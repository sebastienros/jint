using System.Runtime.CompilerServices;
using Jint.Native;
using Jint.Runtime.Environments;
using Jint.Runtime.Interpreter.Expressions;
using Environment = Jint.Runtime.Environments.Environment;

namespace Jint.Runtime.Interpreter.Statements;

/// <summary>
/// An iteration statement and the label set LabelledEvaluation evaluates it with: every label stacked directly on it,
/// so <c>a: b: for (...)</c> is evaluated with {a, b}.
/// https://tc39.es/ecma262/#sec-runtime-semantics-labelledevaluation
/// </summary>
internal abstract class JintIterationStatement<T> : JintStatement<T> where T : Statement
{
    // The labels stacked above the innermost one, which Acornima records on the loop itself (Statement.LabelSet). The
    // outermost JintLabeledStatement of the stack fills this in once, as it is built, and only for two or more labels,
    // so a loop with no label or one is left exactly as it was.
    private string[]? _enclosingLabels;

    protected JintIterationStatement(T statement) : base(statement)
    {
    }

    internal sealed override void SetEnclosingLabels(string[] labels) => _enclosingLabels = labels;

    /// <summary>
    /// Runs the whole loop over a <see cref="LoopBody"/>: the body, <paramref name="update"/> and <paramref name="test"/> in
    /// turn, and for <c>for</c> and <c>while</c> the test once before. A throw ends the loop as it does when the body runs as
    /// the statement it is.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private protected Completion RunLoop(EvaluationContext context, LoopBody body, JintExpression? test, JintExpression? update, bool testFirst)
    {
        if (body.Scope is not { } block)
        {
            return RunPasses(context, body, scope: null, outer: null, test, update, testFirst);
        }

        var engine = context.Engine;
        var outer = engine.ExecutionContext.LexicalEnvironment;
        var scope = block.TakeEnvironment(engine, block.State.Layout!, outer);
        try
        {
            return RunPasses(context, body, scope, outer, test, update, testFirst);
        }
        finally
        {
            engine.UpdateLexicalEnvironment(outer);
            block.Park(engine, scope);
        }
    }

    private Completion RunPasses(
        EvaluationContext context,
        LoopBody body,
        DeclarativeEnvironment? scope,
        Environment? outer,
        JintExpression? test,
        JintExpression? update,
        bool testFirst)
    {
        var discardsUpdate = update is { HasDiscardFastPath: true };

        // Null while the test or the update runs, whose throw is no completion of the body.
        Node? position = null;
        Exception? abrupt = null;
        try
        {
            if (!testFirst || test is null || test.GetBooleanValue(context))
            {
                do
                {
                    if (body.Run(context, scope, ref position) is { } end && !ReferenceEquals(end, LoopJump.Continue))
                    {
                        if (ReferenceEquals(end, LoopJump.Break))
                        {
                            break;
                        }

                        return ThrownValue.ToCompletion(end, _statement);
                    }

                    position = null;

                    if (scope is not null)
                    {
                        // The test and the update do not see the names of the body.
                        context.Engine.UpdateLexicalEnvironment(outer!);
                    }

                    if (update is not null)
                    {
                        if (discardsUpdate)
                        {
                            update.EvaluateAndDiscard(context);
                        }
                        else
                        {
                            update.Evaluate(context);
                        }
                    }
                } while (test is null || test.GetBooleanValue(context));
            }
        }
        catch (Exception ex) when (position is not null && JintStatementList.TakesAbruptCompletion(context, letsThrowsPass: true, ex, ref abrupt))
        {
            // Made a completion behind the catch, which gives back the stack that the exception unwound.
        }

        if (abrupt is not null)
        {
            return JintStatementList.HandleException(context, abrupt, position!);
        }

        // LoopBody.CanRun: nobody reads the value of the loop
        return new Completion(CompletionType.Normal, JsValue.Undefined, _statement);
    }

    /// <summary>
    /// Whether <paramref name="completion"/> of the body is a <c>break</c> that ends this loop.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private protected bool BreaksLoop(in Completion completion)
        => completion.Type == CompletionType.Break
           && (completion.Target is not { } target || string.Equals(target, _statement.LabelSet?.Name, StringComparison.Ordinal));

    /// <summary>
    /// Whether <paramref name="completion"/> of the body is a <c>continue</c> of this loop.
    /// https://tc39.es/ecma262/#sec-loopcontinues
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private protected bool ContinuesLoop(in Completion completion)
        => completion.Type == CompletionType.Continue
           && (completion.Target is not { } target || LabelSetContains(target));

    /// <summary>
    /// LoopContinues steps 4 and 5 for a <c>continue</c> that names a label: whether this loop's label set holds it.
    /// Out of line, because only a labelled <c>continue</c> reaches it and a loop's per-iteration path must not grow.
    /// https://tc39.es/ecma262/#sec-loopcontinues
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private bool LabelSetContains(string target)
    {
        if (string.Equals(target, _statement.LabelSet?.Name, StringComparison.Ordinal))
        {
            return true;
        }

        var enclosing = _enclosingLabels;
        if (enclosing is not null)
        {
            foreach (var label in enclosing)
            {
                if (string.Equals(target, label, StringComparison.Ordinal))
                {
                    return true;
                }
            }
        }

        return false;
    }
}
