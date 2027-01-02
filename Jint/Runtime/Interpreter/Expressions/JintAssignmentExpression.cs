using System.Numerics;
using System.Runtime.CompilerServices;
using Jint.Native;
using Jint.Native.Function;
using Jint.Runtime.Descriptors;
using Jint.Runtime.Environments;

using Environment = Jint.Runtime.Environments.Environment;

namespace Jint.Runtime.Interpreter.Expressions;

internal sealed class JintAssignmentExpression : JintExpression
{
    private readonly JintExpression _left;
    private readonly JintIdentifierExpression? _leftIdentifier;
    private readonly JintMemberExpression? _leftMember;
    private readonly bool _isCompoundMemberEligible;

    // Whether an operand can suspend the frame; no lane that skips the Reference may run then.
    private readonly bool _maySuspend;

    private readonly JintExpression _right;
    private readonly JintTemplateLiteralExpression? _rightTemplate;
    private readonly Operator _operator;

    // A primitive literal right-hand side runs no code, evaluated or converted, so a binding that owned its string
    // before it still does after it. Not a regex literal: that is an object, and converting it runs its toString.
    private readonly bool _rightIsLiteral;

    // Whether the right-hand side is a binary operator, whose GetValue is Evaluate and so puts the current node back.
    private readonly bool _rightIsBinary;

    // For `s = s + t` and a template that begins with `s`, which append as `s += t` does: what the assignment adds to the
    // variable, the `+` or the template. An error is reported there, as the operator or the template reports it. Null for +=.
    private readonly Expression? _appendingExpression;

    // Slot-location cache for the discard-mode fast path; see SlotLocationCache for the
    // validity reasoning (with-statement shadowing, pooling, sharing by function instances).
    private SlotLocationCache _slotCache;

    /// <summary>
    /// What <see cref="TryCompoundSlotValue"/> did. A return value rather than a second out parameter: the discard lane
    /// ignores it, and an address-taken bool there cost the numeric lane that shares the method (TryCompoundUnboxed) a
    /// stack round trip on every compound assignment.
    /// </summary>
    private enum CompoundOutcome : byte
    {
        /// <summary>Declined before evaluating anything, for the next lane to take.</summary>
        Declined,

        /// <summary>Done, and the result is not a string the binding owns.</summary>
        Done,

        /// <summary>Done, and the binding owns the result, so a use of the value must mark it shared.</summary>
        DoneOwned,
    }

    internal JintAssignmentExpression(AssignmentExpression expression) : base(expression)
    {
        _left = Build((Expression) expression.Left);
        _leftIdentifier = _left as JintIdentifierExpression;
        _leftMember = _left as JintMemberExpression;

        _right = Build(expression.Right);
        _rightTemplate = _right as JintTemplateLiteralExpression;
        _operator = expression.Operator;
        _maySuspend = SuspensionPoints.MaySuspend(expression);
        _isCompoundMemberEligible = _leftMember is not null
            && !_maySuspend
            && _operator is not (Operator.NullishCoalescingAssignment or Operator.LogicalAndAssignment or Operator.LogicalOrAssignment);
        _rightIsBinary = expression.Right is NonLogicalBinaryExpression;
        _rightIsLiteral = expression.Right is Literal
        {
            Kind: TokenKind.StringLiteral or TokenKind.NumericLiteral or TokenKind.BooleanLiteral or TokenKind.NullLiteral or TokenKind.BigIntLiteral
        };
    }

    /// <summary>
    /// The append that <c>s = s + t</c> or <c>s = `${s}…`</c> is while <c>s</c> holds a string, for
    /// <see cref="SimpleAssignmentExpression"/>, which enters it at <see cref="TryCompoundSlotValue"/> only.
    /// </summary>
    private JintAssignmentExpression(AssignmentExpression expression, JintIdentifierExpression left, JintExpression right) : base(expression)
    {
        _left = left;
        _leftIdentifier = left;
        _right = right;
        _rightTemplate = expression.Right is TemplateLiteral ? (JintTemplateLiteralExpression) right : null;
        _operator = Operator.AdditionAssignment;
        _rightIsBinary = right._expression is NonLogicalBinaryExpression;
        _appendingExpression = expression.Right;
    }

    internal JintExpression LeftExpression => _left;

    internal JintExpression RightExpression => _right;

    /// <summary>
    /// Whether <c>??=</c>, <c>&amp;&amp;=</c> or <c>||=</c> leaves the target as it is, given its value.
    /// </summary>
    internal bool KeepsLeftValue(JsValue value) => _operator switch
    {
        Operator.NullishCoalescingAssignment => !value.IsNullOrUndefined(),
        Operator.LogicalAndAssignment => !TypeConverter.ToBoolean(value),
        _ => TypeConverter.ToBoolean(value),
    };

    internal static JintExpression Build(AssignmentExpression expression)
    {
        if (PrivateAssignmentExpression.TryBuild(expression) is { } privateAssignment)
        {
            return privateAssignment;
        }

        if (expression.Operator == Operator.Assignment)
        {
            if (expression.Left is DestructuringPattern)
            {
                return new DestructuringPatternAssignmentExpression(expression);
            }

            return new SimpleAssignmentExpression(expression);
        }

        return new JintAssignmentExpression(expression);
    }

    protected override object EvaluateInternal(EvaluationContext context)
    {
        var engine = context.Engine;

        JsValue result;
        CompoundOutcome outcome;

        // Value-producing twin of the discard-mode slot lane (completion-value positions such
        // as eval/script bodies route here even for expression statements). Same gates: the
        // logical/nullish forms short-circuit, overloading and suspension need the Reference.
        if (!_maySuspend
            && _leftIdentifier is not null
            && !context.OperatorOverloadingAllowed
            && _operator is not (Operator.NullishCoalescingAssignment or Operator.LogicalAndAssignment or Operator.LogicalOrAssignment)
            && _slotCache.TryResolve(engine, engine.ExecutionContext.LexicalEnvironment, _leftIdentifier.Identifier, out var slotEnvironment, out var fastSlotIndex)
            && (outcome = TryCompoundSlotValue(context, slotEnvironment, fastSlotIndex, out result)) != CompoundOutcome.Declined)
        {
            return outcome == CompoundOutcome.DoneOwned ? HandOut(result) : result;
        }

        if (_isCompoundMemberEligible
            && !context.OperatorOverloadingAllowed
            && _leftMember!.TryCompoundAssignFast(context, this, out var memberResult))
        {
            return memberResult;
        }

        if (_operator == Operator.AdditionAssignment && _leftIdentifier is not null)
        {
            var appended = TryAppendToIdentifier(context);
            if (appended is not null)
            {
                // The binding owns the result exactly when it is a string still extensible in place: only a claim makes
                // one so, and nothing here claims. Marking it shared only takes that away.
                return appended is JsString.ConcatenatedString { IsExtensibleInPlace: true } ? HandOut(appended) : appended;
            }
        }

        return EvaluateMaterialized(context);
    }

    /// <summary>
    /// The value of this expression is being used (<c>x = (s += t)</c>, <c>f(s += t)</c>, a completion value) and is a
    /// string its binding owns, so it stops being extensible: whatever holds it now must never see it change. The
    /// discard lane does not come through here, which is what keeps a statement-position <c>s += t</c> in place.
    /// </summary>
    private static JsValue HandOut(JsValue value)
    {
        // a type test rather than a cast on the strength of the lane's report; this runs only for an owned result
        if (value is JsString.ConcatenatedString owned)
        {
            owned.MarkShared();
        }

        return value;
    }

    /// <summary>
    /// <c>s += t</c> where <c>s</c> is an identifier the slot lane did not take (a dictionary binding, an outer or eval
    /// environment's binding, a global): one walk that reads the left operand without ending a string's ownership
    /// (<see cref="JintEnvironment.TryGetIdentifierEnvironmentWithBindingValueForAppend"/>), then the right-hand side,
    /// then either an in-place append or the ordinary store. Returns the result, or null when it declines before
    /// evaluating anything: when an operand can suspend (the resume needs the Reference path), under operator overloading,
    /// and when the binding is missing or uninitialized, for <see cref="EvaluateMaterialized"/> to raise the error. A
    /// return value rather than an out parameter, so that the discard lane calls it as it calls EvaluateMaterialized,
    /// with nothing more on its frame.
    /// </summary>
    private JsValue? TryAppendToIdentifier(EvaluationContext context)
    {
        var engine = context.Engine;
        ref readonly var executionContext = ref engine.ExecutionContext;
        if (_maySuspend || context.OperatorOverloadingAllowed)
        {
            return null;
        }

        var strict = executionContext.Strict;
        var identifier = _leftIdentifier!.Identifier;

        if (!JintEnvironment.TryGetIdentifierEnvironmentWithBindingValueForAppend(
                executionContext.LexicalEnvironment,
                identifier,
                strict,
                out var record,
                out var left,
                out var ownsString,
                out var canOwnStrings)
            || left is null)
        {
            return null;
        }

        JsValue result;
        if (canOwnStrings)
        {
            result = AppendToOwningBinding(context, (DeclarativeEnvironment) record, left, ownsString, out var stored);
            if (stored)
            {
                return result;
            }
        }
        else
        {
            result = ComputeCompound(context, left, _right.GetValue(context));
        }

        var lref = engine._referencePool.Rent(record, identifier.Value, strict, thisValue: null);
        engine.PutValue(lref, result);
        engine._referencePool.Return(lref);
        return result;
    }

    /// <summary>
    /// The fully materialized Reference-based path, shared by the value-producing lane's
    /// fallback and the discard lane's fallback (so neither re-runs the fast-path gates).
    /// </summary>
    private JsValue EvaluateMaterialized(EvaluationContext context)
    {
        var engine = context.Engine;
        ref readonly var executionContext = ref engine.ExecutionContext;
        var strict = executionContext.Strict;
        var suspendable = executionContext.Suspendable;

        JsValue originalLeftValue;
        Reference lref;
        if (suspendable is { IsResuming: true }
            && suspendable.Data.TryTake(this, out AssignmentSuspendData? suspendData))
        {
            // Resuming: the left-hand side was evaluated and read before the right-hand side suspended
            // (HandleSuspendedRight), so neither happens again. Re-evaluating would repeat a side effect
            // (obj[++i]), and re-reading would see a write made while the frame was suspended.
            lref = suspendData.Lref;
            originalLeftValue = suspendData.OriginalLeftValue;
        }
        else if (_leftIdentifier is not null && JintEnvironment.TryGetIdentifierEnvironmentWithBindingValue(
                engine.ExecutionContext.LexicalEnvironment,
                _leftIdentifier.Identifier,
                strict,
                out var identifierEnvironment,
                out var temp)
            && temp is not null) // an uninitialized (TDZ) binding reports null; the Reference path below produces the proper ReferenceError
        {
            // The value goes on: as the result where a logical assignment stops here, or to a conversion, whose
            // valueOf receives an arguments object.
            originalLeftValue = JintIdentifierExpression.HandOn(temp);
            lref = engine._referencePool.Rent(identifierEnvironment, _leftIdentifier.Identifier.Value, strict, thisValue: null);
        }
        else
        {
            // fast lookup with binding name failed, we need to go through the reference
            var leftTarget = _left.Evaluate(context);

            // `(await p).x += 1`: the left-hand side suspended and this is the suspension sentinel. It must
            // not be read, and above all must not be parked as the resolved lref below — the resume would
            // then compound into Reference(undefined, undefined) (sebastienros/jint#4086). Nothing is
            // parked, so the resume re-evaluates the left-hand side; the member link parks its own already
            // resolved base, so a side-effecting object expression still runs once.
            if (context.IsSuspended())
            {
                engine._referencePool.Return(leftTarget as Reference);
                return JsValue.Undefined;
            }

            lref = (leftTarget as Reference)!;
            if (lref is null)
            {
                Throw.ReferenceError(context.Engine.Realm, "Invalid left-hand side in assignment");
            }
            originalLeftValue = context.Engine.GetValue(lref, returnReferenceToPool: false);
        }

        JsValue newLeftValue;
        switch (_operator)
        {
            case Operator.NullishCoalescingAssignment:
                {
                    if (KeepsLeftValue(originalLeftValue))
                    {
                        engine._referencePool.Return(lref);
                        return originalLeftValue;
                    }

                    var rval = NamedEvaluation(context, _right);
                    if (context.IsSuspended())
                    {
                        HandleSuspendedRight(engine, suspendable, lref, originalLeftValue);
                        return rval;
                    }

                    newLeftValue = rval;
                    break;
                }

            case Operator.LogicalAndAssignment:
                {
                    if (KeepsLeftValue(originalLeftValue))
                    {
                        engine._referencePool.Return(lref);
                        return originalLeftValue;
                    }

                    var rval = NamedEvaluation(context, _right);
                    if (context.IsSuspended())
                    {
                        HandleSuspendedRight(engine, suspendable, lref, originalLeftValue);
                        return rval;
                    }

                    newLeftValue = rval;
                    break;
                }

            case Operator.LogicalOrAssignment:
                {
                    if (KeepsLeftValue(originalLeftValue))
                    {
                        engine._referencePool.Return(lref);
                        return originalLeftValue;
                    }

                    var rval = NamedEvaluation(context, _right);
                    if (context.IsSuspended())
                    {
                        HandleSuspendedRight(engine, suspendable, lref, originalLeftValue);
                        return rval;
                    }

                    newLeftValue = rval;
                    break;
                }

            default:
                {
                    var rval = _right.GetValue(context);
                    if (context.IsSuspended())
                    {
                        HandleSuspendedRight(engine, suspendable, lref, originalLeftValue);
                        return rval;
                    }

                    JsValue? overloaded = null;
                    if (context.OperatorOverloadingAllowed)
                    {
                        overloaded = EvaluateOperatorOverloading(context, originalLeftValue, rval);
                    }

                    newLeftValue = overloaded ?? ComputeCompound(context, originalLeftValue, rval);
                    break;
                }
        }

        engine.PutValue(lref, newLeftValue);

        engine._referencePool.Return(lref);
        return newLeftValue;
    }

    /// <summary>
    /// Runs the right-hand side of <c>s += t</c> and appends it, where <c>s</c> is a declarative binding that may own
    /// its string (see <see cref="JsString.ConcatenatedString"/>): a string it owns and nothing has read is extended in place and
    /// nothing is stored; any string result the append creates is stored owned, so the next append can be. Reports
    /// in <paramref name="stored"/> whether the binding already holds the result, so the caller skips its store and,
    /// if the value is used, marks it shared. (It is held but not owned only if the claim was refused, which never
    /// happens to a string the append has just created; marking it shared again would be harmless.)
    /// </summary>
    private JsValue AppendToOwningBinding(
        EvaluationContext context,
        DeclarativeEnvironment environment,
        JsValue left,
        bool ownsString,
        out bool stored)
    {
        var name = _leftIdentifier!.Identifier.Key;
        JsValue result;
        if (left is JsString.ConcatenatedString concatenated)
        {
            // ComputeCompound's string path, taken here so the string can be extended in place: the left operand is a
            // string, so ToPrimitive leaves it as it is and the integer lane cannot apply. The right-hand side and its
            // ToPrimitive may run user code, which may read the binding (ending its ownership) or assign it, so
            // ownership is checked after them - by a second lookup, unless the right-hand side is a literal and ran
            // nothing. It may also append to the binding, which leaves it owning the same string, only longer: the
            // length says so, and the append then starts from the text as it was read.
            var length = concatenated.Length;
            string? text;
            double number = 0;
            if (_rightTemplate is null)
            {
                text = EvaluateRightText(context, out number);
            }
            else
            {
                text = AppendTemplate(context, _rightTemplate, environment, slots: null, slotIndex: -1, concatenated);
                if (text is null)
                {
                    stored = true;
                    return concatenated;
                }
            }

            if (ownsString
                && concatenated.IsExtensibleInPlace
                && concatenated.Length == length
                && (_rightIsLiteral || environment.StillOwns(name, concatenated)))
            {
                Append(concatenated, context, text, number);
                stored = true;
                return concatenated;
            }

            result = concatenated.AsReadAt(length).Append(context.Engine.Realm, text ?? TypeConverter.ToString(number));
        }
        else
        {
            result = ComputeCompound(context, JintIdentifierExpression.HandOn(left), _right.GetValue(context));
        }

        // A string the append has just created is held by nothing else, so the binding can own it. Only when the left
        // operand is itself a string is the append's receiver the left operand, so that a result other than it is new:
        // otherwise the receiver is ToPrimitive's answer, which may be any existing string, and an empty append
        // returns its receiver.
        stored = left is JsString
                 && result is JsString.ConcatenatedString produced
                 && !ReferenceEquals(produced, left)
                 && environment.TryStoreOwnedString(name, produced);
        return result;
    }

    /// <summary>
    /// Computes the result of a compound assignment operator (everything except the
    /// logical/nullish forms, which short-circuit before evaluating the right operand).
    /// Operands are fully evaluated; shared by the materialized and discard-mode lanes.
    /// </summary>
    private JsValue ComputeCompound(EvaluationContext context, JsValue originalLeftValue, JsValue rval)
    {
        switch (_operator)
        {
            case Operator.AdditionAssignment:
                {
                    if (originalLeftValue.IsNumber() && rval.IsNumber())
                    {
                        return JsNumber.Create(((JsNumber) originalLeftValue)._value + ((JsNumber) rval)._value);
                    }

                    var lprim = TypeConverter.ToPrimitive(originalLeftValue);
                    var rprim = TypeConverter.ToPrimitive(rval);

                    if (lprim.IsString() || rprim.IsString())
                    {
                        if (lprim is not JsString jsString)
                        {
                            jsString = JsString.Create(TypeConverter.ToString(lprim));
                        }

                        // A new value: the receiver, and whatever else holds it, keeps its text. Append
                        // itself refuses a result past JsString.MaxLength, before allocating it.
                        // Deliberately not checked here: reading the receiver's Length at this call site
                        // costs a virtual dispatch on every `s += t`, which the override does not, because
                        // it already holds the field it measures. A long right operand with no flat text yet is
                        // copied from its chunks rather than flattened (ConcatenatedString.CopiesThroughBuffer).
                        return rprim is JsString.ConcatenatedString { CopiesThroughBuffer: true } longText
                            ? jsString.Append(context.Engine.Realm, longText)
                            : jsString.Append(context.Engine.Realm, TypeConverter.ToString(rprim));
                    }

                    if (JintBinaryExpression.AreNonBigIntOperands(originalLeftValue, rval))
                    {
                        return JsNumber.Create(TypeConverter.ToNumber(lprim) + TypeConverter.ToNumber(rprim));
                    }

                    JintBinaryExpression.AssertValidBigIntArithmeticOperands(lprim, rprim);
                    return JsBigInt.Create(TypeConverter.ToBigInt(lprim) + TypeConverter.ToBigInt(rprim));
                }

            case Operator.SubtractionAssignment:
                {
                    if (originalLeftValue.IsNumber() && rval.IsNumber())
                    {
                        return JsNumber.Create(((JsNumber) originalLeftValue)._value - ((JsNumber) rval)._value);
                    }

                    var leftNumeric = TypeConverter.ToNumeric(originalLeftValue);
                    var rightNumeric = TypeConverter.ToNumeric(rval);

                    if (JintBinaryExpression.AreNonBigIntOperands(leftNumeric, rightNumeric))
                    {
                        return JsNumber.Create(leftNumeric.AsNumber() - rightNumeric.AsNumber());
                    }

                    JintBinaryExpression.AssertValidBigIntArithmeticOperands(leftNumeric, rightNumeric);
                    return JsBigInt.Create(TypeConverter.ToBigInt(leftNumeric) - TypeConverter.ToBigInt(rightNumeric));
                }

            case Operator.MultiplicationAssignment:
                {
                    if (originalLeftValue.IsNumber() && rval.IsNumber())
                    {
                        return JsNumber.Create(((JsNumber) originalLeftValue)._value * ((JsNumber) rval)._value);
                    }

                    var leftNumeric = TypeConverter.ToNumeric(originalLeftValue);
                    var rightNumeric = TypeConverter.ToNumeric(rval);

                    if (JintBinaryExpression.AreNonBigIntOperands(leftNumeric, rightNumeric))
                    {
                        return leftNumeric.AsNumber() * rightNumeric.AsNumber();
                    }

                    JintBinaryExpression.AssertValidBigIntArithmeticOperands(leftNumeric, rightNumeric);
                    return JsBigInt.Create(TypeConverter.ToBigInt(leftNumeric) * TypeConverter.ToBigInt(rightNumeric));
                }

            case Operator.DivisionAssignment:
                if (originalLeftValue.IsNumber() && rval.IsNumber())
                {
                    return JsNumber.Create(((JsNumber) originalLeftValue)._value / ((JsNumber) rval)._value);
                }
                return Divide(context, TypeConverter.ToNumeric(originalLeftValue), TypeConverter.ToNumeric(rval));

            case Operator.RemainderAssignment:
                return Remainder(context, originalLeftValue, rval);

            case Operator.BitwiseAndAssignment:
                if (originalLeftValue.IsNumber() && rval.IsNumber())
                {
                    return JsNumber.Create(TypeConverter.ToInt32(((JsNumber) originalLeftValue)._value) & TypeConverter.ToInt32(((JsNumber) rval)._value));
                }
                return JintBinaryExpression.EvaluateBitwiseOperation(context.Engine, Operator.BitwiseAnd, TypeConverter.ToNumeric(originalLeftValue), TypeConverter.ToNumeric(rval), _left._expression);

            case Operator.BitwiseOrAssignment:
                if (originalLeftValue.IsNumber() && rval.IsNumber())
                {
                    return JsNumber.Create(TypeConverter.ToInt32(((JsNumber) originalLeftValue)._value) | TypeConverter.ToInt32(((JsNumber) rval)._value));
                }
                return JintBinaryExpression.EvaluateBitwiseOperation(context.Engine, Operator.BitwiseOr, TypeConverter.ToNumeric(originalLeftValue), TypeConverter.ToNumeric(rval), _left._expression);

            case Operator.BitwiseXorAssignment:
                if (originalLeftValue.IsNumber() && rval.IsNumber())
                {
                    return JsNumber.Create(TypeConverter.ToInt32(((JsNumber) originalLeftValue)._value) ^ TypeConverter.ToInt32(((JsNumber) rval)._value));
                }
                return JintBinaryExpression.EvaluateBitwiseOperation(context.Engine, Operator.BitwiseXor, TypeConverter.ToNumeric(originalLeftValue), TypeConverter.ToNumeric(rval), _left._expression);

            case Operator.LeftShiftAssignment:
                if (originalLeftValue.IsNumber() && rval.IsNumber())
                {
                    return JsNumber.Create(TypeConverter.ToInt32(((JsNumber) originalLeftValue)._value) << (int) (TypeConverter.ToUint32(((JsNumber) rval)._value) & 0x1F));
                }
                return JintBinaryExpression.EvaluateBitwiseOperation(context.Engine, Operator.LeftShift, TypeConverter.ToNumeric(originalLeftValue), TypeConverter.ToNumeric(rval), _left._expression);

            case Operator.RightShiftAssignment:
                if (originalLeftValue.IsNumber() && rval.IsNumber())
                {
                    return JsNumber.Create(TypeConverter.ToInt32(((JsNumber) originalLeftValue)._value) >> (int) (TypeConverter.ToUint32(((JsNumber) rval)._value) & 0x1F));
                }
                return JintBinaryExpression.EvaluateBitwiseOperation(context.Engine, Operator.RightShift, TypeConverter.ToNumeric(originalLeftValue), TypeConverter.ToNumeric(rval), _left._expression);

            case Operator.UnsignedRightShiftAssignment:
                if (originalLeftValue.IsNumber() && rval.IsNumber())
                {
                    return JsNumber.Create(TypeConverter.ToUint32(((JsNumber) originalLeftValue)._value) >> (int) (TypeConverter.ToUint32(((JsNumber) rval)._value) & 0x1F));
                }
                return JintBinaryExpression.EvaluateBitwiseOperation(context.Engine, Operator.UnsignedRightShift, TypeConverter.ToNumeric(originalLeftValue), TypeConverter.ToNumeric(rval), _left._expression);

            case Operator.ExponentiationAssignment:
                return JintBinaryExpression.Exponentiate(context, TypeConverter.ToNumeric(originalLeftValue), TypeConverter.ToNumeric(rval));

            default:
                Throw.NotImplementedException();
                return null!;
        }
    }

    internal override bool HasDiscardFastPath => true;

    internal override void EvaluateAndDiscard(EvaluationContext context)
    {
        var oldSyntaxElement = context.LastSyntaxElement;
        context.PrepareFor(_expression);

        if (!TryCompoundUnboxed(context)
            && !(_isCompoundMemberEligible
                && !context.OperatorOverloadingAllowed
                && _leftMember!.TryCompoundAssignFast(context, this, out _))
            && (_operator != Operator.AdditionAssignment || _leftIdentifier is null || TryAppendToIdentifier(context) is null))
        {
            // straight to the materialized path — TryCompoundUnboxed already ran the same
            // gates and slot resolution EvaluateInternal's fast lane would repeat
            EvaluateMaterialized(context);
        }

        context.LastSyntaxElement = oldSyntaxElement;
    }

    /// <summary>
    /// Discard-mode fast path: a numeric compound assignment to a slot-stored number binding
    /// computes on raw doubles and stores unboxed, with no materialization of the old or new
    /// value; other slot-stored values complete through <see cref="TryCompoundSlotValue"/>.
    /// The right-hand side runs exactly once. Everything that needs the full semantics
    /// (operator overloading, an operand that can suspend, logical/nullish forms, TDZ, const,
    /// dictionary/global/object environments) falls back before any evaluation.
    /// </summary>
    private bool TryCompoundUnboxed(EvaluationContext context)
    {
        var engine = context.Engine;
        if (_leftIdentifier is null
            || context.OperatorOverloadingAllowed
            || _maySuspend
            || _operator is Operator.NullishCoalescingAssignment or Operator.LogicalAndAssignment or Operator.LogicalOrAssignment)
        {
            return false;
        }

        if (!_slotCache.TryResolve(engine, engine.ExecutionContext.LexicalEnvironment, _leftIdentifier.Identifier, out var declarativeEnvironment, out var slotIndex))
        {
            return false;
        }

        if (!declarativeEnvironment.TryGetNumberSlot(slotIndex, out var left))
        {
            return TryCompoundSlotValue(context, declarativeEnvironment, slotIndex, out _) != CompoundOutcome.Declined;
        }

        var rval = _right.EvaluateNumberOrValue(context, out var right);

        if (rval is null && _operator != Operator.ExponentiationAssignment)
        {
            declarativeEnvironment.SetNumberSlot(slotIndex, ComputeCompoundNumber(left, right));
            return true;
        }

        // rare: number op= non-number (string concat, BigInt mix error, exponentiation)
        var newLeftValue = ComputeCompound(context, JsNumber.Create(left), rval ?? JsNumber.Create(right));
        declarativeEnvironment.SetMutableBinding(_leftIdentifier.Identifier.Key, newLeftValue, context.Engine.ExecutionContext.Strict);
        return true;
    }

    /// <summary>
    /// Evaluates the right-hand side and applies the operator to a left operand that is a Number: null and the result in
    /// <paramref name="number"/> when both operands are Numbers, and the result itself otherwise. Only for a node whose
    /// operands cannot suspend, without operator overloading.
    /// </summary>
    internal JsValue? EvaluateCompoundNumberOrValue(EvaluationContext context, double left, out double number)
    {
        var rval = EvaluateOperandNumberOrValue(context, _right, _rightIsBinary, out var right);
        if (rval is null && _operator != Operator.ExponentiationAssignment)
        {
            number = ComputeCompoundNumber(left, right);
            return null;
        }

        number = 0;
        return ComputeCompound(context, JsNumber.Create(left), rval ?? JsNumber.Create(right));
    }

    /// <summary>
    /// Evaluates the right-hand side and applies the operator to the value of the member that is assigned. A Number on
    /// the left takes the right-hand side unboxed, so that <c>o.x += a * b</c> makes one box, the one that is stored.
    /// The conditions are those of <see cref="EvaluateCompoundNumberOrValue"/>.
    /// </summary>
    internal JsValue EvaluateCompoundValue(EvaluationContext context, JsValue left)
    {
        if (NumberOrValue(left, out var leftNumber) is null)
        {
            return EvaluateCompoundNumberOrValue(context, leftNumber, out var number) ?? JsNumber.Create(number);
        }

        return ComputeCompound(context, left, _right.GetValue(context));
    }

    /// <summary>
    /// The right-hand side of <c>s += t</c> as text, or null and a number, which the append then writes without a string of
    /// its own. Only for a node whose operands cannot suspend, without operator overloading.
    /// </summary>
    private string? EvaluateRightText(EvaluationContext context, out double number)
    {
        var rval = EvaluateOperandNumberOrValue(context, _right, _rightIsBinary, out number);
        if (_appendingExpression is not null)
        {
            context.LastSyntaxElement = _appendingExpression;
        }

        return rval is null ? null : TypeConverter.ToString(TypeConverter.ToPrimitive(rval));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Append(JsString.ConcatenatedString owned, EvaluationContext context, string? text, double number)
    {
        if (text is null)
        {
            owned.AppendInPlace(context.Engine.Realm, number);
        }
        else
        {
            owned.AppendInPlace(context.Engine.Realm, text);
        }
    }

    /// <summary>
    /// Evaluates <paramref name="template"/>, the right-hand side of <c>s += `…`</c>, and appends its parts to
    /// <paramref name="owned"/> without making a string of them. Returns the text instead when the string can no longer be
    /// extended in place, or when a long part was joined rather than copied, and null when it has appended it.
    /// </summary>
    /// <param name="context">The context of the running script.</param>
    /// <param name="template">The right-hand side.</param>
    /// <param name="environment">The environment of the binding.</param>
    /// <param name="slots">The slots the binding was found in, or null to look it up by name.</param>
    /// <param name="slotIndex">Its index in <paramref name="slots"/>.</param>
    /// <param name="owned">The string the binding held before the template ran.</param>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private string? AppendTemplate(
        EvaluationContext context,
        JintTemplateLiteralExpression template,
        DeclarativeEnvironment environment,
        Binding[]? slots,
        int slotIndex,
        JsString.ConcatenatedString owned)
    {
        var length = owned.Length;
        var oldSyntaxElement = context.LastSyntaxElement;

        var parts = StartTemplate(context, template, length, out var startIndex);
        try
        {
            template.EvaluateParts(context, ref parts, startIndex);
            context.LastSyntaxElement = oldSyntaxElement;

            if (parts.Deferred is null
                && owned.IsExtensibleInPlace
                && owned.Length == length
                && (slots is null
                    ? environment.StillOwns(_leftIdentifier!.Identifier.Key, owned)
                    : SlotStillOwns(environment, slots, slotIndex, owned)))
            {
                owned.AppendInPlace(context.Engine.Realm, parts.Text);
                return null;
            }

            return parts.ToJsString().ToString();
        }
        finally
        {
            parts.Dispose();
        }
    }

    /// <summary>
    /// The builder for <paramref name="template"/>, and where to start in it: after the first substitution when that is the
    /// variable itself, whose text then counts for the length limit as it does when the template is evaluated whole.
    /// </summary>
    private ConcatenationBuilder StartTemplate(EvaluationContext context, JintTemplateLiteralExpression template, int leftLength, out int startIndex)
    {
        if (_appendingExpression is null)
        {
            context.PrepareFor(template._expression);
            startIndex = 0;
            return new ConcatenationBuilder(context);
        }

        // where reading the variable leaves it
        context.PrepareFor(template._templateLiteralExpression.Expressions[0]);
        startIndex = 1;
        return new ConcatenationBuilder(context, leftLength);
    }

    /// <summary>
    /// <c>s = s + t</c>, or a template that begins with <c>s</c>, while <c>s</c> holds a string that no append has made. A
    /// short result is one the variable can own, as that of <c>s += t</c> is, so that the next append extends it. A long one
    /// is joined without copying, as the operator and the template do; <paramref name="isNew"/> is then false, because the
    /// result may be one of the operands.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private JsString AppendToFirst(EvaluationContext context, JsString left, out bool isNew)
    {
        JsString right;
        var leftLength = left.Length;
        if (_rightTemplate is null)
        {
            var rval = _right.GetValue(context);
            context.LastSyntaxElement = _appendingExpression!;
            right = TypeConverter.ToJsString(TypeConverter.ToPrimitive(rval));
            if ((long) leftLength + right.Length > JsString.MaxLength)
            {
                Throw.RangeError(context.Engine.Realm, "Invalid string length");
            }
        }
        else
        {
            var oldSyntaxElement = context.LastSyntaxElement;
            var parts = StartTemplate(context, _rightTemplate, leftLength, out var startIndex);
            try
            {
                _rightTemplate.EvaluateParts(context, ref parts, startIndex);
                right = parts.ToJsString();
            }
            finally
            {
                parts.Dispose();
            }

            context.LastSyntaxElement = oldSyntaxElement;
        }

        isNew = leftLength + right.Length < JsString.MinDeferredConcatenationLength;
        return isNew ? left.Append(context.Engine.Realm, right.ToString()) : JsString.Concat(left, right, context);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool SlotStillOwns(DeclarativeEnvironment environment, Binding[] slots, int slotIndex, JsString.ConcatenatedString owned)
    {
        ref var binding = ref slots[slotIndex];
        return ReferenceEquals(environment._slots, slots) && binding.OwnsString && ReferenceEquals(binding.PeekValue, owned);
    }

    /// <summary>
    /// The operator applied to two Numbers, for every compound assignment but <c>**=</c> and the logical ones.
    /// Inlined, so that <see cref="TryCompoundUnboxed"/> stays one method.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private double ComputeCompoundNumber(double left, double right)
    {
        double result;
        switch (_operator)
        {
            case Operator.AdditionAssignment:
                result = left + right;
                break;
            case Operator.SubtractionAssignment:
                result = left - right;
                break;
            case Operator.MultiplicationAssignment:
                result = left * right;
                break;
            case Operator.DivisionAssignment:
                // IEEE 754 division matches the ECMAScript algorithm for all special cases
                result = left / right;
                break;
            case Operator.RemainderAssignment:
                // int32 lane avoids native fmod for integral operands; the fallback IEEE 754
                // remainder (fmod) matches the ECMAScript algorithm for all special cases
                result = RemainderUnboxed(left, right);
                break;
            case Operator.BitwiseAndAssignment:
                result = JintBinaryExpression.EvaluateBitwiseDouble(Operator.BitwiseAnd, left, right);
                break;
            case Operator.BitwiseOrAssignment:
                result = JintBinaryExpression.EvaluateBitwiseDouble(Operator.BitwiseOr, left, right);
                break;
            case Operator.BitwiseXorAssignment:
                result = JintBinaryExpression.EvaluateBitwiseDouble(Operator.BitwiseXor, left, right);
                break;
            case Operator.LeftShiftAssignment:
                result = JintBinaryExpression.EvaluateBitwiseDouble(Operator.LeftShift, left, right);
                break;
            case Operator.RightShiftAssignment:
                result = JintBinaryExpression.EvaluateBitwiseDouble(Operator.RightShift, left, right);
                break;
            case Operator.UnsignedRightShiftAssignment:
                result = JintBinaryExpression.EvaluateBitwiseDouble(Operator.UnsignedRightShift, left, right);
                break;
            default:
                Throw.NotImplementedException();
                return 0;
        }

        return result;
    }

    /// <summary>
    /// Fast path for compound assignment to a slot-stored non-number binding (the string
    /// `s += "x"` loop shape), shared by the discard lane and the value-producing lane:
    /// reads the slot directly, runs the right-hand side exactly once, and either extends a string the
    /// slot owns in place (see <see cref="JsString.ConcatenatedString"/>) or writes the result back
    /// through the same slot (or <see cref="DeclarativeEnvironment.SetMutableBinding(Key, JsValue, bool)"/>
    /// when the right-hand side replaced the slot array). Bails before any evaluation for const
    /// (mutable check) and TDZ/unboxed bindings so the slow path produces the exact error ordering.
    /// </summary>
    private CompoundOutcome TryCompoundSlotValue(EvaluationContext context, DeclarativeEnvironment environment, int slotIndex, out JsValue result)
    {
        result = null!;

        // bounds-checked like the identifier slot-cache read path: a cached index is
        // deterministic per AST node, but a stale/torn cache must fall back, not throw
        var slots = environment._slots;
        if (slots is null || (uint) slotIndex >= (uint) slots.Length)
        {
            return CompoundOutcome.Declined;
        }

        ref var binding = ref slots[slotIndex];
        if (!binding.MutableAndMayOwnString || !binding.HasReferenceValue)
        {
            return TryCompoundGlobalSlotValue(context, ref binding, out result) ? CompoundOutcome.Done : CompoundOutcome.Declined;
        }

        // The lane's own read of its operand, which it hands nowhere but into its result: a string the slot owns
        // stays owned, so it can be extended in place below. The right-hand side can do that too, by appending to the
        // same variable, so the operand is the text up to the length it has here, whatever the operator.
        var originalLeftValue = binding.PeekValue!;
        var concatenated = originalLeftValue as JsString.ConcatenatedString;
        var length = concatenated is null ? 0 : concatenated.Length;

        JsValue newLeftValue;
        var isNew = originalLeftValue is JsString;
        if (concatenated is not null && _operator == Operator.AdditionAssignment)
        {
            // ComputeCompound's string path, taken here so the string can be extended in place: the left operand is
            // a string, so ToPrimitive leaves it as it is and the integer lane cannot apply. ToPrimitive of the
            // right-hand side may run user code, which may read the binding (ending its ownership) or assign it, so
            // ownership is checked after it, against the slot itself.
            string? text;
            double number = 0;
            if (_rightTemplate is null)
            {
                text = EvaluateRightText(context, out number);
            }
            else
            {
                text = AppendTemplate(context, _rightTemplate, environment, slots, slotIndex, concatenated);
                if (text is null)
                {
                    result = concatenated;
                    return CompoundOutcome.DoneOwned;
                }
            }

            if (concatenated.IsExtensibleInPlace
                && concatenated.Length == length
                && SlotStillOwns(environment, slots, slotIndex, concatenated))
            {
                Append(concatenated, context, text, number);
                result = concatenated;
                return CompoundOutcome.DoneOwned;
            }

            newLeftValue = concatenated.AsReadAt(length).Append(context.Engine.Realm, text ?? TypeConverter.ToString(number));
        }
        else if (_appendingExpression is not null)
        {
            newLeftValue = AppendToFirst(context, (JsString) originalLeftValue, out isNew);
        }
        else
        {
            var rval = _right.GetValue(context);
            newLeftValue = ComputeCompound(context, concatenated is null ? originalLeftValue : concatenated.AsReadAt(length), rval);
        }

        // Through the slot already resolved, re-validated as TryAssignSlot does; the full store only if the
        // right-hand side replaced the slot array or changed the binding's state. A string the append has just
        // created is held by nothing else, so the slot owns it and the next append can extend it in place. Only
        // when the left operand is itself a string is the append's receiver the left operand, so that a result
        // other than it is new: otherwise the receiver is ToPrimitive's answer, which may be any existing string,
        // and an empty append returns its receiver.
        var outcome = CompoundOutcome.Done;
        if (ReferenceEquals(environment._slots, slots) && binding.Mutable && binding.IsInitialized())
        {
            binding = isNew
                      && newLeftValue is JsString.ConcatenatedString produced
                      && !ReferenceEquals(produced, originalLeftValue)
                ? binding.ChangeValueOwned(produced)
                : binding.ChangeValue(newLeftValue);
            if (binding.OwnsString)
            {
                outcome = CompoundOutcome.DoneOwned;
            }
        }
        else
        {
            environment.SetMutableBinding(_leftIdentifier!.Identifier.Key, newLeftValue, context.Engine.ExecutionContext.Strict);
        }

        result = newLeftValue;
        return outcome;
    }

    /// <summary>
    /// The part of <see cref="TryCompoundSlotValue"/> for what a script declares at its top level, which never owns a
    /// string (<see cref="BindingFlags.NeverOwnsString"/>), so that every result is a new value. Declines, before
    /// evaluating anything, every other binding that comes here: a constant or one in its temporal dead zone.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private bool TryCompoundGlobalSlotValue(EvaluationContext context, ref Binding binding, out JsValue result)
    {
        if (!binding.Mutable || !binding.HasReferenceValue)
        {
            result = null!;
            return false;
        }

        // The binding is where it was, mutable and initialized, after the right-hand side has run: script cannot delete it,
        // its segment keeps its slots, and RestoreGlobalSnapshot, which takes segments away, refuses to run during an
        // evaluation.
        result = ComputeCompound(context, binding.PeekValue!, _right.GetValue(context));
        binding = binding.ChangeValue(result);
        return true;
    }

    /// <summary>
    /// The right-hand side suspended on a <c>yield</c> or an <c>await</c>: parks the Reference and the value read from
    /// it, which the resume combines with in place of evaluating and reading the left-hand side again. That holds for
    /// an identifier as much as for a member expression: evaluating an identifier has no side effect, but the
    /// specification reads the value once, before the right-hand side
    /// (https://tc39.es/ecma262/#sec-assignment-operators-runtime-semantics-evaluation), so a write made while the
    /// frame was suspended must not reach the result, and the store goes to the binding resolved then
    /// (sebastienros/jint#4268). Only the suspension path comes here; a right-hand side that does not suspend never
    /// touches the parked state.
    /// </summary>
    private void HandleSuspendedRight(Engine engine, ISuspendable? suspendable, Reference lref, JsValue originalLeftValue)
    {
        if (suspendable is not null)
        {
            var data = suspendable.Data.GetOrCreate<AssignmentSuspendData>(this);
            data.Lref = lref;
            data.OriginalLeftValue = originalLeftValue;
        }
        else
        {
            engine._referencePool.Return(lref);
        }
    }

    /// <summary>
    /// The result of the CLR operator that the two values select, or <see langword="null"/> if there is none. It takes
    /// the right-hand side as a value, because that runs once whether an operator applies or not.
    /// </summary>
    private JsValue? EvaluateOperatorOverloading(EvaluationContext context, JsValue originalLeftValue, JsValue rval)
    {
        string? operatorClrName = null;
        switch (_operator)
        {
            case Operator.AdditionAssignment:
                operatorClrName = "op_Addition";
                break;
            case Operator.SubtractionAssignment:
                operatorClrName = "op_Subtraction";
                break;
            case Operator.MultiplicationAssignment:
                operatorClrName = "op_Multiply";
                break;
            case Operator.DivisionAssignment:
                operatorClrName = "op_Division";
                break;
            case Operator.RemainderAssignment:
                operatorClrName = "op_Modulus";
                break;
            case Operator.BitwiseAndAssignment:
                operatorClrName = "op_BitwiseAnd";
                break;
            case Operator.BitwiseOrAssignment:
                operatorClrName = "op_BitwiseOr";
                break;
            case Operator.BitwiseXorAssignment:
                operatorClrName = "op_ExclusiveOr";
                break;
            case Operator.LeftShiftAssignment:
                operatorClrName = "op_LeftShift";
                break;
            case Operator.RightShiftAssignment:
                operatorClrName = "op_RightShift";
                break;
            case Operator.UnsignedRightShiftAssignment:
                operatorClrName = "op_UnsignedRightShift";
                break;
            case Operator.ExponentiationAssignment:
            case Operator.Assignment:
            default:
                break;
        }

        if (operatorClrName is not null
            && JintBinaryExpression.TryOperatorOverloading(context, originalLeftValue, rval, operatorClrName, out var result))
        {
            return JsValue.FromObject(context.Engine, result);
        }

        return null;
    }

    private JsValue NamedEvaluation(EvaluationContext context, JintExpression expression)
    {
        // IsIdentifierRef is false for a CoverParenthesizedExpression. Acornima strips parens by default,
        // but the AssignmentExpression's Range starts at the leading '(' while the inner Identifier's Range
        // starts after it — so a positional difference indicates the LHS was parenthesized.
        if (expression._expression.IsAnonymousFunctionDefinition()
            && _left._expression.Type == NodeType.Identifier
            && _left._expression.Range.Start == _expression.Range.Start)
        {
            var name = ((Identifier) _left._expression).Name;
            if (expression is JintClassExpression classExpression)
            {
                return classExpression.EvaluateWithName(context, name);
            }

            var rval = expression.GetValue(context);
            ((Function) rval).SetFunctionName(name);
            return rval;
        }

        return expression.GetValue(context);
    }

    internal sealed class SimpleAssignmentExpression : JintExpression
    {
        private JintExpression _left = null!;
        private JintExpression _right = null!;

        private JintIdentifierExpression? _leftIdentifier;
        private bool _evalOrArguments;
        private bool _leftIsCoverParenthesized;
        private bool _initialized;

        // Unboxed numeric assignment fast path (WS-5): `lhs = a op b` where lhs is a number-slot
        // identifier and a, b are each a number-slot identifier or a numeric literal, for op in
        // {+,-,*,/,%}. Eligibility is decided once in Initialize; everything else falls through.
        private bool _numericFastPath;
        private Operator _numericOperator;
        private SlotLocationCache _lhsSlotCache;
        private JintIdentifierExpression? _numericLeftId;   // null => use _numericLeftLiteral
        private double _numericLeftLiteral;
        private JintIdentifierExpression? _numericRightId;  // null => use _numericRightLiteral
        private double _numericRightLiteral;

        // Whether the assignment has the structural shape `identifier = (id|lit) op (id|lit)` for an
        // arithmetic op. Computed eagerly (from the AST, before the lazy Initialize) so HasDiscardFastPath
        // only routes this shape through EvaluateAndDiscard; every other assignment keeps its exact path.
        private readonly bool _structurallyNumeric;
        private readonly bool _hasIdentifierLeft;
        private readonly bool _maySuspend;

        // Sum-of-products right-hand sides (the 3d-cube matrix kernels) evaluate on raw doubles
        // and box once instead of per binary node; see JintBinaryExpression.SumOfProductsLane.
        private JintBinaryExpression.SumOfProductsLane? _rightSumOfProducts;

        // Whether this is `s = s + t` or a template that begins with `s`, and the append it is while s holds a string,
        // made when that is first seen.
        private bool _mayAppend;
        private JintAssignmentExpression? _append;

        // Right-hand-side shape, decided once in Initialize. Both are pure AST properties, but the
        // slot-store lane re-tested them on every assignment: `right is JintClassExpression` plus an
        // IsAnonymousFunctionDefinition() node probe before evaluating, and IsFunctionDefinition()
        // plus another type test after. Assignment is the most frequently executed expression form
        // in the interpreter, so both move to fields.
        private bool _rightIsAnonymousClassExpression;
        private bool _rightNeedsFunctionName;

        public SimpleAssignmentExpression(AssignmentExpression expression) : base(expression)
        {
            _hasIdentifierLeft = expression.Left is Identifier;
            _structurallyNumeric = IsNumericAssignmentShape(expression);
            _maySuspend = SuspensionPoints.MaySuspend(expression);
        }

        private static bool IsNumericAssignmentShape(AssignmentExpression expression)
        {
            if (expression.Left is not Identifier || expression.Right is not NonLogicalBinaryExpression binary)
            {
                return false;
            }

            // All five operators produce identical results on the raw-double and boxed paths:
            // IEEE arithmetic is the spec algorithm, the boxed integer-multiply arm routes zero
            // products through double math to preserve -0, and an unboxed slot stores -0 exactly.
            switch (binary.Operator)
            {
                case Operator.Addition:
                case Operator.Subtraction:
                case Operator.Multiplication:
                case Operator.Division:
                case Operator.Remainder:
                    return IsIdentifierOrNumericLiteral(binary.Left) && IsIdentifierOrNumericLiteral(binary.Right);
                default:
                    return false;
            }
        }

        private static bool IsIdentifierOrNumericLiteral(Expression node) => node is Identifier or NumericLiteral;

        private void Initialize()
        {
            var assignmentExpression = (AssignmentExpression) _expression;
            _left = Build((Expression) assignmentExpression.Left);
            _leftIdentifier = _left as JintIdentifierExpression;
            _evalOrArguments = _leftIdentifier?.HasEvalOrArguments == true;

            // IsIdentifierRef is false for a CoverParenthesizedExpression. Acornima strips parens by default,
            // so we detect them by comparing ranges: the AssignmentExpression starts at the leading '(' but
            // the inner Identifier starts after it.
            _leftIsCoverParenthesized = _left._expression.Range.Start != assignmentExpression.Range.Start;

            _right = Build(assignmentExpression.Right);

            _rightIsAnonymousClassExpression = _right is JintClassExpression
                                               && _right._expression.IsAnonymousFunctionDefinition();
            _rightNeedsFunctionName = _right._expression.IsFunctionDefinition()
                                      && _right is not JintClassExpression;

            _mayAppend = _leftIdentifier is not null
                         && !_maySuspend
                         && !_evalOrArguments
                         && !_leftIsCoverParenthesized
                         && IsAppendToItself(assignmentExpression);

            TryEnableNumericFastPath(assignmentExpression);
            if (_leftIdentifier is null)
            {
                _rightSumOfProducts = JintBinaryExpression.SumOfProductsLane.TryBuild(_right);
            }
        }

        /// <summary>
        /// Whether the right-hand side begins with the variable it is assigned to, and so appends to it. Not <c>s = s + s</c>,
        /// which doubles a long string without copying it.
        /// </summary>
        private bool IsAppendToItself(AssignmentExpression expression)
        {
            var name = ((Identifier) expression.Left).Name;
            return expression.Right switch
            {
                NonLogicalBinaryExpression { Operator: Operator.Addition, Left: Identifier first } addition =>
                    string.Equals(first.Name, name, StringComparison.Ordinal)
                    && !(addition.Right is Identifier second && string.Equals(second.Name, name, StringComparison.Ordinal)),
                TemplateLiteral template =>
                    _right is JintTemplateLiteralExpression
                    && template.Expressions.Count > 0
                    && template.Expressions[0] is Identifier first
                    && string.Equals(first.Name, name, StringComparison.Ordinal)
                    && template.Quasis[0].Value.Cooked is { Length: 0 },
                _ => false,
            };
        }

        /// <summary>
        /// Runs the assignment as an append, when the variable holds a string and may own one. Declines before it evaluates
        /// anything.
        /// </summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        private CompoundOutcome TryAppend(EvaluationContext context, DeclarativeEnvironment environment, int slotIndex, out JsValue result)
        {
            if (context.OperatorOverloadingAllowed || !environment._slots![slotIndex].MutableAndMayOwnString)
            {
                result = null!;
                return CompoundOutcome.Declined;
            }

            if (_append is null)
            {
                var expression = (AssignmentExpression) _expression;
                var added = expression.Right is NonLogicalBinaryExpression addition
                    ? JintStackProbeExpression.BuildOperand(addition.Right)
                    : _right;
                _append = new JintAssignmentExpression(expression, _leftIdentifier!, added);
            }

            return _append.TryCompoundSlotValue(context, environment, slotIndex, out result);
        }

        private void TryEnableNumericFastPath(AssignmentExpression assignmentExpression)
        {
            if (_leftIdentifier is null || _evalOrArguments || _leftIsCoverParenthesized
                || assignmentExpression.Right is not NonLogicalBinaryExpression binary)
            {
                return;
            }

            switch (binary.Operator)
            {
                case Operator.Addition:
                case Operator.Subtraction:
                case Operator.Multiplication:
                case Operator.Division:
                case Operator.Remainder:
                    break;
                default:
                    return;
            }

            if (!TryClassifyNumericOperand(binary.Left, out _numericLeftId, out _numericLeftLiteral)
                || !TryClassifyNumericOperand(binary.Right, out _numericRightId, out _numericRightLiteral))
            {
                return;
            }

            _numericOperator = binary.Operator;
            _numericFastPath = true;
        }

        private static bool TryClassifyNumericOperand(Expression node, out JintIdentifierExpression? id, out double literal)
        {
            id = null;
            literal = 0;
            switch (node)
            {
                case Identifier identifier:
                    id = new JintIdentifierExpression(identifier);
                    return true;
                case NumericLiteral numeric:
                    literal = numeric.Value;
                    return true;
                default:
                    return false;
            }
        }

        protected override object EvaluateInternal(EvaluationContext context)
        {
            if (!_initialized)
            {
                Initialize();
                _initialized = true;
            }

            if (_leftIdentifier != null)
            {
                // a populated global-binding cache means the target is a global — the slot lane
                // can never apply, and AssignToIdentifier's cached-global arm is the fast path
                if (_leftIdentifier._cachedGlobalEnv is null
                    && !_evalOrArguments
                    && !_leftIsCoverParenthesized
                    && TryAssignSlot(context, out var slotResult))
                {
                    return slotResult;
                }

                return AssignToIdentifier(context, _leftIdentifier, _right, _evalOrArguments, !_leftIsCoverParenthesized);
            }

            return SetValue(context);
        }

        /// <summary>
        /// Plain assignment to a slot-stored binding (`b = a`, `x = f()` on locals): resolves the
        /// target through the slot-location cache instead of the per-assignment environment walk,
        /// mirroring <see cref="AssignToIdentifier"/>'s right-hand side semantics exactly
        /// (anonymous function/class naming, abrupt completions). Const and
        /// TDZ targets bail before any evaluation so the slow path produces the spec error
        /// ordering; the target binding is re-validated after the right-hand side runs since it
        /// may have been written (or in degenerate cases deleted) during evaluation.
        /// </summary>
        private bool TryAssignSlot(EvaluationContext context, out JsValue result)
        {
            result = null!;

            var engine = context.Engine;

            if (_maySuspend
                || !_lhsSlotCache.TryResolve(engine, engine.ExecutionContext.LexicalEnvironment, _leftIdentifier!.Identifier, out var environment, out var slotIndex))
            {
                return false;
            }

            var slots = environment._slots;
            if (slots is null || (uint) slotIndex >= (uint) slots.Length)
            {
                return false;
            }

            // One bounds-checked element access for both the pre-check and the store. Holding the
            // ref across the right-hand side is equivalent to re-indexing afterwards: the store
            // already targeted this same local `slots` array, so a mid-evaluation reallocation of
            // environment._slots was (and still is) not observed here.
            ref var binding = ref slots[slotIndex];
            if (!binding.Mutable || !binding.IsInitialized())
            {
                return false;
            }

            CompoundOutcome outcome;
            if (_mayAppend
                && binding.PeekValue is JsString
                && (outcome = TryAppend(context, environment, slotIndex, out result)) != CompoundOutcome.Declined)
            {
                if (outcome == CompoundOutcome.DoneOwned)
                {
                    HandOut(result);
                }

                return true;
            }

            JsValue completion;
            var right = _right;
            if (_rightIsAnonymousClassExpression)
            {
                completion = ((JintClassExpression) right).EvaluateWithName(context, _leftIdentifier.Identifier.Value.ToString());
            }
            else
            {
                completion = right.GetValue(context);
            }

            var rval = completion;

            if (_rightNeedsFunctionName)
            {
                ((Function) rval).SetFunctionName(_leftIdentifier.Identifier.Value);
            }

            // Re-validated, not re-resolved: the right-hand side may have written or (degenerately)
            // deleted the binding, so the flags are read live before storing through the same ref.
            if (binding.Mutable && binding.IsInitialized())
            {
                binding = binding.ChangeValue(rval);
            }
            else
            {
                // degenerate: the right-hand side changed the binding's state; the full store
                // produces the exact semantics
                environment.SetMutableBinding(_leftIdentifier.Identifier, rval, engine.ExecutionContext.Strict);
            }

            result = rval;
            return true;
        }

        internal override bool HasDiscardFastPath => _hasIdentifierLeft;

        internal override void EvaluateAndDiscard(EvaluationContext context)
        {
            if (!_initialized)
            {
                Initialize();
                _initialized = true;
            }

            if (_numericFastPath && TryAssignNumeric(context))
            {
                return;
            }

            if (_leftIdentifier is not null
                && _leftIdentifier._cachedGlobalEnv is null
                && !_evalOrArguments
                && !_leftIsCoverParenthesized
                && !_rightIsAnonymousClassExpression
                && !_rightNeedsFunctionName
                && TryAssignSlotDiscard(context))
            {
                return;
            }

            if (_structurallyNumeric)
            {
                // `x = a op b` falls back without the generic entry, which would also put the previous node back;
                // for a const, a temporal dead zone or an unresolvable name the location has to be this assignment.
                context.LastSyntaxElement = _expression;
                EvaluateInternal(context);
                return;
            }

            // Any other assignment run as a statement reached EvaluateInternal through GetValue and so through
            // Evaluate, which points the error location at this assignment and puts the previous node back. What an
            // assignment throws (a const, a binding in its temporal dead zone, an unresolvable name in strict code)
            // is raised from inside it, and a for update, a tight loop body or one half of a comma sequence has
            // nothing else pointing the location at it.
            Evaluate(context);
        }

        private bool TryAssignSlotDiscard(EvaluationContext context)
        {
            var engine = context.Engine;
            if (_maySuspend
                || !_lhsSlotCache.TryResolve(engine, engine.ExecutionContext.LexicalEnvironment, _leftIdentifier!.Identifier, out var environment, out var slotIndex))
            {
                return false;
            }

            var slots = environment._slots;
            if (slots is null || (uint) slotIndex >= (uint) slots.Length)
            {
                return false;
            }

            ref var binding = ref slots[slotIndex];
            if (!binding.Mutable || !binding.IsInitialized())
            {
                return false;
            }

            if (_mayAppend
                && binding.PeekValue is JsString
                && TryAppend(context, environment, slotIndex, out _) != CompoundOutcome.Declined)
            {
                return true;
            }

            var rval = _right.EvaluateNumberOrValue(context, out var rnum);
            if (rval is null)
            {
                if (binding.Mutable && binding.IsInitialized())
                {
                    binding = binding.WithUnboxedNumber(rnum);
                }
                else
                {
                    environment.SetMutableBinding(_leftIdentifier.Identifier, JsNumber.Create(rnum), engine.ExecutionContext.Strict);
                }
            }
            else
            {
                if (binding.Mutable && binding.IsInitialized())
                {
                    binding = binding.ChangeValue(rval);
                }
                else
                {
                    environment.SetMutableBinding(_leftIdentifier.Identifier, rval, engine.ExecutionContext.Strict);
                }
            }

            return true;
        }

        /// <summary>
        /// Discard-mode fast path: a plain assignment whose left side is a slot-stored number and whose
        /// right side is `a op b` over number-slot/literal operands computes on raw doubles and stores
        /// unboxed, with no JsNumber materialization. Operand reads are pure slot reads (never getters),
        /// so declining after a partial read has no observable effect; anything not matching the exact
        /// shape — operator overloading, non-number operands, non-slot bindings — falls back to the boxed
        /// path before storing.
        /// </summary>
        private bool TryAssignNumeric(EvaluationContext context)
        {
            var engine = context.Engine;
            if (context.OperatorOverloadingAllowed)
            {
                return false;
            }

            // The left side is overwritten, but SetNumberSlot requires a mutable, initialized number
            // slot; TryGetNumberSlot confirms exactly that (and that it is slot-stored at all).
            if (!_lhsSlotCache.TryResolve(engine, engine.ExecutionContext.LexicalEnvironment, _leftIdentifier!.Identifier, out var lhsEnv, out var lhsSlot)
                || !lhsEnv.TryGetNumberSlot(lhsSlot, out _))
            {
                return false;
            }

            if (!TryReadNumericOperand(context, _numericLeftId, _numericLeftLiteral, out var left)
                || !TryReadNumericOperand(context, _numericRightId, _numericRightLiteral, out var right))
            {
                return false;
            }

            double result;
            switch (_numericOperator)
            {
                case Operator.Addition:
                    result = left + right;
                    break;
                case Operator.Subtraction:
                    result = left - right;
                    break;
                case Operator.Multiplication:
                    // IEEE 754 multiplication is Number::multiply, including -0 for zero products
                    // of opposite signs; the unboxed slot stores -0 exactly
                    result = left * right;
                    break;
                case Operator.Division:
                    // IEEE 754 division matches the ECMAScript algorithm for all special cases
                    result = left / right;
                    break;
                case Operator.Remainder:
                    // int32 lane avoids native fmod for integral operands; the fallback IEEE 754
                    // remainder (fmod) matches the ECMAScript algorithm for all special cases
                    result = RemainderUnboxed(left, right);
                    break;
                default:
                    return false;
            }

            lhsEnv.SetNumberSlot(lhsSlot, result);
            return true;
        }

        private static bool TryReadNumericOperand(EvaluationContext context, JintIdentifierExpression? id, double literal, out double value)
        {
            if (id is null)
            {
                value = literal;
                return true;
            }

            return id.TryReadNumber(context, out value);
        }

        // https://262.ecma-international.org/5.1/#sec-11.13.1
        private JsValue SetValue(EvaluationContext context)
        {
            var engine = context.Engine;

            // Write-side inline cache for `obj.prop = rhs` (mirrors JintMemberExpression.GetValue's read cache):
            // resolves base+rhs once and stores straight into a live writable data descriptor, otherwise completes
            // through PutValue. Only declines (returns false) before evaluating anything, so the slow path stays sound.
            if (!_maySuspend
                && _left is JintMemberExpression memberLeft
                && (memberLeft.TryAssignFast(context, _right, out var fastResult)
                    || memberLeft.TryAssignComputedFast(context, _right, _rightSumOfProducts, out fastResult)))
            {
                return fastResult;
            }

            var suspendable = _maySuspend ? engine.ExecutionContext.Suspendable : null;

            // slower version
            Reference? lref;
            if (suspendable is { IsResuming: true }
                && suspendable.Data.TryTake(this, out AssignmentSuspendData? suspendData))
            {
                // Resuming: the left-hand side ran to completion before the suspension and may have
                // observable side effects in its base or its computed key (`o[f()] = await x`), so
                // the parked Reference is consumed instead of re-evaluating it. Mirrors the compound
                // path in JintAssignmentExpression.EvaluateMaterialized.
                lref = suspendData.Lref;
            }
            else
            {
                var leftTarget = _left.Evaluate(context);

                // The left-hand side suspended, so this is the suspension sentinel: an unfinished
                // Reference(undefined, undefined) for `(await p).x = 1`, or a Reference(base, undefined)
                // whose key is still to come for `o[await k] = 1`. Parking either one as the resolved lref
                // below is what the parking mechanism must never do — the resume then wrote through it, so
                // `(await p).x = 1` rejected with a TypeError and `o[await k] = 1` landed on the literal key
                // "undefined" and never on the real one (sebastienros/jint#4086). Bailing here also stops
                // the right-hand side from being evaluated on this pass and again on the resume.
                if (suspendable is not null && context.IsSuspended())
                {
                    engine._referencePool.Return(leftTarget as Reference);
                    return JsValue.Undefined;
                }

                lref = leftTarget as Reference;
                if (lref is null)
                {
                    Throw.ReferenceError(engine.Realm, "Invalid left-hand side in assignment");
                }

                lref.AssertValid(engine.Realm);
            }

            // sum-of-products right-hand sides compute on raw doubles and box once
            var rval = _rightSumOfProducts is not null && _rightSumOfProducts.TryEvaluate(context, out var unboxedProductSum)
                ? JsNumber.Create(unboxedProductSum)
                : _right.GetValue(context);

            // Neither state below is reachable while no operand can suspend, so one null test replaces
            // the two execution-context reads the checks would otherwise do on every assignment.
            if (suspendable is not null)
            {
                // If the right-hand side suspended, don't assign: its value at that point is the
                // suspension sentinel (undefined), and storing it would clobber the target's previous
                // value - visible forever if the awaited promise then REJECTS, because the resumed
                // re-entry throws before it can re-assign. The Reference is parked rather than pooled;
                // the resume above owns it from here.
                if (context.IsSuspended())
                {
                    suspendable.Data.GetOrCreate<AssignmentSuspendData>(this).Lref = lref;
                    return rval;
                }

                // A requested generator return abandons the assignment outright — nothing will resume
                // into it, so the Reference goes straight back to the pool.
                if (context.IsGeneratorAborted())
                {
                    engine._referencePool.Return(lref);
                    return rval;
                }
            }

            if (!lref.IsSuperReference
                && lref.ReferencedName is JsNumber elementIndex
                && JintMemberExpression.TryStoreElement(lref.Base, elementIndex._value, rval))
            {
                engine._referencePool.Return(lref);
                return rval;
            }

            // Set LastSyntaxElement for proper error location if PutValue throws
            context.LastSyntaxElement = _left._expression;
            engine.PutValue(lref, rval);
            engine._referencePool.Return(lref);
            return rval;
        }

        /// <summary>
        /// Stores the value of an expression under a name: a plain assignment
        /// (https://tc39.es/ecma262/#sec-assignment-operators-runtime-semantics-evaluation), a <c>var</c> declarator
        /// (https://tc39.es/ecma262/#sec-variable-statement-runtime-semantics-evaluation) or the initializer of a
        /// <c>for (var x = … in …)</c>.
        /// </summary>
        /// <remarks>
        /// The name is looked up once, before the right-hand side runs. When that side suspends and a second lookup could
        /// be told from the first (<see cref="CanLookupDiffer"/>), the environment found is parked and the resume stores
        /// into it. Otherwise the resume looks the name up again, which costs less than parking.
        /// </remarks>
        internal static JsValue AssignToIdentifier(
            EvaluationContext context,
            JintIdentifierExpression left,
            JintExpression right,
            bool hasEvalOrArguments,
            bool nameAnonymousFunction = true)
        {
            var engine = context.Engine;
            ref readonly var executionContext = ref engine.ExecutionContext;
            var env = executionContext.LexicalEnvironment;
            var strict = executionContext.Strict;
            var suspendable = executionContext.Suspendable;
            var identifier = left.Identifier;

            AssignmentTargetSuspendData? parked = null;
            var isResuming = suspendable is { IsResuming: true };
            if (isResuming)
            {
                suspendable!.Data.TryTake(left, out parked);
            }

            // Global-binding fast path: write directly through the cached plain data descriptor.
            // The null pre-check keeps the cost for non-global identifiers to a single field
            // test; the rest stays out-of-line. A resume may take it when the global environment
            // is where the name was found before the wait.
            if (left._cachedGlobalEnv is not null && (parked is null || ReferenceEquals(parked.Target, left._cachedGlobalEnv)))
            {
                // Writable is re-checked through the cached reference: the cache holds read-only
                // globals too, for reads, and defineProperty flips the flag in place without
                // bumping the versions the validator checks. A non-writable hit takes the full
                // path below, which throws in strict code and ignores the write in sloppy code.
                var cachedGlobalDescriptor = left.TryGetValidatedGlobalDescriptor(engine, env);
                if (cachedGlobalDescriptor is not null && cachedGlobalDescriptor.Writable)
                {
                    return AssignToCachedGlobalBinding(context, left, right, cachedGlobalDescriptor, hasEvalOrArguments, nameAnonymousFunction, strict);
                }
            }

            // null when no environment binds the name
            Environment? target;
            if (parked is not null)
            {
                target = parked.Target;
            }
            else if (!JintEnvironment.TryGetIdentifierEnvironmentWithBinding(env, identifier, out target))
            {
                // Without something parked, the name was found before the wait. Only the global object can lose a name
                // then, and it stays the target: the value may still bring the name back.
                target = isResuming ? engine.Realm.GlobalEnv : null;
            }
            else if (strict && hasEvalOrArguments && identifier.Key != KnownKeys.Eval)
            {
                Throw.SyntaxError(engine.Realm, "Invalid assignment target");
            }

            JsValue rval;
            if (nameAnonymousFunction && right is JintClassExpression && right._expression.IsAnonymousFunctionDefinition())
            {
                rval = right.EvaluateNamed(context, identifier.Value.ToString());
            }
            else
            {
                rval = right.GetValue(context);
            }

            if (IsUnfinished(context, left, env, target))
            {
                return rval;
            }

            if (nameAnonymousFunction && right._expression.IsFunctionDefinition() && right is not JintClassExpression)
            {
                ((Function) rval).SetFunctionName(identifier.Value);
            }

            if (target is null)
            {
                AssignToUnresolvable(context, left, rval, strict);
                return rval;
            }

            target.SetMutableBinding(identifier, rval, strict);

            // Populate the global-binding cache from the write side too, so write-first
            // patterns benefit from the next access on. Must run after the set: the set
            // may have created the property (bumping the shape version). No hop
            // restriction — the validator re-walks with shadow probes on every use.
            if (target is GlobalEnvironment globalEnv)
            {
                left.TryRememberGlobalBinding(globalEnv);
            }

            return rval;
        }

        /// <summary>
        /// Whether the right-hand side has no value to store yet, or will not get one because the generator returns.
        /// Storing the placeholder of a suspended one would clobber the target, for good when the awaited promise
        /// rejects. For a suspension, parks <paramref name="target"/> for the resume when that is needed.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static bool IsUnfinished(EvaluationContext context, JintIdentifierExpression left, Environment env, Environment? target)
        {
            var suspendable = context.Engine.ExecutionContext.Suspendable;
            if (suspendable is null)
            {
                return false;
            }

            if (!suspendable.IsSuspended)
            {
                return context.IsGeneratorAborted();
            }

            if (CanLookupDiffer(left, env, target))
            {
                suspendable.Data.GetOrCreate<AssignmentTargetSuspendData>(left).Target = target;
            }

            return true;
        }

        /// <summary>
        /// Whether a second lookup of the name, from <paramref name="env"/> and after a wait, could end elsewhere than at
        /// <paramref name="target"/> or be seen by the script.
        /// </summary>
        /// <remarks>
        /// The names of a scope are fixed, with these exceptions: an object environment (<c>with</c>), the variables that
        /// a sloppy direct <c>eval</c> adds to the function that calls it and that <c>delete</c> removes again, and the
        /// global object. The global environment is the last one, so a lookup that ended there ends there again, or finds
        /// nothing, and the resume knows that case. But a proxy among the prototypes of the global object sees the lookup,
        /// unless the name is an own data property, which the cache of the name tells. A name that nothing binds may be
        /// bound after the wait.
        /// </remarks>
        private static bool CanLookupDiffer(JintIdentifierExpression left, Environment env, Environment? target)
        {
            if (target is null)
            {
                return true;
            }

            while (true)
            {
                if (env is FunctionEnvironment function)
                {
                    if (function._functionObject._functionDefinition?.Initialize().NeedsEvalContext != false)
                    {
                        return true;
                    }
                }
                else if (env is DeclarativeEnvironment declarative)
                {
                    // the variables of a function with parameter expressions have an environment of their own
                    if (declarative._hasInjectedBindings)
                    {
                        return true;
                    }
                }
                else
                {
                    // an object environment, or the global one
                    return !ReferenceEquals(env, left._cachedGlobalEnv);
                }

                if (ReferenceEquals(env, target))
                {
                    return false;
                }

                env = env._outerEnv!;
            }
        }

        /// <summary>
        /// PutValue (https://tc39.es/ecma262/#sec-putvalue) for a name that no environment bound when the assignment
        /// began: a ReferenceError in strict code and a property of the global object in sloppy code, also when the
        /// right-hand side has bound the name in the meantime.
        /// </summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void AssignToUnresolvable(EvaluationContext context, JintIdentifierExpression left, JsValue value, bool strict)
        {
            var engine = context.Engine;

            // Set LastSyntaxElement for proper error location if PutValue throws
            context.LastSyntaxElement = left._expression;
            var lref = engine._referencePool.Rent(Reference.Unresolvable, left.Identifier.Value, strict, thisValue: null);
            engine.PutValue(lref, value);
            engine._referencePool.Return(lref);
        }

        /// <summary>
        /// The cached-global-binding arm of <see cref="AssignToIdentifier"/>, taken only for a
        /// descriptor the caller found writable; semantics are identical to its slow path with the
        /// final store mirroring GlobalObject.SetFromMutableBinding's writable MutableBinding
        /// data-property fast path. The right-hand side runs between that check and the store, so
        /// the store goes through <see cref="CachedGlobalWrite"/>, which takes the slow path's
        /// SetMutableBinding when that code changed the global.
        /// </summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static JsValue AssignToCachedGlobalBinding(
            EvaluationContext context,
            JintIdentifierExpression left,
            JintExpression right,
            PropertyDescriptor descriptor,
            bool hasEvalOrArguments,
            bool nameAnonymousFunction,
            bool strict)
        {
            var engine = context.Engine;
            var identifier = left.Identifier;

            if (strict && hasEvalOrArguments && identifier.Key != KnownKeys.Eval)
            {
                Throw.SyntaxError(engine.Realm, "Invalid assignment target");
            }

            var globalEnv = left._cachedGlobalEnv!;
            var write = new CachedGlobalWrite(globalEnv, descriptor);

            JsValue rval;
            if (nameAnonymousFunction && right is JintClassExpression && right._expression.IsAnonymousFunctionDefinition())
            {
                rval = right.EvaluateNamed(context, identifier.Value.ToString());
            }
            else
            {
                rval = right.GetValue(context);
            }

            if (IsUnfinished(context, left, engine.ExecutionContext.LexicalEnvironment, globalEnv))
            {
                return rval;
            }

            if (nameAnonymousFunction && right._expression.IsFunctionDefinition() && right is not JintClassExpression)
            {
                ((Function) rval).SetFunctionName(identifier.Value);
            }

            write.Complete(identifier, rval, strict);
            return rval;
        }
    }
}
