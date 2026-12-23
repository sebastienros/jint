using System.Runtime.CompilerServices;
using System.Threading;

namespace Jint.Runtime.CallStack;

/// <summary>
/// Runs the continuations <see cref="StackGuard.RunOnEmptyStack{T1,TR}"/> moves to an empty stack, each on a
/// thread that does nothing else meanwhile, and keeps a finished thread for a moment to run the next one.
/// </summary>
/// <remarks>
/// <para>
/// Not the thread pool, because a hop blocks the thread it leaves until everything above it has returned. When
/// that thread is a pool worker, as it would be from the second hop on at the latest, the continuation it queues
/// goes to its own local queue, which other workers look into only once the shared queue is empty: a pool kept
/// busy never got to it, and the script stopped for as long as the host had work. Even an idle pool past its
/// minimum size adds a worker only every half second or slower, and every worker a hop holds is one the host is
/// short of.
/// </para>
/// <para>
/// The threads are reused because a loop whose frame sits just above the edge of the stack hops on every call it
/// makes, and starting a thread costs many times what handing over to a waiting one does.
/// </para>
/// </remarks>
internal sealed class StackHopScheduler : TaskScheduler
{
    public static readonly StackHopScheduler Instance = new(TimeSpan.FromSeconds(2));

    private readonly TimeSpan _idleTimeout;

    // Guards _idle. A thread is in the list exactly while it may be handed a continuation, so whoever removes it,
    // QueueTask or the thread itself when it has waited long enough, decides what it does next.
    private readonly Lock _lock = new();
    private readonly List<HopThread> _idle = [];

    internal StackHopScheduler(TimeSpan idleTimeout)
    {
        _idleTimeout = idleTimeout;
    }

    protected override void QueueTask(Task task)
    {
        HopThread? thread = null;
        lock (_lock)
        {
            if (_idle.Count > 0)
            {
                thread = _idle[_idle.Count - 1];
                _idle.RemoveAt(_idle.Count - 1);
            }
        }

        if (thread is null)
        {
            new HopThread(this).Start(task);
        }
        else
        {
            thread.HandOver(task);
        }
    }

    /// <summary>Never: the thread that waits is the one whose stack has run low.</summary>
    protected override bool TryExecuteTaskInline(Task task, bool taskWasPreviouslyQueued) => false;

    /// <summary>For debuggers only. Nothing is ever queued: a continuation starts on a thread at once.</summary>
    protected override IEnumerable<Task> GetScheduledTasks() => [];

#pragma warning disable CA1001 // nothing asks the semaphore for its wait handle, which is all it would have to release
    private sealed class HopThread
#pragma warning restore CA1001
    {
        private readonly StackHopScheduler _scheduler;
        private readonly SemaphoreSlim _handedOver = new(0);
        private Task? _task;

        public HopThread(StackHopScheduler scheduler)
        {
            _scheduler = scheduler;
        }

        public void Start(Task task)
        {
            _task = task;
            new Thread(Run) { IsBackground = true, Name = "Jint stack hop" }.Start();
        }

        public void HandOver(Task task)
        {
            _task = task;
            _handedOver.Release();
        }

        private void Run()
        {
            do
            {
                RunHandedOverTask();
            }
            while (WaitForNext());
        }

        // A method of its own, so that no local of the loop keeps the last script's state alive while it waits.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private void RunHandedOverTask()
        {
            var task = _task!;
            _task = null;
            _scheduler.TryExecuteTask(task);
        }

        private bool WaitForNext()
        {
            lock (_scheduler._lock)
            {
                _scheduler._idle.Add(this);
            }

            if (_handedOver.Wait(_scheduler._idleTimeout))
            {
                return true;
            }

            lock (_scheduler._lock)
            {
                if (_scheduler._idle.Remove(this))
                {
                    return false;
                }
            }

            // Taken from the list just as the wait ran out, so a continuation is on its way and has to be run.
            _handedOver.Wait();
            return true;
        }
    }
}
