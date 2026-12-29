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
}
