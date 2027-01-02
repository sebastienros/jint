using System.Runtime.CompilerServices;
using Jint.Native;
using Jint.Runtime.Environments;
using Jint.Runtime.Interpreter.Expressions;
using Environment = Jint.Runtime.Environments.Environment;

namespace Jint.Runtime.Interpreter.Statements;

/// <summary>
/// The body of a loop whose statements run without a <see cref="Completion"/> each. Every kind of loop runs its body through
/// this one when the body has the shape for it (<see cref="TryCreate"/>) and nothing can observe the difference
/// (<see cref="CanRun"/>). Other bodies run as the statement they are.
/// </summary>
/// <remarks>
/// The statements run through <see cref="JintStatement.ExecuteDirect"/>. What ends a pass early is a value: a
/// <see cref="LoopJump"/>, or else what <see cref="ThrownValue.ToCompletion"/> makes the completion of the loop.
/// </remarks>
internal sealed class LoopBody
{
    // The handlers of the body itself. Both are null for a body without a statement.
    private readonly JintStatement? _single;
    private readonly JintStatementList? _list;
    private readonly bool _isBlock;

    // The statements of a pass for the amortized checks. A block in an if makes its own.
    private readonly int _steps;

    // What to put back before each pass, because a name can be read before its declaration has run in that pass.
    private readonly SlotLayout? _resetLayout;
    private readonly int _firstResetSlot;

    private LoopBody(bool isBlock, JintStatement? single, JintStatementList? list, JintBlockStatement? scope, SlotLayout? resetLayout, int firstResetSlot)
    {
        _isBlock = isBlock;
        _single = single;
        _list = list is { Count: > 0 } ? list : null;
        _steps = Math.Max(1, list?.Count ?? 1);
        Scope = scope;
        _resetLayout = resetLayout;
        _firstResetSlot = firstResetSlot;
    }

    /// <summary>
    /// The block whose environment every pass runs in, one for all of them, or null when the body declares nothing or the
    /// environment of the loop has its names.
    /// </summary>
    internal JintBlockStatement? Scope { get; }

    /// <summary>
    /// The body, or null when it has to run as the statement it is. The caller has made sure that it cannot suspend.
    /// </summary>
    /// <param name="body">The handler of the body.</param>
    /// <param name="statement">The body.</param>
    /// <param name="loopLayout">The layout of the loop's own environment, when that has the names of the body too.</param>
    /// <param name="firstBodySlot">Where the names of the body start in <paramref name="loopLayout"/>.</param>
    internal static LoopBody? TryCreate(in ProbablyBlockStatement body, Statement statement, SlotLayout? loopLayout = null, int firstBodySlot = 0)
    {
        if (body.BlockStatement is not { } block)
        {
            if (!JintStatement.CanExecuteDirect(statement))
            {
                return null;
            }

            return new LoopBody(isBlock: false, body.Statement is JintEmptyStatement ? null : body.Statement, list: null, scope: null, resetLayout: null, firstResetSlot: 0);
        }

        if (!JintStatement.CanExecuteDirect(in ((NestedBlockStatement) statement).Body))
        {
            return null;
        }

        var state = block.State;
        JintBlockStatement? scope = null;
        SlotLayout? layout = null;
        if (state.Declarations.Count > 0)
        {
            layout = loopLayout;
            if (layout is null)
            {
                if (!state.CanReuseEnvironment)
                {
                    return null;
                }

                scope = block;
                layout = state.Layout;
            }
        }

        return new LoopBody(isBlock: true, block.SingleStatement, block.StatementList, scope, state.AllBodySlotsInitBeforeUse ? null : layout, firstBodySlot);
    }

    /// <summary>
    /// Whether nothing needs the single statements now: no limit that is checked for each, no debugger, no coverage and
    /// nobody who reads the completion value of the loop.
    /// </summary>
    internal static bool CanRun(EvaluationContext context)
        => !context.CompletionValuesObservable && !context.ShouldRunPerStatementChecks && !context.DebugMode;

    /// <summary>
    /// A body of one statement or none that has no environment of its own and nothing to reset. The statement may declare a
    /// name that lives in the environment of the loop.
    /// </summary>
    private readonly struct SmallBody;

    private readonly struct AnyBody;

    /// <summary>
    /// What the position stands for that <see cref="RunPasses"/> or <see cref="RunPass"/> has written: the statement of the
    /// body's block where the block would locate a throw that does not say where it was raised.
    /// </summary>
    internal Node NodeAt(int position) => _single is not null ? _single._statement : _list!.NodeAt(position);

    /// <summary>
    /// Runs the passes of a <c>for</c>, <c>while</c> or <c>do-while</c> loop: the body, <paramref name="update"/> and
    /// <paramref name="test"/> in turn, and with <paramref name="testFirst"/> the test once before. Returns null when the loop
    /// ended normally or with a <c>break</c>, and otherwise what ended it.
    /// </summary>
    /// <remarks>
    /// This method has no exception handler, and must not get one. What a handler or its filter uses lives on the stack and not
    /// in a register, and for a body of one small statement that is a good part of the pass. The caller has the handler.
    /// </remarks>
    /// <param name="context">The context of the engine.</param>
    /// <param name="scope">The environment of <see cref="Scope"/>.</param>
    /// <param name="outer">The environment of the test and the update, when there is a <paramref name="scope"/>.</param>
    /// <param name="test">The test of the loop.</param>
    /// <param name="update">What runs after each pass.</param>
    /// <param name="testFirst">Whether the test runs before the first pass.</param>
    /// <param name="position">
    /// Receives what runs, for <see cref="NodeAt"/>. It is negative while the test or the update runs, whose throw is no
    /// completion of the body, and always for a body that is no block, which lets every exception go on.
    /// </param>
    internal JsValue? RunPasses(
        EvaluationContext context,
        DeclarativeEnvironment? scope,
        Environment? outer,
        JintExpression? test,
        JintExpression? update,
        bool testFirst,
        ref int position)
        => _list is null && scope is null && _resetLayout is null
            ? RunPasses<SmallBody>(context, scope, outer, test, update, testFirst, ref position)
            : RunPasses<AnyBody>(context, scope, outer, test, update, testFirst, ref position);

    /// <typeparam name="TBody">
    /// <see cref="SmallBody"/> or <see cref="AnyBody"/>. Each gets machine code of its own, and the first has so few values
    /// to keep that they fit into registers.
    /// </typeparam>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private JsValue? RunPasses<TBody>(
        EvaluationContext context,
        DeclarativeEnvironment? scope,
        Environment? outer,
        JintExpression? test,
        JintExpression? update,
        bool testFirst,
        ref int position) where TBody : struct
    {
        if (typeof(TBody) == typeof(SmallBody))
        {
            scope = null;
        }

        if (testFirst && test is not null && !test.GetBooleanValue(context))
        {
            return null;
        }

        // In locals, because the JIT reads a field again after each call.
        var single = _single;
        var list = typeof(TBody) == typeof(SmallBody) ? null : _list;
        var resetLayout = typeof(TBody) == typeof(SmallBody) ? null : _resetLayout;
        var singlePosition = _isBlock ? 0 : -1;
        var discardsUpdate = update is { HasDiscardFastPath: true };
        do
        {
            var end = typeof(TBody) == typeof(SmallBody)
                ? RunSmall(context, single, singlePosition, ref position)
                : Run(context, scope, single, list, resetLayout, singlePosition, ref position);
            if (end is not null && !ReferenceEquals(end, LoopJump.Continue))
            {
                return ReferenceEquals(end, LoopJump.Break) ? null : end;
            }

            position = -1;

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

        return null;
    }

    /// <summary>
    /// Runs the body once, for a loop with a driver of its own. Returns null when it ended normally, and otherwise what ended
    /// the pass. With a <paramref name="scope"/> the caller puts the environment back after that.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal JsValue? RunPass(EvaluationContext context, DeclarativeEnvironment? scope, ref int position)
        => Run(context, scope, _single, _list, _resetLayout, _isBlock ? 0 : -1, ref position);

    // What Run does for such a body. It is written out, because Run with constants came out slower.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static JsValue? RunSmall(EvaluationContext context, JintStatement? single, int singlePosition, ref int position)
    {
        context.RunAmortizedConstraintChecks();
        if (single is null)
        {
            context.ChargeStatement();
            return null;
        }

        position = singlePosition;
        return single.ExecuteDirect(context);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private JsValue? Run(
        EvaluationContext context,
        DeclarativeEnvironment? scope,
        JintStatement? single,
        JintStatementList? list,
        SlotLayout? resetLayout,
        int singlePosition,
        ref int position)
    {
        if (context.RunsAmortizedChecks)
        {
            // Asked here as well, so that an engine without such limits does not read the number.
            context.RunAmortizedConstraintChecks(_steps);
        }

        if (single is null)
        {
            // Run as a statement, a list charges once for its block, and an empty statement for itself.
            context.ChargeStatement();
        }

        if (scope is not null)
        {
            context.Engine.UpdateLexicalEnvironment(scope);
        }

        if (resetLayout is not null)
        {
            resetLayout.Reset(scope ?? (DeclarativeEnvironment) context.Engine.ExecutionContext.LexicalEnvironment, _firstResetSlot);
        }

        if (single is not null)
        {
            position = singlePosition;
            return single.ExecuteDirect(context);
        }

        return list?.ExecuteDirectPass(context, ref position);
    }
}

/// <summary>
/// What <see cref="JintStatement.ExecuteDirect"/> gives for a <c>break</c> or a <c>continue</c> without a label, in place of the
/// value of a <c>return</c>. Only the innermost loop sees it, and no script does.
/// </summary>
internal sealed class LoopJump : JsValue
{
    internal static readonly LoopJump Break = new();
    internal static readonly LoopJump Continue = new();

    private LoopJump() : base(InternalTypes.TailCall)
    {
    }

    public override object? ToObject() => throw new InvalidOperationException("The end of a pass escaped its loop.");
}
