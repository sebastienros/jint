using Jint.Browser;
using Jint.Constraints;

namespace Jint.Tests.Browser;

internal static class TaskClock
{
    /// <summary>
    /// Measures <c>BrowserOptions.MaxTaskDuration</c> on <paramref name="clock"/>. <c>Constraints.TimeProvider</c> does not: that
    /// is the clock of <c>LimitExecutionTime</c>, and this limit takes its own only when it is created.
    /// </summary>
    internal static Options UseTaskClock(this Options options, TimeProvider clock)
        => options
            .RemoveConstraints(static constraint => constraint is OperationDeadlineConstraint)
            .AddConstraint(() => new OperationDeadlineConstraint(clock));

    /// <summary>
    /// Gives each task a <c>MaxTaskDuration</c> that only its own work uses up, so that an endless loop ends and a slow computer
    /// ends nothing. An engine asks its clock every few statements, and each question takes a ten-thousandth of
    /// <paramref name="limit"/>, one second when it is left out. A load asks some hundred times.
    /// </summary>
    internal static BrowserOptions LimitTasksByWork(this BrowserOptions options, TimeSpan? limit = null)
    {
        options.MaxTaskDuration = limit ?? TimeSpan.FromSeconds(1);
        var step = options.MaxTaskDuration / 10_000;
        // One clock per engine: a worker gets the constraints of its page, and its work is not that of the page.
        return options.ConfigureEngine(engine => engine
            .RemoveConstraints(static constraint => constraint is OperationDeadlineConstraint)
            .AddConstraint(() => new OperationDeadlineConstraint(new WorkClock(step))));
    }

    private sealed class WorkClock(TimeSpan step) : TimeProvider
    {
        private long _ticks;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => _ticks += step.Ticks;
    }
}

/// <summary>A clock that only the test moves.</summary>
internal sealed class ManualClock : TimeProvider
{
    private long _ticks = 1;

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public override long GetTimestamp() => Interlocked.Read(ref _ticks);

    internal void Advance(TimeSpan elapsed) => Interlocked.Add(ref _ticks, elapsed.Ticks);
}
