namespace Jint.Browser.Runtime;

/// <summary>
/// What one watcher of a page is told, in the order a page does it.
/// </summary>
/// <remarks>
/// <para>
/// The seam the protocol layer hangs off, and the only one: a <c>Page</c> target is a
/// <c>Jint.DevTools.DevToolsTarget</c> that implements this, and everything a client is told about a page —
/// the frame it navigated, the document that committed, the lifecycle it reached, the dialog it opened — is
/// one of these calls turned into an event. One observer per page, because a page has one target.
/// </para>
/// <para>
/// <b>The members that carry a <see cref="PageRuntime"/> or a <see cref="DialogEventArgs"/> run on the page
/// loop thread</b>, and <see cref="DocumentCreated"/> runs with the engine of the document that is about to
/// be parsed: that is what makes it the place to replace a target's engine, re-install its bindings, and run
/// the scripts a client asked to be evaluated on every new document. Nothing here may block — the loop it is
/// on is what would have to run whatever it waited for. <see cref="NavigationRequested"/> runs on the loop
/// inside the script or input action that requested it, <see cref="NavigationStarted"/> runs on whichever
/// thread started the navigation, <see cref="NetworkIdle"/> on the page's own quiet-period timer, and
/// <see cref="Closed"/> on whichever thread closed the page; none carries anything that belongs to an
/// engine.
/// </para>
/// <para>
/// <b>A <c>loaderId</c> names one committed document</b> and every signal of that document carries it. It is
/// minted when a navigation starts, so <see cref="NavigationStarted"/> and the <see cref="Phase"/> calls that
/// follow it agree; a same-document move keeps the one the document already had.
/// </para>
/// </remarks>
internal interface IPageObserver
{
    /// <summary>A renderer-initiated navigation has been requested, before it is started.</summary>
    /// <param name="url">Where the page was asked to go, resolved against the current document.</param>
    /// <param name="reason">What in the document requested the navigation.</param>
    /// <remarks>Runs on the page loop inside the script or input action that requested it.</remarks>
    void NavigationRequested(string url, PageNavigationReason reason)
    {
    }

    /// <summary>A navigation has been asked for, before anything has been fetched.</summary>
    /// <param name="url">Where the page is going, resolved against the current document.</param>
    /// <param name="loaderId">The identifier the document this produces will carry.</param>
    /// <remarks>
    /// Runs on the loop, and on another thread when the page has no engine yet. Not called for a navigation that a later one of the
    /// same script replaced.
    /// </remarks>
    void NavigationStarted(string url, string loaderId)
    {
    }

    /// <summary>
    /// A navigation ended without <see cref="NavigationPhase.Loaded"/> or <see cref="NavigationPhase.Stopped"/>, and the page loads
    /// nothing else: a <c>204</c>, a download, a refused URL, a <c>beforeunload</c> that cancelled it, a failed connection, a limit
    /// or an XML error that ended the load after the commit. Not called when a later navigation took its place.
    /// </summary>
    /// <param name="loaderId">The identifier that <see cref="NavigationStarted"/> gave.</param>
    /// <remarks>Runs off the loop.</remarks>
    void NavigationStopped(string loaderId)
    {
    }

    /// <summary>
    /// The engine of the next document exists, its window is installed, and nothing of the document has been
    /// parsed yet.
    /// </summary>
    /// <param name="runtime">The page runtime of the new engine.</param>
    /// <param name="loaderId">The identifier this document carries.</param>
    void DocumentCreated(PageRuntime runtime, string loaderId)
    {
    }

    /// <summary>
    /// The document exists and is parsed, and this is the runtime it belongs to.
    /// </summary>
    /// <param name="runtime">The page runtime of the parsed document.</param>
    /// <param name="loaderId">The identifier this document carries.</param>
    /// <remarks>
    /// <para>
    /// Raised immediately before <see cref="Phase"/> with <see cref="NavigationPhase.Committed"/>, which is
    /// the same moment: what it adds is the runtime, which <see cref="Phase"/> cannot carry because the other
    /// two phases are reported after a document may already have navigated away.
    /// </para>
    /// <para>
    /// This is the first point at which a watcher can look at the tree, so it is where anything that observes
    /// a document arms itself. The alternative is to remember the runtime from
    /// <see cref="DocumentCreated"/> — which fires before the parse, when there is nothing to observe — and
    /// then act on a phase; that is two steps and one field for one event, and the field is a second answer
    /// to "which document is showing" that can disagree with the page's.
    /// </para>
    /// <para>Runs on the page loop thread, with the parsed document's engine.</para>
    /// </remarks>
    void DocumentParsed(PageRuntime runtime, string loaderId)
    {
    }

    /// <summary>The document load left the parser, including when it failed before committing.</summary>
    /// <remarks>Runs on the page loop, in the load's cleanup path; it does not imply success.</remarks>
    void DocumentLoadFinished()
    {
    }

    /// <summary>The load reached one of its points, or was stopped.</summary>
    /// <param name="phase">How far it got.</param>
    /// <param name="loaderId">The document that reached it.</param>
    void Phase(NavigationPhase phase, string loaderId)
    {
    }

    /// <summary>A navigation that kept the document moved the page's URL.</summary>
    /// <param name="url">Where the page now says it is.</param>
    /// <param name="loaderId">The document, which is the one that was already showing.</param>
    /// <remarks><c>pushState</c>, <c>replaceState</c>, a fragment navigation and a same-document traversal.</remarks>
    void SameDocumentNavigated(string url, string loaderId)
    {
    }

    /// <summary>The document's title is what a client should now be told it is.</summary>
    /// <param name="title">The title.</param>
    void TitleChanged(string title)
    {
    }

    /// <summary>The page is calling <c>alert</c>, <c>confirm</c> or <c>prompt</c>, and nobody has answered.</summary>
    /// <param name="dialog">What it asked. A watcher may answer it by setting the event's own members.</param>
    /// <remarks>
    /// <para>
    /// Runs inside the script that opened the dialog. <b>The dialog does not wait</b>: the page has no thread
    /// to block, because the thread a client's answer would be delivered on is this one. So a watcher answers
    /// from a decision it already holds rather than from one it goes and asks for.
    /// </para>
    /// <para>
    /// <b>The host's own handler runs after this and wins.</b> <see cref="Page.DialogOpened"/> is the
    /// embedder's, and an embedder that attached one owns the answer; a watcher's decision is the default the
    /// handler starts from.
    /// </para>
    /// </remarks>
    void DialogOpening(DialogEventArgs dialog)
    {
    }

    /// <summary>The dialog is settled, and this is what the page is about to be told.</summary>
    /// <param name="dialog">What it asked and what was decided.</param>
    void DialogClosed(DialogEventArgs dialog)
    {
    }

    /// <summary>The page's network has been quiet since the document loaded.</summary>
    /// <param name="loaderId">The document whose load this belongs to.</param>
    /// <remarks>Runs on the page's own timer rather than on the loop: a page with nothing scheduled never
    /// turns its loop and would never notice the quiet.</remarks>
    void NetworkIdle(string loaderId)
    {
    }

    /// <summary>A task of the page's loop ran out of its budget and was stopped; the page goes on.</summary>
    /// <param name="exception">What the budget threw: a <see cref="TimeoutException"/> or a memory-limit failure.</param>
    /// <remarks>
    /// Runs on the page loop, after the stopped turn has closed and before another opens, so the page's
    /// <see cref="PageBudget.Turn"/> still names the turn that stopped. Nothing of the task survives it: a
    /// reaction its checkpoint would have run is gone, which is why a protocol command waiting on one is
    /// answered here rather than left waiting.
    /// </remarks>
    void TaskStopped(Exception exception)
    {
    }

    /// <summary>The page has been closed, and nothing else will arrive.</summary>
    /// <remarks>Runs on whichever thread closed the page, after its loop has stopped.</remarks>
    void Closed()
    {
    }
}

/// <summary>What in a document requested a navigation.</summary>
internal enum PageNavigationReason
{
    ScriptInitiated,
    AnchorClick,
    FormSubmissionGet,
    FormSubmissionPost,
    Reload,
}
