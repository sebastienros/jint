using System.Diagnostics;
using System.Runtime.CompilerServices;
using Jint.Runtime;

namespace Jint.Constraints;

/// <summary>
/// Fails execution once the engine has worked for a fixed interval, measured against a deadline captured when
/// the constraint is reset.
/// </summary>
/// <remarks>
/// <para>
/// <b>The clock runs while the engine works and stands still while it waits.</b> An entry starts it with the
/// whole interval, and leaves it stopped with the whole interval again. Whatever then runs without an entry of
/// its own (the continuation of an <c>await</c>, a timer, a callback, a getter the host reads) runs it on what
/// is left, so all of that work together has one interval until the next entry. <c>Engine</c> decides when:
/// see <c>Engine.TryStartExecutionClock</c>.
/// </para>
/// <para>
/// The deadline is compared inline rather than observed through a <c>CancellationTokenSource</c>
/// timer. A timer only makes the elapsed time visible once its callback has run on the thread pool,
/// so detection was bounded by scheduling rather than by the timeout itself — the same reason the
/// regular expression timeout moved to an inline deadline. Reading the timestamp costs a
/// <see cref="Stopwatch.GetTimestamp"/> per check, which the amortized check cadence already bounds,
/// and in exchange every execution stops allocating a token source and registering (then cancelling)
/// a timer.
/// </para>
/// <para>
/// The clock is <see cref="Stopwatch"/> unless <c>Options.Constraints.TimeProvider</c> named another one,
/// in which case that provider answers every timestamp this constraint reads. The field is
/// <see langword="null"/> for a default engine — see <c>ConstraintClock.Resolve</c> for the fold and
/// for why the branch it costs is the shape this seam had to take.
/// </para>
/// <para>
/// <b>The clock arrives from the engine, not from the options the interval was configured on.</b>
/// <c>LimitExecutionTime</c> registers a factory, and a factory can be replayed onto a <em>different</em>
/// <see cref="Options"/> instance — <c>WorkerRequest.CreateDefaultOptions</c> is the one thing that does it,
/// and it did so onto a worker that had a clock of its own. A closure over the configuring group therefore
/// put one engine's two time budgets on two different clocks
/// (<see href="https://github.com/sebastienros/jint/issues/3481">#3481</see>). <c>BindClock</c> is called by
/// <c>Engine</c> with the very provider <c>Engine.GetWaitTimestamp</c> reads, so the execution timeout and
/// the <c>PromiseTimeout</c> drain cannot disagree about what time it is.
/// </para>
/// </remarks>
internal sealed class TimeConstraint : Constraint
{
    // Options.LimitExecutionTime only constructs this for 0 < timeout < TimeSpan.MaxValue. The clamp inside
    // ToTimestampTicks keeps `now + _timeoutTicks` from overflowing for very large intervals, which would
    // otherwise wrap to a deadline already in the past.
#if NET8_0_OR_GREATER
    // Kept, and the ticks are mutable, because binding a clock re-expresses the interval on that clock's
    // tick scale. On the targets with no TimeProvider there is one scale and both are fixed at construction.
    private readonly TimeSpan _timeout;
    private long _timeoutTicks;

    // Null in every engine that did not name a clock, which is what keeps Check() on the direct
    // Stopwatch read it has always used.
    private TimeProvider? _timeProvider;
#else
    private readonly long _timeoutTicks;
#endif

    // Timestamp the current execution must not pass, on whichever clock this constraint reads; 0 means that no
    // execution has started or that the clock is stopped, and Check never fails then.
    private long _deadline;

    // What was left of the interval when the clock was stopped. Not positive once the interval is used up.
    private long _remaining;

    internal TimeConstraint(TimeSpan timeout)
    {
#if NET8_0_OR_GREATER
        _timeout = timeout;
#endif
        _timeoutTicks = ConstraintClock.ToTimestampTicks(timeout, Stopwatch.Frequency);
    }

#if NET8_0_OR_GREATER
    /// <summary>
    /// Points this constraint at the clock of the engine it was built for, and re-expresses the interval on
    /// that clock's tick scale.
    /// </summary>
    /// <param name="resolvedProvider">
    /// A provider already put through <c>ConstraintClock.Resolve</c> — so <see langword="null"/> both for
    /// "no clock named" and for <see cref="TimeProvider.System"/>, and validated for a usable frequency at
    /// the point the host supplied it rather than here.
    /// </param>
    /// <remarks>
    /// Called once, from the <see cref="Engine"/> constructor, before the constraint has seen an execution.
    /// A constraint that is never bound keeps the <see cref="Stopwatch"/> scale its constructor computed,
    /// which is the same answer binding <see langword="null"/> gives.
    /// </remarks>
    internal void BindClock(TimeProvider? resolvedProvider)
    {
        _timeProvider = resolvedProvider;
        _timeoutTicks = ConstraintClock.ToTimestampTicks(_timeout, ConstraintClock.FrequencyOf(resolvedProvider));
    }
#endif

    /// <summary>
    /// A deadline is external state that <see cref="Check"/> only reads, and a clock only advances, so
    /// checking less often bounds how late the timeout is noticed rather than changing what is measured.
    /// </summary>
    public override bool IsAmortizable => true;

    public override void Check()
    {
        var deadline = _deadline;
        if (deadline != 0 && GetTimestamp() >= deadline)
        {
            Throw.TimeoutException();
        }
    }

    /// <summary>Starts the clock with the whole interval.</summary>
    public override void Reset() => Run(_timeoutTicks);

    /// <summary>
    /// Whether the clock was stopped and waits for the next work. <see langword="false"/> until the first
    /// execution, which is what leaves an engine that was never entered without a time limit.
    /// </summary>
    internal bool IsStopped { get; private set; }

    /// <summary>Goes on with what was left when the clock was stopped.</summary>
    internal void Start() => Run(_remaining);

    /// <summary>Stops the clock and keeps what is left.</summary>
    internal void Stop() => StopWith(_deadline - GetTimestamp());

    /// <summary>Stops the clock with the whole interval left.</summary>
    internal void Rewind() => StopWith(_timeoutTicks);

    private void Run(long remaining)
    {
        var deadline = GetTimestamp() + remaining;

        // 0 is the sentinel of a clock that does not run, so never store it as a real deadline
        _deadline = deadline == 0 ? 1 : deadline;
        IsStopped = false;
    }

    private void StopWith(long remaining)
    {
        _remaining = remaining;
        _deadline = 0;
        IsStopped = true;
    }

#if NET8_0_OR_GREATER
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private long GetTimestamp()
    {
        var provider = _timeProvider;
        return provider is null ? Stopwatch.GetTimestamp() : provider.GetTimestamp();
    }
#else
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static long GetTimestamp() => Stopwatch.GetTimestamp();
#endif
}
