using Jint.Runtime.CallStack;
using Jint.Runtime.Interpreter.Expressions;

namespace Jint.Runtime.Interpreter.Statements;

/// <summary>
/// Probes the native stack, then runs the statement it stands in for. Built only into a tree deeper than
/// <see cref="SyntaxNesting.MaxUnprobedDepth"/> levels: one per <see cref="SyntaxNesting.EvaluationProbeInterval"/> arms
/// of an <c>else if</c> chain, and one ahead of every statement of the body that holds the tree. So a script of ordinary
/// depth never contains one and runs exactly as it did.
/// </summary>
/// <remarks>
/// <para>
/// The statement counterpart of <see cref="JintStackProbeExpression"/>, for the other shape a proxy auto-config file
/// is made of. Running an <c>else if</c> chain recurses once per arm, and the hoisting walk does not count those arms
/// against its fixed limit, so the chain has to bound itself. It probes the way a call expression does: with
/// <c>MaxExecutionStackCount</c> set, a low stack moves the statement to a fresh one; otherwise the backstop throws
/// a catchable <c>RangeError</c>.
/// </para>
/// <para>
/// It is transparent. <see cref="JintStatement.Execute"/> runs the per-statement checks once, for the node both
/// handlers share, and the wrapped statement then runs without them; the completion is the wrapped statement's.
/// </para>
/// </remarks>
internal sealed class JintStackProbeStatement : JintStatement
{
    private readonly JintStatement _wrapped;

    internal JintStackProbeStatement(JintStatement wrapped) : base(wrapped._statement)
    {
        _wrapped = wrapped;
    }

    protected override Completion ExecuteInternal(EvaluationContext context)
    {
        if (JintStackProbeExpression.MustMoveToFreshStack(context))
        {
            return StackGuard.RunOnEmptyStack(_wrapped.ExecuteWithoutStatementChecks, context);
        }

        return _wrapped.ExecuteWithoutStatementChecks(context);
    }

    internal override void ExecuteDiscarded(EvaluationContext context)
    {
        if (JintStackProbeExpression.MustMoveToFreshStack(context))
        {
            StackGuard.RunOnEmptyStack(ExecuteDiscardedOnFreshStack, context);
            return;
        }

        _wrapped.ExecuteDiscarded(context);
    }

    private bool ExecuteDiscardedOnFreshStack(EvaluationContext context)
    {
        _wrapped.ExecuteDiscarded(context);
        return true;
    }
}
