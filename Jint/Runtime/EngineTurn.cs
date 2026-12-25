using System.Threading;

namespace Jint.Runtime;

/// <summary>
/// Which thread is in an engine whose promises can be settled from any thread. A host call takes the turn when it
/// enters the engine and nobody has it. A thread that settles a registered promise runs the jobs the settle queued
/// only while no other thread has the turn. Otherwise it leaves them, and the thread that has the turn runs them
/// before it is done.
/// </summary>
/// <remarks>
/// <para>
/// Created by <see cref="Engine.RegisterPromise"/>, which hands out the only functions that run jobs on a thread
/// the host has not given to the engine. An engine without registered promises has no turns to take.
/// </para>
/// <para>
/// Nobody waits for the turn. A host call that finds another one in the engine, or a settling thread that is
/// running a job, goes ahead beside it: that one may be waiting for this very call. Script that the host runs
/// without a call into the engine, by reading a property that has a getter, takes no turn.
/// </para>
/// </remarks>
internal sealed class EngineTurn
{
    private const int Nobody = 0;

    private readonly Engine _engine;

    /// <summary>
    /// The managed id of the thread that has the turn, or <see cref="Nobody"/>.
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

    internal void EnterHostCall()
    {
        if (TryEnter())
        {
            _isHostCall = true;
        }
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
    /// Takes the turn for a host call or a blocking wait, if nobody has it. A wait then ends with
    /// <see cref="Leave"/>.
    /// </summary>
    internal bool TryEnter()
        => Interlocked.CompareExchange(ref _holder, Environment.CurrentManagedThreadId, Nobody) == Nobody;

    internal void Leave() => Interlocked.Exchange(ref _holder, Nobody);

    /// <summary>
    /// Whether running the jobs of a settle is left to another thread, which is in the engine.
    /// </summary>
    internal bool IsTakenByAnotherThread
    {
        get
        {
            var holder = Volatile.Read(ref _holder);
            return holder != Nobody && holder != Environment.CurrentManagedThreadId;
        }
    }

    /// <summary>
    /// Runs the jobs a settle has queued, or leaves them to the thread that has the turn.
    /// </summary>
    internal void RunSettledJobs()
    {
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
        while (Volatile.Read(ref _jobsLeft) != 0 && !IsTakenByAnotherThread && !eventLoop.IsLeftToWaitingThreads)
        {
            // Before the queue is looked at, so that a job queued afterwards sets it again.
            Interlocked.Exchange(ref _jobsLeft, 0);
            if (!eventLoop.RunAvailableContinuations(_engine, this))
            {
                Interlocked.Exchange(ref _jobsLeft, 1);
            }
        }
    }
}
