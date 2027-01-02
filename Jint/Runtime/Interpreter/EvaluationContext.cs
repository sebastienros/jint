using System.Runtime.CompilerServices;
using Jint.Constraints;
using Jint.Native;
using Jint.Native.Generator;
using Jint.Runtime.Interpreter.Statements;

namespace Jint.Runtime.Interpreter;

/// <summary>
/// Per Engine.Evaluate() call context.
/// </summary>
internal sealed class EvaluationContext
{
    /// <summary>
    /// How many statements may execute between checks of the amortized constraints (see
    /// Engine.Constraints.cs for the partition rationale). Small enough that timeout /
    /// cancellation detection latency stays far below anything observable at the granularity
    /// those constraints operate on, large enough that the per-statement cost collapses to a
    /// countdown decrement and branch. Nothing whose budget a single statement can blow past is
    /// checked at this cadence; see <see cref="Constraint.IsAmortizable"/>. Statements that call
    /// user CLR code re-check on return instead — see
    /// <see cref="Engine.CheckAmortizedConstraintsAtHostBoundary"/>.
    /// </summary>
    internal const int AmortizedConstraintCheckInterval = 64;

    private readonly bool _shouldRunPerStatementChecks;
    private readonly bool _bypassStatementFastPaths;
    private bool _runsAmortizedChecks;
    private readonly MaxStatementsConstraint? _statementCounter;

    public EvaluationContext(Engine engine)
    {
        Engine = engine;

        // Debug mode and coverage collection both need every executed statement to reach
        // RunPerStatementChecks - the debugger's step hook and the coverage counters both ride along
        // there - so both force the generic path and disarm the statement fast paths. Engine._isDebugMode
        // and Engine._coverage are settled before this context is built and never change afterwards, so
        // snapshotting them here is exact.
        _bypassStatementFastPaths = engine._isDebugMode || engine._coverage is not null;

        // A lone statement counter does not have to disarm the statement fast paths: it is charged
        // inline instead (see ChargeStatement), once per executed statement, at the same points
        // RunPerStatementChecks would have reached.
        _statementCounter = _bypassStatementFastPaths ? null : engine._inlineStatementCounter;
        _shouldRunPerStatementChecks = (engine._exactConstraints.Length > 0 || _bypassStatementFastPaths)
                                       && _statementCounter is null;
        RefreshAmortizedChecks();
    }

    // for fast evaluation checks only
    public EvaluationContext()
    {
        Engine = null!;
        _shouldRunPerStatementChecks = false;
        _bypassStatementFastPaths = false;
        _runsAmortizedChecks = false;
        _statementCounter = null;
    }

    public readonly Engine Engine;
    public bool DebugMode => Engine._isDebugMode;

    /// <summary>
    /// Whether anything rides the amortized cadence: an observation-only constraint, a sampling
    /// profiler, or the cancellable token of an <c>*Async</c> entry in progress
    /// (<see cref="Engine._asyncEntryToken"/>). One flag rather than three, so the per-statement path stays
    /// the single field test it has always been however many things end up hanging off the cadence.
    /// </summary>
    private static bool ResolveAmortizedChecks(Engine engine)
        => engine._amortizedConstraints.Length > 0 || engine._sampler is not null || engine._asyncEntryToken.CanBeCanceled;

    /// <summary>
    /// Re-reads that flag. Unlike everything else this context snapshots, a sampling session can open and
    /// close during the engine's life, and so does an <c>*Async</c> entry's token; the context is built once
    /// per engine.
    /// </summary>
    internal void RefreshAmortizedChecks()
    {
        _runsAmortizedChecks = ResolveAmortizedChecks(Engine);
        HasStatementChecks = _runsAmortizedChecks || _shouldRunPerStatementChecks || _statementCounter is not null;
    }

    /// <summary>
    /// Whether the amortized cadence is currently driven at all. Read by tests pinning that a host token which
    /// can never be cancelled leaves the interpreter on the path it ran before.
    /// </summary>
    internal bool RunsAmortizedChecks => _runsAmortizedChecks;

    /// <summary>
    /// Whether <see cref="RunBeforeExecuteStatementChecks"/> has anything to do. Compiled code asks this before each
    /// statement, in place of the call.
    /// </summary>
    internal bool HasStatementChecks { get; private set; }

    /// <summary>
    /// Frozen per context (exact constraints or debug mode at creation); statement fast paths
    /// that skip <see cref="RunBeforeExecuteStatementChecks"/> must be gated on this AND keep
    /// amortized constraints live by driving <see cref="RunAmortizedConstraintChecks"/> at a
    /// bounded cadence (e.g. once per loop iteration), AND charge <see cref="ChargeStatement()"/>
    /// once per statement they execute.
    /// </summary>
    internal bool ShouldRunPerStatementChecks => _shouldRunPerStatementChecks;

    /// <summary>
    /// Whether a statement whose result the interpreter can produce without executing it must be executed
    /// anyway. Set for debug mode (the debugger has to step onto the statement) and for coverage collection
    /// (the statement has to be counted). Frozen per context from engine state that is fixed for the engine's
    /// lifetime, so the read is one field rather than a hop through <see cref="Engine"/>.
    /// <para>
    /// The one such shortcut today is <see cref="JintStatementList"/>'s pre-resolved
    /// <c>return &lt;literal&gt;;</c>.
    /// </para>
    /// </summary>
    internal bool BypassStatementFastPaths => _bypassStatementFastPaths;

    /// <summary>
    /// Returns true if the generator is suspended (yielded) or a return was requested.
    /// This is the combined check that should be used after evaluating sub-expressions.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool IsGeneratorAborted()
    {
        var generator = Engine.ExecutionContext.Generator;
        return generator is not null &&
               (generator._generatorState == GeneratorState.SuspendedYield || generator._returnRequested);
    }

    /// <summary>
    /// Returns true if execution is suspended (generator at yield or async function at await).
    /// Use this after evaluating expressions that may suspend.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool IsSuspended() => Engine?.ExecutionContext.IsSuspended == true;

    public Node LastSyntaxElement
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => Engine.GetLastSyntaxElement();
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        set => Engine._lastSyntaxElement = value;
    }

    /// <summary>
    /// Whether an operand may have a CLR operator behind it
    /// (<c>Options.Interop.AllowOperatorOverloading</c>). Read from the engine rather than
    /// snapshotted here: this context is built before <c>Options.Apply</c> runs the host's
    /// configuration callbacks, and one of those may still enable the option — the same reason
    /// <see cref="Engine._maxRecursionDepth"/> is read after Apply. The engine's field is the
    /// snapshot, fixed for its lifetime, so this stays a per-engine constant the way the call sites
    /// assume.
    /// <para>
    /// The null test is for the engine-less context above, which constant folding builds at
    /// preparation time and which has to answer <see langword="false"/> rather than throw.
    /// </para>
    /// </summary>
    public bool OperatorOverloadingAllowed => Engine is { _operatorOverloadingAllowed: true };

    /// <summary>
    /// Whether an expression may take its unboxed lane, <see cref="Expressions.JintExpression.EvaluateNumberOrValue"/>,
    /// as far as the engine decides it: no CLR operator can sit behind an operand. The lane carries no suspension
    /// bookkeeping, so a handler also asks <see cref="SuspensionPoints.MaySuspend"/>, once, when it is built.
    /// <para>
    /// The null test is for the engine-less context that constant folding builds at preparation time, where the lane
    /// would dereference an engine that is not there and the fold, swallowing the exception, would silently stop
    /// folding. That context answers <see langword="false"/>, so the fold keeps taking the operator's original path.
    /// </para>
    /// </summary>
    internal bool CanEvaluateUnboxed
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get
        {
            var engine = Engine;
            return engine is not null && !engine._operatorOverloadingAllowed;
        }
    }

    /// <summary>
    /// Whether Normal-completion values of statements are observable in the current frame.
    /// True at eval/module top level, and at script top level under <c>Engine.Evaluate</c>, where the value is
    /// the result; false at script top level under <c>Engine.Execute</c>, which discards it, and inside function
    /// bodies, where the spec only surfaces Return/Throw completions - letting expression statements skip
    /// materializing their value. A function body that runs through <see cref="JintStatement.ExecuteDirect"/> keeps the
    /// flag of its caller, because no statement in it looks at the flag.
    /// Set by <c>Engine.ScriptEvaluation</c> for a script and by <see cref="JintStatementList.Execute"/> for the
    /// lists that do not inherit it, both with save/restore semantics.
    /// </summary>
    public bool CompletionValuesObservable = true;

    public void RunBeforeExecuteStatementChecks(StatementOrExpression statement)
    {
        if (_shouldRunPerStatementChecks)
        {
            Engine.RunPerStatementChecks(statement);
        }
        else
        {
            // Mutually exclusive by construction: _statementCounter is only set when the exact list
            // collapsed to that one constraint, which is precisely when _shouldRunPerStatementChecks
            // is false. Charging in both branches would double-count.
            ChargeStatement();
        }

        RunAmortizedConstraintChecks();
    }

    /// <summary>
    /// Charges one executed statement against the inline statement counter, if there is one. Statement
    /// fast paths that bypass <see cref="RunBeforeExecuteStatementChecks"/> must call this exactly where
    /// the generic path would have run the check — once per non-block statement, plus once for a block
    /// whose contents run through a <see cref="JintStatementList"/> — so the statement at which
    /// <see cref="MaxStatementsConstraint"/> throws is the same with the fast path armed or disarmed.
    /// <see cref="MaxStatementsConstraint"/> is sealed, so this is a devirtualized, inlineable call, and a
    /// null field is a predictable branch when no counter is configured.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void ChargeStatement()
    {
        _statementCounter?.Check();
    }

    /// <summary>
    /// The checks that <see cref="JintStatement.ExecuteDirect"/> owes for a statement: all but the amortized ones, which its
    /// caller makes.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void ChargeStatement(StatementOrExpression statement)
    {
        if (_shouldRunPerStatementChecks)
        {
            // A constraint of the host may throw, and the exception then says where.
            LastSyntaxElement = statement;
            Engine.RunPerStatementChecks(statement);
            return;
        }

        ChargeStatement();
    }

    /// <summary>
    /// The amortized slice of the before-statement checks: with only observation-only constraints
    /// registered (e.g. a timeout — the common embedder configuration) this is the whole
    /// per-statement cost, a countdown decrement and branch. The countdown is
    /// <em>per-engine</em> state (<see cref="Engine._amortizedConstraintCountdown"/>, which explains
    /// why), so detection latency stays bounded at <see cref="AmortizedConstraintCheckInterval"/>
    /// statements regardless of which call sites drive it, of how many top-level entries the host
    /// makes, and of how short each of them is.
    /// <para>
    /// The <see cref="_runsAmortizedChecks"/> test must stay first: the parameterless
    /// constructor leaves <see cref="Engine"/> null and relies on it short-circuiting.
    /// </para>
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void RunAmortizedConstraintChecks()
    {
        if (_runsAmortizedChecks && --Engine._amortizedConstraintCountdown <= 0)
        {
            Engine._amortizedConstraintCountdown = AmortizedConstraintCheckInterval;
            Engine.CheckAmortizedConstraints();
        }
    }

    /// <summary>
    /// Establishes <paramref name="node"/> as the node an error would be reported against. This is
    /// the whole of the per-node ceremony: abrupt completions travel out of band as a
    /// <see cref="JavaScriptException"/>, and a break or continue label travels on the
    /// <see cref="Completion"/> it belongs to, so there is no completion state on the context left
    /// to reset.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void PrepareFor(Node node) => LastSyntaxElement = node;

    /// <summary>
    /// An operator is about to convert its operands, and what that throws is reported at <paramref name="node"/>, the
    /// operator's own expression. Folding constants runs operators without an engine, where nothing is reported.
    /// The node sets the stack trace, and <see cref="JavaScriptException.Location"/> too where the error is made with a
    /// realm. <see cref="Throw.TypeErrorNoEngine"/> without a node, as for a symbol or a mix with BigInt, leaves
    /// that Location to the statement.
    /// </summary>
    public void ReportErrorsAt(Node node)
    {
        var engine = Engine;
        if (engine is not null)
        {
            engine._lastSyntaxElement = node;
        }
    }

    /// <summary>
    /// <see cref="ReportErrorsAt(Node)"/> where it costs nothing for the operands that most scripts have: converting one
    /// throws or runs code only for an object, a symbol or a BigInt.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void ReportErrorsAt(Node node, JsValue left, JsValue right)
    {
        const InternalTypes MayThrow = InternalTypes.Object | InternalTypes.Symbol | InternalTypes.BigInt;
        if (((left._type | right._type) & MayThrow) != InternalTypes.Empty)
        {
            ReportErrorsAt(node);
        }
    }

    /// <inheritdoc cref="ReportErrorsAt(Node, JsValue, JsValue)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void ReportErrorsAt(Node node, JsValue operand) => ReportErrorsAt(node, operand, operand);
}
