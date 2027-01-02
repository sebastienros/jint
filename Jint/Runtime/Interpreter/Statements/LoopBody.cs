using System.Runtime.CompilerServices;
using Jint.Native;
using Jint.Runtime.Environments;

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
    // The handlers of the body itself. Both are null for an empty statement.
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
        _list = list;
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
    /// Runs the body once. Returns null when it ended normally, and otherwise what ended the pass. With a
    /// <paramref name="scope"/> the caller puts the environment back after that.
    /// </summary>
    /// <param name="context">The context of the engine.</param>
    /// <param name="scope">The environment of <see cref="Scope"/>.</param>
    /// <param name="position">
    /// Receives the statement of the body's block that runs, where the block would locate a throw that does not say where it
    /// was raised. It stays null for a body that is no block, which lets every exception go on.
    /// </param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal JsValue? Run(EvaluationContext context, DeclarativeEnvironment? scope, ref Node? position)
    {
        if (context.RunsAmortizedChecks)
        {
            // Asked here as well, so that an engine without such limits does not read the number.
            context.RunAmortizedConstraintChecks(_steps);
        }

        var single = _single;
        if (single is null)
        {
            // Run as a statement, a list charges once for its block, and an empty statement for itself.
            context.ChargeStatement();
        }

        if (scope is not null)
        {
            context.Engine.UpdateLexicalEnvironment(scope);
        }

        if (_resetLayout is { } layout)
        {
            layout.Reset(scope ?? (DeclarativeEnvironment) context.Engine.ExecutionContext.LexicalEnvironment, _firstResetSlot);
        }

        if (single is not null)
        {
            if (_isBlock)
            {
                position = single._statement;
            }

            return single.ExecuteDirect(context);
        }

        return _list?.ExecuteDirectPass(context, ref position);
    }

    /// <summary>
    /// <see cref="Run"/> for a caller that is too large to take it in.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal JsValue? RunOutOfLine(EvaluationContext context, DeclarativeEnvironment? scope, ref Node? position)
        => Run(context, scope, ref position);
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
