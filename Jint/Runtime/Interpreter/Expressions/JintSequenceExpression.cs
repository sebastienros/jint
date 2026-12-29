using Jint.Native;

namespace Jint.Runtime.Interpreter.Expressions;

internal sealed class JintSequenceExpression : JintExpression
{
    private readonly JintExpression[] _expressions;
    private readonly bool _hasDiscardFastPath;
    private readonly bool _maySuspend;

    public JintSequenceExpression(SequenceExpression expression) : base(expression)
    {
        ref readonly var expressions = ref expression.Expressions;
        var temp = new JintExpression[expressions.Count];
        for (var i = 0; i < (uint) temp.Length; i++)
        {
            temp[i] = Build(expressions[i]);
            _hasDiscardFastPath |= temp[i].HasDiscardFastPath;
        }

        _expressions = temp;
        _maySuspend = SuspensionPoints.MaySuspend(expression);
    }

    internal override bool HasDiscardFastPath => _hasDiscardFastPath;

    internal override void EvaluateAndDiscard(EvaluationContext context)
    {
        // suspension bookkeeping (resume index) lives in EvaluateInternal; only operands that
        // cannot suspend may be discarded one by one (e.g. `i++, j--`)
        if (_maySuspend)
        {
            GetValue(context);
            return;
        }

        var oldSyntaxElement = context.LastSyntaxElement;
        context.PrepareFor(_expression);

        var expressions = _expressions;
        for (var i = 0; i < expressions.Length; i++)
        {
            expressions[i].EvaluateAndDiscard(context);
        }

        context.LastSyntaxElement = oldSyntaxElement;
    }

    protected override object EvaluateInternal(EvaluationContext context)
    {
        var expressions = _expressions;
        var startIndex = 0;

        // When resuming a generator, skip sub-expressions that were already evaluated
        // before the yield point to avoid duplicate side effects
        var suspendable = _maySuspend ? context.Engine.ExecutionContext.Suspendable : null;
        if (suspendable is { IsResuming: true }
            && suspendable.Data.TryTake(this, out SequenceSuspendData? suspendData))
        {
            startIndex = suspendData.ExpressionIndex;
        }

        var result = JsValue.Undefined;
        for (var i = startIndex; i < expressions.Length; i++)
        {
            result = expressions[i].GetValue(context);

            // Check for generator suspension after each expression
            if (_maySuspend && (context.IsSuspended() || context.IsGeneratorAborted()))
            {
                // Record which sub-expression we were at for proper resume
                if (suspendable is not null && context.IsSuspended())
                {
                    var data = suspendable.Data.GetOrCreate<SequenceSuspendData>(this);
                    data.ExpressionIndex = i;
                }

                return result;
            }
        }

        return result;
    }
}