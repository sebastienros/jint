using System.Runtime.ExceptionServices;
using Jint.Native;
using Jint.Native.Promise;
using Jint.Runtime;

namespace Jint;

public partial class Engine
{
    private TaskOperations? _tasks;

    /// <summary>
    /// Gets the host loop: the turns this engine needs before a timer callback, a worker message or a
    /// host-settled promise can run.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Jint never starts a thread, so an engine nobody pumps runs no <c>setTimeout</c> callback. A host
    /// using timers, workers or host-settled promises has to call
    /// <see cref="TaskOperations.ProcessTasks"/>, and
    /// <see cref="TaskOperations.TimeUntilNextScheduledWork"/> answers when.
    /// </para>
    /// <para>
    /// Created on first access, so an engine that does none of those never allocates one.
    /// </para>
    /// </remarks>
    public TaskOperations Tasks => _tasks ??= new TaskOperations(this);

    /// <summary>
    /// The host loop: the turns an <see cref="Engine"/> needs before queued or scheduled work can run.
    /// </summary>
    public sealed partial class TaskOperations
    {
        private readonly Engine _engine;

        internal TaskOperations(Engine engine)
        {
            _engine = engine;
        }

        /// <summary>
        /// Gives the engine a turn: runs everything the event loop currently has to run — queued jobs,
        /// promise reactions, a due timer, a completion that arrived from a background thread — and returns.
        /// </summary>
        /// <remarks>
        /// <para>
        /// <b>This is the canonical host loop, together with
        /// <see cref="TimeUntilNextScheduledWork"/>, which answers <i>when</i> to call it.</b> Jint never
        /// starts a thread to run script, so an engine nobody pumps runs no <c>setTimeout</c> callback,
        /// settles no <c>Atomics.waitAsync</c> and delivers no worker message. Any host using timers,
        /// promises or workers has to call this, or one of the blocking waits built on it
        /// (<see cref="WaitForScheduledWork(TimeSpan, System.Threading.CancellationToken)"/>).
        /// </para>
        /// <para>
        /// It runs what is available and does not wait for more: it is not a drain for a budget, and there is
        /// deliberately no such method — see the loop shapes on <see cref="TimeUntilNextScheduledWork"/>.
        /// A JavaScript callback that another thread is running in the engine is let finish first, for at most
        /// <c>Options.Constraints.PromiseTimeout</c>.
        /// A job belonging to an evaluation cycle that
        /// <see cref="AdvancedOperations.RestoreGlobalSnapshot"/> has ended is discarded rather than run.
        /// Jobs queued before <see cref="AdvancedOperations.Retire"/> are also discarded.
        /// </para>
        /// </remarks>
        /// <exception cref="InvalidOperationException">
        /// Another thread is using this engine, or a callback did not finish in time.
        /// </exception>
        public void ProcessTasks()
        {
            using var ownership = _engine.EnterPumpTurn();
            _engine.RunAvailableContinuations(allowTaskDrain: true);
        }

        internal void ConfigureTaskBudget(IEventLoopTaskBudget budget)
            => _engine._eventLoop.ConfigureTaskBudget(budget);

        internal void ConfigureTaskStart(Action taskStart)
            => _engine._eventLoop.ConfigureTaskStart(taskStart);

        internal bool IsRunningJob => _engine._eventLoop.IsRunningJob;

        // The parser owns the current HTML task until it returns to its continuation. Keep the usual
        // evaluation checkpoint, but leave other tasks for the host's next explicit pump. Use only
        // around synchronous script execution, never across a fetch pump or an asynchronous wait.
        internal EventLoop.TaskDrainScope DeferTaskDrain()
            => _engine._eventLoop.DeferTaskDrain();

        internal void ProcessTask()
        {
            using var ownership = _engine.EnterPumpTurn();
            _engine._eventLoop.RunAvailableContinuations(_engine, singleTask: true, allowTaskDrain: true);
        }

        /// <summary>
        /// Enqueues <paramref name="action"/> as an event-loop job, from any thread, waking a parked pump.
        /// </summary>
        /// <remarks>
        /// <para>
        /// <b>The action runs on whichever thread pumps the engine, never on the caller's.</b> It queues
        /// behind everything already queued and runs in the next <see cref="ProcessTasks"/> — or in a drain a
        /// running evaluation performs — so one posted from inside a job runs after that job, in order with
        /// the jobs already queued.
        /// </para>
        /// <para>
        /// <b>It is the one entry a thread that does not own the engine may call.</b> It claims nothing and is
        /// never refused as concurrent use, and it ends a
        /// <see cref="WaitForScheduledWork(TimeSpan, System.Threading.CancellationToken)"/> the way any other
        /// cross-thread arrival does.
        /// </para>
        /// <para>
        /// <b>A turn is not a run.</b> Execution constraints are not re-armed for it — see
        /// <see cref="Constraint.Reset"/> — so it inherits the counters the engine has, while its allocation
        /// budget begins afresh like every other external event's. An exception it throws erupts out of the
        /// pump that ran it, leaving everything queued behind it to run on the next turn.
        /// </para>
        /// <para>
        /// The job belongs to the evaluation cycle current when it was posted, so an
        /// <see cref="AdvancedOperations.RestoreGlobalSnapshot"/> in between drops it, and so does a call that exceeds
        /// <c>LimitMemory</c>. Post again after the restore, or after the call has failed and its callbacks have returned.
        /// Retirement also drops queued posts and refuses new ones permanently.
        /// <b><see cref="Engine.Dispose"/> is a barrier</b> — a post to a disposed engine is refused with
        /// <see cref="ObjectDisposedException"/>, so subscribe to <see cref="Engine.Disposed"/> or check
        /// <see cref="Engine.IsDisposed"/> rather than posting and hoping.
        /// </para>
        /// </remarks>
        /// <param name="action">The callback to run on the engine's own thread.</param>
        /// <exception cref="ArgumentNullException"><paramref name="action"/> is <c>null</c>.</exception>
        /// <exception cref="ObjectDisposedException">The engine has been disposed.</exception>
        /// <exception cref="InvalidOperationException">The engine has been retired.</exception>
        /// <example>
        /// One thread per engine, with the rest of the process handing it work:
        /// <code>
        /// // any thread
        /// engine.Tasks.Post(() => engine.Invoke("onMessage", payload));
        ///
        /// // the engine's own thread
        /// engine.Tasks.WaitForScheduledWork(TimeSpan.FromMilliseconds(50), token);
        /// engine.Tasks.ProcessTasks();
        /// </code>
        /// </example>
        public void Post(Action action)
        {
            if (action is null)
            {
                Throw.ArgumentNullException(nameof(action));
            }

            if (_engine.IsDisposed)
            {
                // One documented exception rather than whatever the queue happens to raise, because this is
                // the entry a thread that does not own the engine calls and it can lose the race with the
                // owner's Dispose at any point. Engine.Disposed is how a host stops before it gets here.
                Throw.ObjectDisposedException(
                    nameof(Engine),
                    "The engine has been disposed; nothing will pump it again, so this job could never run.");
            }

            _engine.ThrowIfRetired();

            // Deliberately unguarded — no EnterHostCall — because the caller is the thread that does not own
            // the engine; the queue is concurrent and the enqueue is what wakes a park.
            //
            // The generation is read here rather than at dequeue so that a post belongs to the cycle the host
            // made it in, exactly as a registered promise belongs to the cycle it was registered in. The
            // overload carrying no memory state is the one for work that is not part of any single engine
            // operation: a host thread's post has no originating operation whose budget its turn belongs to,
            // and capturing one would mean writing to the running operation's state from this thread.
            _engine.AddToEventLoop(action, _engine.EventLoopGeneration, EventLoopJobKind.Task);
        }

        /// <summary>
        /// Hands script a promise this host settles itself, returning the promise together with its resolve
        /// and reject functions.
        /// </summary>
        /// <remarks>
        /// <para>
        /// <b>Resolve and reject may be called from another thread, and take a CLR value.</b> Settlement is
        /// enqueued safely and drains inline only when the calling thread can claim exclusive engine
        /// ownership; otherwise the owning host turn or a later <see cref="ProcessTasks"/> call drains it. The
        /// conversion of the value happens in that enqueued job — on the engine's thread — which is the
        /// reason the parameter is <see cref="object"/> and not <see cref="JsValue"/>: a host settling from a
        /// <see cref="System.Threading.Tasks.Task"/> continuation holds a CLR value and has nowhere safe to
        /// convert it, because a <see cref="JsValue"/> belongs to the engine that made it and that engine may
        /// be busy. Passing a <see cref="JsValue"/> is still correct and costs nothing extra, and passing
        /// <see langword="null"/> settles with <see cref="JsValue.Null"/>.
        /// </para>
        /// <para>
        /// A promise registered before an <see cref="AdvancedOperations.RestoreGlobalSnapshot"/> is dropped
        /// when it settles rather than resuming into the restored globals; register one that must outlive a
        /// restore after it. The same goes for one from before a call exceeded <c>LimitMemory</c>, or from that call:
        /// settling it does nothing, and the promise stays pending. Retirement drops pending settlements and refuses
        /// new registrations permanently.
        /// </para>
        /// <para>
        /// This is a low-level primitive — the supported way for host code to hand script a promise it
        /// settles itself — and it is an ordinary part of the public surface: unlike the diagnostics marked
        /// <c>JINT0001</c> (see <see cref="JintDiagnosticIds"/>), what it returns is a real capability rather
        /// than a report about an internal representation, so a change to it is a migration-guide row like
        /// any other. It carried an "EXPERIMENTAL! Subject to change" banner from before that distinction
        /// existed; the banner was removed rather than promoted, so that the word means one thing here.
        /// </para>
        /// </remarks>
        /// <returns>a Promise instance and functions to either resolve or reject it</returns>
        /// <exception cref="InvalidOperationException">The engine has been retired.</exception>
        public ManualPromise RegisterPromise()
        {
            using var ownership = _engine.EnterHostCall();
            _engine.ThrowIfRetired();
            return _engine.RegisterPromise();
        }

        /// <summary>
        /// Event raised when a promise is rejected without a handler (operation = Reject),
        /// or when a handler is added to a previously unhandled rejected promise (operation = Handle).
        /// This implements the HostPromiseRejectionTracker abstract operation from the TC39 spec.
        /// </summary>
        /// <remarks>
        /// https://tc39.es/ecma262/#sec-host-promise-rejection-tracker
        /// </remarks>
        public event EventHandler<PromiseRejectionTrackerEventArgs>? PromiseRejectionTracker;

        internal void RaisePromiseRejectionTracker(JsPromise promise, PromiseRejectionOperation operation)
        {
            PromiseRejectionTracker?.Invoke(_engine, new PromiseRejectionTrackerEventArgs(promise, operation));
        }

        /// <summary>
        /// Occurs when the engine drops its pending work: a snapshot was restored, a memory limit was exceeded or the
        /// engine was retired.
        /// </summary>
        /// <remarks>
        /// <para>
        /// A promise reaction, a timer or an import from before the event never runs. Subscribe to fail what waits for
        /// one on another thread, and unsubscribe when the wait ends.
        /// </para>
        /// <para>
        /// Handlers run on the thread that runs the engine. When <see cref="AdvancedOperations.Retire"/> meets a busy
        /// engine, they run once its current call returns. A handler must not throw, run script or wait for another
        /// thread. It must not restore a snapshot either: each restore raises the event again.
        /// </para>
        /// <para>
        /// To start work again, call <see cref="Post"/> in the handler, unless the engine is retired. Do it each time: a
        /// call that exceeds <c>LimitMemory</c> can raise the event more than once, and each one drops what was posted
        /// before.
        /// </para>
        /// <para>
        /// <see cref="Dispose"/> does not raise it. Use <see cref="Disposed"/> for that.
        /// </para>
        /// </remarks>
        public event EventHandler<EvaluationCycleEndedEventArgs>? EvaluationCycleEnded;

        internal void RaiseEvaluationCycleEnded(CycleEndReason reason)
        {
            if (EvaluationCycleEnded is not { } handlers)
            {
                return;
            }

            // This does not count as telling the host, see EventLoop.IsEndKnown: a debugger subscribes too, and a wait
            // of the host still has to hear why it ends.
            var arguments = new EvaluationCycleEndedEventArgs(reason.EndedWait());
            ExceptionDispatchInfo? failure = null;
            foreach (var handler in handlers.GetInvocationList())
            {
                try
                {
                    ((EventHandler<EvaluationCycleEndedEventArgs>) handler)(_engine, arguments);
                }
                catch (Exception exception)
                {
                    // One waiting party must not leave the others waiting.
                    failure ??= ExceptionDispatchInfo.Capture(exception);
                }
            }

            failure?.Throw();
        }
    }
}

/// <summary>
/// Event arguments for the <see cref="Engine.TaskOperations.EvaluationCycleEnded"/> event.
/// </summary>
public sealed class EvaluationCycleEndedEventArgs : EventArgs
{
    internal EvaluationCycleEndedEventArgs(Exception reason)
    {
        Reason = reason;
    }

    /// <summary>
    /// Gets why the pending work was dropped, as the exception to fail a wait with.
    /// </summary>
    /// <remarks>
    /// A <see cref="MemoryLimitExceededException"/> for a memory limit, otherwise an
    /// <see cref="InvalidOperationException"/>.
    /// </remarks>
    public Exception Reason { get; }
}

/// <summary>
/// Event arguments for the PromiseRejectionTracker event.
/// </summary>
public sealed class PromiseRejectionTrackerEventArgs : EventArgs
{
    /// <summary>
    /// The promise that triggered the rejection tracking.
    /// </summary>
    public JsValue Promise { get; }

    /// <summary>
    /// The rejection reason (only meaningful when Operation is Reject).
    /// </summary>
    public JsValue? Value { get; }

    /// <summary>
    /// Whether this is a new unhandled rejection ("Reject") or a previously
    /// unhandled rejection that now has a handler ("Handle").
    /// </summary>
    public PromiseRejectionOperation Operation { get; }

    internal PromiseRejectionTrackerEventArgs(JsPromise promise, PromiseRejectionOperation operation)
    {
        Promise = promise;
        Value = promise.State == PromiseState.Rejected ? promise.Value : null;
        Operation = operation;
    }
}
