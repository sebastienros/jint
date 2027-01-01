#if NET8_0_OR_GREATER
using System.Diagnostics.CodeAnalysis;
using Jint.Runtime;
using Jint.WebApi.DomException;

namespace Jint.WebApi;

/// <summary>
/// The errors the web APIs raise at the script that called them.
/// </summary>
internal static class WebApiErrors
{
    /// <summary>
    /// https://webidl.spec.whatwg.org/#quotaexceedederror, with the ceiling and the count the refused
    /// operation would have reached — the same shape the timer queue and the socket ceiling already refuse
    /// with, so <c>e.constructor === QuotaExceededError</c> and <c>e.quota</c> answer as a script expects.
    /// </summary>
    [DoesNotReturn]
    internal static void ThrowQuotaExceededError(Engine engine, Realm realm, string message, double? quota = null, double? requested = null)
    {
        var exception = realm.Intrinsics.QuotaExceededError.CreateException(message, quota, requested);
        Throw.JavaScriptException(engine, exception);
    }

    /// <summary>
    /// A <c>DOMException</c> of the named kind (https://webidl.spec.whatwg.org/#dfn-error-names-table).
    /// </summary>
    /// <remarks>
    /// <paramref name="cause"/> rides the error value for the host, which reads it with
    /// <c>JintException.TryGetClrException</c>; script cannot see it.
    /// </remarks>
    [DoesNotReturn]
    internal static void ThrowDomException(Engine engine, Realm realm, string name, string message, Exception? cause = null)
    {
        var exception = realm.Intrinsics.DomException.CreateException(name, message);
        if (cause is not null)
        {
            exception.SetClrException(cause);
        }

        Throw.JavaScriptException(engine, exception);
    }
}
#endif
