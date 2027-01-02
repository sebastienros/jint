using System.Diagnostics;
using System.Numerics;
using System.Runtime.CompilerServices;
using Jint.Native;
using Jint.Native.Function;
using Jint.Native.Number;

namespace Jint.Runtime.Interpreter.Expressions;

internal abstract class JintExpression
{
    protected internal readonly Expression _expression;

    /// <summary>
    /// The signal one optional-chain link hands the next when the chain short-circuits — that is, when a
    /// <c>?.</c> found its <em>own</em> base nullish (https://tc39.es/ecma262/#sec-optional-chaining-evaluation).
    /// It exists so that a short circuit is distinguishable from a link that legitimately produced
    /// <c>undefined</c>: <c>({})?.a['b']</c> must throw because <c>({})?.a</c> did not short-circuit, and
    /// <c>(0, undefined)()</c> must throw because nothing in it is a chain at all.
    /// <para>
    /// It cannot reach a script. A link produces it only when the node that evaluates it asked to receive
    /// it — <see cref="EnableShortCircuitPropagation"/>, called at build time by the member/call node that
    /// owns it as its object/callee — and every such node tests for it in the statement immediately
    /// following that evaluation and returns instead of using it. A link nobody asked (the outermost link
    /// of the chain, i.e. whatever a <c>ChainExpression</c> wraps) returns a real
    /// <see cref="JsValue.Undefined"/>, which is precisely what the chain's value is.
    /// </para>
    /// </summary>
    private protected static readonly JsValue ShortCircuited = OptionalChainShortCircuit.Instance;

    protected JintExpression(Expression expression)
    {
        _expression = expression;
    }

    /// <summary>
    /// Tells this node that whoever built it will evaluate it as the base of the next link in the same
    /// optional chain, and so will consume <see cref="ShortCircuited"/> rather than mistake it for a value.
    /// Only the link types — <see cref="JintMemberExpression"/>, <see cref="JintPrivateMemberExpression"/> and
    /// <see cref="JintCallExpression"/> — can short-circuit at all, so every other node ignores the request.
    /// Build time only; nothing calls this during evaluation.
    /// </summary>
    internal virtual void EnableShortCircuitPropagation()
    {
    }

    /// <summary>
    /// Whether evaluating <paramref name="expression"/> can end in an optional chain's short circuit: it is
    /// itself a <c>?.</c> link, or it is a link whose own base can. A <c>ChainExpression</c> is deliberately
    /// transparent here — the predicate gates fast paths, where over-approximating costs a fast lane and
    /// never correctness; the chain <em>boundary</em> a <c>ChainExpression</c> marks is honoured where
    /// propagation is enabled instead.
    /// </summary>
    private protected static bool CanShortCircuit(Expression expression)
    {
        if (expression.IsOptional())
        {
            return true;
        }

        return expression switch
        {
            ChainExpression chainExpression => CanShortCircuit(chainExpression.Expression),
            CallExpression callExpression => CanShortCircuit(callExpression.Callee),
            MemberExpression memberExpression => CanShortCircuit(memberExpression.Object),
            _ => false
        };
    }

    /// <summary>
    /// Resolves the underlying value for this expression.
    /// By default uses the Engine for resolving.
    /// </summary>
    /// <param name="context"></param>
    /// <seealso cref="JintLiteralExpression"/>
    public virtual JsValue GetValue(EvaluationContext context)
    {
        var result = Evaluate(context);
        if (result is not Reference reference)
        {
            // Not a Reference, so the evaluation protocol guarantees a JsValue (asserted for
            // every node in Evaluate). An unchecked reinterpret keeps CastHelpers.ChkCastClass off
            // the value path, which every expression read and every assignment right-hand side
            // travels through.
            return Unsafe.As<JsValue>(result);
        }

        // Set LastSyntaxElement for proper error location if GetValue throws
        context.LastSyntaxElement = _expression;
        return context.Engine.GetValue(reference, returnReferenceToPool: true);
    }

    /// <summary>
    /// The NamedEvaluation of a function or class definition, the only expressions this may be called on. A class has
    /// the name before its static elements run, and a definition with a name of its own keeps that one.
    /// </summary>
    internal JsValue EvaluateNamed(EvaluationContext context, string name)
    {
        if (this is not JintClassExpression classExpression)
        {
            var function = GetValue(context);
            ((Function) function).SetFunctionName(name);
            return function;
        }

        // As in Evaluate, so that a class that cannot be defined is reported where it stands.
        var oldSyntaxElement = context.LastSyntaxElement;
        context.PrepareFor(_expression);
        var constructor = classExpression.EvaluateWithName(context, name);
        context.LastSyntaxElement = oldSyntaxElement;
        return constructor;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining | (MethodImplOptions) 512)]
    public object Evaluate(EvaluationContext context)
    {
        var oldSyntaxElement = context.LastSyntaxElement;
        context.PrepareFor(_expression);

        var result = EvaluateInternal(context);
        AssertEvaluationResult(result);

        context.LastSyntaxElement = oldSyntaxElement;

        return result;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal object EvaluateWithoutNodeTracking(EvaluationContext context)
    {
        var result = EvaluateInternal(context);
        AssertEvaluationResult(result);
        return result;
    }

    /// <summary>
    /// The evaluation protocol: every <see cref="EvaluateInternal"/> implementation returns either a
    /// <see cref="JsValue"/> or a <see cref="Reference"/>, never anything else. Callers that have
    /// ruled out <see cref="Reference"/> rely on that to reinterpret the result as a
    /// <see cref="JsValue"/> without a checked cast, so the contract is enforced here — in one place
    /// for all node types — rather than trusted at each of those call sites.
    /// </summary>
    [Conditional("DEBUG")]
    private static void AssertEvaluationResult(object result)
    {
        Debug.Assert(result is JsValue or Reference, $"expression evaluation produced {result?.GetType().ToString() ?? "null"}, which is neither a JsValue nor a Reference");
    }

    protected abstract object EvaluateInternal(EvaluationContext context);

    /// <summary>
    /// True when this expression type overrides <see cref="EvaluateAndDiscard"/> with a
    /// non-materializing fast path; callers use it to keep every other expression on its
    /// exact current call sequence.
    /// </summary>
    internal virtual bool HasDiscardFastPath => false;

    /// <summary>
    /// Evaluates the expression for its side effects only; the caller guarantees the result
    /// is unobservable (e.g. an expression statement inside a function body). Expression types
    /// with a non-materializing fast path override this; the default matches <see cref="GetValue"/>.
    /// </summary>
    internal virtual void EvaluateAndDiscard(EvaluationContext context)
    {
        GetValue(context);
    }

    /// <summary>
    /// Resolves this expression as a boolean value.
    /// Comparison expressions override this to avoid creating a JsBoolean wrapper.
    /// </summary>
    public virtual bool GetBooleanValue(EvaluationContext context)
    {
        return TypeConverter.ToBoolean(GetValue(context));
    }

    /// <summary>
    /// Evaluates this expression and, when the result is a JavaScript Number, returns
    /// <see langword="null"/> with the unboxed IEEE-754 value in <paramref name="number"/>
    /// (avoiding intermediate <see cref="JsNumber"/> allocations). For any non-number result,
    /// returns the already-evaluated <see cref="JsValue"/> so the expression is never evaluated twice.
    /// </summary>
    internal virtual JsValue? EvaluateNumberOrValue(EvaluationContext context, out double number)
    {
        return NumberOrValue(GetValue(context), out number);
    }

    /// <summary>
    /// <see cref="EvaluateNumberOrValue"/> of <paramref name="operand"/>, which leaves the current node where
    /// <see cref="GetValue"/> leaves it, so that what the caller throws next is reported there.
    /// </summary>
    /// <param name="context">The context of the running script.</param>
    /// <param name="operand">An operand that cannot suspend, without operator overloading.</param>
    /// <param name="isBinary">Whether it is a binary operator, whose GetValue is Evaluate and so puts the node back.</param>
    /// <param name="number">The number, when the result is null.</param>
    private protected static JsValue? EvaluateOperandNumberOrValue(EvaluationContext context, JintExpression operand, bool isBinary, out double number)
    {
        if (isBinary)
        {
            var oldSyntaxElement = context.LastSyntaxElement;
            context.PrepareFor(operand._expression);
            var value = operand.EvaluateNumberOrValue(context, out number);
            context.LastSyntaxElement = oldSyntaxElement;
            return value;
        }

        if (operand is JintIdentifierExpression)
        {
            context.LastSyntaxElement = operand._expression;
            return operand.EvaluateNumberOrValue(context, out number);
        }

        // The unboxed lane of a member read leaves the node where its GetValue does; that of a unary operator does not.
        return operand is JintMemberExpression
            ? operand.EvaluateNumberOrValue(context, out number)
            : NumberOrValue(operand.GetValue(context), out number);
    }

    /// <summary>
    /// The answer of <see cref="EvaluateNumberOrValue"/> for a value that is evaluated already.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private protected static JsValue? NumberOrValue(JsValue value, out double number)
    {
        if (value.IsNumber())
        {
            number = Unsafe.As<JsNumber>(value)._value;
            return null;
        }

        number = 0;
        return value;
    }

    /// <summary>
    /// If we'd get Esprima source, we would just refer to it, but this makes error messages easier to decipher.
    /// </summary>
    internal string SourceText => ToString(_expression) ?? "*unknown*";

    internal static string? ToString(Expression expression)
    {
        while (true)
        {
            if (expression is Literal literal)
            {
                return AstExtensions.LiteralKeyToString(literal);
            }

            if (expression is Identifier identifier)
            {
                return identifier.Name;
            }

            if (expression is MemberExpression memberExpression)
            {
                return ToString(memberExpression.Object) + "." + ToString(memberExpression.Property);
            }

            if (expression is CallExpression callExpression)
            {
                expression = callExpression.Callee;
                continue;
            }

            return null;
        }
    }

    protected internal static JintExpression Build(Expression expression)
    {
        // INVARIANT: every engine that runs a prepared script shares its AST, so UserData may hold only a handler
        // without state of an engine: a JintConstantExpression (Engine.Ast.cs). See JintStatement.Build.
        if (expression.UserData is JintExpression preparedExpression)
        {
            return preparedExpression;
        }

        // A node's constructor builds its operands through here, so building is as deep as the expression,
        // and the parser hands over a left-deep `a || b || …` chain however many operands it has. Once per
        // node built, never per evaluation.
        using var nesting = SyntaxNesting.Enter();

        var result = expression.Type switch
        {
            NodeType.AssignmentExpression => JintAssignmentExpression.Build((AssignmentExpression) expression),
            NodeType.ArrayExpression => JintArrayExpression.Build((ArrayExpression) expression),
            NodeType.ArrowFunctionExpression => new JintArrowFunctionExpression((ArrowFunctionExpression) expression),
            NodeType.BinaryExpression => JintBinaryExpression.Build((NonLogicalBinaryExpression) expression),
            NodeType.CallExpression => JintCallExpression.Build((CallExpression) expression),
            NodeType.ConditionalExpression => new JintConditionalExpression((ConditionalExpression) expression),
            NodeType.FunctionExpression => new JintFunctionExpression((FunctionExpression) expression),
            NodeType.Identifier => new JintIdentifierExpression((Identifier) expression),
            NodeType.PrivateIdentifier => new JintPrivateIdentifierExpression((PrivateIdentifier) expression),
            NodeType.Literal => JintLiteralExpression.Build((Literal) expression),
            NodeType.LogicalExpression => ((LogicalExpression) expression).Operator switch
            {
                Operator.LogicalAnd => new JintLogicalAndExpression((LogicalExpression) expression),
                Operator.LogicalOr => new JintLogicalOrExpression((LogicalExpression) expression),
                Operator.NullishCoalescing => new NullishCoalescingExpression((LogicalExpression) expression),
                _ => null
            },
            NodeType.MemberExpression => JintMemberExpression.Build((MemberExpression) expression),
            NodeType.NewExpression => JintNewExpression.Build((NewExpression) expression),
            NodeType.ObjectExpression => JintObjectExpression.Build((ObjectExpression) expression),
            NodeType.SequenceExpression => new JintSequenceExpression((SequenceExpression) expression),
            NodeType.ThisExpression => new JintThisExpression((ThisExpression) expression),
            NodeType.UpdateExpression => JintUpdateExpression.Build((UpdateExpression) expression),
            NodeType.UnaryExpression => JintUnaryExpression.Build((NonUpdateUnaryExpression) expression),
            NodeType.SpreadElement => new JintSpreadExpression((SpreadElement) expression),
            NodeType.TemplateLiteral => new JintTemplateLiteralExpression((TemplateLiteral) expression),
            NodeType.TaggedTemplateExpression => new JintTaggedTemplateExpression((TaggedTemplateExpression) expression),
            NodeType.ClassExpression => new JintClassExpression((ClassExpression) expression),
            NodeType.ImportExpression => JintImportExpression.Build((ImportExpression) expression),
            NodeType.Super => new JintSuperExpression((Super) expression),
            NodeType.MetaProperty => new JintMetaPropertyExpression((MetaProperty) expression),
            NodeType.ChainExpression => ((ChainExpression) expression).Expression.Type == NodeType.CallExpression
                ? new JintCallExpression((CallExpression) ((ChainExpression) expression).Expression)
                : JintMemberExpression.Build((MemberExpression) ((ChainExpression) expression).Expression),
            NodeType.AwaitExpression => new JintAwaitExpression((AwaitExpression) expression),
            NodeType.YieldExpression => new JintYieldExpression((YieldExpression) expression),
            _ => null
        };

        if (result is null)
        {
            Throw.ArgumentOutOfRangeException(nameof(expression), $"unsupported expression type '{expression.Type}'");
        }

        return result;
    }

    protected static JsValue Remainder(EvaluationContext context, JsValue left, JsValue right)
    {
        var result = JsValue.Undefined;
        if (AreIntegerOperands(left, right))
        {
            var leftInteger = left.AsInteger();
            var rightInteger = right.AsInteger();

            if (rightInteger == 0)
            {
                result = JsNumber.DoubleNaN;
            }
            else
            {
                // long math: int.MinValue % -1 raises a hardware overflow in 32-bit division
                var modulo = (long) leftInteger % rightInteger;
                if (modulo == 0 && leftInteger < 0)
                {
                    result = JsNumber.NegativeZero;
                }
                else
                {
                    result = JsNumber.Create(modulo);
                }
            }
        }
        else
        {
            left = TypeConverter.ToNumeric(left);
            right = TypeConverter.ToNumeric(right);

            if (JintBinaryExpression.AreNonBigIntOperands(left, right))
            {
                var n = left.AsNumber();
                var d = right.AsNumber();

                // A non-finite dividend, or a NaN divisor, gives NaN. An infinite *divisor* does not,
                // and is handled by the branch below, so only n gets the full finiteness test.
                if (!double.IsFinite(n) || double.IsNaN(d))
                {
                    result = JsNumber.DoubleNaN;
                }
                else if (double.IsInfinity(d))
                {
                    result = n;
                }
                else if (NumberInstance.IsPositiveZero(d) || NumberInstance.IsNegativeZero(d))
                {
                    result = JsNumber.DoubleNaN;
                }
                else if (NumberInstance.IsPositiveZero(n) || NumberInstance.IsNegativeZero(n))
                {
                    result = n;
                }
                else
                {
                    result = JsNumber.Create(n % d);
                }
            }
            else
            {
                JintBinaryExpression.AssertValidBigIntArithmeticOperands(left, right);

                var bn = TypeConverter.ToBigInt(left);
                var bd = TypeConverter.ToBigInt(right);

                if (bd == 0)
                {
                    Throw.RangeError(context.Engine.Realm, "Division by zero");
                }
                else if (bn == 0)
                {
                    result = JsBigInt.Zero;
                }
                else
                {
                    result = JsBigInt.Create(bn % bd);
                }
            }
        }

        return result;
    }

    /// <summary>
    /// Number::remainder over raw doubles with an int32 fast lane — the raw-double lanes
    /// otherwise pay a native fmod call even for the dominant integral loop-counter shapes.
    /// Anything failing the round-trip gate (NaN, ±Infinity, fractional values, operands
    /// beyond int32 range, a zero divisor) falls back to IEEE 754 %, which matches the
    /// ECMAScript algorithm for all special cases.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    protected static double RemainderUnboxed(double left, double right)
    {
        // int32-representable check: NaN/±Infinity/fractional values fail the round-trip
        // equality and defer to fmod, as does a zero divisor (fmod gives the spec NaN);
        // a -0 dividend round-trips to 0 and is re-signed below
        var leftInteger = (int) left;
        var rightInteger = (int) right;
        if (leftInteger == left && rightInteger == right && rightInteger != 0)
        {
            // long math: int.MinValue % -1 raises a hardware overflow in 32-bit division
            var modulo = (long) leftInteger % rightInteger;
            // Number::remainder gives the result the dividend's sign, so a zero remainder
            // from a negative (or -0) dividend is -0 — integer math cannot represent it,
            // test the sign bit of the original double (left is proven non-NaN by the gate)
            return modulo == 0 && BitConverter.DoubleToInt64Bits(left) < 0 ? -0.0 : modulo;
        }

        return left % right;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    protected static JsValue Divide(EvaluationContext context, JsValue left, JsValue right)
    {
        JsValue result;
        if (AreIntegerOperands(left, right))
        {
            result = DivideInteger(left, right);
        }
        else if (JintBinaryExpression.AreNonBigIntOperands(left, right))
        {
            result = DivideComplex(left, right);
        }
        else
        {
            JintBinaryExpression.AssertValidBigIntArithmeticOperands(left, right);
            var x = TypeConverter.ToBigInt(left);
            var y = TypeConverter.ToBigInt(right);

            if (y == 0)
            {
                Throw.RangeError(context.Engine.Realm, "Division by zero");
            }

            result = JsBigInt.Create(x / y);
        }

        return result;
    }

    private static JsValue DivideInteger(JsValue lval, JsValue rval)
    {
        var lN = lval.AsInteger();
        var rN = rval.AsInteger();

        if (lN == 0 && rN == 0)
        {
            return JsNumber.DoubleNaN;
        }

        if (rN == 0)
        {
            return lN > 0 ? double.PositiveInfinity : double.NegativeInfinity;
        }

        // long math: int.MinValue / -1 (and % -1) raises a hardware overflow in 32-bit division
        if ((long) lN % rN == 0 && (lN != 0 || rN > 0))
        {
            return JsNumber.Create((long) lN / rN);
        }

        return (double) lN / rN;
    }

    private static JsValue DivideComplex(JsValue lval, JsValue rval)
    {
        if (lval.IsUndefined() || rval.IsUndefined())
        {
            return JsValue.Undefined;
        }
        else
        {
            var lN = TypeConverter.ToNumber(lval);
            var rN = TypeConverter.ToNumber(rval);

            if (double.IsNaN(rN) || double.IsNaN(lN))
            {
                return JsNumber.DoubleNaN;
            }

            if (double.IsInfinity(lN) && double.IsInfinity(rN))
            {
                return JsNumber.DoubleNaN;
            }

            if (double.IsInfinity(lN) && rN == 0)
            {
                if (NumberInstance.IsNegativeZero(rN))
                {
                    return -lN;
                }

                return lN;
            }

            if (lN == 0 && rN == 0)
            {
                return JsNumber.DoubleNaN;
            }

            if (rN == 0)
            {
                if (NumberInstance.IsNegativeZero(rN))
                {
                    return lN > 0 ? -double.PositiveInfinity : -double.NegativeInfinity;
                }

                return lN > 0 ? double.PositiveInfinity : double.NegativeInfinity;
            }

            return lN / rN;
        }

    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    protected static JsValue Compare(JsValue x, JsValue y, bool leftFirst = true) =>
        x.IsNumber() && y.IsNumber()
            ? CompareNumber(x, y, leftFirst)
            : CompareComplex(x, y, leftFirst);

    private static JsValue CompareNumber(JsValue x, JsValue y, bool leftFirst)
    {
        // only called from Compare which has proven both operands via IsNumber()
        Debug.Assert(x is JsNumber && y is JsNumber);

        if (x.IsInteger() && y.IsInteger())
        {
            return x.AsInteger() < y.AsInteger() ? JsBoolean.True : JsBoolean.False;
        }

        double nx, ny;
        if (leftFirst)
        {
            nx = Unsafe.As<JsNumber>(x)._value;
            ny = Unsafe.As<JsNumber>(y)._value;
        }
        else
        {
            ny = Unsafe.As<JsNumber>(y)._value;
            nx = Unsafe.As<JsNumber>(x)._value;
        }

        if (double.IsNaN(nx) || double.IsNaN(ny))
        {
            return JsValue.Undefined;
        }

        return nx < ny ? JsBoolean.True : JsBoolean.False;
    }

    private static JsValue CompareComplex(JsValue x, JsValue y, bool leftFirst)
    {
        JsValue px, py;
        if (leftFirst)
        {
            px = TypeConverter.ToPrimitive(x, Types.Number);
            py = TypeConverter.ToPrimitive(y, Types.Number);
        }
        else
        {
            py = TypeConverter.ToPrimitive(y, Types.Number);
            px = TypeConverter.ToPrimitive(x, Types.Number);
        }

        var typea = px.Type;
        var typeb = py.Type;

        if (typea != Types.String || typeb != Types.String)
        {
            if (typea == Types.BigInt || typeb == Types.BigInt)
            {
                if (typea == typeb)
                {
                    return TypeConverter.ToBigInt(px) < TypeConverter.ToBigInt(py) ? JsBoolean.True : JsBoolean.False;
                }

                if (typea == Types.BigInt)
                {
                    if (py is JsString jsStringY)
                    {
                        if (!TypeConverter.TryStringToBigInt(jsStringY.ToString(), out var temp))
                        {
                            return JsValue.Undefined;
                        }
                        return TypeConverter.ToBigInt(px) < temp ? JsBoolean.True : JsBoolean.False;
                    }

                    var numberB = TypeConverter.ToNumber(py);
                    if (double.IsNaN(numberB))
                    {
                        return JsValue.Undefined;
                    }

                    if (double.IsPositiveInfinity(numberB))
                    {
                        return JsBoolean.True;
                    }

                    if (double.IsNegativeInfinity(numberB))
                    {
                        return JsBoolean.False;
                    }

                    var normalized = new BigInteger(Math.Ceiling(numberB));
                    return TypeConverter.ToBigInt(px) < normalized ? JsBoolean.True : JsBoolean.False;
                }

                if (px is JsString jsStringX)
                {
                    if (!TypeConverter.TryStringToBigInt(jsStringX.ToString(), out var temp))
                    {
                        return JsValue.Undefined;
                    }
                    return temp < TypeConverter.ToBigInt(py) ? JsBoolean.True : JsBoolean.False;
                }

                var numberA = TypeConverter.ToNumber(px);
                if (double.IsNaN(numberA))
                {
                    return JsValue.Undefined;
                }

                if (double.IsPositiveInfinity(numberA))
                {
                    return JsBoolean.False;
                }

                if (double.IsNegativeInfinity(numberA))
                {
                    return JsBoolean.True;
                }

                var normalizedA = new BigInteger(Math.Floor(numberA));
                return normalizedA < TypeConverter.ToBigInt(py);
            }

            var nx = TypeConverter.ToNumber(px);
            var ny = TypeConverter.ToNumber(py);

            if (double.IsNaN(nx) || double.IsNaN(ny))
            {
                return JsValue.Undefined;
            }

            if (nx == ny)
            {
                return JsBoolean.False;
            }

            if (double.IsPositiveInfinity(nx))
            {
                return JsBoolean.False;
            }

            if (double.IsPositiveInfinity(ny))
            {
                return JsBoolean.True;
            }

            if (double.IsNegativeInfinity(ny))
            {
                return JsBoolean.False;
            }

            if (double.IsNegativeInfinity(nx))
            {
                return JsBoolean.True;
            }

            return nx < ny ? JsBoolean.True : JsBoolean.False;
        }

        // Both primitives are strings: compare them, not the operands, which would run an object's toString again
        // (https://tc39.es/ecma262/#sec-islessthan step 3).
        return string.CompareOrdinal(px.ToString(), py.ToString()) < 0 ? JsBoolean.True : JsBoolean.False;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    protected static bool AreIntegerOperands(JsValue left, JsValue right)
    {
        return left._type == right._type && left._type == InternalTypes.Integer;
    }
}

/// <summary>
/// The single instance behind <see cref="JintExpression.ShortCircuited"/>. A dedicated type rather than a
/// reused <see cref="JsValue.Undefined"/> (which is exactly what made the short circuit indistinguishable
/// from a value) or a marker string (which would masquerade as one if it ever escaped): it claims no
/// JavaScript type at all, so nothing coerces or compares it into looking like a value, and the one member
/// through which a host could observe it throws instead of answering.
/// </summary>
internal sealed class OptionalChainShortCircuit : JsValue
{
    internal static readonly OptionalChainShortCircuit Instance = new();

    private OptionalChainShortCircuit() : base(Types.Empty)
    {
    }

    public override object? ToObject()
    {
        Throw.InvalidOperationException("The optional chain short-circuit signal escaped the chain that produced it.");
        return null;
    }

    public override string ToString() => "[[optional chain short-circuit]]";
}
