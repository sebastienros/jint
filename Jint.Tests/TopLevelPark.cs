#nullable enable

using System.Diagnostics;

namespace Jint.Tests;

/// <summary>
/// A <em>top-level</em> park on <see cref="Engine.TaskOperations.WaitForScheduledWork"/> run on a thread
/// of its own, together with the only two observations that can tell a test what state the park is in:
/// <see cref="WaitUntilOwningTheEngine"/> for "it holds the engine", and
/// <see cref="WaitUntilAdmittingCallbacks"/> for the strictly later "and its callback-admission window is
/// open", which is the one an admission test depends on.
/// </summary>
/// <remarks>
/// <para>
/// The two halves live in one place because they are one handshake, not two. The pump runs no script, so a
/// parked wait has nothing to announce itself with: a test can only learn that the park owns the engine by
/// touching the engine from another thread and being refused. That probe is a claim attempt like any other,
/// and a claim attempt is the one thing that can refuse the park's <em>own</em> entry — a top-level park may
/// only be entered on an engine no other thread is holding, and the entry fails fast rather than waiting. In
/// a healthy test the detector is therefore the only thing that can stop the park it is looking for.
/// </para>
/// <para>
/// Only the entry is fragile, which is why nothing else here needs this treatment. Once the park owns the
/// engine it yields the thread for each idle wait and re-claims it afterwards by <em>waiting</em>, so a
/// probe — or an admitted callback — that claims the engine there delays the park rather than failing it.
/// The drain's window is not fragile at either end for the same reason, and its tests
/// (<c>HostDrainAdmissionTests</c>) need none of this. What <em>is</em> fragile at the same end, and is a
/// separate matter from the entry, is the park's callback-admission window: it opens a statement after the
/// entry succeeds, so a refused probe does not yet mean an authorized callback would be admitted. That is
/// what <see cref="WaitUntilAdmittingCallbacks"/> exists to wait for, and its remarks carry the whole of it.
/// </para>
/// <para>
/// The race is narrow and its dominant cause is systematic rather than random. Measured on an idle 32-core
/// machine over 50 rounds of exactly this shape: a warm probe holds the engine for 0–4 µs while the park
/// thread's entry lands 6–17 µs after the detection loop starts, so the two miss each other. The very first
/// probe in a process is the exception — it pays the JIT for <c>ProcessTasks</c> and holds for 1402 µs, which
/// the entry lands inside — and that was the one round of the fifty that lost the race.
/// <see cref="WarmTheProbePath"/> removes it. What remains is a probe preempted while holding, which is what
/// a loaded CI runner produces and what no ordering can remove; a refused entry is therefore retried, but
/// <em>only</em> when a detection probe was provably in flight across it. A refusal with the detector idle is
/// not this race, and is left to fail the test.
/// </para>
/// </remarks>
internal sealed class TopLevelPark
{
    /// <summary>
    /// How often the detection loop looks. It decides only when an observation is made, never what it has to
    /// be: every probe before the park is an empty <see cref="Engine.TaskOperations.ProcessTasks"/> loop.
    /// </summary>
    private static readonly TimeSpan ProbeInterval = TimeSpan.FromMilliseconds(20);

    private readonly Engine _engine;

    /// <summary>
    /// Incremented on the way into a detection probe and again on the way out, so an odd value means a probe
    /// owns the engine right now and any change at all means one ran. It is what makes a refused entry
    /// attributable: the park thread samples it before an attempt and again if that attempt is refused.
    /// </summary>
    private long _probeState;

    private int _refusedStarts;

    private int _refusedCanaries;

    /// <summary>
    /// The one order <see cref="NextSequence"/> hands out, shared by the park thread and the test's threads.
    /// </summary>
    private long _sequence;

    private long _returnedAt;

    /// <summary>
    /// The park this class runs itself.
    /// </summary>
    private TopLevelPark(Engine engine, TimeSpan ceiling, CancellationToken cancellationToken)
    {
        _engine = engine;

        // Last, and the thread's body reads nothing this constructor has not already set.
        Completed = DedicatedThread.RunAsync(() => Park(ceiling, cancellationToken));
    }

    /// <summary>
    /// A park the caller started itself.
    /// </summary>
    private TopLevelPark(Engine engine, Task parked)
    {
        _engine = engine;
        Completed = parked;
    }

    /// <summary>
    /// Parks on <paramref name="engine"/> from a thread of its own. The park ends when
    /// <paramref name="cancellationToken"/> is cancelled, when work arrives, or when
    /// <paramref name="ceiling"/> runs out — and <see cref="Completed"/> reports none of those as a failure,
    /// because which of them a test uses is the test's own business.
    /// </summary>
    public static TopLevelPark Start(Engine engine, TimeSpan ceiling, CancellationToken cancellationToken = default)
    {
        // Before the thread exists, so that nothing is racing the engine while this runs, and so that the
        // detection loop's first probe against the engine is a microsecond claim rather than a millisecond one.
        WarmTheProbePath();

        return new TopLevelPark(engine, ceiling, cancellationToken);
    }

    /// <summary>
    /// The detection half on its own, for a park the caller started itself — the asynchronous form, whose
    /// reservation is taken synchronously by the call that returns the task and which therefore has no start
    /// race to retry.
    /// </summary>
    public static void WaitUntilOwningTheEngine(Engine engine, Task parked)
        => new TopLevelPark(engine, parked).WaitUntilOwningTheEngine();

    /// <summary>
    /// Completes when the park returns, whatever ended it. Faults only on something this class does not
    /// recognise — including a refusal the detector cannot account for.
    /// </summary>
    public Task Completed { get; }

    /// <summary>
    /// What the park answered: whether it found work for <see cref="Engine.TaskOperations.ProcessTasks"/>.
    /// Read after awaiting <see cref="Completed"/>, which is what publishes it.
    /// </summary>
    public bool Reported { get; private set; }

    /// <summary>
    /// How long the park that actually held the engine took — an attempt refused at entry is not counted,
    /// because it never waited for anything.
    /// </summary>
    public TimeSpan Elapsed { get; private set; }

    /// <summary>
    /// How many entries lost the start race to the detector's own probe. Zero on a healthy run; reported in
    /// the failure messages so a suite that starts losing it says so.
    /// </summary>
    public int RefusedStarts => Volatile.Read(ref _refusedStarts);

    /// <summary>
    /// How many canaries were refused before the admission window opened. Zero on a run whose park reached
    /// its window before the first canary; reported in the failure messages, like <see cref="RefusedStarts"/>.
    /// </summary>
    public int RefusedCanaries => Volatile.Read(ref _refusedCanaries);

    /// <summary>
    /// Where the park's return falls in the order <see cref="NextSequence"/> hands out: taken on the park
    /// thread as the first thing after the engine call returns, and zero until then.
    /// </summary>
    public long ReturnedAt => Volatile.Read(ref _returnedAt);

    /// <summary>
    /// The next position in one order shared by the park thread and every thread of the test, so that a test
    /// can place an event of its own — a callback starting — before or after the park's return
    /// (<see cref="ReturnedAt"/>) without comparing clocks.
    /// </summary>
    public long NextSequence() => Interlocked.Increment(ref _sequence);

    /// <summary>
    /// Blocks until the park provably owns the engine, which the engine proves by refusing an unrelated
    /// public entry from this thread. Ends on that refusal, on the park returning without ever having owned
    /// the engine — reporting what stopped it rather than hanging — or on <see cref="TestBudgets.WedgeCeiling"/>.
    /// </summary>
    public void WaitUntilOwningTheEngine() => WaitForOwnership(ranOutIsFailure: true);

    private bool WaitForOwnership(bool ranOutIsFailure)
    {
        var elapsed = Stopwatch.StartNew();
        while (!ProbeIsRefused())
        {
            if (Completed.IsCompleted)
            {
                if (!ranOutIsFailure && Completed.Status == TaskStatus.RanToCompletion)
                {
                    return false;
                }

                // Deliberately not `await Completed`: that throws whatever stopped the park and loses the
                // sentence saying what was being waited for, which is the whole of what a reader needs here.
                throw new AssertionException(
                    "the park returned without ever owning the engine: " + Describe(),
                    Completed.Exception?.GetBaseException());
            }

            if (elapsed.Elapsed > TestBudgets.WedgeCeiling)
            {
                throw new AssertionException($"the park did not claim the engine within {TestBudgets.WedgeCeiling}");
            }

            Thread.Sleep(ProbeInterval);
        }

        return true;
    }

    /// <summary>
    /// Blocks until the park is provably <em>admitting</em> authorized callbacks, which is a strictly later
    /// instant than <see cref="WaitUntilOwningTheEngine"/>'s and the one every admission test actually
    /// depends on. Ends on <paramref name="canary"/> being admitted, on the park ending without ever having
    /// admitted anything, or on <see cref="TestBudgets.WedgeCeiling"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Owning the engine and admitting callbacks are two states, and the park passes through the first on
    /// its way to the second: <c>Engine.WaitForScheduledWork</c> claims the engine and <em>then</em> opens
    /// its callback-admission window, so between those two statements the park refuses an authorized
    /// callback exactly as an unrelated caller would — while already refusing the detection probe, which is
    /// what made the earlier state look like the later one. That is what
    /// <see href="https://github.com/sebastienros/jint/issues/3402">#3402</see> reported: a callback the
    /// test had every right to expect admitted, refused because the park had not reached its window yet.
    /// Reproduced deliberately by holding the park for half a second between those two statements, which
    /// fails three tests in this suite with that issue's exact message; the same widening leaves them green
    /// once they wait here instead.
    /// </para>
    /// <para>
    /// The window is not observable any other way. It is engine state and this file compiles into the suite
    /// <em>without</em> <c>InternalsVisibleTo</c>, and no public entry distinguishes the two states either —
    /// <see cref="Engine.TaskOperations.ProcessTasks"/> is refused in both. An authorized callback is the
    /// one thing whose answer differs, so the observation has to be made with the very capability the tests
    /// are about: being admitted <em>is</em> the proof the window is open. Once open it stays open for the
    /// whole park — a callback arriving while the park holds the thread between idle waits waits its turn
    /// rather than being refused, measured by holding the engine for a second and a half with the window
    /// open, which admits every one of them — so a single admitted canary settles it for the dispatch that
    /// follows, for as long as the park lasts. A park of a fraction of a second can run out between the canary
    /// and that dispatch, and the dispatched callback then runs on an engine nobody is parked on; a test using
    /// such a park places the callback's start against <see cref="ReturnedAt"/> to tell the two apart.
    /// </para>
    /// <para>
    /// The park still running is sampled <em>before</em> each canary, the way <see cref="_probeState"/> is
    /// sampled before an entry attempt and for the same reason: a canary admitted onto an engine the park
    /// has already released observed nothing at all, and saying so beats reporting a window that was never
    /// looked at.
    /// </para>
    /// </remarks>
    /// <param name="canary">
    /// An authorized callback of the caller's own — one this engine handed the host, so that it carries an
    /// authorization to be matched against the window. It is invoked for its admission and nothing else, so
    /// it must be cheap and must queue no work: work it queued would end the park it is inspecting.
    /// </param>
    public void WaitUntilAdmittingCallbacks(Action canary)
    {
        WaitForOwnership(ranOutIsFailure: true);
        WaitForAdmission(canary, ranOutIsFailure: true);
    }

    /// <summary>
    /// <see cref="WaitUntilAdmittingCallbacks"/> for a park whose ceiling is shorter than this observation can
    /// be promised to take: <see langword="false"/>, rather than a failure, when the park returned normally —
    /// ran out its own ceiling — before it was seen admitting a callback. Everything else that ends the wait
    /// early still fails.
    /// </summary>
    /// <remarks>
    /// A park whose ceiling is the wedge ceiling ends before it is observed only on a genuine wedge, so for it
    /// that ending is a failure. A park of a fraction of a second ends before it is observed whenever this
    /// thread is descheduled for longer than that, which a loaded runner does: the test can only see the
    /// park by probing it, and a probe needs this thread to run. Such a park observed nothing and admitted
    /// nothing, so the honest answer is that this attempt has nothing to report — and the caller, which owns
    /// the park, decides whether to try again.
    /// </remarks>
    public bool TryWaitUntilAdmittingCallbacks(Action canary)
        => WaitForOwnership(ranOutIsFailure: false) && WaitForAdmission(canary, ranOutIsFailure: false);

    private bool WaitForAdmission(Action canary, bool ranOutIsFailure)
    {
        var elapsed = Stopwatch.StartNew();
        while (true)
        {
            var parkWasRunning = !Completed.IsCompleted;
            if (CanaryIsAdmitted(canary))
            {
                if (!parkWasRunning)
                {
                    if (!ranOutIsFailure && Completed.Status == TaskStatus.RanToCompletion)
                    {
                        return false;
                    }

                    throw new AssertionException(
                        "the canary was admitted by an engine the park had already released, so nothing was "
                        + "observed about the admission window: " + Describe(),
                        Completed.Exception?.GetBaseException());
                }

                return true;
            }

            Interlocked.Increment(ref _refusedCanaries);

            if (Completed.IsCompleted)
            {
                if (!ranOutIsFailure && Completed.Status == TaskStatus.RanToCompletion)
                {
                    return false;
                }

                // Deliberately not `await Completed`: see WaitUntilOwningTheEngine.
                throw new AssertionException(
                    "the park ended without ever admitting a callback: " + Describe(),
                    Completed.Exception?.GetBaseException());
            }

            if (elapsed.Elapsed > TestBudgets.WedgeCeiling)
            {
                throw new AssertionException(
                    $"the park did not open its callback-admission window within {TestBudgets.WedgeCeiling}: "
                    + Describe());
            }

            Thread.Sleep(ProbeInterval);
        }
    }

    private static bool CanaryIsAdmitted(Action canary)
    {
        try
        {
            canary();
            return true;
        }
        catch (InvalidOperationException e) when (e.Message.Contains("already in use", StringComparison.Ordinal))
        {
            return false;
        }
    }

    private void Park(TimeSpan ceiling, CancellationToken cancellationToken)
    {
        var retrying = Stopwatch.StartNew();
        var backoff = new SpinWait();
        while (true)
        {
            var probes = Volatile.Read(ref _probeState);
            var attempt = Stopwatch.StartNew();
            try
            {
                Reported = _engine.Tasks.WaitForScheduledWork(ceiling, cancellationToken);
                Volatile.Write(ref _returnedAt, NextSequence());
                Elapsed = attempt.Elapsed;
                return;
            }
            catch (OperationCanceledException)
            {
                // How a test ends a park it has finished with; what it asserts is what happened while the
                // park was in force.
                Volatile.Write(ref _returnedAt, NextSequence());
                Elapsed = attempt.Elapsed;
                return;
            }
            catch (InvalidOperationException) when (ADetectionProbeWasInFlight(probes) && retrying.Elapsed < TestBudgets.WedgeCeiling)
            {
                // The start race, and the only refusal this class hides: the detector's own probe owned the
                // engine across this attempt, so the engine was in use and the entry was right to refuse.
                // The backoff is what keeps a retry from spinning a core for as long as that probe holds.
                Interlocked.Increment(ref _refusedStarts);
                backoff.SpinOnce();
            }
        }
    }

    private bool ProbeIsRefused()
    {
        // Bracketed so that a refused entry can be attributed to this probe rather than to the engine.
        Interlocked.Increment(ref _probeState);
        try
        {
            // An engine with nothing queued, so a probe landing before the park costs an empty loop.
            _engine.Tasks.ProcessTasks();
            return false;
        }
        catch (InvalidOperationException e) when (e.Message.Contains("already in use", StringComparison.Ordinal))
        {
            return true;
        }
        finally
        {
            Interlocked.Increment(ref _probeState);
        }
    }

    /// <summary>
    /// Whether a detection probe held the engine at any point between <paramref name="before"/> being sampled
    /// and now: it was already inside one (an odd sample), or one has started or finished since.
    /// </summary>
    private bool ADetectionProbeWasInFlight(long before)
        => (before & 1) == 1 || Volatile.Read(ref _probeState) != before;

    private string Describe()
    {
        var refused = RefusedStarts;
        var retried = refused == 0 ? "" : $", having lost the start race {refused} time(s) first";

        var canaries = RefusedCanaries;
        retried += canaries == 0 ? "" : $", with {canaries} canary(s) refused before the window opened";

        return Completed.Exception?.GetBaseException() is { } failure
            ? $"it failed with {failure.GetType().Name}: {failure.Message}{retried}"
            : $"it returned normally{retried}";
    }

    /// <summary>
    /// Pays the JIT for the detection probe's path on an engine of its own, rather than on the one under
    /// test — where it would drain a queue a test may have filled deliberately. See the class remarks for the
    /// measurement that makes this the difference between the first park in a process losing the start race
    /// and not.
    /// </summary>
    private static void WarmTheProbePath()
    {
        using var warmup = new Engine();
        warmup.Tasks.ProcessTasks();
    }
}
