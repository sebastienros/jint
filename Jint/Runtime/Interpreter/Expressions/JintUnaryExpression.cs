using Jint.Extensions;
using Jint.Native;
using Jint.Runtime.Interop;
using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;

using Environment = Jint.Runtime.Environments.Environment;

namespace Jint.Runtime.Interpreter.Expressions;

internal sealed class JintUnaryExpression : JintExpression
{
    /// <summary>
    /// A unary operator's resolution is the operand type's first <see cref="MethodInfo"/> of that name taking
    /// one parameter, which is why this key carries nothing about the engine and this table may be shared by
    /// the process: no score is computed, so neither <c>Options.Interop.ValueCoercion</c> nor the installed
    /// <see cref="Jint.Runtime.Interop.ClrTypeConverter"/> is consulted.
    /// </summary>
    /// <remarks>
    /// That is what makes it different from <see cref="JintBinaryExpression"/>'s table, which since #3578
    /// caches only the <em>candidate set</em> for its name and operand types and re-runs selection on every
    /// evaluation, because a two-operand score can depend on the argument values in hand (#3424, #3567). A
    /// unary operator has no second candidate to choose between, so the chosen descriptor itself is safe to
    /// remember — and the moment anything gives this table a scoring step,
    /// <see cref="Jint.Runtime.Interop.InteropHelper.FindBestMatch"/>, it must follow the binary lane's
    /// design rather than inherit this one's.
    /// </remarks>
    private readonly record struct OperatorKey(string OperatorName, Type Operand);
    private static readonly ConcurrentDictionary<OperatorKey, MethodDescriptor?> _knownOperators = new();

    private readonly JintExpression _argument;
    private readonly Operator _operator;

    private JintUnaryExpression(NonUpdateUnaryExpression expression) : base(expression)
    {
        _argument = Build(expression.Argument);
        _operator = expression.Operator;
    }

    internal static JintExpression Build(NonUpdateUnaryExpression expression)
    {
        if (expression.Operator == Operator.TypeOf)
        {
            return new JintTypeOfExpression(expression);
        }

        return BuildConstantExpression(expression) ?? new JintUnaryExpression(expression);
    }

    internal static JintExpression? BuildConstantExpression(NonUpdateUnaryExpression expression)
    {
        if (expression is { Operator: Operator.UnaryNegation, Argument: Literal literal })
        {
            var value = JintLiteralExpression.ConvertToJsValue(literal);
            if (value is not null)
            {
                // valid for caching
                var evaluatedValue = EvaluateMinus(value);
                return new JintConstantExpression(expression, evaluatedValue);
            }
        }

        return null;
    }

    private sealed class JintTypeOfExpression : JintExpression
    {
        private readonly JintExpression _argument;

        public JintTypeOfExpression(NonUpdateUnaryExpression expression) : base(expression)
        {
            _argument = Build(expression.Argument);
        }

        public override JsValue GetValue(EvaluationContext context)
        {
            // need to notify correct node when taking shortcut
            context.LastSyntaxElement = _expression;
            return (JsValue) EvaluateInternal(context);
        }

        protected override object EvaluateInternal(EvaluationContext context)
        {
            var engine = context.Engine;
            var result = _argument.Evaluate(context);

            // `typeof (await p).x`: the operand suspended and what came back is the suspension sentinel,
            // never a reference to read (sebastienros/jint#4086). The value is discarded by the caller's
            // own suspension check; the resume re-evaluates the operand.
            if (context.IsSuspended())
            {
                engine._referencePool.Return(result as Reference);
                return JsValue.Undefined;
            }

            JsValue v;

            if (result is Reference rf)
            {
                if (rf.IsUnresolvableReference)
                {
                    engine._referencePool.Return(rf);
                    return JsString.UndefinedString;
                }

                v = engine.GetValue(rf, returnReferenceToPool: true);
            }
            else
            {
                // see JintExpression.GetValue: not a Reference means the protocol guarantees a JsValue
                v = Unsafe.As<JsValue>(result);
            }

            return GetTypeOfString(v);
        }

        private static JsString GetTypeOfString(JsValue v)
        {
            if (v.IsUndefined())
            {
                return JsString.UndefinedString;
            }

            if (v.IsNull())
            {
                return JsString.ObjectString;
            }

            // IsHTMLDDA: typeof returns "undefined"
            if ((v._type & InternalTypes.IsHTMLDDA) != InternalTypes.Empty)
            {
                return JsString.UndefinedString;
            }

            switch (v.Type)
            {
                case Types.Boolean: return JsString.BooleanString;
                case Types.Number: return JsString.NumberString;
                case Types.BigInt: return JsString.BigIntString;
                case Types.String: return JsString.StringString;
                case Types.Symbol: return JsString.SymbolString;
            }

            if (v.HasCall)
            {
                return JsString.FunctionString;
            }

            return JsString.ObjectString;
        }
    }

    public override JsValue GetValue(EvaluationContext context)
    {
        // need to notify correct node when taking shortcut
        context.LastSyntaxElement = _expression;
        return EvaluateJsValue(context);
    }

    protected override object EvaluateInternal(EvaluationContext context)
    {
        return EvaluateJsValue(context);
    }

    public override bool GetBooleanValue(EvaluationContext context)
    {
        // `!x` in a boolean context (if/while/ternary/nested !) is exactly !ToBoolean(x), so the
        // argument can take the unboxed boolean path instead of materializing a JsBoolean only to
        // unbox it again. Gated identically to the logical expressions: operator overloading
        // (op_LogicalNot), generator/async suspension and the engine-less fast-eval context fall
        // back to the materializing base path. The single operand carries no left-operand state,
        // so no suspend bookkeeping is needed on this fast path (it never runs while suspendable).
        if (_operator == Operator.LogicalNot)
        {
            var suspendable = context.Engine?.ExecutionContext.Suspendable;
            if (suspendable is null && context.Engine is not null && !context.OperatorOverloadingAllowed)
            {
                return !_argument.GetBooleanValue(context);
            }
        }

        return base.GetBooleanValue(context);
    }

    internal override JsValue? EvaluateNumberOrValue(EvaluationContext context, out double number)
    {
        if (_operator is Operator.UnaryNegation or Operator.BitwiseNot or Operator.UnaryPlus
            && !context.OperatorOverloadingAllowed
            && context.Engine is { ExecutionContext.Suspendable: null })
        {
            context.LastSyntaxElement = _expression;
            var argVal = _argument.EvaluateNumberOrValue(context, out var argNum);
            if (argVal is null)
            {
                if (_operator == Operator.UnaryNegation)
                {
                    number = -argNum;
                }
                else if (_operator == Operator.UnaryPlus)
                {
                    number = argNum;
                }
                else
                {
                    var intVal = (int) argNum;
                    if (intVal != argNum)
                    {
                        intVal = TypeConverter.ToInt32(argNum);
                    }
                    number = ~intVal;
                }

                return null;
            }

            if (context.IsSuspended())
            {
                number = 0;
                return JsValue.Undefined;
            }

            switch (_operator)
            {
                case Operator.UnaryPlus:
                    number = TypeConverter.ToNumber(argVal);
                    return null;
                case Operator.UnaryNegation:
                    var minusRes = EvaluateMinus(argVal);
                    if (minusRes.IsNumber())
                    {
                        number = Unsafe.As<JsNumber>(minusRes)._value;
                        return null;
                    }
                    number = 0;
                    return minusRes;
                case Operator.BitwiseNot:
                    var numeric = TypeConverter.ToNumeric(argVal);
                    if (numeric.IsNumber())
                    {
                        number = ~TypeConverter.ToInt32(numeric);
                        return null;
                    }
                    number = 0;
                    return JsBigInt.Create(~numeric.AsBigInt());
            }
        }

        return base.EvaluateNumberOrValue(context, out number);
    }

    private JsValue EvaluateJsValue(EvaluationContext context)
    {
        var engine = context.Engine;
        switch (_operator)
        {
            case Operator.UnaryPlus:
                {
                    var v = _argument.GetValue(context);
                    if (context.IsSuspended())
                    {
                        return JsValue.Undefined;
                    }

                    if (context.OperatorOverloadingAllowed &&
                        TryOperatorOverloading(context, v, "op_UnaryPlus", out var result))
                    {
                        return result;
                    }

                    return TypeConverter.ToNumber(v);
                }
            case Operator.UnaryNegation:
                {
                    if (!context.OperatorOverloadingAllowed && engine?.ExecutionContext.Suspendable is null)
                    {
                        var argVal = _argument.EvaluateNumberOrValue(context, out var argNum);
                        if (argVal is null)
                        {
                            return JsNumber.Create(-argNum);
                        }
                        if (context.IsSuspended())
                        {
                            return JsValue.Undefined;
                        }
                        return EvaluateMinus(argVal);
                    }

                    var v = _argument.GetValue(context);
                    if (context.IsSuspended())
                    {
                        return JsValue.Undefined;
                    }

                    if (context.OperatorOverloadingAllowed &&
                        TryOperatorOverloading(context, v, "op_UnaryNegation", out var result))
                    {
                        return result;
                    }

                    return EvaluateMinus(v);
                }
            case Operator.BitwiseNot:
                {
                    if (!context.OperatorOverloadingAllowed && engine?.ExecutionContext.Suspendable is null)
                    {
                        var argVal = _argument.EvaluateNumberOrValue(context, out var argNum);
                        if (argVal is null)
                        {
                            var intVal = (int) argNum;
                            if (intVal != argNum)
                            {
                                intVal = TypeConverter.ToInt32(argNum);
                            }
                            return JsNumber.Create(~intVal);
                        }
                        if (context.IsSuspended())
                        {
                            return JsValue.Undefined;
                        }
                        var numeric = TypeConverter.ToNumeric(argVal);
                        return numeric.IsNumber()
                            ? JsNumber.Create(~TypeConverter.ToInt32(numeric))
                            : JsBigInt.Create(~numeric.AsBigInt());
                    }

                    var v = _argument.GetValue(context);
                    if (context.IsSuspended())
                    {
                        return JsValue.Undefined;
                    }

                    if (context.OperatorOverloadingAllowed &&
                        TryOperatorOverloading(context, v, "op_OnesComplement", out var result))
                    {
                        return result;
                    }

                    var value = TypeConverter.ToNumeric(v);
                    if (value.IsNumber())
                    {
                        return JsNumber.Create(~TypeConverter.ToInt32(value));
                    }

                    return JsBigInt.Create(~value.AsBigInt());
                }
            case Operator.LogicalNot:
                {
                    var v = _argument.GetValue(context);
                    if (context.IsSuspended())
                    {
                        return JsValue.Undefined;
                    }

                    if (context.OperatorOverloadingAllowed &&
                        TryOperatorOverloading(context, v, "op_LogicalNot", out var result))
                    {
                        return result;
                    }

                    return !TypeConverter.ToBoolean(v) ? JsBoolean.True : JsBoolean.False;
                }

            case Operator.Delete:
                // https://262.ecma-international.org/5.1/#sec-11.4.1
                var deleteTarget = _argument.Evaluate(context);

                // `delete (await p).x`: the operand suspended, so this is the suspension sentinel and the
                // delete has not happened yet — deleting through it coerced undefined to an object and
                // threw inside the suspended frame (sebastienros/jint#4086). The resume re-runs the whole
                // operator, so answering anything here is fine; the caller discards it.
                if (context.IsSuspended())
                {
                    engine._referencePool.Return(deleteTarget as Reference);
                    return JsValue.Undefined;
                }

                if (deleteTarget is not Reference r)
                {
                    return JsBoolean.True;
                }

                if (r.IsUnresolvableReference)
                {
                    if (r.Strict)
                    {
                        Throw.SyntaxError(engine.Realm, "Delete of an unqualified identifier in strict mode.");
                    }

                    engine._referencePool.Return(r);
                    return JsBoolean.True;
                }

                if (r.IsPropertyReference)
                {
                    if (r.IsSuperReference)
                    {
                        Throw.ReferenceError(engine.Realm, "Unsupported reference to 'super'");
                    }

                    var o = TypeConverter.ToObject(engine.Realm, r.Base);

                    r.EvaluateAndCachePropertyKey();
                    var deleteStatus = o.Delete(r.ReferencedName);

                    if (!deleteStatus)
                    {
                        if (r.Strict)
                        {
                            Throw.TypeError(engine.Realm, $"Cannot delete property '{r.ReferencedName}' of {o.Type}");
                        }

                        if (engine.ExecutionContext.Strict && !r.Base.AsObject().GetOwnProperty(r.ReferencedName).Configurable)
                        {
                            Throw.TypeError(engine.Realm, $"Cannot delete property '{r.ReferencedName}' of {o.Type}");
                        }
                    }

                    engine._referencePool.Return(r);
                    return deleteStatus ? JsBoolean.True : JsBoolean.False;
                }

                if (r.Strict)
                {
                    Throw.SyntaxError(engine.Realm);
                }

                var bindings = (Environment) r.Base;
                var bindingName = r.ReferencedName.ToString();
                engine._referencePool.Return(r);

                return bindings.DeleteBinding(bindingName) ? JsBoolean.True : JsBoolean.False;

            case Operator.Void:
                _argument.GetValue(context);
                // No need to check suspension - we always return undefined anyway
                return JsValue.Undefined;

            default:
                Throw.ArgumentException();
                return null;
        }
    }

    internal static JsValue EvaluateMinus(JsValue value)
    {
        if (value.IsInteger())
        {
            var asInteger = value.AsInteger();
            if (asInteger != 0)
            {
                // long math: -int.MinValue overflows int32
                return JsNumber.Create(-(long) asInteger);
            }
        }

        value = TypeConverter.ToNumeric(value);
        if (value.IsNumber())
        {
            var n = Unsafe.As<JsNumber>(value)._value;
            return double.IsNaN(n) ? JsNumber.DoubleNaN : JsNumber.Create(n * -1);
        }

        var bigInt = value.AsBigInt();
        return JsBigInt.Create(BigInteger.Negate(bigInt));
    }

    /// <summary>
    /// Calls the CLR operator a host operand declares under <paramref name="clrName"/>, if there is one. Only a
    /// <see cref="JintBinaryExpression.IsHostOperand">host operand</see> is offered to the lookup: a BigInt, a
    /// number or a Date has a CLR form with operators of its own, and its meaning is the specification's.
    /// </summary>
    internal static bool TryOperatorOverloading(EvaluationContext context, JsValue value, string clrName, [NotNullWhen(true)] out JsValue? result)
    {
        if (!JintBinaryExpression.IsHostOperand(value))
        {
            result = null;
            return false;
        }

        return HostInterop.Instance.TryUnaryOperator(context, value, clrName, out result);
    }

    internal static bool TryOperatorOverloadingWithReflection(EvaluationContext context, JsValue value, string clrName, [NotNullWhen(true)] out JsValue? result)
    {
        var operand = value.ToObject();

        if (operand != null)
        {
            var operandType = operand.GetType();
            var arguments = new[] { value };

            var key = new OperatorKey(clrName, operandType);
            var method = _knownOperators.GetOrAdd(key, _ =>
            {
                MethodInfo? foundMethod = null;
                foreach (var x in operandType.GetOperatorOverloadMethods())
                {
                    if (string.Equals(x.Name, clrName, StringComparison.Ordinal) && x.GetParameters().Length == 1)
                    {
                        foundMethod = x;
                        break;
                    }
                }

                if (foundMethod != null)
                {
                    return new MethodDescriptor(foundMethod);
                }
                return null;
            });

            if (method != null)
            {
                result = method.Call(context.Engine, null, arguments);
                context.Engine.CheckAmortizedConstraintsAtHostBoundary();
                return true;
            }
        }
        result = null;
        return false;
    }
}
