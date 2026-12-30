using System.Diagnostics;
using Jint.Runtime;

namespace Jint.Browser.Runtime.Parsing;

/// <summary>
/// Keeps a page running while its parser waits for something, such as a script that blocks the parse.
/// </summary>
/// <remarks>
/// <b>Timers fire exactly where a browser fires them.</b> The native parser runs on the page loop. While it is
/// tokenizing, the loop runs nothing else, because in a browser the parser is the task the event loop is running.
/// While it waits, <see cref="PumpUntil(Task, CancellationToken)"/> runs one task and its microtasks at a time, so timers, promise
/// jobs and animation frames run while the page waits for the network.
/// </remarks>
internal sealed class ParserPump
{
    private readonly Engine _engine;
    private readonly Engine.TaskOperations _tasks;
    private readonly TimeSpan _idle;
    private readonly CancellationToken _cancellationToken;
    private readonly Action _beforeTask;
    private readonly Action<Exception> _onPumpError;

    /// <summary>Whether a wait is on the stack.</summary>
    internal bool IsWaiting { get; private set; }

    /// <param name="engine">The engine of the page.</param>
    /// <param name="idle">The longest time to wait without a look at the page.</param>
    /// <param name="beforeTask">
    /// What each wait does before it takes a task. It is no task itself, so a wait in it can run tasks.
    /// </param>
    /// <param name="onPumpError">Who hears of a failure of a task or of <paramref name="beforeTask"/>.</param>
    /// <param name="cancellationToken">The token of the document.</param>
    internal ParserPump(Engine engine, TimeSpan idle, Action beforeTask, Action<Exception> onPumpError, CancellationToken cancellationToken)
    {
        _engine = engine;
        _tasks = engine.Tasks;
        _idle = idle <= TimeSpan.Zero ? TimeSpan.FromMilliseconds(5) : idle;
        _cancellationToken = cancellationToken;
        _beforeTask = beforeTask;
        _onPumpError = onPumpError;
    }

    /// <summary>
    /// Waits for <paramref name="task"/> on the loop, running due timers, promise jobs and animation frames
    /// while it is in flight.
    /// </summary>
    /// <exception cref="OperationCanceledException"><paramref name="stop"/> ended the wait.</exception>
    internal T PumpUntil<T>(Task<T> task, CancellationToken stop)
    {
        PumpUntil((Task) task, stop);

        // A client of the host can go on after its request was cancelled.
        if (!task.IsCompleted) throw new OperationCanceledException(stop);
        return task.GetAwaiter().GetResult();
    }

    /// <inheritdoc cref="PumpUntil{T}(Task{T}, CancellationToken)" />
    /// <remarks>
    /// When the load stops, the document is left or the page closes, this returns before the task has completed.
    /// </remarks>
    internal void PumpUntil(Task task, CancellationToken stop)
    {
        // Without this wake the loop would sit out an idle interval after the network answered.
        task.ContinueWith(static (_, state) => Wake((Engine.TaskOperations) state!), _tasks, TaskScheduler.Default);

        PumpUntil(() => task.IsCompleted, TimeSpan.MaxValue, stop);
    }

    /// <summary>
    /// Pumps until <paramref name="completed"/> answers <see langword="true"/> or <paramref name="deadline"/>
    /// passes, and answers whether it completed. <paramref name="stop"/> ends the wait too, after the task that cancels it.
    /// </summary>
    /// <remarks>
    /// The overload for work that has no <see cref="Task"/> to await: a module import settles into the
    /// engine's own job queue, so it makes progress only when the loop gives it turns and there is nothing
    /// but the operation itself to ask.
    /// </remarks>
    internal bool PumpUntil(Func<bool> completed, TimeSpan deadline, CancellationToken stop)
    {
        if (completed())
        {
            return true;
        }

        var outer = IsWaiting;
        IsWaiting = true;
        try
        {
            return PumpUntilCompleted(completed, deadline, stop);
        }
        finally
        {
            IsWaiting = outer;
        }
    }

    private bool PumpUntilCompleted(Func<bool> completed, TimeSpan deadline, CancellationToken stop)
    {
        var started = Stopwatch.GetTimestamp();

        while (!completed())
        {
            if (stop.IsCancellationRequested || Stopwatch.GetElapsedTime(started) > deadline)
            {
                return false;
            }

            PageLoop.RunStep(_beforeTask, static beforeTask => beforeTask(), _onPumpError);

            if (stop.IsCancellationRequested || completed())
            {
                continue;
            }

            Drain();

            if (stop.IsCancellationRequested || completed())
            {
                continue;
            }

            var next = _tasks.TimeUntilNextScheduledWork;
            var wait = next is { } due && due < _idle ? due : _idle;

            if (wait <= TimeSpan.Zero)
            {
                continue;
            }

            try
            {
                _tasks.WaitForScheduledWork(wait, _cancellationToken);
            }
            catch (OperationCanceledException)
            {
                return completed();
            }
        }

        return true;
    }

    /// <summary>Ends the loop's wait, from a thread that is not the loop's.</summary>
    /// <remarks>
    /// A page whose engine has gone needs no wake. <c>Engine.Tasks.Post</c> refuses a disposed engine, and here
    /// that would be a faulted continuation nobody observes.
    /// </remarks>
    private static void Wake(Engine.TaskOperations tasks)
    {
        try
        {
            tasks.Post(EventLoop.WakeJob);
        }
        catch (ObjectDisposedException)
        {
        }
    }

    /// <summary>One drain of the engine's job queue, bracketed and reported the way the page loop does it.</summary>
    /// <remarks>
    /// <para>
    /// <b>A task and its checkpoint are one turn</b>, just as in <c>PageLoop.Pump</c>: these
    /// tasks run <i>inside</i> the mailbox request that is parsing the document, so without a bracket a
    /// timer callback firing while a parser-blocking script is on its way would run with no budget at all —
    /// and the enclosing turn's deadline would go stale across a slow fetch. A nested turn re-arms it and
    /// hands the enclosing turn a full budget back, which is exactly what <see cref="PageBudget"/> is for.
    /// </para>
    /// <para>
    /// A job erupting out of the pump must not abandon the parse — the same trade <c>PageLoop.Pump</c> makes
    /// — but it must not vanish either. The diagnostics sink covers what a callback throws; what reaches here
    /// is what it does not, and a budget running out is the case that matters.
    /// </para>
    /// </remarks>
    private void Drain()
    {
        PageLoop.RunStep(_tasks, static tasks => tasks.ProcessTask(), _onPumpError);

        if (PageRuntime.Find(_engine) is not { } runtime)
        {
            return;
        }

        PageLoop.RunStep(runtime, static runtime => runtime.UpdateRendering(), _onPumpError);

        // HTML's "spin the event loop": while the parser waits, the page answers what a caller polls it with, also
        // after a task or a rendering step that failed.
        PageLoop.RunStep(runtime.Page.Loop, static loop => loop.DrainReentrant(), _onPumpError);
    }
}
