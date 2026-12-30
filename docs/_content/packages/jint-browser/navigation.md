---
title: "Navigation"
description: "Open pages, and choose what to wait for."
---
```csharp
var response = await page.NavigateAsync(
    "https://example.org/",
    new NavigationOptions
    {
        WaitUntil = WaitUntilState.DomContentLoaded,
        Timeout = TimeSpan.FromSeconds(20),
    });
```

`WaitUntil` can be:

- `Commit`: the response is committed as the new document.
- `DomContentLoaded`: parsing completed and `DOMContentLoaded` fired.
- `Load`: the window `load` event fired. This is the default.

The timeout covers fetching, parsing, and waiting. When it is over, a document that still loads stops, and the page stays usable. A call that has returned by then, with `Commit` or `DomContentLoaded`, gets an entry in `Page.Errors` instead of an exception. `SetContentAsync` and a navigation that a script starts have the default of 30 seconds. On a page that a protocol client can drive, only the calls of your own that wait for `Load` have this limit. `NavigationFailedException` means no usable document was produced, such as a refused URL, transport failure, unsupported content type, or timeout. HTTP error statuses are not navigation failures: a `404` or `500` body is still loaded and returned as a `PageResponse`.

A `204`, a `205` or a download (`Content-Disposition: attachment`) has no document, so the page keeps the one it shows, with its URL and history, and `NavigateAsync` throws `NavigationFailedException`. `SubmitFormAsync` and `ReloadAsync` throw too. When a script, `ClickAsync` or `PressAsync` started that navigation, `WaitForNavigationAsync` returns `false`, `ClickAsync` still returns `true`, and `Page.Errors` names a download but not a `204`.

`PageResponse` exposes the final URL, status, status text, headers, redirect state, and `Ok`.

`BrowserContextOptions.BaseUrl` names a server once for every page of a context: a relative address passed to
`NavigateAsync` or `WaitForUrlAsync(string)` resolves against it with the URL standard's rules, so
`NavigateAsync("/admin")` keeps its host. It is the host's address bar only; links, forms and `location`
writes resolve against the document, and an absolute address is used as given.

```csharp
var context = await browser.NewContextAsync(new BrowserContextOptions { BaseUrl = "http://127.0.0.1:5000" });
var page = await context.NewPageAsync();
await page.NavigateAsync("/login");
```

## Script-triggered navigation

Arm the wait before triggering a navigation that does not return its own task:

```csharp
var navigated = page.WaitForNavigationAsync(TimeSpan.FromSeconds(10));
await page.EvaluateAsync("location.href = '/next'");
await navigated;
```

`ClickAsync`, `PressAsync`, and `SubmitFormAsync` capture and await navigation they directly cause.

### When a page navigates while it loads

A script, a link or a form can take a page to another document before the first one has loaded. As in a browser, the first one
stops loading at the next request it waits for:

- Its open requests are cancelled, also those of `fetch()` and `XMLHttpRequest`, and its scripts hear nothing of them. `Page.Requests` shows them as failed. Scripts and timers go on until the next document commits.
- `document.readyState` becomes `complete`, but neither `DOMContentLoaded` nor `load` fires.
- `NavigateAsync` returns the response of the first document, without an exception, and the page shows that incomplete document. To get the next one, wait with `WaitForUrlAsync`.
- `Page.Errors` gets no entry for it.

A `mailto:` or `tel:` URL, a download and a move to a fragment give the page no other document, so the load goes on. If the next document does not come, the first one stays, incomplete.

The last navigation wins. A script that sets `location` twice loads one document and gets one history entry. The same goes for
a popup that gets a second URL before the first has arrived. `NavigateAsync` and `SubmitFormAsync` throw
`OperationCanceledException` when a script starts another navigation before the document of the call has committed. `ClickAsync`,
`PressAsync` and the other inputs return as usual, because the input has happened.

### JavaScript URLs and frames

JavaScript URLs run their percent-decoded source in the active document. Canceling a link's click prevents
that execution. A non-string result leaves the document and URL unchanged; a string result replaces the
document as HTML at the existing URL, without fetching or adding a history entry. Scripting policy and
cross-page origin checks still apply.

Same-origin child windows support `location.assign()`, `location.replace()`, `location.reload()` and
`location.href` assignment through the existing frame loader. The iframe's `src` attribute and the parent
document are unchanged. Child session history and stable WindowProxy identity across navigation remain
unsupported; keep the iframe element and read its current `contentWindow` after loading.

An iframe shows an empty `about:blank` document until the document of its `src` arrives, as in a browser.
That document then comes with a window of its own, so what a script stored on the first `contentWindow` is
gone.

An iframe whose document cannot be fetched or shown still fires `load`, as in a browser. Its
`contentDocument` is null, and `Page.Errors` says what failed. An error status such as 404 is not a
failure: the frame shows the document the server sent with it.

A frame does not load a `javascript:`, `mailto:` or `tel:` URL, and `Page.Errors` names it. A new frame then
shows an empty `about:blank` document and fires `load`; one that has a document keeps it.

A frame whose request is answered with a `204`, a `205` or a download keeps its document and fires no `load`.

A `frame` of a `frameset` loads the document of its `src` in the same way. Each one counts for
`BrowserOptions.MaxFrameDocuments`.

The `name` attribute gives a frame its name when the frame enters the document. After that only
`window.name` in the frame changes the name by which the page finds its window. A frame that got no
document, because `MaxFrameDocuments` was reached, has no window: the name in its attribute finds the element.

## History

```csharp
await page.GoBackAsync(TimeSpan.FromSeconds(10));
await page.GoForwardAsync(TimeSpan.FromSeconds(10));
await page.ReloadAsync();
```

Fragment changes and `pushState` retain the engine and document. A fragment change fires `popstate` at once and then `hashchange`; `pushState` fires neither. Cross-document traversal creates a new engine; there is no back/forward cache. `ReloadAsync` replaces the current document without adding a history entry.

A navigation that a script starts adds an entry, except in these cases, where it replaces the current one as in a browser:

- The document has the URL already. That is also so for a form that posts to its own URL.
- The document has not finished loading, `load` and `pageshow` listeners included, and the script uses `location` or submits a form. A `location` change adds an entry nevertheless when a user pressed a mouse button or a key, or tapped, in the last five seconds. A link adds an entry at this time too.
