using System.Runtime.CompilerServices;
using Jint.Native;

namespace Jint.Runtime.Interpreter.Expressions;

internal sealed class NullishCoalescingExpression : JintExpression
{
    private readonly JintExpression _left;
    private readonly JintExpression? _right;
    private readonly JsValue? _constant;
    private readonly bool _maySuspend;

    public NullishCoalescingExpression(LogicalExpression expression) : base(expression)
    {
        _left = JintStackProbeExpression.BuildOperand(expression.Left);
        _maySuspend = SuspensionPoints.MaySuspend(expression);

        // we can create a fast path for common literal case like variable ?? 0
        if (expression.Right is Literal l)
        {
            _constant = JintLiteralExpression.ConvertToJsValue(l);
        }
        else
        {
            _right = JintStackProbeExpression.BuildOperand(expression.Right);
        }
    }

    public override JsValue GetValue(EvaluationContext context)
    {
        // need to notify correct node when taking shortcut
        context.LastSyntaxElement = _expression;
        return EvaluateConstantOrExpression(context);
    }

    protected override object EvaluateInternal(EvaluationContext context)
    {
        return EvaluateConstantOrExpression(context);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private JsValue EvaluateConstantOrExpression(EvaluationContext context)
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

        if (!left.IsNullOrUndefined())
        {
            return left;
        }

        if (_constant is not null)
        {
            return _constant;
        }

        var right = _right!.GetValue(context);
        if (suspendable is not null && context.IsSuspended())
        {
            suspendable.Data.GetOrCreate<LeftOperandSuspendData>(this).LeftValue = left;
        }

        return right;
    }
}