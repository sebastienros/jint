namespace Jint.Browser.Runtime;

/// <summary>
/// What the caller of https://html.spec.whatwg.org/multipage/browsing-the-web.html#navigate asks for.
/// <see cref="Page.ReplacesEntry"/> decides from it whether the navigation adds an entry to the session history.
/// </summary>
internal enum HistoryHandling
{
    /// <summary>A new entry, unless the document has the URL already.</summary>
    Auto,

    /// <summary><see cref="Replace"/> until the document has completely loaded, and <see cref="Auto"/> from then on.</summary>
    ReplaceBeforeLoad,

    /// <summary>A new entry.</summary>
    Push,

    /// <summary>The current entry, for the new URL.</summary>
    Replace,
}
