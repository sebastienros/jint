# The page runtime

Governs `Page*.cs`, `Runtime/`, `Layout/` and `Workers/`. The thread rule is in [the package file](../AGENTS.md), the
parser driver in [Parsing](Parsing/AGENTS.md), the box model in [box-model.md](../Layout/box-model.md).

## The page loop

- **A public `Page` member that touches the engine or the DOM posts a request**: `_loop.PostAsync(engine => …)`. Convert
  the result inside it. A member that reads what the loop has published, such as `Url`, needs none.
- `PostAsync` writes the request first and then wakes the loop with an empty engine task. Without that a request waits for
  `PumpIdle`.
- After a close, a request fails with `ObjectDisposedException`. Only a navigation turns it into
  `OperationCanceledException`, which `NavigateAsync` documents.
- Teardown runs in the loop's shutdown, not as a request. A request would wait for the work that the close must end.
- `WaitForIdleAsync` waits inside one request, because a probe from outside is work itself. A close ends the wait.
- Every other wait looks from outside. One that reads the document uses one `PostReentrantAsync` per look. Holding the loop
  would stop the navigation you wait for. A caller's predicate runs off the loop, on the copied value.

## Budgets

- **A turn is one mailbox request, one engine task with its microtasks, or one inline script.** `PageBudget` gives each
  `MaxTaskDuration` and `MemoryLimit`. The engine's own limits start again at every entry, so they do not bound a turn
  ([why](../../Jint/Constraints/AGENTS.md#bounding-a-host-driven-sequence)).
- **Post a request that pumps with `bracketed: false`.** The engine brackets each task. A bracket around the wait would
  charge all of them to one budget.
- A request that exceeds its budget fails for its caller. A page's task becomes a `BudgetExceeded` page error, and the page
  goes on.
- A nested script gets its own time and gives the outer turn its full time back. Memory does not start again, and neither
  do the statement limits while script runs: `document.write` would renew the limits of its caller.
- **The tasks that run at the end of an entry share one `MaxTaskDuration` for the whole turn**, in real time. Each has its own
  budget, so nothing else ends a chain that queues itself. The drain stops after a task, never before its
  first one, and the loop runs the rest.
- `ReplaceEngine` ends the turn on the old engine and starts one on the new.
- Microtasks have their own lane, so that a queued command cannot separate a task from them. Pump with `ProcessTask`, one
  task at a time, so that a busy page cannot hide a close.
- Keep the two counts of `MaxDomNodes` apart: the nodes of the parsed document, and the wrappers of one engine. With one
  count, script could not walk a document of the allowed size.
- A worker gets the parent's constraints, but not its web API limits. Name a new limit in `ThreadPerWorkerProvider` too.
- A shared worker belongs to the `BrowserContext` and can outlive the document that started it. Build its engine without
  that document's cancellation, and keep the host's cancellation and the budgets.

## The window

- **An operation that needs its page is a `WindowInstaller.Operation`, not a `Method` of the shape.** A page calls
  `alert()` without a receiver, so a `Method` has no engine to ask and throws, although `window.alert()` works. Test both
  forms.
- Named access (`<div id=x>` as `x`) sits below `Window.prototype`, so only a name that nothing else owns asks the
  document. Do not answer it from the global: every global read would pay. The object lists none of its names and refuses
  every define and delete, as Web IDL says. No prototype on the window's chain can be replaced, so no lookup there runs script.
- `event` and `customElements` are own properties of the global. `document` and `location` cannot be replaced, and
  assigning `location` navigates.
- Do not add a property to a shaped prototype. It loses its shape and its caches. Own properties are right for a single
  object such as `Location`.

## Pages that reach each other

- Popups and shared workers cross only with serialized messages, origin facts, URLs, encoded bytes and port endpoints. No
  `JsValue`, node or callback crosses.
- Read another page's name, opener and closed state from its `BrowsingContextHandle`, not from its runtime.
- Reserve the handle before the page exists, so that two opens with one name get one page.

## Geometry

- `Layout/FlatLayout` answers every box, hit test and mouse position. Compute no box elsewhere: a client reads a box,
  clicks its centre and asks what it hit.
- An element without a box gives script zeros and no rectangles, and the protocol an error (`-32000`). A client would read
  zeros as a real box.
- What makes a stored measurement invalid is in [layout-invalidation.md](../../docs/design/layout-invalidation.md).

## Navigation

- The fetch runs off the loop (`DocumentFetch`), because the new engine does not exist yet. `beforeunload` fires before the
  fetch, in a request of its own.
- The commit is one request, in this order: `pagehide`, `unload`, cancel the old document's token, `ReplaceEngine`, parse.
- That token ends the old document's requests. `BrowserEngineFactory` registers it as a `CancellationConstraint`.
- **Every caller of `SendForStreamAsync` reports the final response and the bytes itself**
  (`FetchObservation.FinalResponse`). Otherwise the request log and `Network` show a request that never ends.
- The page runs the `UrlFilter` for the first hop and the transport for each redirect.
- A subresource (`SubresourceFetch`) uses the credentials mode `same-origin`, and an error status is a failure, except for a
  frame's document. A navigation uses `include` and shows the error document.
- A 204, a 205 or a download leaves the page as it is (`NavigationFailedException.KeepsDocument`): `NavigateAsync`,
  `ReloadAsync` and `SubmitFormAsync` throw, and a wait for a navigation ends with `false`. After a script or an input call
  (`NavigateByInputAsync`) nobody hears the exception, so a download is a page error there, and a 204 is not.
- One navigation runs at a time, in the order in which they were asked for. `TakePlace` gives one its place before it goes
  through the pool, where the order is lost. If one that a script started fails, it becomes a page error, or rejects the
  promise when the Navigation API started it.
- **The last navigation wins.** `Page.Start` gives up those that have not committed (`_ongoingNavigation`), that of the host and
  of another page too, and stops a document that still loads. Two navigations of the host wait for each other. An input call
  whose navigation was given up does not fail.
- Whatever a host waits for must also end when a load stops: that load reports `NavigationPhase.Stopped` and nothing after it.
- **A move to a fragment is done at once when the request came from the engine the page shows**: `popstate` fires before the
  call returns, `hashchange` is a task, and `WaitForNavigationAsync` ends after it. Do not ask `_load` or the navigation gate
  instead: both look busy while a document's own scripts run.
- `Load` waits for the commit request itself, so that the page's state is published before `NavigateAsync` returns.
- The client, filter, cookies and storage belong to the context (`PageNetwork`), for documents, subresources, `fetch`,
  `XMLHttpRequest` and workers alike.
- **A move through the history belongs to the page, not to the document it was asked of.** `Commit` hands a move that has not
  started to the new engine (`_moves`), and `GoBackAsync` answers for its own move only.
- History entries that share a document id move without a load. Others load again. Leaving the first `about:blank`
  replaces it.
- **`Page.ReplacesEntry` alone decides whether a script's navigation adds an entry or replaces one.** A caller passes the
  `HistoryHandling` that its section of the standard names: `ReplaceBeforeLoad` for `Location` and a form, `Auto` for a link.
- `PageRuntime.DocumentUrl` is the URL. A script's request resolves against its own realm's base URL.

## Emulation

- `PageMediaEnvironment` is the only media input, and `EmulationState.SetViewport` the only way to change the viewport.
- Overrides belong to the page and outlive its document. Time zone, locale and the script switch act from the next document
  on.
- `Page.EmulateMediaAsync` merges. The protocol's command replaces.
- `matchMedia` and style sheets read the same values with different grammars. Do not replace one evaluator with the other.

## The observer

- A page has one `IPageObserver`, the protocol layer. Set it on the loop.
- `DocumentCreated` comes after the window is installed and before the parse. Init scripts run right after it, in the empty
  document, and not in child frames.
- Notify the observer before you complete the caller's phase signal.
