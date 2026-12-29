using Jint.Native;

namespace Jint.Runtime.Interpreter.Expressions;

internal sealed class JintLogicalAndExpression : JintExpression
{
    private readonly JintExpression _left;
    private readonly JintExpression _right;
    private readonly bool _maySuspend;

    public JintLogicalAndExpression(LogicalExpression expression) : base(expression)
    {
        _left = JintStackProbeExpression.BuildOperand(expression.Left);
        _right = JintStackProbeExpression.BuildOperand(expression.Right);
        _maySuspend = SuspensionPoints.MaySuspend(expression);
    }

    protected override object EvaluateInternal(EvaluationContext context)
    {
        JsValue left;
        var suspendable = _maySuspend ? context.Engine?.ExecutionContext.Suspendable : null;
        if (suspendable is { IsResuming: true }
            && suspendable.Data.TryTake(this, out LeftOperandSuspendData? suspendData))
        {
            left = suspendData.LeftValue;
        }
        else
        {
            left = _left.GetValue(context);

            // Check for generator suspension after evaluating left operand
            if (_maySuspend && context.IsSuspended())
            {
                return left;
            }
        }

        if (left is JsBoolean b && !b._value)
        {
            return b;
        }

        if (!TypeConverter.ToBoolean(left))
        {
            return left;
        }

        var right = _right.GetValue(context);
        if (suspendable is not null && context.IsSuspended())
        {
            suspendable.Data.GetOrCreate<LeftOperandSuspendData>(this).LeftValue = left;
        }

        return right;
    }

    public override bool GetBooleanValue(EvaluationContext context)
    {
        // While no operand can suspend, both take the unboxed boolean path (comparison lanes return raw
        // bools) instead of materializing a JsValue only to feed TypeConverter.ToBoolean. C# && preserves
        // the JS short-circuit: the right operand is skipped when the left is falsy. Operator overloading,
        // an operand that can suspend and the engine-less fast-eval context all fall back to the
        // materializing base path (ToBoolean(GetValue)), whose EvaluateInternal keeps the left operand's
        // side effects from re-running across a suspend/resume.
        if (!_maySuspend && context.Engine is not null && !context.OperatorOverloadingAllowed)
        {
            return _left.GetBooleanValue(context) && _right.GetBooleanValue(context);
        }

        return base.GetBooleanValue(context);
    }
}
