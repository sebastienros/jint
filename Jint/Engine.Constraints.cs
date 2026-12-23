using Jint.Constraints;
using Jint.Runtime;

namespace Jint;

public partial class Engine
{
    public ConstraintOperations Constraints { get; }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Auto)]
    private readonly record struct ConstraintPartition(
        Constraint[] Exact,
        Constraint[] Amortized,
        MaxStatementsConstraint? InlineStatementCounter);

    /// <summary>
    /// Materializes the constraint set for this engine.
    /// </summary>
    /// <remarks>
    /// Constraints hold per-execution state — a statement counter, a deadline, an observed token — and
    /// <see cref="ResetConstraints"/> rewinds the ordinary resettable state at the start of every execution.
    /// The memory constraint establishes its thread-local segments through the entry lifecycle instead, so a
    /// completed operation remains observable through <see cref="MemoryLimitConstraint.AllocatedBytes"/>. Sharing one
    /// <see cref="Options"/> instance across engines is a supported (and recommended) pattern, so the
    /// engine cannot simply take a reference to whatever the options hold: two engines would then share
    /// one budget and one engine's reset would rewind another engine's in-flight execution. Factory
    /// registrations therefore produce a fresh instance per engine here. Instances registered directly
    /// through <see cref="OptionsExtensions.AddConstraint(Options, Constraint)"/> are used as given — that
    /// overload is documented as single-engine-only, and nothing can be cloned out of an arbitrary
    /// user-derived <see cref="Constraint"/>.
    /// </remarks>
    private static Constraint[] BuildConstraints(Options.ConstraintOptions options)
    {
        var factories = options.ConstraintFactories;
        var instances = options.Constraints;

        if (factories.Count == 0)
        {
            return instances.Count == 0 ? [] : instances.ToArray();
        }

        var constraints = new Constraint[factories.Count + instances.Count];
        var index = 0;
        foreach (var factory in factories)
        {
            var constraint = factory();
            if (constraint is null)
            {
                Throw.InvalidOperationException("A registered constraint factory returned null.");
            }

            constraints[index++] = constraint;
        }

        foreach (var instance in instances)
        {
            constraints[index++] = instance;
        }

        return constraints;
    }

#if NET8_0_OR_GREATER
    /// <summary>
    /// Points every <see cref="TimeConstraint"/> this engine built at the engine's own clock.
    /// </summary>
    /// <remarks>
    /// The clock belongs to the engine, not to the <see cref="Options"/> instance
    /// <see cref="ConstraintsOptionsExtensions.LimitExecutionTime"/> was called on, and the two are the same
    /// object for every engine a host builds directly. They are <b>not</b> the same for a worker:
    /// <c>WorkerRequest.CreateDefaultOptions</c> replays the parent's constraint factories onto a fresh
    /// <see cref="Options"/>, so a factory that closed over the configuring group measured the worker's
    /// execution timeout on the parent's clock while the worker's inherited <c>PromiseTimeout</c> ran on its
    /// own — one engine, two budgets, two clocks
    /// (<see href="https://github.com/sebastienros/jint/issues/3481">#3481</see>).
    /// <para>
    /// The provider passed here is already resolved, so a host that named no clock (or named
    /// <see cref="TimeProvider.System"/>) binds <see langword="null"/> and the constraint keeps reading
    /// <see cref="System.Diagnostics.Stopwatch"/> directly.
    /// </para>
    /// </remarks>
    private static void BindConstraintClocks(Constraint[] constraints, TimeProvider? resolvedClock)
    {
        foreach (var constraint in constraints)
        {
            if (constraint is TimeConstraint timeConstraint)
            {
                timeConstraint.BindClock(resolvedClock);
            }
        }
    }
#endif

    /// <summary>
    /// Splits the registered constraints by required check frequency, which each constraint declares for
    /// itself through <see cref="Constraint.IsAmortizable"/>. An amortizable constraint only observes
    /// external state that a check reads without consuming, so checking it every N statements is
    /// semantically equivalent to checking per statement — only the detection latency is bounded instead
    /// of immediate (the same reasoning bulk built-ins apply via <see cref="ConstraintCheckInterval"/>).
    /// Everything else stays exact, which is the default and therefore what a user-derived constraint gets
    /// unless it opts in. See <see cref="Constraint.IsAmortizable"/> for when opting in is sound, and each
    /// built-in constraint for why it answers the way it does.
    /// <para>
    /// <see cref="MaxStatementsConstraint"/> additionally gets a dedicated lane: when it is the
    /// <em>only</em> exact constraint it is also reported as
    /// <see cref="ConstraintPartition.InlineStatementCounter"/>, so the interpreter can charge it directly
    /// (a devirtualized call on a sealed type) at exactly the same points <see cref="RunPerStatementChecks"/>
    /// would, and the tight-loop lanes — which cannot run the exact list — stay armed.
    /// </para>
    /// <para>
    /// Interop call sites additionally re-check on return from user CLR code — see
    /// <see cref="CheckAmortizedConstraintsAtHostBoundary"/> for that mechanism's rationale.
    /// </para>
    /// </summary>
    private static ConstraintPartition PartitionConstraints(Constraint[] constraints)
    {
        if (constraints.Length == 0)
        {
            return new ConstraintPartition([], [], null);
        }

        var exact = new List<Constraint>(constraints.Length);
        var amortized = new List<Constraint>(constraints.Length);
        foreach (var constraint in constraints)
        {
            if (constraint.IsAmortizable)
            {
                amortized.Add(constraint);
            }
            else
            {
                exact.Add(constraint);
            }
        }

        // A lone statement counter is the one exact constraint the interpreter can charge itself, so
        // report it separately and let the per-statement path skip the exact-list walk entirely.
        // MaxStatementsConstraint is sealed, hence the exact type match.
        var inlineStatementCounter = exact.Count == 1 ? exact[0] as MaxStatementsConstraint : null;

        return new ConstraintPartition(exact.ToArray(), amortized.ToArray(), inlineStatementCounter);
    }

    /// <summary>
    /// <see cref="ConstraintOperations.Find{T}"/> without claiming the engine, for a caller that is waiting for
    /// it. The set is built once and never changes.
    /// </summary>
    private T? FindConstraint<T>() where T : Constraint
    {
        foreach (var constraint in _constraints)
        {
            if (constraint is T match)
            {
                return match;
            }
        }

        return null;
    }

    /// <summary>
    /// Goes on with the time limit for work that begins outside an entry, on what the last entry and the work
    /// since then have left of it.
    /// </summary>
    /// <returns>
    /// Whether the clock was stopped, so that the caller has to call <see cref="StopExecutionClock"/> when the
    /// work is done. <see langword="false"/> when it runs already, for an entry or for work around this one.
    /// </returns>
    internal bool TryStartExecutionClock()
    {
        if (_timeConstraint is not { IsStopped: true } timeLimit)
        {
            return false;
        }

        timeLimit.Start();
        RefreshImplicitOperations();
        return true;
    }

    /// <summary>
    /// Stops the clock <see cref="TryStartExecutionClock"/> started. An entry made meanwhile has stopped it
    /// already, with a new interval that stays.
    /// </summary>
    internal void StopExecutionClock()
    {
        if (_timeConstraint is { IsStopped: false } timeLimit)
        {
            timeLimit.Stop();
            RefreshImplicitOperations();
        }
    }

    /// <summary>
    /// Stops the clock for a wait inside an entry, such as <c>Modules.Import</c> waiting for a top-level
    /// <c>await</c>. A wait inside a call that a script or a job made is part of what that call takes.
    /// </summary>
    /// <returns>Whether the clock was running and has to be started again after the wait.</returns>
    private bool TryStopExecutionClockForWait()
    {
        if (_timeConstraint is not { IsStopped: false } || _executionContexts.Count > 1 || _eventLoop.IsRunningJob)
        {
            return false;
        }

        StopExecutionClock();
        return true;
    }

    /// <summary>
    /// Works out whether the next execution context pushed may have to begin something, so that pushing one
    /// costs a single test otherwise.
    /// </summary>
    private void RefreshImplicitOperations()
        => _beginsImplicitOperations = _memoryLimitConstraint is not null || _timeConstraint is { IsStopped: true };

    public sealed class ConstraintOperations
    {
        private readonly Engine _engine;

        internal ConstraintOperations(Engine engine)
        {
            _engine = engine;
        }

        /// <summary>
        /// Checks engine's active constraints. Propagates exceptions from constraints.
        /// </summary>
        public void Check()
        {
            _engine.ThrowIfConstraintsNotBuilt();
            using var ownership = _engine.EnterHostCall();
            try
            {
                foreach (var constraint in _engine._constraints)
                {
                    constraint.Check();
                }

                // Also the self-check every long built-in loop makes, so an *Async entry's token reaches
                // those loops the way the registered constraints do.
                _engine.ThrowIfAsyncEntryCancelled();
            }
            catch (Exception exception) when (
                _engine._implicitMemoryContextDepth != 0 && exception is not JavaScriptException)
            {
                // Same reason as the interpreter's own constraint loops: the implicit memory operation's
                // exit check must not replace the constraint that actually fired.
                _engine.AbandonImplicitMemoryOperation();
                throw;
            }
        }

        /// <summary>
        /// Returns the first registered constraint assignable to <typeparamref name="T"/>, or
        /// <see langword="null"/> when this engine has none.
        /// </summary>
        /// <remarks>
        /// The match is <c>is T</c>. Through 4.16 it was <c>GetType() == typeof(T)</c>, an exact type
        /// identity, so a host that put its own constraints behind a base class had to name every leaf, and
        /// <c>Find&lt;Constraint&gt;()</c> answered <see langword="null"/> on an engine that had several.
        /// Registration order decides which of several matches is returned; ask for the most derived type
        /// you know when that matters. Note that an engine builds its constraint set once, from
        /// <see cref="Options.Constraints"/>, and that a factory registration produces a fresh instance per
        /// engine — so what comes back belongs to this engine.
        /// </remarks>
        /// <typeparam name="T">The constraint type to look for; base types match too.</typeparam>
        public T? Find<T>() where T : Constraint
        {
            _engine.ThrowIfConstraintsNotBuilt();
            using var ownership = _engine.EnterHostCall();
            return _engine.FindConstraint<T>();
        }

        /// <summary>
        /// Resets all execution constraints back to their initial state.
        /// </summary>
        public void Reset()
        {
            _engine.ThrowIfConstraintsNotBuilt();
            using var ownership = _engine.EnterHostCall();
            foreach (var constraint in _engine._constraints)
            {
                constraint.Reset();
            }
        }
    }
}
