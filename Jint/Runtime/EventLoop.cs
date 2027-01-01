using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using Jint.Constraints;
using Jint.Native;
using Jint.Native.Promise;

namespace Jint.Runtime;

/// <summary>
/// What a piece of deferred work captured on the engine thread when it was registered, and has to carry
/// back with it however much later it completes: the evaluation cycle it belongs to (see
/// <see cref="EventLoop.Generation"/>) and the operation whose allocation budget its engine-thread turn is
/// charged to (see <see cref="MemoryLimitConstraint"/>). A <see langword="null"/>
/// <see cref="MemoryState"/> means the turn begins an ordinary budget of its own, which is what every
/// persistent external event source and every repeating timer wants.
/// </summary>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct EventLoopRegistration(
    int Generation,
    MemoryLimitConstraint.OperationState? MemoryState);

/// <summary>
/// Why an evaluation cycle ended, see <see cref="EventLoop.NextGeneration"/>.
/// </summary>
/// <param name="Description">What ended it, as a sentence without its full stop.</param>
/// <param name="CreateException">Makes the exception of the kind a host gets for that, with a given message.</param>
/// <param name="ByHost">Whether the host asked for it, with a restore or by retiring the engine.</param>
internal sealed record CycleEndReason(string Description, Func<string, Exception> CreateException, bool ByHost = false)
{
    /// <summary>What a host call fails with that was waiting when the cycle ended.</summary>
    internal Exception EndedWait() => CreateException(Description + ", so this call stopped waiting.");
}

/// <summary>
/// Which of HTML's two queues an entry belongs on: its <i>microtask
/// queue</i>, or one of its <i>task queues</i>.
/// <para>
/// https://html.spec.whatwg.org/multipage/webappapis.html#event-loop-processing-model
/// </para>
/// </summary>
/// <remarks>
/// <para>
/// Engine hosts without IndexedDB retain one FIFO; IndexedDB and browser engines separate tasks from
/// microtasks. A browser task and its complete checkpoint share one budget. Both modes need the same classification:
/// <see cref="EventLoop.RunMicrotaskCheckpoint"/> has to know where the microtasks end. So every enqueue
/// site says which it is, at the site, and the two <see cref="Engine.AddToEventLoop(Action, EventLoopJobKind)"/>
/// overloads take it with no default — a new source of deferred work has to decide rather than inherit.
/// </para>
/// <para>
/// The rule is the specification that defines the work, not what the work does. "Queue a microtask" and
/// ECMAScript's <i>jobs</i> — a promise reaction, a resolve-thenable job — are
/// <see cref="Microtask"/>; "queue a task", "queue a global task" and everything a host hands the engine
/// from outside are <see cref="Task"/>. When a source says neither, it is a <see cref="Task"/>: that is what
/// every entry was before the classification existed, so nothing that was promised can change by leaving one
/// alone.
/// </para>
/// </remarks>
internal enum EventLoopJobKind : byte
{
    /// <summary>
    /// A task. It runs outside the microtask checkpoint.
    /// </summary>
    Task,

    /// <summary>
    /// A microtask. The checkpoint runs it, and so does the drain when no checkpoint reached it first.
    /// </summary>
    Microtask,
}

/// <summary>
/// A single queued event-loop entry: either an opaque <see cref="Action"/> continuation or a
/// promise reaction job carried as its (reaction, type, argument) triple so that enqueueing a reaction
/// does not allocate a closure per job.
/// </summary>
internal readonly struct EventLoopJob
{
    private readonly object _state;
    private readonly JsValue? _argument;
    private readonly MemoryLimitConstraint.OperationState? _memoryState;
    private readonly EventLoopJobKind _kind;
    private readonly ReactionType _reactionType;

    /// <summary>
    /// The <see cref="EventLoop.Generation"/> this job belongs to. A job whose generation is no longer the
    /// loop's current one belongs to an evaluation cycle that has since been ended by
    /// <see cref="Engine.AdvancedOperations.RestoreGlobalSnapshot"/>, and is dropped rather than run — see
    /// <see cref="EventLoop.RunAvailableContinuations"/>.
    /// </summary>
    private readonly int _generation;

    public EventLoopJob(
        Action continuation,
        int generation,
        MemoryLimitConstraint.OperationState? memoryState,
        EventLoopJobKind kind)
    {
        _state = continuation;
        _argument = null;
        _generation = generation;
        _memoryState = memoryState;
        _kind = kind;
    }

    public EventLoopJob(
        PromiseReaction reaction,
        ReactionType reactionType,
        JsValue argument)
    {
        _state = reaction;
        _reactionType = reactionType;
        _argument = argument;
        _generation = reaction.Registration.Generation;
        _memoryState = reaction.Registration.MemoryState;

        // A promise reaction is a microtask in every specification that has both, so this one is not asked.
        _kind = EventLoopJobKind.Microtask;
    }

    public int Generation => _generation;
    public MemoryLimitConstraint.OperationState? MemoryState => _memoryState;
    internal bool IsTask => _kind == EventLoopJobKind.Task && !ReferenceEquals(_state, EventLoop.WakeJob);

    /// <summary>
    /// Whether <see cref="EventLoop.RunMicrotaskCheckpoint"/> may run this job: a
    /// <see cref="EventLoopJobKind.Microtask"/>, which is what the checkpoint exists to run, or
    /// <see cref="EventLoop.WakeJob"/>, which is not work at all and so is neither run nor stopped at.
    /// </summary>
    internal bool MayRunInMicrotaskCheckpoint
        => _kind == EventLoopJobKind.Microtask || ReferenceEquals(_state, EventLoop.WakeJob);

    /// <summary>The job itself when it resolves a promise with a thenable, or <see langword="null"/>.</summary>
    internal PromiseResolveThenableJob? ThenableJob => (_state as Action)?.Target as PromiseResolveThenableJob;

    public void Run(Engine engine)
    {
        // Tested for the delegate because that type is sealed, which makes the test one comparison. The constructors
        // allow nothing but the two.
        if (_state is Action continuation)
        {
            continuation();
        }
        else
        {
            Unsafe.As<PromiseReaction>(_state).Run(engine, _reactionType, _argument!);
        }
    }
}

/// <summary>
/// The browser's budget over a task and its complete microtask checkpoint, never over a pump drain.
/// </summary>
internal interface IEventLoopTaskBudget
{
    bool BeginTask(bool isTask);
    void EndTask();

    /// <summary>How long the tasks at the end of a host's call may go on now, all of them together, in real time.</summary>
    TimeSpan DrainAllowance { get; }

    /// <summary>Takes the time of one such series off what is left for the call.</summary>
    void ChargeDrain(TimeSpan elapsed);
}

internal sealed record EventLoop
{
    /// <summary>
    /// The job that carries no work: enqueued only for <see cref="Enqueue(in EventLoopJob)"/>'s side effect
    /// of ending a park, which is how a thread wakes a pumped engine for something that is not itself an
    /// event-loop job — a page's mailbox request, a parser handing the document back.
    /// </summary>
    /// <remarks>
    /// It exists as a shared instance because <see cref="RunMicrotaskCheckpoint"/> identifies it by
    /// reference: a checkpoint runs the microtasks at the head of the queue and stops at the first task, and
    /// a wake is neither a microtask to run nor a task to stop at, so an equivalent empty lambda posted from
    /// a call site would silently cost every callback that returned while it was queued its checkpoint.
    /// </remarks>
    internal static readonly Action WakeJob = static () => { };

    // Do not peek into these queues. From the first look at an entry on, ConcurrentQueue leaves every entry of that segment
    // in place when it is dequeued, so a job that has run stays reachable with all it captured. An enumeration does so only
    // until the next job runs, because it also closes the segment. IsEmpty and Count are safe.
    // Null until the first job: a queue allocates room for 32 at once, and many engines never get one.
    // Volatile for those who look for work without taking _waitersLock.
    private volatile ConcurrentQueue<EventLoopJob>? _events;
    private ConcurrentQueue<EventLoopJob>? _tasks;
    private IEventLoopTaskBudget? _taskBudget;
    private Action? _taskStart;
    private Action? _taskCleanup;
    private int _taskDrainDeferralDepth;

    // The queue to add a job to. Any thread may add the first one, so read this only under _waitersLock.
    private ConcurrentQueue<EventLoopJob> Events => _events ??= new ConcurrentQueue<EventLoopJob>();

    private bool TryDequeueEvent(out EventLoopJob job)
    {
        if (_events is { } events)
        {
            return events.TryDequeue(out job);
        }

        job = default;
        return false;
    }

    /// <summary>
    /// The task at the head of the line that <see cref="RunMicrotaskCheckpoint"/> had to dequeue to see that it may not
    /// run it. It is still queued, in front of <see cref="_events"/>. Only the engine thread touches it, and never while
    /// tasks have their own queue.
    /// </summary>
    private EventLoopJob _heldTask;

    /// <summary>Whether there is a <see cref="_heldTask"/>. Other threads read it to see whether work is waiting.</summary>
    private volatile bool _hasHeldTask;

    internal TaskDrainScope DeferTaskDrain()
    {
        _taskDrainDeferralDepth++;
        return new TaskDrainScope(this);
    }

    // Engine-thread-only and nested in lexical using scopes. Returning the concrete struct avoids
    // boxing; each scope must be disposed once, including when script execution throws.
    internal readonly struct TaskDrainScope(EventLoop eventLoop) : IDisposable
    {
        public void Dispose() => eventLoop._taskDrainDeferralDepth--;
    }

    // Installed before a browser engine runs script. Embedders without IndexedDB retain their single FIFO and
    // host-owned budget contract; a browser needs HTML's two lanes to keep a task's reactions ahead of
    // the next task, even when that task was queued before the reactions.
    internal void ConfigureTaskBudget(IEventLoopTaskBudget budget)
    {
        if (_taskBudget is not null)
        {
            Throw.InvalidOperationException("The event loop already has a task budget.");
        }

        _taskBudget = budget;
        SeparateTaskQueue();
    }

    private void SeparateTaskQueue()
    {
        lock (_waitersLock)
        {
            if (_tasks is not null) return;
            var tasks = new ConcurrentQueue<EventLoopJob>();
            var pending = new Queue<EventLoopJob>();
            while (TryTakeNext(out var job))
            {
                if (job.IsTask)
                {
                    tasks.Enqueue(job);
                }
                else
                {
                    pending.Enqueue(job);
                }
            }

            foreach (var job in pending)
            {
                Events.Enqueue(job);
            }
            _tasks = tasks;
        }
    }

    // IndexedDB needs the cleanup event loop step even on engines without a browser task budget.
    internal void ConfigureTaskCleanup(Action cleanup)
    {
        SeparateTaskQueue();
        _taskCleanup = cleanup;
    }

    internal void FinishHostTask(Engine engine)
    {
        if (_taskCleanup is null || IsRunningJob) return;
        RunMicrotaskCheckpoint(engine);
        _taskCleanup();
    }

    // A host may reconcile pending native work only at a healthy, budgeted entry, inside the
    // task's existing try/finally. Ordinary engines keep their existing FIFO without this hook.
    internal void ConfigureTaskStart(Action taskStart) => _taskStart = taskStart;

    /// <summary>
    /// Tracks whether we are currently processing the event loop.
    /// Uses Interlocked.CompareExchange for atomic check-then-set to prevent
    /// TOCTOU race conditions between checking and setting.
    /// 0 = not processing, 1 = processing.
    /// </summary>
    private int _isProcessing;

    /// <summary>
    /// Whether a dequeued job is currently executing. While one is, an exception escaping it has no
    /// caller left to catch it — it erupts out of whatever host call happened to be draining the loop —
    /// so code that can fail from inside a job consults this to decide between throwing to its caller
    /// and settling the failure into the operation it belongs to.
    /// </summary>
    internal bool IsRunningJob => Volatile.Read(ref _isProcessing) == 1;

    /// <summary>
    /// Whether either lane has queued work, including wake entries.
    /// </summary>
    internal bool HasPendingJobs => HasPendingCheckpointJobs || _tasks is { IsEmpty: false };

    /// <summary>
    /// Stricter than <c>!</c><see cref="HasPendingJobs"/>: no queued job <em>and</em> no separate task lane,
    /// because draining a task lane runs the task cleanup step even when the lane is empty.
    /// </summary>
    internal bool HasNothingToDrain => _tasks is null && !HasPendingCheckpointJobs;

    // Feature pumps yield to the original FIFO without task lanes, but only to reactions with task lanes.
    // Yielding to other tasks on the separate lane would let two feature pumps defer on each other forever.
    // The queue is read first: a checkpoint sets the flag before it dequeues, so a task on its way from one to the other
    // is always seen.
    internal bool HasPendingCheckpointJobs => _events is { IsEmpty: false } || _hasHeldTask;

    /// <summary>
    /// Tracks the thread ID of the thread that is currently waiting on a promise.
    /// Only this thread (or any thread if -1) is allowed to process continuations.
    /// This prevents background threads (e.g., Task.ContinueWith callbacks) from
    /// executing JavaScript code on the Engine.
    /// </summary>
    internal volatile int _waitingThreadId = -1;

    /// <summary>
    /// Async wake signals registered by callers of <see cref="WaitForEventAsync(CancellationToken)"/>.
    /// Each call appends its own TCS so that <see cref="Enqueue(in EventLoopJob)"/> can wake every
    /// outstanding waiter. Engine ownership permits only one host async operation at a time, but a list
    /// keeps registration and wake-up correct if an internal path temporarily has more than one waiter.
    /// </summary>
    private readonly Lock _waitersLock = new();
    private List<TaskCompletionSource<bool>>? _waiters;

    /// <summary>
    /// The synchronous counterpart of the async waiters above: set on every <see cref="Enqueue(in EventLoopJob)"/>
    /// so a thread blocked in <see cref="WaitForWork"/> — the drain behind a synchronous
    /// <c>Engine.Modules.Import</c> waiting out an asynchronous load — wakes when the settle arrives instead
    /// of running out its poll interval. Lazily allocated exactly like <see cref="JsPromise.CompletedEvent"/>,
    /// and for the same reason: most engines never block-drain, so they never pay for the primitive. Reset
    /// only by the single draining thread, inside <see cref="WaitForWork"/>.
    /// </summary>
    private ManualResetEventSlim? _workArrived;

    private ManualResetEventSlim WorkArrivedEvent
    {
        get
        {
            if (_workArrived is not null)
            {
                return _workArrived;
            }

            var newEvent = new ManualResetEventSlim(false);
            var existing = Interlocked.CompareExchange(ref _workArrived, newEvent, null);
            if (existing is not null)
            {
                newEvent.Dispose();
                return existing;
            }

            return newEvent;
        }
    }

    /// <summary>
    /// The current evaluation cycle. Every job carries the generation that was current when the work was
    /// <em>registered</em>, and <see cref="RunAvailableContinuations"/> drops any job whose generation has
    /// since moved on. <see cref="Engine.AdvancedOperations.RestoreGlobalSnapshot"/> advances it, which is
    /// what makes the discard a fence rather than a point-in-time flush: <see cref="Clear"/> can only throw
    /// away what is already queued, and a host <c>Task</c> started by the previous cycle enqueues its settle
    /// job whenever it happens to complete — possibly long after the restore.
    /// </summary>
    private int _generation;
    private int _retired;

    /// <summary>The generation up to which the host knows that the cycles before it have ended.</summary>
    private int _endsKnownUpTo;

    /// <summary>What tells the waits of the current cycle that it ended. Made by the first of them.</summary>
    private CancellationTokenSource? _cycleEnd;

    internal int Generation => Volatile.Read(ref _generation);

    /// <summary>Why the last cycle ended, or <see langword="null"/> in the first one.</summary>
    internal CycleEndReason? LastCycleEnd { get; private set; }

    /// <summary>
    /// Ends the current cycle: work registered before this call no longer belongs to the engine's timeline
    /// and is dropped at dequeue. Stamping happens at registration and the check happens at dequeue, and
    /// both run on the engine thread, so there is no window in which a settle enqueued by a background
    /// thread can be mistaken for current work. Call <see cref="Engine.EndEvaluationCycle"/>, which also tells the host.
    /// </summary>
    /// <param name="reason">Told to a host that still waits for something of the ended cycle.</param>
    internal void NextGeneration(CycleEndReason reason)
    {
        // First, so that whoever sees the new generation sees why.
        LastCycleEnd = reason;
        Interlocked.Increment(ref _generation);
        if (reason.ByHost)
        {
            _endsKnownUpTo = Generation;
        }

        Interlocked.Exchange(ref _cycleEnd, null)?.Cancel();
    }

    /// <summary>
    /// Whether the host knows that the cycle <paramref name="generation"/> has ended: it ended it itself, or a wait of
    /// its failed for that.
    /// </summary>
    internal bool IsEndKnown(int generation) => _endsKnownUpTo > generation;

    /// <summary>
    /// Fails a wait for a promise or a load once the cycle it began in has ended: the reactions, jobs and loads that
    /// were pending are dropped, so the wait would run into its timeout, or never end. A host can still settle the
    /// promise directly, but nothing says whether one will.
    /// </summary>
    /// <param name="generation">
    /// The <see cref="Generation"/> when the wait was asked for, so read before the wait lets anyone else run.
    /// </param>
    internal void ThrowIfCycleEnded(int generation)
    {
        if (Generation != generation)
        {
            throw FailWait();
        }
    }

    private Exception FailWait()
    {
        _endsKnownUpTo = Generation;
        return LastCycleEnd!.EndedWait();
    }

    /// <summary>
    /// The same for a host that waits on another thread for a reaction to complete <paramref name="wait"/>: runs
    /// <paramref name="end"/> if the current cycle ends first. Call it on the engine's thread, where
    /// <paramref name="end"/> runs too. A caller that gives up has to complete <paramref name="wait"/>, or it stays
    /// registered for the rest of the cycle.
    /// </summary>
    /// <param name="wait">
    /// The wait, made with <see cref="TaskCreationOptions.RunContinuationsAsynchronously"/>: the end of a cycle is no
    /// place for host code.
    /// </param>
    /// <param name="end">Completes the wait with what ended the cycle.</param>
    internal void EndWithCycle<T>(TaskCompletionSource<T> wait, Action<TaskCompletionSource<T>, Exception> end)
    {
        var cycleEnd = _cycleEnd ??= new CancellationTokenSource();
        var registration = cycleEnd.Token.Register(() =>
        {
            try
            {
                end(wait, FailWait());
            }
            catch (Exception exception)
            {
                wait.TrySetException(exception);
            }

            // Read, so that a wait its caller has given up on does not count as an unobserved failure.
            _ = wait.Task.Exception;
        });

        // A page or a pooled engine can stay in one cycle for ever, so a wait that ended leaves nothing behind.
        _ = wait.Task.ContinueWith(
            static (_, state) => ((CancellationTokenRegistration) state!).Dispose(),
            registration,
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    public bool IsEmpty => !HasPendingJobs;

    /// <summary>
    /// How many jobs are queued right now, for <see cref="Engine.DiagnosticOperations.GetMemoryReport(int)"/>.
    /// A sample rather than a stable value: a background thread settling a promise enqueues from there, and another thread
    /// can read one too many during a checkpoint.
    /// </summary>
    internal int QueueDepth => (_events?.Count ?? 0) + (_hasHeldTask ? 1 : 0) + (_tasks?.Count ?? 0);

    public void Enqueue(Action continuation, EventLoopJobKind kind)
        => Enqueue(new EventLoopJob(continuation, Generation, memoryState: null, kind));

    public void Enqueue(in EventLoopJob job)
    {
        List<TaskCompletionSource<bool>>? toSignal;
        lock (_waitersLock)
        {
            // Queue selection is atomic with a live feature enablement splitting the FIFO.
            var queue = job.IsTask ? _tasks ?? Events : Events;
            queue.Enqueue(job);
            toSignal = TakeWaiters();
        }

        Wake(toSignal);
    }

    internal void Signal()
    {
        List<TaskCompletionSource<bool>>? toSignal;
        lock (_waitersLock)
        {
            toSignal = TakeWaiters();
        }

        Wake(toSignal);
    }

    private List<TaskCompletionSource<bool>>? TakeWaiters()
    {
        if (_waiters is not { Count: > 0 } waiters)
        {
            return null;
        }

        _waiters = null;
        return waiters;
    }

    private void Wake(List<TaskCompletionSource<bool>>? toSignal)
    {
        // Null means no thread has ever block-drained this engine, so there is nobody to wake.
        // WaitForWork checks the queue and the retirement latch after resetting this event, closing
        // the race with either kind of signal.
        Volatile.Read(ref _workArrived)?.Set();

        // Wake every registered async waiter. Each one re-checks its own promise
        // state on resume, so spurious wakes loop harmlessly back to WaitForEventAsync.
        if (toSignal is not null)
        {
            for (var i = 0; i < toSignal.Count; i++)
            {
                toSignal[i].TrySetResult(true);
            }
        }
    }

    internal void Retire()
    {
        Volatile.Write(ref _retired, 1);
        Signal();
    }
    /// <summary>
    /// Blocks until new work is enqueued, <paramref name="completedEvent"/> is signaled, cancellation is
    /// requested, or <paramref name="timeout"/> elapses — whichever comes first. The synchronous sibling of
    /// <see cref="WaitForEventAsync(CancellationToken)"/>, used by the drain loops that hold the calling
    /// thread. Only the single draining thread may call this, because it resets <see cref="_workArrived"/>.
    /// </summary>
    /// <remarks>
    /// The reset-then-check order closes the race with a producer: an enqueue before the reset is seen by the
    /// queue check, an enqueue after it sets the event the wait is about to block on. A caller must treat a
    /// return as a hint and re-check its own condition — like the async waiters, spurious wakes are expected.
    /// </remarks>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled.</exception>
    internal void WaitForWork(ManualResetEventSlim? completedEvent, TimeSpan timeout, CancellationToken cancellationToken)
    {
        if (Volatile.Read(ref _retired) != 0)
        {
            return;
        }

        var workArrived = WorkArrivedEvent;

        workArrived.Reset();

        // A non-empty queue only ends the wait when this thread can actually drain it. Nested inside a job
        // (IsRunningJob), the re-entrancy guard makes queued jobs unrunnable from here, and returning early
        // for them would turn this bounded wait into a hot spin for the caller's whole timeout.
        if (Volatile.Read(ref _retired) != 0 || (HasPendingJobs && !IsRunningJob) || completedEvent?.IsSet == true)
        {
            return;
        }

        // Waiting on the work signal alone is deliberate: with this thread registered as the drainer,
        // nothing but a job it runs can advance the condition, and every settle path — a Task continuation,
        // a module load completion, a setTimeout — announces itself through Enqueue. The bounded timeout
        // keeps the old poll cadence as the backstop for anything that does not.
        workArrived.Wait(timeout, cancellationToken);
    }

    /// <summary>
    /// Waits asynchronously for events to be enqueued, releasing the current thread.
    /// Used by the async API path (EvaluateAsync/ExecuteAsync/InvokeAsync) to avoid
    /// blocking a thread during IO-bound operations. During the wait, zero threads
    /// are consumed. Multiple concurrent waiters are supported — each registers its
    /// own TCS and is signaled on every <see cref="Enqueue(in EventLoopJob)"/>.
    /// </summary>
    /// <param name="cancellationToken">Token to observe for cancellation.</param>
    /// <returns>A task that completes when events are available or cancellation is requested.</returns>
    public Task WaitForEventAsync(CancellationToken cancellationToken)
    {
        // Fast path: already have events queued
        if (Volatile.Read(ref _retired) != 0 || HasPendingJobs)
        {
            return Task.CompletedTask;
        }

        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        lock (_waitersLock)
        {
            (_waiters ??= new List<TaskCompletionSource<bool>>()).Add(tcs);
        }

        // Double-check after registration to close the race window where an event
        // was enqueued between our IsEmpty check and the list insertion. Self-signal
        // rather than removing from the list — Enqueue's broadcast TrySetResult on
        // an already-completed TCS is a no-op, so leaving the entry costs nothing
        // beyond a single GC root until the next Enqueue clears the list.
        if (Volatile.Read(ref _retired) != 0 || HasPendingJobs)
        {
            tcs.TrySetResult(true);
            return tcs.Task;
        }

        if (cancellationToken.CanBeCanceled)
        {
            var ctr = cancellationToken.Register(static state => ((TaskCompletionSource<bool>) state!).TrySetCanceled(), tcs);
            _ = tcs.Task.ContinueWith(static (_, state) => ((CancellationTokenRegistration) state!).Dispose(), ctr, TaskScheduler.Default);
        }

        return tcs.Task;
    }

    /// <summary>
    /// The bounded form of <see cref="WaitForEventAsync(CancellationToken)"/>: also completes once
    /// <paramref name="timeout"/> has elapsed. Needed because a timer coming due enqueues nothing and so
    /// wakes nobody — the only thing that knows it is time to pump again is the clock.
    /// </summary>
    /// <remarks>
    /// One <see cref="Task.Delay(TimeSpan, CancellationToken)"/> per idle wait, and only while a timer is
    /// actually pending; an engine with no timers keeps taking the unbounded overload and allocates nothing
    /// extra. If the delay wins the race, the wake registration the wait made stays in the waiter list until
    /// the next <see cref="Enqueue(in EventLoopJob)"/> clears it. That is deliberately harmless: the
    /// broadcast completes an already-completed or abandoned <see cref="TaskCompletionSource{TResult}"/> as
    /// a no-op, so a stale entry costs one GC root and nothing else — the same trade the double-check in the
    /// unbounded overload already makes.
    /// </remarks>
    /// <param name="timeout">How long to wait at most.</param>
    /// <param name="cancellationToken">Token to observe for cancellation.</param>
    public async Task WaitForEventAsync(TimeSpan timeout, CancellationToken cancellationToken)
    {
        var waitTask = WaitForEventAsync(cancellationToken);
        if (waitTask.IsCompleted)
        {
            return;
        }

        // Neither task is awaited directly, so neither can throw here: cancellation of either one leaves a
        // cancelled task that WhenAny simply reports as the winner, and the caller re-checks its own
        // condition and its own token on resume, exactly as it does after an unbounded wait.
        await Task.WhenAny(waitTask, Task.Delay(timeout, cancellationToken)).ConfigureAwait(false);
    }

    /// <summary>
    /// Discards every currently queued job without running it. Used by
    /// <see cref="Engine.AdvancedOperations.RestoreGlobalSnapshot"/>: a reaction left behind by an
    /// evaluation's unsettled promise would otherwise run during the next evaluation's drain, against
    /// globals it was never meant to see. This only reaches what is already queued — the fence for work
    /// that arrives later is <see cref="NextGeneration"/>.
    /// </summary>
    internal void Clear()
    {
        while (TryTakeNext(out _))
        {
        }

        if (_tasks is { } tasks)
        {
            while (tasks.TryDequeue(out _))
            {
            }
        }
    }

    /// <summary>Dequeues from <see cref="_events"/>, after the task that a checkpoint left in front of it.</summary>
    private bool TryTakeNext(out EventLoopJob job)
    {
        if (!_hasHeldTask)
        {
            return TryDequeueEvent(out job);
        }

        job = _heldTask;
        _heldTask = default;
        _hasHeldTask = false;
        return true;
    }

    /// <summary>
    /// Dequeues the job at the head of the line if a checkpoint may run it, and otherwise keeps it as the
    /// <see cref="_heldTask"/>.
    /// </summary>
    private bool TryTakeNextMicrotask(out EventLoopJob job)
    {
        // Left by an earlier checkpoint, or by one inside the job that this checkpoint has just run.
        if (_hasHeldTask)
        {
            job = default;
            return false;
        }

        // Before the dequeue, see HasPendingCheckpointJobs.
        _hasHeldTask = true;
        var dequeued = TryDequeueEvent(out job);
        if (dequeued && !job.MayRunInMicrotaskCheckpoint)
        {
            _heldTask = job;
            return false;
        }

        _hasHeldTask = false;
        return dequeued;
    }

    public void RunAvailableContinuations(Engine engine, bool singleTask = false, bool allowTaskDrain = false)
    {
        // If there's a waiting thread (e.g., in UnwrapIfPromise), only that thread
        // should execute continuations. This prevents background threads (from Task
        // completions) from executing JavaScript on the Engine.
        var waitingThreadId = _waitingThreadId;
        if (waitingThreadId != -1 && Environment.CurrentManagedThreadId != waitingThreadId)
        {
            return;
        }

        // Atomically check and set _isProcessing to prevent re-entrant calls
        // which can cause stack overflow. If we're already processing, the outer
        // loop will handle any new events.
        if (Interlocked.CompareExchange(ref _isProcessing, 1, 0) != 0)
        {
            return;
        }

        var interruptionsBefore = engine._interruptionCount;

        // Once for the whole drain rather than for each job, whose own part may be smaller than a clock read.
        var startedClock = false;
        try
        {
            startedClock = engine.TryStartExecutionClock();
            if (_tasks is not null)
            {
                RunTasks(engine, singleTask, allowTaskDrain);
                return;
            }

            while (true)
            {
                if (_tasks is not null)
                {
                    RunTasks(engine, singleTask, allowTaskDrain);
                    return;
                }

                // An Atomics.waitAsync timeout is the one piece of scheduled work that cannot wait for the
                // queue to run dry: the microtask spin test262's $262.agent.setTimeout polyfill is built from
                // keeps the queue permanently non-empty for as long as the script is polling for the wait it
                // is waiting on, so a timeout looked at only on exhaustion would never be looked at at all.
                // Ordering is unaffected, because settling only *enqueues* the resolution, at the back of the
                // queue behind everything already in it. Cost on every target framework: one predictable null
                // test per job on an engine with no such wait pending, which is every engine that has not
                // called Atomics.waitAsync with a timeout — see Engine.SettleTimedOutAtomicsWaiters.
                engine.SettleTimedOutAtomicsWaiters();

                if (!TryTakeNext(out var job))
                {
                    // Every job of this drain has ended as usual, so an interruption that came in one was caught there.
                    if (engine.EndInterruptions(interruptionsBefore))
                    {
                        continue;
                    }

                    // The queue is empty, which is HTML's microtask checkpoint: every job this turn queued
                    // has run, so a rejection nothing has handled by now is one nothing in this turn is
                    // going to handle. HTML performs "notify about rejected promises" at the end of every
                    // checkpoint and fires the events from a task it queues; here the checkpoint is exactly
                    // this exhaustion, so firing them from it puts them where that task would be — before a
                    // timer is promoted, and with whatever a listener queues given a turn of its own by the
                    // continue below. Costs one field read per drain on an engine that has never had an
                    // unhandled rejection.
                    if (engine.NotifyAboutRejectedPromises())
                    {
                        continue;
                    }

                    // Still empty, so this is the moment — and the only moment — a timer may join it,
                    // and failing that an idle callback may run. Promoting exactly one due timer per
                    // exhaustion is what makes this single queue behave as the microtask queue HTML
                    // specifies: everything a job queues, transitively, runs before the next timer is even
                    // looked at, so Promise.resolve().then(f) beats setTimeout(g, 0) and a chain of reactions
                    // can never be starved by a due interval. The check costs one predictable null test per
                    // drain on an engine without timers, and on a target framework that has no timers at all
                    // the call folds away to nothing.
                    if (engine.TryPromoteDueTimerJob())
                    {
                        continue;
                    }

                    break;
                }

                // Work registered before a RestoreGlobalSnapshot belongs to a cycle the engine has ended.
                // Running it would resume a previous evaluation's continuation against the restored global
                // surface — the cross-cycle channel a fresh-engine-per-evaluation host never had. Dropping
                // it here rather than refusing the enqueue is what makes the check race-free: a background
                // Task completion can enqueue at any moment, but only the engine thread dequeues.
                // Re-read per job rather than once per drain: a job is free to call back into host code
                // that restores a snapshot, and everything queued behind it is then stale too.
                if (job.Generation != Generation)
                {
                    continue;
                }

                // note that a job can enqueue new events
                engine.RunEventLoopJob(in job);
            }
        }
        finally
        {
            // A script can go on after the drain that it or its host asked for, so the end of its run may be far away.
            // Once for the whole drain: a later job writes over what an earlier one left as far as it goes, and the rest
            // waits for the end of the drain.
            engine.ReleaseUnusedFrames();
            Interlocked.Exchange(ref _isProcessing, 0);
            if (startedClock)
            {
                engine.StopExecutionClock();
            }
        }
    }

    private void RunTasks(Engine engine, bool singleTask, bool allowTaskDrain)
    {
        var interruptionsBefore = engine._interruptionCount;
        engine.SettleTimedOutAtomicsWaiters();

        // Pending reactions belong to the surrounding script/mailbox request when there is one, not to
        // a new budget just because that script has returned to the pump.
        if (_events is { IsEmpty: false } || engine.HasPendingRejectionNotifications)
        {
            var entered = _taskBudget?.BeginTask(isTask: false) ?? false;
            try
            {
                _taskStart?.Invoke();
                RunTaskCheckpoint(engine, interruptionsBefore);
            }
            finally
            {
                if (entered)
                {
                    _taskBudget!.EndTask();
                }
            }
        }
        _taskCleanup?.Invoke();

        if (singleTask || _taskBudget is not { } budget)
        {
            RunTaskSeries(engine, singleTask, allowTaskDrain, interruptionsBefore, started: 0, TimeSpan.MaxValue);
            return;
        }

        // Each task has a budget of its own, so none of them ends a chain in which every task queues the next one.
        var started = Stopwatch.GetTimestamp();
        try
        {
            RunTaskSeries(engine, singleTask, allowTaskDrain, interruptionsBefore, started, budget.DrainAllowance);
        }
        finally
        {
            budget.ChargeDrain(Stopwatch.GetElapsedTime(started));
        }
    }

    private void RunTaskSeries(Engine engine, bool singleTask, bool allowTaskDrain, int interruptionsBefore, long started, TimeSpan allowance)
    {
        while (true)
        {
            // https://html.spec.whatwg.org/multipage/webappapis.html#event-loop-processing-model
            // The full initial checkpoint above still belongs to the enclosing script's budget.
            // An explicit host pump bypasses deferral for this call only: a nested evaluation must
            // still see the depth, and IndexedDB-enabled Engine hosts also use this separate task lane.
            if (!allowTaskDrain && _taskDrainDeferralDepth != 0)
            {
                return;
            }

            if (_tasks!.IsEmpty)
            {
                if (engine.TryPromoteDueTimerJob(includeIdleCallbacks: false))
                {
                    continue;
                }

                // Unlike a timer, an idle callback runs directly rather than being promoted to a job.
                // It still owns one budget together with its reactions.
                _taskBudget?.BeginTask(isTask: true);
                try
                {
                    _taskStart?.Invoke();
                    if (!engine.TryRunIdleCallback())
                    {
                        return;
                    }

                    RunTaskCheckpoint(engine, interruptionsBefore);
                }
                finally
                {
                    _taskCleanup?.Invoke();
                    _taskBudget?.EndTask();
                }

                if (singleTask || HasUsedUpAllowance())
                {
                    return;
                }

                continue;
            }

            _taskBudget?.BeginTask(isTask: true);
            try
            {
                _taskStart?.Invoke();
                // Recovery may throw, or replace the queue through a snapshot restore. Consume
                // only after it succeeds, and validate what is at the head then.
                if (!_tasks.TryDequeue(out var task) || task.Generation != Generation) continue;
                engine.RunEventLoopJob(in task);
                RunTaskCheckpoint(engine, interruptionsBefore);
            }
            finally
            {
                _taskCleanup?.Invoke();
                _taskBudget?.EndTask();
            }

            if (singleTask || HasUsedUpAllowance())
            {
                return;
            }
        }

        // After a task and not before the first one: a wait for a promise drains again and again until the task that settles it
        // has run. What is left stays queued in its order, for the pump of the host.
        bool HasUsedUpAllowance() => allowance != TimeSpan.MaxValue && Stopwatch.GetElapsedTime(started) >= allowance;
    }

    /// <summary>
    /// The promises that wait for another promise they were resolved with, by that one. It has none of them among its
    /// reactions yet: https://tc39.es/ecma262/#sec-promise-resolve-functions calls its <c>then</c> in a job.
    /// </summary>
    internal Dictionary<JsPromise, List<JsPromise>> CollectAdoptions()
    {
        // The held task is none of them: only a microtask resolves a promise with a thenable.
        var adoptions = new Dictionary<JsPromise, List<JsPromise>>();
        if (_events is not { } events)
        {
            return adoptions;
        }

        foreach (var queued in events)
        {
            if (queued.ThenableJob is { Thenable: JsPromise adopted } job)
            {
                if (!adoptions.TryGetValue(adopted, out var adopting))
                {
                    adoptions.Add(adopted, adopting = []);
                }

                adopting.Add(job.Promise);
            }
        }

        return adoptions;
    }

    private void RunTaskCheckpoint(Engine engine, int interruptionsBefore)
    {
        // https://html.spec.whatwg.org/multipage/webappapis.html#perform-a-microtask-checkpoint
        // No new budget inside this loop: a recursive Promise.then/queueMicrotask chain is still part
        // of the task that queued it, including when unrelated tasks are already waiting.
        do
        {
            while (true)
            {
                engine.SettleTimedOutAtomicsWaiters();
                if (!TryDequeueEvent(out var job))
                {
                    break;
                }

                if (job.Generation == Generation)
                {
                    engine.RunEventLoopJob(in job);
                }
            }
        } while (engine.EndInterruptions(interruptionsBefore) || engine.NotifyAboutRejectedPromises());
    }

    /// <summary>
    /// HTML's <i>perform a microtask checkpoint</i>
    /// (https://html.spec.whatwg.org/multipage/webappapis.html#perform-a-microtask-checkpoint), run from
    /// inside whatever is already executing rather than from a drain of its own — which is what a callback
    /// returning to an empty execution context stack owes, and the reason
    /// <see cref="Engine.CleanUpAfterRunningScript"/> exists.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>It runs the microtasks at the head of the queue and stops at the first task.</b> An ordinary
    /// Engine without IndexedDB has a single queue where HTML has a microtask queue and a set of task queues, so an entry's kind
    /// is carried by the entry: every enqueue site states an <see cref="EventLoopJobKind"/>, and
    /// <see cref="EventLoopJob.MayRunInMicrotaskCheckpoint"/> is that answer. Running a task from here would
    /// run one inside a checkpoint, which no event loop does; <b>skipping past it</b> to a microtask behind
    /// it would reorder the one queue, which is the approximation that remains — a
    /// <c>queueMicrotask</c> callback queued behind an <c>XMLHttpRequest</c> delivery waits for the turn's
    /// own drain, where a browser would run it first. That is the behaviour every dispatch had before this
    /// method existed, so what still waits costs nothing that was ever promised.
    /// IndexedDB-enabled and browser engines instead put tasks on a separate lane, so this checkpoint reaches every reaction
    /// without running or reordering tasks.
    /// <see cref="WakeJob"/> is looked past rather than stopped at, because a wake is not work.
    /// </para>
    /// <para>
    /// <b>Nothing is promoted.</b> A due timer and an idle callback are tasks that
    /// <see cref="RunAvailableContinuations"/> promotes when the queue runs dry; a checkpoint reaching them
    /// would let a <c>setTimeout(f, 0)</c> beat a listener that had not run yet.
    /// </para>
    /// <para>
    /// <see cref="_isProcessing"/> is raised for the duration and put back, rather than claimed with the
    /// compare-and-swap above: the checkpoint is deliberately re-entrant — the case it exists for is a
    /// dispatch that a job started — and while it runs, a job <i>is</i> running, which is what
    /// <see cref="IsRunningJob"/> is asked about by everything that has to choose between throwing to a
    /// caller and settling a failure into the operation it belongs to.
    /// </para>
    /// </remarks>
    internal void RunMicrotaskCheckpoint(Engine engine)
    {
        // The whole cost on the common path: one queue-emptiness read per callback that returns to an empty
        // stack. Nothing is allocated, and a dispatch with no reaction pending behaves exactly as before. Behind a
        // task that an earlier checkpoint stopped at, there is nothing for this one either.
        if (_events is not { IsEmpty: false } || _hasHeldTask)
        {
            return;
        }

        // Same rule as the drain above: with a thread registered as the drainer, only that thread may run
        // script on this engine.
        var waitingThreadId = _waitingThreadId;
        if (waitingThreadId != -1 && Environment.CurrentManagedThreadId != waitingThreadId)
        {
            return;
        }

        var wasProcessing = Interlocked.Exchange(ref _isProcessing, 1);
        var interruptionsBefore = engine._interruptionCount;
        try
        {
            do
            {
                while (TryTakeNextMicrotask(out var job))
                {
                    // The generation fence, re-read per job for the reason RunAvailableContinuations re-reads it.
                    if (job.Generation != Generation)
                    {
                        continue;
                    }

                    engine.RunEventLoopJob(in job);
                }
            } while (engine.EndInterruptions(interruptionsBefore));
        }
        finally
        {
            Interlocked.Exchange(ref _isProcessing, wasProcessing);
        }
    }
}
