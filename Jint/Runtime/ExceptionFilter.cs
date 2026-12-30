using System.Diagnostics.CodeAnalysis;

namespace Jint.Runtime;

internal static class ExceptionFilter
{
    /// <summary>
    /// The last condition of an exception filter: keeps the exception that the filter takes, for its handler. It is always
    /// <see langword="true"/>.
    /// </summary>
    /// <remarks>
    /// The handler must read <paramref name="kept"/>, a local that is declared before the <c>try</c>, and not the variable of
    /// its <c>catch</c>. C# stores every exception there that the filter is asked about, also one that it declines. That can
    /// happen after the filter has taken one: a <c>finally</c> further in calls a function of the host, whose exception passes
    /// the filter before the clean-up of the host puts another in its place. A <c>catch</c> of a type without a filter has no
    /// such problem, and neither has a handler that does not read the exception. When the filter takes the exception that is
    /// replaced as well, <paramref name="kept"/> is that one: the filter cannot tell the two apart.
    /// </remarks>
    internal static bool Keep(Exception exception, [NotNull] ref Exception? kept)
    {
        kept = exception;
        return true;
    }
}
