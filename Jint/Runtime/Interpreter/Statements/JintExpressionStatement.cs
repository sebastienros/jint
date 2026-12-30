using Jint.Native;
using Jint.Runtime.Interpreter.Expressions;

namespace Jint.Runtime.Interpreter.Statements;

internal sealed class JintExpressionStatement : JintStatement<ExpressionStatement>
{
    private readonly JintExpression _expression;

    // identifiers are queried the most
    private readonly JintIdentifierExpression? _identifierExpression;

    // only node types with a non-materializing discard path divert; gating here keeps
    // every other statement on the exact same call sequence as before
    private readonly bool _expressionCanDiscard;

    // a suspension or a return() surfaces through the value of the statement
    private readonly bool _maySuspend;

    public JintExpressionStatement(ExpressionStatement statement) : base(statement)
    {
        _expression = JintExpression.Build(statement.Expression);
        _identifierExpression = _expression as JintIdentifierExpression;
        _expressionCanDiscard = _expression.HasDiscardFastPath;
        _maySuspend = SuspensionPoints.MaySuspend(statement);
    }

    /// <summary>
    /// Called by the statement list or block that runs this statement directly: a <c>yield</c> making up the whole
    /// statement may then hand a return() resumption back as a value, since that runner tests the request next.
    /// </summary>
    internal void MarkStatementPosition(YieldStatementPosition position)
    {
        if (_expression is JintYieldExpression yieldExpression)
        {
            yieldExpression.MarkStatementPosition(position);
        }
    }

    protected override Completion ExecuteInternal(EvaluationContext context)
    {
        if (!_expressionCanDiscard
            || _maySuspend
            || context.CompletionValuesObservable)
        {
            var value = _identifierExpression is not null
                ? _identifierExpression.GetValue(context)
                : _expression.GetValue(context);

            return new Completion(CompletionType.Normal, value, _statement);
        }

        _expression.EvaluateAndDiscard(context);
        return new Completion(CompletionType.Normal, JsValue.Undefined, _statement);
    }

    /// <summary>
    /// Tight-loop entry: evaluates the expression for side effects only, skipping the
    /// per-statement ceremony (PrepareFor, constraint checks, Completion construction).
    /// Callers guarantee that the statement cannot suspend, no constraint/debug checks and dead
    /// completion values; expression evaluation still tracks the current node for errors.
    /// </summary>
    internal override void ExecuteDiscarded(EvaluationContext context)
    {
        context.ChargeStatement();

        if (_expressionCanDiscard)
        {
            _expression.EvaluateAndDiscard(context);
        }
        else
        {
            _expression.GetValue(context);
        }
    }
}
