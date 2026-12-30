using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Threading;
using Jint.Native;
using Jint.Native.Promise;

namespace Jint.Runtime;

/// <summary>
/// A single queued event-loop entry: either an opaque <see cref="Action"/> continuation or a
/// promise reaction job carried as its (reaction, type, argument) triple so that enqueueing a reaction
/// does not allocate a closure per job.
/// </summary>
internal readonly struct EventLoopJob
{
    private readonly object _state;
    private readonly JsValue? _argument;
    private readonly ReactionType _reactionType;

    /// <summary>
    /// The <see cref="EventLoop.Generation"/> this job belongs to. A job whose generation is no longer the
    /// loop's current one belongs to an evaluation cycle that has since been ended by
    /// <see cref="Engine.AdvancedOperations.RestoreGlobalSnapshot"/>, and is dropped rather than run — see
    /// <see cref="EventLoop.RunAvailableContinuations"/>.
    /// </summary>
    private readonly int _generation;

    public EventLoopJob(Action continuation, int generation)
    {
        _state = continuation;
        _argument = null;
        _generation = generation;
    }

    public EventLoopJob(PromiseReaction reaction, ReactionType reactionType, JsValue argument)
    {
        _state = reaction;
        _reactionType = reactionType;
        _argument = argument;
        _generation = reaction.Generation;
    }

    public int Generation => _generation;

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

internal sealed record EventLoop
{
    private readonly ConcurrentQueue<EventLoopJob> _events = new();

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
    /// The IDs of the threads that are currently waiting on a promise, one entry per wait, so a thread
    /// that waits again inside a job it runs has two. Guarded by <see cref="_waitersLock"/>.
    /// While there are any, only these threads are allowed to process continuations.
    /// This prevents background threads (e.g., Task.ContinueWith callbacks) from
    /// executing JavaScript code on the Engine.
    /// </summary>
    /// <remarks>
    /// Waits on different threads can overlap and end in any order, so each one takes out its own entry
    /// rather than putting back what it found.
    /// </remarks>
    private List<int>? _waitingThreads;

    /// <summary>
    /// The number of <see cref="_waitingThreads"/>, readable without the lock: an engine nobody waits on
    /// drains without taking it.
    /// </summary>
    private volatile int _waitingThreadCount;

    /// <summary>
    /// Records the calling thread as one that waits on a promise. The same thread must call
    /// <see cref="EndWait"/> when the wait is over.
    /// </summary>
    internal void BeginWait()
    {
        lock (_waitersLock)
        {
            var waitingThreads = _waitingThreads ??= new List<int>();
            waitingThreads.Add(Environment.CurrentManagedThreadId);
            _waitingThreadCount = waitingThreads.Count;
        }
    }

    /// <summary>
    /// Ends a wait the calling thread started with <see cref="BeginWait"/>.
    /// </summary>
    internal void EndWait()
    {
        lock (_waitersLock)
        {
            var waitingThreads = _waitingThreads!;
            waitingThreads.Remove(Environment.CurrentManagedThreadId);
            _waitingThreadCount = waitingThreads.Count;
        }
    }

    private bool IsWaitingThread()
    {
        lock (_waitersLock)
        {
            return _waitingThreads!.Contains(Environment.CurrentManagedThreadId);
        }
    }

    /// <summary>
    /// Whether others wait and the calling thread does not, so that running jobs is left to them.
    /// </summary>
    internal bool IsLeftToWaitingThreads => _waitingThreadCount != 0 && !IsWaitingThread();

    /// <summary>
    /// Async wake signals registered by callers of <see cref="WaitForEventAsync(CancellationToken)"/>.
    /// Each call appends its own TCS so that <see cref="Wake"/> can wake every
    /// outstanding waiter — supporting concurrent awaiters on a single engine
    /// (e.g. a caller that <c>await</c>s two engine-internal promises in parallel
    /// via <c>Task.WhenAll</c>). Replaces an earlier single-field design that
    /// silently dropped the second waiter and could spin until the first one
    /// happened to resume.
    /// </summary>
    private readonly Lock _waitersLock = new();
    private List<TaskCompletionSource<bool>>? _waiters;

    /// <summary>
    /// The synchronous counterpart of the async waiters above: set on every <see cref="Wake"/>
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

    internal int Generation => Volatile.Read(ref _generation);

    /// <summary>
    /// Ends the current cycle: work registered before this call no longer belongs to the engine's timeline
    /// and is dropped at dequeue. Stamping happens at registration and the check happens at dequeue, and
    /// both run on the engine thread, so there is no window in which a settle enqueued by a background
    /// thread can be mistaken for current work.
    /// </summary>
    internal void NextGeneration() => Interlocked.Increment(ref _generation);

    public bool IsEmpty => _events.IsEmpty;

    public void Enqueue(Action continuation) => Enqueue(new EventLoopJob(continuation, Generation));

    public void Enqueue(in EventLoopJob job)
    {
        _events.Enqueue(job);
        Wake();
    }

    /// <summary>
    /// Wakes everyone waiting on this loop, because a job was queued or because a drain that ran one has ended.
    /// </summary>
    private void Wake()
    {
        // Null means no thread has ever block-drained this engine, so there is nobody to wake. An enqueue
        // and WaitForWork's event-creation are both full fences, so whichever of the two raced ahead,
        // either this read sees the event or the waiter's queue check sees the job.
        Volatile.Read(ref _workArrived)?.Set();

        // Wake every registered async waiter. Each one re-checks its own promise
        // state on resume, so spurious wakes loop harmlessly back to WaitForEventAsync.
        List<TaskCompletionSource<bool>>? toSignal = null;
        lock (_waitersLock)
        {
            if (_waiters is { Count: > 0 })
            {
                toSignal = _waiters;
                _waiters = null;
            }
        }

        if (toSignal is not null)
        {
            for (var i = 0; i < toSignal.Count; i++)
            {
                toSignal[i].TrySetResult(true);
            }
        }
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
        var workArrived = WorkArrivedEvent;

        workArrived.Reset();

        // A non-empty queue only ends the wait when this thread can actually drain it. Nested inside a job
        // (IsRunningJob), the re-entrancy guard makes queued jobs unrunnable from here, and returning early
        // for them would turn this bounded wait into a hot spin for the caller's whole timeout.
        if ((!_events.IsEmpty && !IsRunningJob) || completedEvent?.IsSet == true)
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
    /// own TCS and is signaled on every <see cref="Enqueue(in EventLoopJob)"/>, and when a drain
    /// that ran a job ends.
    /// </summary>
    /// <remarks>
    /// What the caller waits for may have come about, with its wake, before this call registered. So the
    /// caller reads its own condition once more between this call and the await.
    /// </remarks>
    /// <param name="cancellationToken">Token to observe for cancellation.</param>
    /// <returns>A task that completes when the caller should look again or cancellation is requested.</returns>
    public Task WaitForEventAsync(CancellationToken cancellationToken)
    {
        // Fast path: already have events queued
        if (!_events.IsEmpty)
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
        // rather than removing from the list — the broadcast TrySetResult of Wake on
        // an already-completed TCS is a no-op, so leaving the entry costs nothing
        // beyond a single GC root until the next Wake clears the list.
        if (!_events.IsEmpty)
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
    /// <paramref name="timeout"/> has elapsed. Needed because an <c>Atomics.waitAsync</c> timeout coming due
    /// enqueues nothing and so wakes nobody — the only thing that knows it is time to pump again is the clock.
    /// </summary>
    /// <remarks>
    /// One <see cref="Task.Delay(TimeSpan, CancellationToken)"/> per idle wait, and only while such work is
    /// actually pending; an engine with none keeps taking the unbounded overload and allocates nothing extra.
    /// If the delay wins the race, the wake registration the wait made stays in the waiter list until the next
    /// <see cref="Wake"/> clears it. That is deliberately harmless: the broadcast
    /// completes an already-completed or abandoned <see cref="TaskCompletionSource{TResult}"/> as a no-op, so
    /// a stale entry costs one GC root and nothing else — the same trade the double-check in the unbounded
    /// overload already makes.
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
        while (_events.TryDequeue(out _))
        {
        }
    }

    /// <summary>
    /// The promises that wait for another promise they were resolved with, by that one. It has none of them among its
    /// reactions yet: https://tc39.es/ecma262/#sec-promise-resolve-functions calls its <c>then</c> in a job.
    /// </summary>
    internal Dictionary<JsPromise, List<JsPromise>> CollectAdoptions()
    {
        var adoptions = new Dictionary<JsPromise, List<JsPromise>>();
        foreach (var queued in _events)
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

    /// <param name="engine">The engine.</param>
    /// <param name="turn">Given by a thread that settles a promise, which gives way to one that has the turn.</param>
    /// <returns>
    /// <see langword="false"/> when running jobs is left to a thread that waits or has the turn.
    /// </returns>
    public bool RunAvailableContinuations(Engine engine, EngineTurn? turn = null)
    {
        // If there are waiting threads (e.g., in UnwrapIfPromise), only those
        // should execute continuations. This prevents background threads (from Task
        // completions) from executing JavaScript on the Engine.
        if (IsLeftToWaitingThreads)
        {
            return false;
        }

        // Atomically check and set _isProcessing to prevent re-entrant calls
        // which can cause stack overflow. If we're already processing, the outer
        // loop will handle any new events.
        //
        // That loop may be on another thread and just have found the queue empty, so whoever ran one looks at
        // the queue again once it has let go: a job queued in between may have nobody else to run it.
        while (Interlocked.CompareExchange(ref _isProcessing, 1, 0) == 0)
        {
            Drain(engine, turn);

            if (_events.IsEmpty)
            {
                break;
            }

            if (turn is { IsTakenByAnotherThread: true })
            {
                return false;
            }
        }

        return true;
    }

    private void Drain(Engine engine, EngineTurn? turn)
    {
        var ranJob = false;
        var interruptionsBefore = engine._interruptionCount;
        try
        {
            // Looked at before every job: a host call may have begun while the last one ran.
            while (turn is not { IsTakenByAnotherThread: true })
            {
                // An Atomics.waitAsync timeout is the one piece of scheduled work that cannot wait for the
                // queue to run dry: the microtask spin test262's $262.agent.setTimeout polyfill is built from
                // keeps the queue permanently non-empty for as long as the script is polling for the wait it
                // is waiting on, so a timeout looked at only on exhaustion would never be looked at at all.
                // Ordering is unaffected, because settling only *enqueues* the resolution, at the back of the
                // queue behind everything already in it. Cost: one predictable null test per job on an engine
                // with no such wait pending, which is every engine that has not called Atomics.waitAsync with
                // a timeout — see Engine.SettleTimedOutAtomicsWaiters.
                engine.SettleTimedOutAtomicsWaiters();

                if (!_events.TryDequeue(out var job))
                {
                    // Every job of this drain has ended as usual, so an interruption that came in one was caught there.
                    if (engine.EndInterruptions(interruptionsBefore))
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
                ranJob = true;
                job.Run(engine);
            }
        }
        finally
        {
            if (!engine.IsEvaluationInProgress)
            {
                // A host that only runs the queue, or a thread that settled a promise: no call ends after this one.
                engine._exceptionLeftToHost = null;
                engine.EndInterruptions(since: 0);

                // Not on a thread that settled a promise: a host call can begin meanwhile, and rents from the same pool.
                // The loop of a pending EvaluateAsync gets here on a thread of its own: the host may not call into the
                // engine before that task has completed, and _isProcessing keeps the settling threads out.
                if (turn is null)
                {
                    engine._referencePool.ReleaseValues();
                }
            }

            Interlocked.Exchange(ref _isProcessing, 0);

            // A waiter the enqueue woke while this drain was running could run nothing itself, so it is
            // waiting again, and settling its promise enqueues nothing that would wake it. Only a drain that
            // ran a job can have settled one: waking after an empty drain would have two waiters wake each
            // other for ever.
            if (ranJob)
            {
                Wake();
            }
        }
    }
}
