using Jint.HtmlParser;
using Jint.Browser.Dom;
using Jint.Browser.Runtime.Parsing;

namespace Jint.Browser.Runtime;

/// <summary>
/// The page's entry into a parse: hands the markup to <see cref="ParserDriver"/> and answers what it built.
/// </summary>
/// <remarks>
/// It is one method because the parse is one thing now: the driver owns the native session, script
/// scheduling, the subresource loads and the load lifecycle. What stays here is the shape a navigation
/// commits through, so that <c>Page.Navigation</c> has one call and not five.
/// </remarks>
internal static class PageDocument
{
    /// <summary>
    /// Opens <paramref name="markup"/> as <paramref name="url"/>, read the way <paramref name="contentType"/>
    /// says, and runs its scripts.
    /// </summary>
    /// <remarks>
    /// <c>beforeParse</c> runs once the empty document is the runtime's, with <c>readyState</c>
    /// <c>loading</c>, and before the parser reads a byte: where the init scripts run.
    /// </remarks>
    internal static PageLoad Load(
        PageRuntime runtime,
        string markup,
        string url,
        string contentType,
        Action<NavigationPhase>? onPhase = null, DateTimeOffset? lastModified = null, string? defaultStyle = null,
        Action<ParserDriver>? beforeParse = null)
        => ParserDriver.Load(runtime, markup, url, contentType, onPhase, lastModified, defaultStyle, beforeParse);
}

/// <summary>What one parse produced: the document, the context that owns it, and how much script ran.</summary>
internal sealed record PageLoad(Document Document, DomBrowsingContext Context, int ScriptsRun);

/// <summary>
/// How far a load has got, so that <see cref="WaitUntilState"/> can answer at three different points.
/// </summary>
/// <remarks>
/// They are three separate moments now that the parser driver owns the parse: <see cref="Committed"/> is the
/// end of the parse, with every parser-blocking and deferred classic script run;
/// <see cref="DomContentLoaded"/> follows the module scripts; and <see cref="Loaded"/> follows every
/// subresource the page fetched.
/// </remarks>
internal enum NavigationPhase
{
    /// <summary>The document exists and is the page's; the parse and its classic scripts have finished.</summary>
    Committed,

    /// <summary><c>DOMContentLoaded</c> has been dispatched.</summary>
    DomContentLoaded,

    /// <summary><c>load</c> and <c>pageshow</c> have been dispatched at the window.</summary>
    Loaded,

    /// <summary>
    /// The load ended before its time, because the page goes to another document. It comes after <see cref="Committed"/>, and
    /// none of the others follows.
    /// </summary>
    Stopped,
}
