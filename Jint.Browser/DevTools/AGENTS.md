# Agent instructions: the page-level protocol

> **Read this when:** You are touching `Jint.Browser/DevTools/` — a page target, a page-level domain (`Page`, `DOM`,
> `Network`, `Fetch`, `Input`, `Emulation`, `Accessibility`, `Jint`), or the request log the protocol reads.
>
> This is one of the co-located instruction files indexed from the repository-root [`AGENTS.md`](../../AGENTS.md).
> Read that first, then [`Jint.DevTools/AGENTS.md`](../../Jint.DevTools/AGENTS.md) for the thread rule and the
> manifest, and [`Jint.Browser/AGENTS.md`](../AGENTS.md) for the package's principle. Nothing below is repeated in
> any of them.

### The protocol layer

`DevTools/` is what makes a page drivable by Puppeteer, Playwright and their .NET ports. The public surface
is one method — `DevToolsServerExtensions.AddBrowser(server, browser)`. Read
[`Jint.DevTools/AGENTS.md`](../../Jint.DevTools/AGENTS.md) first: the thread rule, the mailbox, the
target/runtime split and the manifest are there and none of it is repeated here.

- **A target is a page and a runtime is a document.** `PageTarget : DevToolsTarget` holds what a client keeps
  addressing — the identifier, the frame it names, the bindings, the emulation, and (through the page's own
  store) the new-document scripts —
  and the engine under it is replaced on every navigation. The frame identifier **is** the target
  identifier: there is one scripted frame per page, and a client matching the frame it navigated against the
  context it evaluates in gets one string from both.
- **`IPageObserver` is the only seam, and a page has exactly one observer.** Every event a client hears is
  one of its calls turned into a protocol event. `DocumentCreated` runs after the window installer and
  before the parse, on the loop, which is what makes it the place to replace the engine and re-install the
  bindings. `addScriptToEvaluateOnNewDocument` writes the **page's** store, the one `Page.AddInitScriptAsync`
  writes, and the page runs it — with no client attached too — once the empty document exists, before the parser. `DocumentParsed` is the commit, with the runtime: it is the first moment
  there is a tree, so it is where anything that watches a document arms itself, and why the mutation bridge
  needs no field remembering an engine from before the parse.
- **Frame commit is not engine creation.** Publish `lifecycleEvent(init)` and `frameNavigated` at
  `DocumentParsed`, before fulfilling the host's commit signal. Publishing the frame before the parse
  releases Playwright's click barrier while a parser-blocking script can still hide the success DOM.
  Context replacement still happens at `DocumentCreated`, the new-document scripts just after it. Buffer navigation and
  history notices raised during that parse until after its frame commit, or that commit consumes the next
  navigation or masks its URL. Chromium can commit a streaming document earlier; Jint's commit is the
  parsed-document boundary, not a promise to await unrelated later redirects or asynchronous scripts.
  Input delivered during the parse must await publication of notices it creates before replying, without
  blocking the loop. A failed parse discards its history notices, still publishes queued cross-document
  requests, and fails waiting input replies; none may leak into the next document's commit.
- **The console is the one event that does not cross `IPageObserver`.** `Runtime.consoleAPICalled` comes
  from `Jint.DevTools`' own `DevToolsConsoleSink`, which a `TargetRuntime` binds to — so
  `BrowserEngineFactory` installs it, outermost and last, on every document's engine whether or not a
  client is attached (#4589). Unbound it only forwards and asks for no stack trace. `ConsoleSinkDecorator`
  and `EngineConfiguration` run before it and are wrapped; a host that replaces `Options.WebApi.Console.Sink`
  after the engine is built has a page whose console no client hears.
- **Every command runs on the page loop**, so it may touch the DOM directly — and one that waits
  (`Page.navigate`) waits by `await`ing, never by blocking: the loop it is on runs the commit it waits for.
- **`DOM` and `Input` are where a client stops evaluating and starts driving.** A node reaches a client as a
  `RemoteObject` the `DomRemoteObjectDescriber` named — `subtype: "node"`, the interface, `div#id.cls` — and
  that subtype is what makes a client library build an *element* handle out of it. `DomNodeTracker` holds the
  two identifiers: a `nodeId` per document, thrown away at the engine swap and announced with
  `documentUpdated` on every commit — after `Page.frameNavigated`, Chrome's order, which chromedp's frame
  bookkeeping needs —
  and a `backendNodeId` per node for the page's life, keyed in a `ConditionalWeakTable`. Both are shared by
  every attachment, the way the remote-object table is; what is **not** shared is which nodes an attachment
  has been *sent*, and that is what decides which mutation events reach it — Chrome's own rule, and the
  reason a client that never called `getDocument` hears nothing. The records are native mutation records, delivered on
  the engine's queue at the same checkpoint a page's own `MutationObserver` fires. Every box is the flat
  model's ([`Runtime/AGENTS.md`](../Runtime/AGENTS.md)), and a node with no box is refused in Chrome's wording
  rather than answered with zeros. `performSearch` is Chrome's three arms in Chrome's order — a selector,
  an XPath expression (the same evaluator `document.evaluate` answers from), then a text substring — and a
  query that is none of them contributes nothing rather than failing, because a search box is typed into
  one character at a time. `Input` is `dispatchMouseEvent`, `dispatchKeyEvent`, `insertText` and an
  `imeSetComposition` that is accepted and changes nothing; touch, drag and the synthesized gestures are
  honestly `-32601`, and the public `Page.ClickAsync`/`TypeAsync`/`PressAsync` reach the same dispatcher
  rather than a second one. **`DOM.setFileInputFiles` is the file chooser there is none of**: clicking an
  `<input type=file>` only records that a page asked for a picker, so this command, `Page.SetInputFilesAsync`
  and the Playwright adapter all run one algorithm, `Dom/Files/FileSelection`. It reads the host paths on the
  loop before it changes anything — a `File` here is memory the engine owns, not a handle, so a failed read
  leaves the previous selection standing and is `-32000` naming the path rather than an empty selection. The keyboard's own rules are
  one character at a time. `Input` is `dispatchMouseEvent`, `dispatchKeyEvent`, `dispatchTouchEvent`,
  `insertText` and an `imeSetComposition` that is accepted and changes nothing; drag and the synthesized
  gestures are honestly `-32601`, and the public `Page.ClickAsync`/`TypeAsync`/`PressAsync`/`TapAsync` reach
  the same dispatcher rather than a second one. A touch is delivered whether or not
  `Emulation.setTouchEmulationEnabled` was sent — that command decides what a page *detects* — and the
  gesture's own rules are [`../Events/AGENTS.md`](../Events/AGENTS.md#touch-a-gesture-outlives-the-command). The keyboard's own rules are
  [above](../Events/AGENTS.md#the-keyboard-and-the-editor-under-it).
- **A named isolated world is made again over every document.** Chrome does that, and Puppeteer and
  Playwright each create one utility world when they attach and then use it for the life of the page — so a
  world that ended with the first document leaves `$`, `$$` and `waitForSelector` waiting for a context that
  never arrives. `DevToolsTarget.Replace` re-mints it under the same name with a fresh identifier, after the
  default context is announced.
- **Tab targets exist because Puppeteer requires them.** Its browser-level `setAutoAttach` filter excludes
  `page`; it reaches a page by sending `setAutoAttach` again on the tab's session. `TabTarget` answers about
  the page's engine rather than one of its own. Found by driving the client, not by reading the protocol.
- **The `Jint` domain is ours, and it is described rather than invented.**
  `tools/devtools-protocol/jint_protocol.json` sits beside the vendored Chrome files in the same format, so
  `Jint.getMarkdown`, `Jint.getText` and `Jint.getAccessibilitySnapshot` are generated like any other
  command. They are what the screenshot refusal names, and `JintDomainTests` closes that loop by following
  the refusal to a command that answers.
- **Three divergences, each stated where it is made.** An isolated world is an alias for the document's own
  realm; a dialog does not block the page, so `handleJavaScriptDialog` sets the standing decision the next
  one reads; and `captureScreenshot` / `printToPDF` answer `-32000` with a sentence naming the text and
  markdown alternatives, because this browser renders no pixels.
- **`Network` and `Fetch` read the page's own request log; they are never a second observer.**
  `Runtime/PageNetworkRecorder` is the engine's `FetchObserver` and already sees the document, every
  subresource, every `fetch` and `XMLHttpRequest` and a worker's module loads, so `Page.Requests` and the
  protocol say the same thing about the same request and the two domains share identifiers. **The
  notifications and the interception run on the transport thread, not the page loop**, and
  [`Runtime/AGENTS.md`](../Runtime/AGENTS.md#the-request-log-is-the-protocols-seam-too) argues why moving them
  would deadlock the one fetch a page cannot pump through. **The three commands that release a pause run
  there too**, which is what makes "a pause never blocks the loop's answer" unconditional rather than true
  with one exception: `PageTarget.RunsOffThread` names `Fetch.continueRequest`, `failRequest`,
  `fulfillRequest` and `continueResponse` — they look one entry up and complete a promise, touching no
  engine, no `JsValue` and no node, which is the bar
  [`Jint.DevTools/AGENTS.md`](../../Jint.DevTools/AGENTS.md#the-thread-rule) sets — so a `<script src>` a
  running script inserted, fetched with the loop *blocked* rather than pumping, is released while it
  blocks. **`continueResponse` is on that list for a reason no weaker than the other three's**: the loop is
  blocked on the *whole* fetch (`ParserDriver`'s `fetch.GetAwaiter().GetResult()`), from the request stage
  through the body read, so a response-stage pause holds it exactly as a request-stage pause does. `Fetch.enable` and `disable` are deliberately not named: they are the domain's
  own state, not a request's. The document's request carries the `loaderId` as its `requestId`, which is how
  every client tells a navigation apart.
- **What is accepted and not effective says so, in place.** `Audits.enable` and `Inspector.enable` (chromedp's) are answered because a refusal fails an ordinary
  connection. **Authentication is here**:
  `handleAuthRequests` turns it on, a `401` carrying a `WWW-Authenticate` pauses as `Fetch.authRequired`, and
  `continueWithAuth` answers it over `FetchObserver.OnAuthRequiredAsync`. Only `Basic` can be answered, every
  other scheme is still *reported* — being asked is how a client tells "unsupported" from "never challenged" —
  and `ProvideCredentials` for one of those is refused with an error naming the scheme rather than accepted
  and dropped. A `407` is a proxy's and is not reported, the proxy belonging to the context's `HttpClient`, so
  `source` is always `Server`. The `Fetch` **response stage** is here: a
  pattern asking for `requestStage: "Response"` pauses with the response's status and headers, and
  `continueResponse`, `fulfillRequest` and `failRequest` answer one — a default pattern still pauses the
  request stage only, that being the protocol's own default, and pausing both would double every pause a
  recorded client expects. **`Fetch.getResponseBody` is here**, over the engine's
  `FetchResponseInterceptionContext`: it is the only thing that ever buffers a paused body, so a pattern that
  pauses responses copies nothing until a client asks, and what it reads is **replayed ahead of the unread
  remainder** — the page receives every original byte exactly once whether the read succeeded, was refused or
  never happened. Both the bytes and the base64 reply are charged to the page's one reservation ledger
  (`PageNetworkRecorder.TryReserve`, bounded by `BrowserOptions.MaxCapturedResponseBytes` and shared with the
  `Network` captures, which it evicts and is never evicted by), and the reply's lease is held until the
  transport has actually written it — `IDevToolsConnection.SendTrackedAsync` reached through
  `CommandContext.HoldUntilReplyWritten`, which is what stops repeated commands queueing unboundedly many
  encoded copies behind a slow socket. A body the ledger refuses is `-32000` and **not** a resolved pause. **A
  read and a terminal decision are serialised per pause**: a `continueResponse`/`fulfillRequest`/`failRequest`
  arriving mid-read is refused with an explicit invalid-state error, while detach, disable and the fetch's own
  cancellation always end the pause and are merely deferred for as long as the read lasts — swapping the
  response's content out from under a read in flight is the one thing the replay cannot survive.
  **`IO` and `takeResponseBodyAsStream` stay absent**: a stream handle is a second lifetime to bound for a
  shape no recorded client sends, and that domain's mainstream producers are `Page.printToPDF` and `Tracing`,
  neither of which exists here. Still absent with a reason: `eventSourceMessageReceived` (a stream is
  observed as bytes rather than as the events they decode into, so its requests are in the log as
  `ResourceType: EventSource` and its messages are nowhere), and the three `webSocketFrame*` events (the
  engine's socket observer is told about the two handshakes and the close, and a frame never reaches it).
  **The other four WebSocket events are here**, over that observer, and a socket is deliberately *not* in
  the request log: it stays open for as long as the page wants it, so an entry would leave a request
  outstanding for that whole time and `networkIdle` would never fire. Its identifier is `ws-`-prefixed for
  the same reason — a client must not be able to ask `getResponseBody` of a socket.
  **`Network`'s timing document is no longer among them, and the shape of the answer is the point**: the
  transport measures the one interval it can see exactly — the hop going out and its headers coming back —
  so `requestTime` and `receiveHeaders*` are real and every phase behind the host's own `HttpClient` (proxy,
  DNS, connect, TLS, worker, push) is `-1`, the protocol's own value for a phase that did not happen here,
  rather than the zero that would read as one which happened instantly. **`Emulation` is no longer among any
  of it either**: every command of that domain is either effective or an accepted no-op whose summary says
  what there is none of.
- **`Accessibility` publishes the tree `Accessibility/` computes**, in Chrome's `AXNode` shape with the `DOM`
  domain's `backendNodeId` on every node — which is what makes a node a client found by role one it can then
  measure and click. It is computed per request and never maintained, which is why `loadComplete` and
  `nodesUpdated` are not emitted: an event stream would promise that the answer is being watched.
- **`Security` and `Overlay` answer what a front end sends while attaching and nothing more.** `Overlay`
  would draw on a surface that does not exist; `Security` has no certificate decision to report, the
  transport being the host's own `HttpClient`.
- **`CSS` is two reads and a coverage run, and every editing command is still `-32601`.**
  `getComputedStyleForNode` and `getInlineStylesForNode` read the shared native cascade and authored inline declarations;
  `startRuleUsageTracking`, `takeCoverageDelta` and `stopRuleUsageTracking` — with `styleSheetAdded` and
  `getStyleSheetText`, which are the rest of what a coverage client sends — are
  `page.coverage.startCSSCoverage()`. Four things about them are decisions:
  - **A rule is used when it matched an element in a cascade computation.** `Dom/Views/CssRuleUsage` is the
    seam and `Dom/Views/CssCascade` is where it sits, so every `getComputedStyle`, every box the flat model
    measures and this domain's own computed style feed it. It is armed only while a window is open — a
    process-wide array, a volatile read and a length test — so a page nobody is tracking pays what a page
    with no `Network` client pays. The native traversal reports matching rule identities to the coverage
    window, independently of which declarations win. Conditional groups use the same active rule set as
    the computed query, and a rule recorded once is not recorded twice.
  - **Starting a window walks the document once, and so does a commit.** Blink's `startRuleUsageTracking`
    marks every element for style recalculation and runs it before returning; nothing renders here, so a
    document nobody queries would otherwise yield an empty report. That sweep is selector matching and no
    value computation.
  - **The offsets index the text this domain hands out and no other string.** `CssStyleSheetText`
    serializes the native sheet and measures that same
    serialization, which is what `getStyleSheetText` answers with — one rule per line, two spaces of
    nesting, an LF line break everywhere — so two platforms report the same offsets, and a client
    slicing the text it was given gets the rule it was told about.
  - **Sheets are reconciled when a client asks, not watched.** `CssStyleSheetTracker` mints identifiers — a document's, shared by
    every attachment, exactly as `DomNodeTracker` mints a `nodeId` — and `styleSheetAdded` is emitted at
    `enable`, at each commit, and before any command that hands out an offset. `styleSheetChanged` and
    `styleSheetRemoved` are absent for the same reason, and their absence is what a client cannot notice:
    it can cache a text that a page has since edited.

`Jint.Tests.Browser/DevTools/` holds two handshake replays — every *method* four recorded clients sent, and
every parameter **shape** they sent it with, the second built out of each call's own `paramsKeys` and typed
from the vendored protocol, because the two Playwright defects C7 found were shapes (`Target.getTargetInfo`
with no parameters, a default-context page naming no context) and a name-only pin cannot see one —
`PageProtocolManifestTests` (the page half of the property `Jint.Tests.DevTools`
holds for the engine half), a suite per domain — `DomDomainTests`, `NetworkDomainTests`, `FetchDomainTests`,
`EmulationDomainTests`, `AccessibilityDomainTests`, `FrontEndDomainTests` — and the two client suites, the
only tests here that can claim client compatibility, because they are the only ones that satisfy a library
nobody here wrote.

**Two clients rather than one, and the second is not a duplicate.** `PuppeteerSharpPageTests` and
`PuppeteerSharpCourseTests` say that `$`, `$$`, `click`, `waitForSelector`, a bounding box,
`emulateMediaFeatures`, `emulateTimezone`, `setJavaScriptEnabled` and `accessibility.snapshot()` work;
`PlaywrightCourseTests` drives the same pages over `connectOverCDP` and asks for different things at every
step — an HTTP discovery document rather than a socket address, a `browserContextId` on *every* page target,
`scrollIntoViewIfNeeded` + `getContentQuads` rather than `describeNode`, `Storage.getCookies` on the browser
session rather than the page's. Four defects came out of that difference alone (`Target.getTargetInfo` with
no identifier, the default context naming nothing, `Node.getRootNode`, browser-session `Storage`), and none
of them was reachable from the recorded handshake, which pins what a client *sends* rather than what it is
told. Playwright's suite is gated on `JINT_BROWSER_CLIENTS` because its driver is a Node process; the
`browser-clients` CI leg sets it, and also proves the gate switches.

The pages both suites drive are the obstacle course, `Jint.Tests.Browser/Fixtures/`: real vendored libraries
on a real origin, so what a client is driving is a page rather than a document written to be driven.

### The request log is the protocol's seam too

`Runtime/PageNetworkRecorder` is the page's `FetchObserver`, and it is now two things rather than one: the
log behind `Page.Requests`, and the seam the `Network` and `Fetch` domains read through
(`Runtime/IPageNetworkListener`). One observer, two consumers — a second observer on the transport would be
a second truth about the same request.

- **Every listener call runs on the thread the observation arrived on, which is a transport thread.**
  Delivering them through the page loop was considered and is wrong: `RequestWillBeSentAsync` is where a
  client's `Fetch` pause blocks, and the one fetch a page cannot pump through is a `<script src>` a running
  script inserted — `Parsing/AGENTS.md` says why it blocks the loop rather than pumping — so a pause
  delivered on the loop would deadlock exactly there. Nothing in the listener touches an engine or a node,
  which is what makes that safe: the frame identifier is a string, and the loader identifier and document
  URL are read off `Page`'s own volatile fields as the request goes out.
- **The listener may answer, so the recorder intercepts as well as watches.** The extra headers a client
  set, its user-agent override, its blocked URLs, its network conditions and a `Fetch` pause all come back as a
  `PageNetworkDecision`, which the recorder turns into the engine's own `FetchInterception`. With no
  listener registered it answers `null` to every hop and copies nothing, which is what a page with no client
  attached costs.
- **A URL pattern a client names is compiled on the loop and matched off it.** The engine's `URLPattern`
  matches through engine `RegExp`s, which the transport thread may not run, so
  `emulateNetworkConditionsByRule` and `setBlockedURLs` compile each `urlPattern` through
  `UrlPatternMatcher.TryCompile` — the engine's own parser, then a .NET `Regex` or an ordinal comparison
  generated from the part list, nothing of the engine kept — and refuse a regexp group with `-32602`, as
  Chromium does. A listener throw lets the request through, so a matcher must not throw either. Two globs
  remain and are not interchangeable: `setBlockedURLs`' deprecated `urls` are Chromium's unanchored `*`
  glob (`BlockedUrlGlob`), `Fetch.enable`'s are `base::MatchPattern` (`FetchUrlGlob`) — anchored, `?` for at
  most one character, backslash escapes, the fragment removed — and neither is URLPattern syntax.
- **A host's routes answer through the same decision, after the listener.** `Page.RouteAsync` and
  `BrowserContext.RouteAsync` fill `Runtime/PageRoutes`, which the recorder asks only about a hop the listener
  let through (a protocol pause, a blocked URL and the offline switch decide first) and whose answer is a
  `PageNetworkDecision` translated exactly as a `Fetch` pause's is — one interception, two clients. Unlike
  a pause, which only awaits, a host matcher or handler may block, so `PageRouter` moves to the thread pool
  when a script's `fetch` or a parser's subresource reaches it on the loop; its throw fails the request
  rather than being swallowed, because a route is asked to decide. The context's `UrlFilter` still refuses the first hop before
  either is asked.
- **A navigation's request is addressed by its `loaderId`**, passed into `DocumentFetch.LoadAsync` rather
  than read from the page: the field still holds the document that is showing while the fetch is in flight,
  and a client tells the navigation apart from every other request by exactly that string.
- **`DocumentFetch` and `SubresourceFetch` hand their bytes to the observer.** Both read their own body, so
  neither raises `OnData` for free; without the call the log would have a response with no body and
  `Network.getResponseBody` would answer nothing for the document a client just navigated to. It is the same
  debt `FetchObservation.FinalResponse` names, and the body half of it.
- **The capture is bounded and off by default.** `BrowserOptions.MaxCapturedResponseBytes` bounds the total
  a page holds, the oldest capture is dropped to stay under it, and the copying is armed only while a client
  has the `Network` domain enabled. **That figure is one ledger with two kinds of holder**: a captured body
  and a `Fetch.getResponseBody` reservation spend it together, because two allowances would each be a bound
  and neither would bound the page. A chunk charges before it is copied and evicts the oldest capture to make
  room; a reservation does the same and is itself **pinned**, since the bytes behind it are owed to a
  response nobody has received yet — so a capture that no longer fits beside one is dropped rather than
  allowed to overrun. Neither ever waits for a sibling to let go: a sibling may itself be paused.

**The URL is the runtime's.** `PageRuntime.DocumentUrl` is what `location`, `document.URL` and relative
resolution read, and `pushState` and a fragment navigation move it without reloading. `LocationInstaller`
implements the script-visible interface and schedules navigation on the owning page loop. A script's request
resolves against its realm's document base URL and sends that document's URL as its referrer, through the
engine's `IEnvironmentSettingsProvider` seam (`PageRuntime` implements it), so a `pushState` and a
`<base href>` move them too; `Options.WebApi.Fetch.BaseUrl` and `Referrer` only answer for a realm with no
document yet.

**The history entry is not the document.** Each loaded document gets an id and every entry carries one, so a
traversal within a cluster (`pushState` siblings, a fragment) is same-document — `popstate`, `hashchange`, no
fetch — and one across clusters is a navigation that reloads, there being no back/forward cache. The cluster
is rebound to the new id afterwards, or every step among its siblings would become a reload too. A traversal
is always queued, never inline; and navigating away from the initial `about:blank` is a **replace**, so
`history.length` counts what a browser counts.
