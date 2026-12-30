namespace Jint.Browser;

/// <summary>
/// The three buttons a browser puts above the page: back, forward and reload.
/// </summary>
/// <remarks>
/// <para>
/// They are the session history <c>history.back()</c>, <c>history.forward()</c> and
/// <c>location.reload()</c> move — one history, so a page's own script and a caller here cannot disagree
/// about where it has been — and they are the same entries the protocol's
/// <c>Page.getNavigationHistory</c> and <c>Page.navigateToHistoryEntry</c> address.
/// </para>
/// <para>
/// <b>A traversal is asynchronous, which is HTML's own model.</b> These members wait for it: a step that
/// stays in one document is a <c>popstate</c> or a <c>hashchange</c> on the page's own loop, and one that
/// crosses documents is a navigation like any other, because there is no back/forward cache here.
/// </para>
/// </remarks>
public sealed partial class Page
{
    /// <summary>Goes back one entry in the session history.</summary>
    /// <param name="timeout">The ceiling on the wait for the step to commit.</param>
    /// <returns>
    /// <see langword="true"/> when a step was taken and committed, <see langword="false"/> when there was
    /// nothing to go back to, the timeout won, or the step ended without a commit, for example because another
    /// navigation took its place.
    /// </returns>
    /// <exception cref="ObjectDisposedException">The page has been closed.</exception>
    public Task<bool> GoBackAsync(TimeSpan timeout) => TraverseAsync(-1, timeout);

    /// <summary>Goes forward one entry in the session history.</summary>
    /// <param name="timeout">The ceiling on the wait for the step to commit.</param>
    /// <returns>
    /// <see langword="true"/> when a step was taken and committed, <see langword="false"/> when there was
    /// nothing to go forward to, the timeout won, or the step ended without a commit, for example because another
    /// navigation took its place.
    /// </returns>
    /// <exception cref="ObjectDisposedException">The page has been closed.</exception>
    public Task<bool> GoForwardAsync(TimeSpan timeout) => TraverseAsync(1, timeout);

    /// <summary>Loads the current URL again, replacing the document and the engine behind it.</summary>
    /// <param name="options">How far to wait and how long to allow; the defaults when omitted.</param>
    /// <returns>The response the document came from, or <see langword="null"/> for a URL that reached no network.</returns>
    /// <remarks>
    /// It is a reload rather than a navigation to the same address, which matters for a URL with a fragment:
    /// navigating to that would be a same-document fragment move, and this replaces the document. The
    /// history entry is rewritten rather than added, so a reload does not lengthen the history — which is
    /// what a browser does.
    /// </remarks>
    /// <exception cref="NavigationFailedException">There was no document to show.</exception>
    /// <exception cref="ObjectDisposedException">The page has been closed.</exception>
    public Task<PageResponse?> ReloadAsync(NavigationOptions? options = null)
    {
        ObjectDisposedException.ThrowIf(_closed, this);

        return NavigateCoreAsync(new NavigationRequest(
            Url,
            options ?? NavigationOptions.Default,
            HistoryMode.Replace,
            TraversalIndex: -1,
            Body: null,
            ContentType: null,
            Reload: true,
            Referrer: null,
            // The host is this browser's address bar: HTML's navigate and reload fire no navigate event for a
            // "browser UI" navigation, so a page can neither intercept nor cancel it.
            // https://html.spec.whatwg.org/multipage/browsing-the-web.html#reload
            BrowserUi: true));
    }

    /// <summary>Steps <paramref name="delta"/> entries through the history and waits for that step.</summary>
    private async Task<bool> TraverseAsync(int delta, TimeSpan timeout)
    {
        ObjectDisposedException.ThrowIf(_closed, this);

        var move = await _loop.PostAsync(engine => RequestMove(delta, rendererInitiated: false)).ConfigureAwait(false);
        if (move is null)
        {
            return false;
        }

        try
        {
            return await move.Task.WaitAsync(timeout, _loop.Closing).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is TimeoutException or OperationCanceledException)
        {
            return false;
        }
    }
}
