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
    /// See <see cref="JintStatement.ExecuteDirect"/>. The loop takes the jumps of its own body, so none comes out of here.
    /// </summary>
    internal sealed override JsValue? ExecuteDirect(EvaluationContext context)
    {
        // The head can throw without saying where, and a branch or a block around the loop has not said it either.
        context.PrepareFor(_statement);
        context.ChargeStatement(_statement);

        // A function body that runs directly leaves the flag as its caller has it, and the loop asks for it.
        var completion = context.CompletionValuesObservable ? ExecuteUnobserved(context) : ExecuteInternal(context);
        return completion.Type switch
        {
            CompletionType.Normal => null,
            CompletionType.Throw => context.Thrown.With(in completion),
            _ => completion.Value,
        };
    }

    // Out of line for its handler: of the calls in each other, only the outermost comes here.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private Completion ExecuteUnobserved(EvaluationContext context)
    {
        context.CompletionValuesObservable = false;
        try
        {
            return ExecuteInternal(context);
        }
        finally
        {
            context.CompletionValuesObservable = true;
        }
    }

    /// <summary>
    /// Runs the whole loop over a <see cref="LoopBody"/>: the body, <paramref name="update"/> and <paramref name="test"/> in
    /// turn, and for <c>for</c> and <c>while</c> the test once before. A throw ends the loop as it does when the body runs as
    /// the statement it is.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private protected Completion RunLoop<TLoop>(EvaluationContext context, LoopBody body, JintExpression? test, JintExpression? update) where TLoop : struct
    {
        if (body.Scope is not { } block)
        {
            return RunPasses<TLoop>(context, body, scope: null, outer: null, test, update);
        }

        var engine = context.Engine;
        var outer = engine.ExecutionContext.LexicalEnvironment;
        var scope = block.TakeEnvironment(engine, block.State.Layout!, outer);
        try
        {
            return RunPasses<TLoop>(context, body, scope, outer, test, update);
        }
        finally
        {
            engine.UpdateLexicalEnvironment(outer);
            block.Park(engine, scope);
        }
    }

    private Completion RunPasses<TLoop>(
        EvaluationContext context,
        LoopBody body,
        DeclarativeEnvironment? scope,
        Environment? outer,
        JintExpression? test,
        JintExpression? update) where TLoop : struct
    {
        var position = -1;
        Exception? abrupt = null;
        JsValue? end = null;
        try
        {
            end = body.RunPasses<TLoop>(context, scope, outer, test, update, ref position);
        }
        catch (Exception ex) when (position >= 0 && JintStatementList.TakesAbruptCompletion(context, letsThrowsPass: true, ex, ref abrupt))
        {
            // Made a completion behind the catch, which gives back the stack that the exception unwound.
        }

        if (abrupt is not null)
        {
            return JintStatementList.HandleException(context, abrupt, body.NodeAt(position));
        }

        // LoopBody.CanRun: nobody reads the value of a loop that ended normally
        return end is null
            ? new Completion(CompletionType.Normal, JsValue.Undefined, _statement)
            : ThrownValue.ToCompletion(end, _statement);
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
