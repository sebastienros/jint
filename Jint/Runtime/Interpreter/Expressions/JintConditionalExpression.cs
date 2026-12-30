using Jint.Native;

namespace Jint.Runtime.Interpreter.Expressions;

internal sealed class JintConditionalExpression : JintExpression
{
    private readonly JintExpression _test;
    private readonly JintExpression _consequent;
    private readonly JintExpression _alternate;
    private readonly bool _maySuspend;

    public JintConditionalExpression(ConditionalExpression expression) : base(expression)
    {
        _test = Build(expression.Test);
        _consequent = Build(expression.Consequent);
        _alternate = Build(expression.Alternate);
        _maySuspend = SuspensionPoints.MaySuspend(expression);
    }

    protected override object EvaluateInternal(EvaluationContext context)
    {
        // While no operand can suspend, the test can take the unboxed boolean path (comparison lanes
        // return raw bools) instead of materializing a JsValue only to feed TypeConverter.ToBoolean.
        if (!_maySuspend && context.Engine is not null)
        {
            return _test.GetBooleanValue(context)
                ? _consequent.GetValue(context)
                : _alternate.GetValue(context);
        }

        JsValue testValue;
        var suspendable = context.Engine?.ExecutionContext.Suspendable;
        if (suspendable is { IsResuming: true }
            && suspendable.Data.TryTake(this, out LeftOperandSuspendData? suspendData))
        {
            testValue = suspendData.LeftValue;
        }
        else
        {
            testValue = _test.GetValue(context);

            // Check for generator suspension after evaluating test
            if (context.IsSuspended())
            {
                return testValue;
            }
        }

        var result = TypeConverter.ToBoolean(testValue)
            ? _consequent.GetValue(context)
            : _alternate.GetValue(context);

        if (context.IsSuspended())
        {
            if (suspendable is not null)
            {
                suspendable.Data.GetOrCreate<LeftOperandSuspendData>(this).LeftValue = testValue;
            }

            return result;
        }

        return result;
    }
}
