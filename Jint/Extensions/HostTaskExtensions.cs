namespace Jint.Extensions;

internal static class HostTaskExtensions
{
    /// <summary>
    /// Why the completed <paramref name="task"/> has no result, as an <c>await</c> of it would throw it, or
    /// <see langword="null"/> when it has one. Several failures stay in their <see cref="AggregateException"/>, so that
    /// none is lost; around a single one it says nothing.
    /// </summary>
    internal static Exception? GetFailure(this Task task)
    {
        if (task.Exception is { } aggregate)
        {
            return aggregate.InnerExceptions.Count == 1 ? aggregate.InnerExceptions[0] : aggregate;
        }

        return task.IsCanceled ? new TaskCanceledException(task) : null;
    }
}
