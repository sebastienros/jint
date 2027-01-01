# The page-level protocol

Governs `DevTools/`: the page target, its domains, and what they read from the request log. The thread rule and the manifest
are in [`Jint.DevTools`](../../Jint.DevTools/AGENTS.md).

## Targets and documents

- **A target is a page, a runtime is a document.** `PageTarget` keeps what a client addresses, and the engine under it changes
  with every navigation. Read the current runtime in each command, and keep no engine.
- The frame identifier is the target identifier, so a client gets one string from both. The protocol names only the main
  frame, although child frames run scripts.
- `DocumentCreated` is the place to replace the engine and install the bindings again. `DocumentParsed` is the first moment
  with a tree: arm there what watches the document.
- **Publish `frameNavigated` at `DocumentParsed`, not when the engine is created.** Playwright's click waits for it, and would
  continue while a script still blocks the parse.
- Keep the navigation and history notices of a parse until that commit. Otherwise a client takes this frame for the next
  navigation.
- A failed parse drops its history notices and still sends the requested navigations. Input that arrived during the parse
  answers after the notices it caused.
- **Every `frameStartedLoading` needs a `frameStoppedLoading`**, or a client that waits after a click hangs. When a navigation
  ends without a document, or its load fails after the commit, `Page` reports it (`NavigationStopped`), unless a later one runs
  or waits. No lifecycle event then.
- `DOM.documentUpdated` comes after `frameNavigated`, as in Chrome.
- Make a named isolated world again for every document (`DevToolsTarget.Replace`). Puppeteer and Playwright create theirs
  once.
- Tab targets exist because Puppeteer reaches a page only through one.
- Console calls come from `DevToolsConsoleSink`, not from `IPageObserver`. It is the outermost sink of every engine, with or
  without a client.
- A command that waits uses `await`. Blocking would stop the loop that runs what it waits for.

## Domains

- What each command does, and why one is missing, is in the comments of `tools/devtools-protocol/manifest.json`. Update them
  with the command.
- A `nodeId` lives as long as its document, a `backendNodeId` as long as the page. Attachments share both.
- Send mutation events only for nodes that this attachment has been sent, as Chrome does.
- Refuse a node without a box in Chrome's wording. Do not answer zeros.
- `Input` and the `Page` members use one dispatcher, and every way to choose a file uses `Dom/Files/FileSelection`.
- An override of `Emulation` is written to the page's `EmulationState`, not to the target.
- A rule counts as used when it matched in a cascade query. Read styles only through `CssCascade`, or coverage misses the
  read.
- Offsets of `CSS` index the text that `getStyleSheetText` returns, and no other text.
- Three answers differ from Chrome: an isolated world is the document's own realm, a dialog does not block, and there are no
  screenshots.

## Requests

- `Runtime/PageNetworkRecorder` is the page's only network observer. `Page.Requests`, `Network`, `Fetch` and `Page.RouteAsync`
  read or answer through it, so all of them agree about a request.
- **Its notifications run on the transport thread, and so do the commands that answer a pause**
  (`PageTarget.RunsOffThread`). A script that a running script inserted is fetched with the page loop blocked. A pause handled
  on the loop would wait for itself. So nothing there touches an engine, a `JsValue` or a node.
- A command may join `RunsOffThread` only if it touches none of these.
- A host's route handler may block, so `PageRouter` moves it to the thread pool. If it throws, the request fails.
- Compile a client's URL pattern on the loop, with `UrlPatternMatcher.TryCompile`, and match off it. The engine's `RegExp`
  cannot run on the transport thread. The two old glob forms (`BlockedUrlGlob`, `FetchUrlGlob`) differ. Keep both.
- A navigation's request has its `loaderId` as identifier. Pass it in: the page's field still names the old document.
- The `net::ERR_*` code of a failure comes from `PageNetworkErrors.CodeOf`, which reads the type and the kind of the exception.
  Never read a code from a message: it names the URL, and a URL can hold any text.
- Captured bodies and paused bodies share one limit, `MaxCapturedResponseBytes`. Charge before you copy. A new holder of
  response bytes uses `TryReserve` too.
- While `getResponseBody` reads a paused response, `continueResponse`, `fulfillRequest` and `failRequest` are refused.
  Disable, detach and cancellation still end the pause, after the read.
- A web socket is not in the request log. It stays open, and the page would not become network idle.

## Tests

- Only the two client suites (PuppeteerSharp and Playwright) prove that a client works. The recorded handshakes hold what a
  client sends, not what it needs back.
- Set `JINT_BROWSER_CLIENTS` to run Playwright's. CI does.
