using System.Threading;

namespace Jint.Runtime;

/// <summary>
/// Which thread may run script on an engine whose promises can be settled from any thread. A host call takes
/// the turn when it enters the engine, and a thread that settles a registered promise takes it to run the jobs
/// the settle queued. When the settling thread finds the turn taken it leaves the jobs, and the thread that has
/// the turn runs them before it is done.
/// </summary>
/// <remarks>
/// <para>
/// Created by <see cref="Engine.RegisterPromise"/>, which hands out the only functions that run jobs on a thread
/// the host has not given to the engine. An engine without registered promises has no turns to take.
/// </para>
/// <para>
/// It only keeps settling threads apart from host calls. Host calls are not kept apart from each other: one that
/// arrives while another has the turn may be what that one is waiting for. Script that the host runs without a
/// call into the engine, by reading a property that has a getter, takes no turn.
/// </para>
/// </remarks>
internal sealed class EngineTurn
{
    private const int Nobody = 0;

    private readonly Engine _engine;

    /// <summary>
    /// Who has the turn: the managed id of the thread, negative when it runs the jobs of a settle, or
    /// <see cref="Nobody"/>.
    /// </summary>
    private int _holder;

    /// <summary>
    /// Whether <see cref="EnterHostCall"/> took the turn. Written only by the thread that has it.
    /// </summary>
    private bool _isHostCall;

    /// <summary>
    /// 1 when a settle has queued a job that nobody has looked for since.
    /// </summary>
    private int _jobsLeft;

    /// <param name="engine">The engine.</param>
    /// <param name="insideHostCall">Whether a host call is running, which then has the turn from the start.</param>
    internal EngineTurn(Engine engine, bool insideHostCall)
    {
        _engine = engine;
        if (insideHostCall)
        {
            EnterHostCall();
        }
    }

    /// <summary>
    /// Takes the turn for a host call, waiting for a settling thread that has it to run out of jobs.
    /// </summary>
    /// <remarks>
    /// A job of that thread may itself be waiting for this call, so the wait has the bound every wait for a promise
    /// has, <see cref="Options.ConstraintOptions.PromiseTimeout"/>. The call then goes ahead without the turn.
    /// </remarks>
    internal void EnterHostCall()
    {
        if (!TryEnterHostCall())
        {
            var milliseconds = _engine.Options.Constraints.PromiseTimeout.TotalMilliseconds;
            SpinWait.SpinUntil(TryEnterHostCall, milliseconds is > 0 and < int.MaxValue ? (int) milliseconds : Timeout.Infinite);
        }
    }

    /// <returns>Whether the call may go ahead, with the turn or beside whoever has it.</returns>
    private bool TryEnterHostCall()
    {
        var threadId = Environment.CurrentManagedThreadId;
        var holder = Interlocked.CompareExchange(ref _holder, threadId, Nobody);
        if (holder == Nobody)
        {
            _isHostCall = true;
            return true;
        }

        // Only a settle is waited for, and not the one whose job is making this call.
        return holder > 0 || holder == -threadId;
    }

    /// <summary>
    /// Gives the turn back at the end of the host call that took it. Does nothing in a call that never had it.
    /// </summary>
    internal void LeaveHostCall()
    {
        if (_isHostCall)
        {
            _isHostCall = false;
            Leave();
        }
    }

    /// <summary>
    /// Takes the turn for a blocking wait, if nobody has it. The wait then ends with <see cref="Leave"/>.
    /// </summary>
    internal bool TryEnterWait() => TryEnter(Environment.CurrentManagedThreadId);

    internal void Leave() => Interlocked.Exchange(ref _holder, Nobody);

    private bool TryEnter(int holder) => Interlocked.CompareExchange(ref _holder, holder, Nobody) == Nobody;

    /// <summary>
    /// Runs the jobs a settle has queued, or leaves them to the thread that has the turn.
    /// </summary>
    internal void RunSettledJobs()
    {
        if (Math.Abs(Volatile.Read(ref _holder)) == Environment.CurrentManagedThreadId)
        {
            _engine.RunAvailableContinuations();
            return;
        }

        Interlocked.Exchange(ref _jobsLeft, 1);
        RunJobsLeft();
    }

    /// <summary>
    /// Runs the jobs that settling threads left. A host call or a blocking wait does so once it is done, where the
    /// settling thread would have run them had it come a moment later.
    /// </summary>
    internal void RunJobsLeft()
    {
        // A settling thread sets the mark and then looks whether it may run the jobs. Everybody who can be in its
        // way gets out of it and then looks at the mark. The barrier keeps each in that order, so one of the two
        // sees the other.
        Interlocked.MemoryBarrier();

        var eventLoop = _engine.EventLoop;
        while (Volatile.Read(ref _jobsLeft) != 0
               && !eventLoop.IsLeftToWaitingThreads
               && TryEnter(-Environment.CurrentManagedThreadId))
        {
            try
            {
                // Before the queue is looked at, so that a job queued afterwards sets it again.
                Interlocked.Exchange(ref _jobsLeft, 0);
                if (!eventLoop.RunAvailableContinuations(_engine))
                {
                    Interlocked.Exchange(ref _jobsLeft, 1);
                }
            }
            finally
            {
                Leave();
            }
        }
    }
}
