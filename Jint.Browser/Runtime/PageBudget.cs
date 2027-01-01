using System.Globalization;
using Jint.Constraints;
using Jint.Runtime;

namespace Jint.Browser.Runtime;

/// <summary>
/// The limits of one turn of a page's loop, and the bracket that arms them.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why a bracket at all.</b> A constraint bounds one entry into the engine, not a series of them. A
/// page is a host-driven sequence of entries, and each entry starts <c>LimitStatements</c>,
/// <c>LimitExecutionTime</c> and every other resettable constraint again, so they bound no turn that makes
/// several. And a page's event loop is <i>pumped</i>: a task running under <c>Tasks.ProcessTask</c> never
/// reaches <c>ExecuteWithConstraints</c> at all, so it is not an entry and starts nothing again. The bracket
/// answers both. It starts the resettable constraints for the turn as an entry would, and it arms the two
/// whose window the host owns, which no entry inside the turn starts again:
/// <see cref="OperationDeadlineConstraint"/> for wall-clock and <see cref="MemoryLimitConstraint"/> for
/// allocation.
/// </para>
/// <para>
/// <b>One code path for both profiles.</b> The constraints are found on the engine rather than created here:
/// under <see cref="BrowserOptions.ForUntrustedContent"/> they are the pair
/// <c>Options.ForUntrustedCode</c> registered, and otherwise they are the pair
/// <c>BrowserEngineFactory</c> registered from <see cref="BrowserOptions.MaxTaskDuration"/> and
/// <see cref="BrowserOptions.MemoryLimit"/>. Either way a turn is armed the same way, which is what
/// <c>UntrustedCodeLimits.BeginOperation</c> does for a host operation — that method is not called here
/// because the budget a page turn takes is <see cref="BrowserOptions.MaxTaskDuration"/> rather than the
/// limits' own <c>MaxOperationDuration</c>, and because a page owns its engine and needs no reference-equality
/// handshake to prove it.
/// </para>
/// <para>
/// <b>A nested turn is a turn.</b> An inline <c>&lt;script&gt;</c> runs inside the mailbox request that is
/// parsing the document, so a bracket can be entered while one is already open. The inner one re-arms the
/// deadline with a full budget of its own and hands the enclosing turn a full budget back on the way out:
/// each script is bounded, and a document with many of them is not failed because it had many. The
/// allocation budget is <i>not</i> re-armed for a nested turn — the enclosing turn's is what bounds it —
/// because <see cref="MemoryLimitConstraint.Begin"/> refuses to start while the engine is executing, which
/// is exactly where a nested turn may be opened from once the parser driver can run a script from inside
/// one. The resettable constraints follow the deadline, except in that very place: a script that opened a
/// turn, as <c>document.write</c> does, would renew its own limits with it. So the two halves of a nested
/// turn end differently and deliberately: a script or a listener that runs out of <i>time</i> ends and the load
/// goes on, while a listener of the load that runs out of <i>allocation</i> has spent the whole turn's budget and
/// the navigation fails with it. That limit also ends the evaluation cycle, and with it the queued work that the
/// load waits for (<see cref="CycleEnded"/>). A script that runs out of allocation is recorded. The navigation
/// fails after it when the load waits for something that is lost, or at the next listener, which is stopped as it starts.
/// </para>
/// <para>
/// Everything here is touched on the thread that owns the engine, which is the page loop for a page and the
/// worker's own pump for a worker.
/// </para>
/// </remarks>
internal sealed class PageBudget : IEventLoopTaskBudget
{
    private readonly Engine _engine;
    private readonly OperationDeadlineConstraint? _deadline;
    private readonly MemoryLimitConstraint? _memory;
    private readonly TimeSpan _turn;
    private readonly long _memoryLimit;
    private int _depth;
    private int _cycle;
    private int _stoppedCycle = -1;

    // What the tasks at the end of the entries of the open turn have taken of it, in real time: a clock of the host can stand
    // still, and a page whose tasks never end would then never give its thread back.
    private readonly TimeSpan _drainLimit;
    private TimeSpan _drained;

    // Every turn is numbered, a nested one too, so a stop names the turn it ended rather than the outermost
    // one around it: a parser network wait pumps whole tasks as nested turns of the navigation's request.
    private long _serial;
    private long _current;
    private Stack<long>? _enclosing;

    // What the turn that ended last ran out of, read before its constraints were re-armed or ended. A stop
    // reported after its turn closed is described from these, against the constraints' own clocks.
    private long _lastEnded;
    private bool _lastDeadlineExpired;
    private bool _lastMemoryExceeded;

    private PageBudget(Engine engine, OperationDeadlineConstraint? deadline, MemoryLimitConstraint? memory, TimeSpan turn, long memoryLimit)
    {
        _engine = engine;
        _deadline = deadline;
        _memory = memory;
        _turn = turn;
        _memoryLimit = memoryLimit;
        _drainLimit = turn > TimeSpan.Zero && turn != TimeSpan.MaxValue ? turn : BrowserOptions.DefaultMaxTaskDuration;
    }

    /// <summary>The budget bracketing every turn of <paramref name="engine"/>.</summary>
    /// <remarks>
    /// A <see cref="MemoryLimitConstraint"/> is taken only where the runtime can account allocations at all:
    /// its <c>Begin</c> throws <see cref="PlatformNotSupportedException"/> where it cannot, and a page loop
    /// is the wrong place to discover that. Where accounting is unavailable the engine's own per-entry path
    /// fails just as loudly on the first entry, so nothing is hidden by declining it here.
    /// </remarks>
    internal static PageBudget For(Engine engine, BrowserOptions options)
    {
        var turn = options.MaxTaskDuration;
        var deadline = turn > TimeSpan.Zero ? engine.Constraints.Find<OperationDeadlineConstraint>() : null;

        var memory = MemoryLimitConstraint.Accuracy == MemoryLimitAccuracy.ExecutionThread
            ? engine.Constraints.Find<MemoryLimitConstraint>()
            : null;

        var budget = new PageBudget(engine, deadline, memory, turn, options.MemoryLimit);
        engine.Tasks.ConfigureTaskBudget(budget);
        return budget;
    }

    bool IEventLoopTaskBudget.BeginTask(bool isTask)
    {
        if (!isTask && _depth > 0)
        {
            return false;
        }

        BeginTurn();
        return true;
    }

    void IEventLoopTaskBudget.EndTask() => EndTurn();

    // A turn can enter the engine several times, also from inside its own script, and all of its entries share one allowance.
    TimeSpan IEventLoopTaskBudget.DrainAllowance => _depth == 0 ? _drainLimit : _drainLimit - _drained;

    void IEventLoopTaskBudget.ChargeDrain(TimeSpan elapsed) => _drained += elapsed;

    /// <summary>
    /// Whether the evaluation cycle in which the outermost turn began has ended. The memory limit does that and drops the queued
    /// work of the engine. <c>MaxArraySize</c> throws the same exception and does not. It answers until the next turn begins.
    /// </summary>
    internal bool CycleEnded => _engine.HasCycleEnded(_cycle);

    /// <summary>
    /// Whether <paramref name="exception"/> is the memory limit of a turn that this has been asked about already. What a turn
    /// has allocated does not go down, so after the first stop every job that still arrives in it is refused before it runs:
    /// those are no failures of their own.
    /// </summary>
    internal bool RepeatsMemoryStop(Exception exception)
    {
        if (exception is not MemoryLimitExceededException || !CycleEnded)
        {
            return false;
        }

        var repeated = _stoppedCycle == _cycle;
        _stoppedCycle = _cycle;
        return repeated;
    }

    /// <summary>Fails a wait of the turn with what ended the cycle (<see cref="CycleEnded"/>).</summary>
    internal void ThrowIfCycleEnded() => _engine.EventLoop.ThrowIfCycleEnded(_cycle);

    /// <summary>Gets the number of the innermost turn open now, or zero outside every turn.</summary>
    /// <remarks>
    /// What a protocol command awaiting a promise is tagged with when it runs, so that a stop of that very
    /// turn — its own microtask checkpoint — can answer it (<c>EngineDispatcher.StopAwaiting</c>).
    /// </remarks>
    internal long Turn => _current;

    /// <summary>Gets the number of the turn that ended last, which is the one a stop that reached a pump ended.</summary>
    /// <remarks>
    /// Read on the loop after the failure has left the turn's bracket and before anything opens another, which
    /// is when <c>IPageObserver.TaskStopped</c> runs.
    /// </remarks>
    internal long LastEndedTurn => _lastEnded;

    /// <summary>
    /// The sentence naming the budget that stopped a turn, or <see langword="null"/> when
    /// <paramref name="exception"/> is not one of this bracket's.
    /// </summary>
    /// <param name="exception">What the engine threw.</param>
    /// <param name="ended">
    /// Whether the turn that threw has already closed — a stop reported from a pump — rather than still being
    /// the innermost open one, as it is for a command that caught the stop itself.
    /// </param>
    /// <remarks>
    /// <para>
    /// <b>Which of the page's options to raise is the whole message.</b> The constraint says "the operation's
    /// time budget elapsed", which a reader of a Playwright failure cannot act on: the budget is
    /// <see cref="BrowserOptions.MaxTaskDuration"/>, which <c>jint-browser</c> spells
    /// <c>--max-task-duration</c>, and the page goes on running after it (#4619).
    /// </para>
    /// <para>
    /// <b>An exception is this bracket's only when its own constraint says so.</b> Under
    /// <see cref="BrowserOptions.ForUntrustedContent"/> a per-entry <c>LimitExecutionTime</c> raises the same
    /// <see cref="TimeoutException"/>, and <c>MaxArraySize</c> the same <see cref="MemoryLimitExceededException"/>;
    /// naming the turn budget for either would send the reader to an option that cannot help. So the deadline is
    /// asked whether it has passed, on the clock it is armed from — a host's own, if it supplied one — and the
    /// allocation budget whether it is the one exceeded, and anything else keeps the constraint's message.
    /// </para>
    /// </remarks>
    internal string? Describe(Exception exception, bool ended = false)
    {
        if (exception is TimeoutException && (ended ? _lastDeadlineExpired : DeadlineExpired()))
        {
            return $"Task exceeded MaxTaskDuration ({Format(_turn)}): one task and its microtasks may run for at most "
                + $"{Format(_turn)}. Raise BrowserOptions.MaxTaskDuration (jint-browser --max-task-duration); 0 removes the ceiling.";
        }

        if (exception is MemoryLimitExceededException && _memoryLimit > 0 && (ended ? _lastMemoryExceeded : MemoryExceeded()))
        {
            return $"Task exceeded MemoryLimit ({_memoryLimit.ToString(CultureInfo.InvariantCulture)} bytes): one task and its "
                + "microtasks allocated more than that. Raise BrowserOptions.MemoryLimit (jint-browser --memory-limit).";
        }

        return null;
    }

    /// <summary>A duration the way the command line takes one: <c>5s</c>, <c>250ms</c>, <c>1.5s</c>, <c>2m</c>.</summary>
    internal static string Format(TimeSpan duration)
    {
        if (duration.TotalSeconds < 1)
        {
            return duration.TotalMilliseconds.ToString("0.###", CultureInfo.InvariantCulture) + "ms";
        }

        if (duration.TotalMinutes >= 1 && duration.Ticks % TimeSpan.TicksPerMinute == 0)
        {
            return duration.TotalMinutes.ToString("0", CultureInfo.InvariantCulture) + "m";
        }

        return duration.TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture) + "s";
    }

    /// <summary>Opens one turn. Dispose it in a <c>finally</c>; nesting is allowed and documented above.</summary>
    internal TurnScope BeginTurn()
    {
        var depth = ++_depth;

        if (depth > 1)
        {
            (_enclosing ??= new Stack<long>()).Push(_current);
        }

        _current = ++_serial;
        ResetEntryLimits(turnEnded: false);

        // Deliberately no cancellation token: the engine already carries a CancellationConstraint over the
        // page's own token (BrowserEngineFactory registers it), and handing the same token here as well
        // would make a closing page's pending work fail with a bare OperationCanceledException from
        // whichever constraint was checked first instead of the ExecutionCanceledException it fails with
        // today.
        _deadline?.Begin(_turn);

        if (depth == 1)
        {
            _cycle = _engine.EventLoopGeneration;
            _drained = TimeSpan.Zero;
            _memory?.Begin();
        }

        return new TurnScope(this);
    }

    private void EndTurn()
    {
        _lastEnded = _current;
        _lastDeadlineExpired = DeadlineExpired();
        _lastMemoryExceeded = MemoryExceeded();

        var depth = --_depth;

        if (depth > 0)
        {
            _current = _enclosing!.Pop();

            // Back to the enclosing turn, which gets a full budget rather than what is left of its own: the
            // time the nested turn spent was charged to a bound of its own, and a document is not failed for
            // containing more than one script.
            ResetEntryLimits(turnEnded: false);
            _deadline?.Begin(_turn);
            return;
        }

        _depth = 0;
        _current = 0;
        _enclosing?.Clear();
        ResetEntryLimits(turnEnded: true);
        _deadline?.End();
        _memory?.End();
    }

    /// <summary>
    /// Starts <c>LimitStatements</c>, <c>LimitExecutionTime</c> and the host's own constraints again, unless a
    /// script is running: they are then that script's. After the outermost turn the time limit stands still, so
    /// that an idle page does not use it up.
    /// </summary>
    private void ResetEntryLimits(bool turnEnded)
    {
        if (!_engine.IsEvaluationInProgress)
        {
            _engine.ResetConstraints(entryEnded: turnEnded);
        }
    }

    /// <summary>Whether the turn's own deadline has passed, by the clock that deadline is armed from.</summary>
    /// <remarks>
    /// <see cref="OperationDeadlineConstraint"/> publishes no "has elapsed" of its own, and its check is that
    /// question exactly: it is armed with no token, so the only thing it can throw is the timeout. An unexpired
    /// deadline costs one clock read; an expired one is a turn that has already failed.
    /// </remarks>
    private bool DeadlineExpired()
    {
        if (_deadline is null)
        {
            return false;
        }

        try
        {
            _deadline.Check();
            return false;
        }
        catch (TimeoutException)
        {
            return true;
        }
    }

    /// <summary>Whether the allocation budget is the one that has been exceeded in the current operation.</summary>
    private bool MemoryExceeded() => _memory?.HasExceeded == true;

    /// <summary>Whether <paramref name="exception"/> is a budget this bracket armed running out.</summary>
    /// <remarks>
    /// The two the constraints throw, and nothing else: a <see cref="TimeoutException"/> is what
    /// <see cref="OperationDeadlineConstraint"/> and <c>LimitExecutionTime</c> both raise, and
    /// <see cref="MemoryLimitExceededException"/> is the allocation half.
    /// </remarks>
    internal static bool IsBudgetFailure(Exception exception)
        => exception is TimeoutException or MemoryLimitExceededException;

    /// <summary>One open turn. A <c>readonly struct</c>, so a turn costs no allocation.</summary>
    internal readonly struct TurnScope : IDisposable
    {
        private readonly PageBudget? _budget;

        internal TurnScope(PageBudget budget)
        {
            _budget = budget;
        }

        /// <inheritdoc />
        public void Dispose() => _budget?.EndTurn();
    }
}
