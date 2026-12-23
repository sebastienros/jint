# Agent instructions: the page runtime

> **Read this when:** You are touching `Jint.Browser/Page.cs`, `Jint.Browser/Page.Navigation.cs`, anything
> under `Jint.Browser/Runtime/`, `Jint.Browser/Layout/` or `Jint.Browser/Workers/`, or a navigation, a form
> submission, the session history, cookies, storage, a box or the scroll offset.
>
> This is one of the co-located instruction files indexed from the repository-root
> [`AGENTS.md`](../../AGENTS.md). Read that first, and read
> [`Jint.Browser/AGENTS.md`](../AGENTS.md) beside it — it carries the package's principle, the binding layer
> these sections stand on, the divergence tables, and the emulation section that argues
> `PageMediaEnvironment`, `EmulationState`, `NavigatorInstaller`, and `TouchEmulation`.
> Nothing below is repeated in either.
> The design this implements is [`docs/design/headless-browser.md`](../../docs/design/headless-browser.md):
> §3 for the runtime model, §5 for events, §6 for navigation and the parse, §7 for the per-page constraints.

### The page loop, and the thread rule

**One thread per page owns its engine and its DOM, and nothing else may touch either.** `Runtime/PageLoop`
is that thread: it drains a mailbox of requests, processes one engine task and its microtasks, and parks in
`Tasks.WaitForScheduledWork` for the shorter of `BrowserOptions.PumpIdle` and
`Tasks.TimeUntilNextScheduledWork`. The engine is built on it and disposed on it, because both are
engine-owning operations, and a navigation replaces the engine from inside a mailbox request rather than from
outside. Jint starts no thread of its own; this is what makes a page's timers fire at all.

**The page thread explicitly requests an 8 MiB native stack through `Thread(ThreadStart, int)`, and idle threads are pooled across pages.**
The platform default can be only about 512 KiB on macOS, where a finite framework traversal exhausts it
before its JavaScript work is finished (#3884). The runtime/OS governs the actual reservation, rounding and
commitment; the request is not 8 MiB of managed allocation per page. `StackOverflowGuard` and configured
recursion limits stay in force. All public and protocol page creation, including the test fixtures, uses
this same `PageLoop` constructor; never compensate with a larger stack only in a test host. Each live page
still owns one dedicated thread exclusively for its lifetime; after `CloseAsync`, `PageLoopThreadPool` parks
up to 16 idle workers for 30 s to avoid repeated OS thread/stack churn. Pooled workers start under
`ExecutionContext.SuppressFlow()` and run every page inside a clean captured `ExecutionContext` with
`CurrentCulture` / `CurrentUICulture` reset on exit so no page can leak ambient thread state to the next.

Five rules follow, and each of them is a way to break the package silently:

- **Every public `Page` member is a mailbox request, and the request is what holds the engine.** A new member
  is `_loop.PostAsync(engine => …)`, never a field read that reaches into the runtime. A caller is on some
  other thread by definition.
- **Nothing that belongs to an engine may be in the returned task.** A `JsValue` belongs to the engine that
  made it *and* to the thread that owns it, and native DOM nodes are mutable page-loop state.
  Convert inside the request — `JsValue.ToObject()`, a `string`, a `PageError` rendered by
  `ValueInspector` — and let the task carry the conversion. `PageTests` pins that what comes back is not from
  Jint's assembly, which is the cheapest possible check and worth keeping.
- **Posting wakes the park.** `PostAsync` writes to the mailbox and then calls `engine.Tasks.Post` with an
  empty action, purely for its documented side effect of ending a `WaitForScheduledWork`. Without it a request
  waits out `PumpIdle`; the channel write happens first, so the wake can never be lost.
- **A request that arrives after the loop stopped fails with `ObjectDisposedException`.** It is never left to
  hang, and the pending queue is failed the same way on the way down. **A navigation translates that one
  exception into `OperationCanceledException`**, and it is the only caller that does: it comes back to the
  loop several times — `beforeunload`, the client, the commit — so a close wins whichever of those races it
  reaches first, and which one it won is nothing the caller can act on. `Page.NavigateAsync` documents the
  cancellation, so a loaded machine may not hand out the loop's internal disposal instead
  ([#3802](https://github.com/sebastienros/jint/issues/3802)). That is also why `PageLoop.Closing` hands out a
  token taken once at construction: the caller who most needs to read it is running after the source is
  disposed.
- **Teardown is not a request.** `PageLoop.CloseAsync` takes the action that releases the document and the
  browsing context and runs it in the loop's own shutdown, because a request would queue behind whatever is
  running — and what is running may be the very wait the close is ending. Posting it instead deadlocks.

`WaitForIdleAsync` runs its whole wait *inside* one request rather than polling from outside, because the wake
poke is itself an engine job: a probe posted from another thread would find the queue non-empty and never see
idle. Idle is `TimeUntilNextScheduledWork is null`. It holds the loop for its whole duration, so it takes the
page's cancellation token: a wait that closing could not end would make closing wait out its ceiling.

### Budgets: what a turn is, and which constraints can bound one

Read the repository-root [`AGENTS.md`](../../AGENTS.md#gotchas) constraints gotcha and
[`Jint/Constraints/AGENTS.md`](../../Jint/Constraints/AGENTS.md#bounding-a-host-driven-sequence) before
changing anything here; neither is restated. What they mean *for a page* is that the trap applies twice over.
A page is a host-driven sequence of entries, each of which starts `LimitStatements` and `LimitExecutionTime`
again, so neither bounds a turn that makes several; and a page's event loop is **pumped**, so a task never
reaches `ExecuteWithConstraints` and nothing would start them again for it. `Runtime/PageBudget` does both
jobs: it starts the resettable constraints for each turn, and arms the two whose window the *host* owns, which
no entry inside the turn starts again — `OperationDeadlineConstraint` and `MemoryLimitConstraint`.

**A budget turn is one mailbox request, one engine task together with its complete microtask checkpoint,
or one inline `<script>`.** A timer callback, a rendering/observer task, an animation-frame batch and a
protocol command are separate tasks, even when all were queued before one pump. Each takes
`BrowserOptions.MaxTaskDuration` and, where configured, `BrowserOptions.MemoryLimit`. The engine's internal
`IEventLoopTaskBudget` hook arms `PageBudget` around the task and the checkpoint, not around a drain.
`PageLoop.Turns` remains a scheduling instrument: it counts mailbox requests and pump passes, including an
empty pass, not these potentially nested budget scopes. Four consequences are easy to get wrong:

- **A request's bracket is outside `PostAsync`'s own `try`/`catch`**, which is what makes a budget failure the
  *caller's*: `Page.EvaluateAsync` faults with `TimeoutException`. A task's erupts into the pump, becomes a
  `PageErrorKind.BudgetExceeded` entry, and the loop goes on — a page survives its scripts. A protocol command
  is told which budget stopped it (`PageBudget.Describe`), and one awaiting a promise of the stopped turn is
  answered through `IPageObserver.TaskStopped` (#4619).
- **A request that pumps is posted `bracketed: false`.** `WaitForIdleAsync` is one; the engine brackets each
  task, so bracketing the wait would charge unrelated tasks and parks to one budget. Timing decides whether it or
  the loop runs a task, so both report a failed one through `Page.PumpFailed` and go on. Page, parser and worker
  pumps use internal `ProcessTask`, returning after one task and its checkpoint so a busy task source cannot
  hide cancellation or the page mailbox. A `Page` member added later wants the default request bracket.
- **`ReplaceEngine` closes the outgoing engine's turn and opens one on the incoming engine.** A constraint
  belongs to one engine, so the turn a navigation request opened cannot be closed on the engine that replaced
  it — and doing it this way is also what stops an engine construction from spending the budget the new
  document's first script will meet.
- **A nested turn re-arms the deadline and hands the enclosing turn a full budget back**, so a document with
  many scripts is not failed for having many, while each script is bounded. The *allocation* budget is not
  re-armed: `MemoryLimitConstraint.Begin` refuses to start while the engine is executing, which is exactly
  where the parser driver opens a nested turn from. Nor are the resettable constraints while a script runs, or
  `document.write` would renew the limits of the script that calls it.

A worker's pump takes the same bracket over its own engine's constraints, which it has because
`WorkerRequest.CreateDefaultOptions` replays the parent's constraint **factories**. What that replay does
*not* carry is a web-API setting, so `MaxActiveTimers`, `MaxResponseBytes`, `FetchTimeout` and the page's
user agent are named again in `ThreadPerWorkerProvider`; a new page-sized limit needs the same second call or a worker keeps the engine
default.

`SharedWorkerRegistry` belongs to `BrowserContext`, not the first page's provider. Its lock protects
constructor-origin/URL/name reservations, clients and live instances, including closing workers. Shared
workers reuse that provider's engine setup and pump, but never its dedicated-worker ownership list.
Remove only the first document's cancellation constraint: host cancellation and turn budgets must survive.
Engine disposal/restore releases document ownership; the last owner ends the connection immediately.
Only serialization records and port endpoints cross engines; `connect` constructs its event on the worker
thread. Shared runtime errors stay in its global error channel, unlike dedicated-worker owner propagation.

**The browser has separate task and microtask lanes; an ordinary `Engine` keeps its existing FIFO.**
`PageBudget.For` installs the internal hook before the engine is published (also before a worker starts).
The separate lane is necessary for accounting, not merely ordering: a command already queued behind the
running command must not separate that command from a reaction it queues later. Every recursive
`Promise.then`/`queueMicrotask` and nested event-listener checkpoint spends the same budget. Microtasks
drained at the end of a mailbox evaluation keep that evaluation's budget too. The generation fence, queue
clearing and wake/wait checks cover both lanes. `EngineDispatcher.Drain` answers one command per posted job;
the debugger's inline paused drain stays nested and must not re-arm the suspended task.
`HasPendingEventLoopJobs` means pending checkpoint work on this lane, not other tasks; otherwise two
web-API feature pumps could defer forever on each other. Timer promotion still waits for both lanes to
empty. Idle callbacks execute directly during promotion, not as queued jobs, so the pump must give each
one its own task/checkpoint budget too.

`BrowserOptions.ForUntrustedContent` applies `Options.ForUntrustedCode` from inside the factory's own
construction callback, so the profile is expanded before the engine builds anything and re-expanded over the
host's `ConfigureEngine` callbacks. It registers the same two constraints, which is why `PageBudget` *finds*
them on the engine rather than creating them: one code path arms a turn under either profile. Two things it
costs a page and both are deliberate — there is no module loader (the profile replaces the page's own, so its module scripts do not run; a worker's is
installed by the provider afterwards and is untouched) and `RetainFunctionSourceText` is off, so a recorded
stack names less.

`MaxDomNodes` is one number checked against two quantities, and that is deliberate rather than a compromise.
The parse counts the *document* and refuses a navigation over the ceiling; `DomRealm` counts the *node
wrappers* one engine has made and refuses the projection that would pass it. Making them share a count — the
parse seeding the wrapper counter — was tried and is wrong: it makes merely **walking** a document of the
permitted size a refusal, which is a limit no real page survives, and a framework touching most of its own
tree is the ordinary case rather than the abusive one. So the two together bound a page at roughly twice the
number, and a host setting it should read it as "this big a document, and this many nodes handed to script".
Script-driven growth is bounded by `MemoryLimit` first — an `innerHTML` assignment materializes a subtree with
no wrapper of its own, so nothing counts it — and by this second.

### The window: why the global stays `GlobalObject`, and the trap in it

`Runtime/WindowInstaller` sets the global object's `[[Prototype]]` to
`Window.prototype → WindowProperties → EventTarget.prototype → Object.prototype` and installs the
per-document singletons (`window`, `self`, `frames`, `top`, `parent`, `document`, `location`, `screen`) as own
lazy globals through the public `Engine.AddLazyGlobal`. Substituting a host global would forfeit the
global-identifier inline cache and mean re-installing every intrinsic; the prototype swap costs nothing, and
`GlobalEnvironment.HasBindingOnGlobalPrototype` already resolves a prototype member as a global.

**`WindowProperties` is HTML's named access, and where it sits is the whole of why it is free.**
`Runtime/WindowNamedProperties` makes `<div id=x>` and `<iframe name=x>` reach script as `x`, and WebIDL puts
the *named properties object* below the interface prototype object rather than on the global — so a name the
global owns and a member `Window.prototype` declares are both found before the document is consulted, and what
reaches the lookup is a **miss**. Nothing about an ordinary global read changes, structurally rather than by
hope: `JintIdentifierExpression.TryRememberGlobalBinding` admits only a descriptor the global object *owns*,
because a prototype mutation bumps no global version, so a name answered there is never cached and never
displaces one that is. It answers the **indexed** properties too — `frames[0]` is a child browsing context in
tree order — and an `<iframe name=x>` gives that frame's window and not the element, both through
`Runtime/FrameWindows`. One divergence is stated on the class: a name several elements answer to gives the
first rather than an `HTMLCollection`.

**`window.event` and `window.customElements` are the two members that are own properties of the global**
rather than accessors on the shaped prototype, because WebIDL's `[Global]` puts an interface's members on the
global object itself and these two are the ones a page can tell apart — `assert_own_property(window,
"event")`, and a page that saves `Object.getOwnPropertyDescriptor(window, "customElements")`, replaces the
global and puts the descriptor back (`custom-elements/overwritten-customElements-global.html`, whose restore
threw on an `undefined` descriptor). The registry's is a *lazy* global, so a document that never mentions it
still builds none. The slot it reads is the
engine's — DOM's *current event*, maintained by the dispatch — and the engine maintains it only because the
installer sets `GlobalEventTarget.IsWindow`, which is also what turns on DOM's default passive value.

**The trap: a shape *method* on `Window.prototype` cannot find its page.** A page calls `alert(…)` and
`requestAnimationFrame(…)` unqualified, and an unqualified call to a member of the global object passes
`undefined` as the receiver — the global environment record has no `with` base object — so a member body
reading `thisObject` has no engine to reach the runtime through and can only answer `Illegal invocation`.
Accessors are unaffected, because a bare identifier *read* goes through the global object's `[[Get]]` with the
global as receiver. So: **an operation that needs its page is a `PerRealmSlot` holding a `ClrFunction` bound to
the engine** (`WindowInstaller.Operation`), and only an operation that needs nothing — `stop`, `blur`,
`focus` — stays a `Method`. Adding a window operation the other way compiles, passes `window.foo()`, and fails
`foo()`. `getSelection` crossed that line the moment it had a selection to answer.

Some members are own properties of their object rather than accessors on a shaped prototype. **`document` is no
longer one of them**: its eight runtime-answered members are getter hooks on `Document.prototype` (and
`Node.prototype`, for `baseURI`), so `Object.getOwnPropertyNames(document)` is empty as a browser's is. Left: the four touch handler attributes on `document` under emulation; and **`Location`**, which
`Runtime/LocationInstaller` owns outright and where own properties are the *correct* answer, every member of
`Location` being `[LegacyUnforgeable]`. **Such a member shadows the prototype and is visible to
`Object.getOwnPropertyNames`**: the right tool for one object and the wrong one for a class, since a shaped
prototype that takes an undeclared property loses its shape and its inline caching with it.

**`document` and `location` are `[LegacyUnforgeable]` globals**, so no script can replace them for every other
script on the page — and `location` is an accessor, because it is also `[PutForwards=href]`:
`window.location = '/next'` is a navigation, where a writable data property replaced the global and went
nowhere.

### Popups cross pages through handles, never engines

`BrowserContext.ChoosePopup` reserves a `BrowsingContextHandle` before asynchronous page creation, so
named opens racing initialization still return one identity. Its FIFO queues engine-free operations until
registration and the off-loop `Page.Popup` announcement; closing the context also awaits opening popups.
Once registered, shutdown waits for the page, not its announcement callback, so a handler can close the context.
Each `PageRuntime` caches its own `RemoteWindowProxy` per handle. **No JsValue, DOM node or source-engine
callback enters the destination loop.** Messaging crosses as `SerializationRecord` and immutable origin
facts, deserializes on the recipient, and creates `MessageEvent.source` using that recipient's proxy cache.
Navigation crosses as URL/referrer/origin facts and encoded POST bytes. Names, opener and closed state are
thread-safe handle/page mirrors, never reads of another runtime. A separate navigation FIFO awaits each
load without blocking the handle's message/close queue. Self-close waits past the current task;
remote close can interrupt a parked target. The intentionally cross-origin-only surface, including for same-origin
pages, and the unsupported transfer lists are recorded in `Dom/divergences.md`.

### The events bridge has a file of its own

**There is one script-visible event system.** A Jint `Event` is dispatched through the engine's
tree-aware dispatcher over native DOM identities, at the algorithm
points this package owns. Which point raises which event, what activation without a layout can and cannot be,
why handler content attributes need no native subscription, where form submission is cut in half,
and the keyboard and the editor under it are [`../Events/AGENTS.md`](../Events/AGENTS.md). Two rules to carry
across without opening it: **every listener the loop fires returns to a microtask checkpoint**, because the
point that fires it is a turn of this loop rather than a script — `AnimationFrameLane` owes the same cleanup
by hand, since one frame is one job over many callbacks — and `Runtime/FormSubmitter` is the second half of a
submission whose first half is `Events/FormSubmission`, cut where HTML cuts it.

### The expression wait, and why it is not a pump

`Page.WaitForAsync(expression, timeout)` is the general form of `Page.Input.cs`'s two other waits, and it
is built the same way rather than the obvious way: the page is looked at from **off** the loop, after
each turn of it and at least every `WaitPoll`, through one `PostReentrantAsync` read per look, which a parse
waiting for a script answers too. Holding the loop and pumping inside a single request —
which is what `WaitForIdleAsync` does — would be a wait for something the page could never do, because the
loop it is holding is the one a navigation commits on and the one a mailbox request runs on. One wait
mechanism, every native `WaitFor*` member over it. **A caller's `Regex` or predicate runs off the loop**,
over the detached value a look read (`Page.States.cs`), so it can neither touch page state nor hold the loop.

**An expression that throws is not yet true**, so a condition written against an element a framework has
not rendered is usable; the last failure is kept, and a timeout rethrows it rather than answering
`false`, so a typo in the expression is a failure with a reason.

### The flat box model, and the one number it is built from

**One model answers every geometric question, and that is the point.** `Element.getBoundingClientRect`,
`document.elementFromPoint`, `DOM.getBoxModel`, `DOM.getContentQuads`, `DOM.getNodeForLocation` and
`Input.dispatchMouseEvent(x, y)` are all `Layout/FlatLayout` — every rendered element gets an ordinal in
tree order and owns one row of the page — so a client that reads a box, clicks its centre and asks what was hit is
told one consistent story rather than three approximations that disagree, and a second geometry beside it
is how that story breaks. Three things bite before that file is open. **An element with no box answers
zeros, no client rectangles, and `-32000` rather than a box of zeros over the protocol**, because a client
reads zeros as a real box at the origin. **`PageLayout` owns Browser-local invalidation and may reuse measurements across unchanged reads.**
Generated setters and operations other than classified reads enter a mutation scope; manual/native writes
must enter the same scope through `DomRealm.MutateLayout()` or `PageLayout.BeginMutation()`. A scope retires
queries on entry and exit and disables reuse inside callbacks, including exceptional exits. It does not retire
the shared computed-style traversal: [that has its own witnesses](../../docs/design/layout-invalidation.md#the-computed-style-traversal). Typed native
dirty summaries may preserve unrelated rendered flags/rows/children, never old cascade/work/token ownership;
unknown writes and unclassified callbacks discard them. Never
add a native write without this bracket. Document replacement clears the cache; media and URL are also checked before reuse, and focus,
press and hover only when the rule plan says a selector names them. Construction, unclassified `RunOnLoopAsync` callbacks,
any `ConfigureEngine` customization and active CSS coverage keep query-local behavior. External stylesheet
attachment/import changes have independent resource and CSSOM witnesses. No document-wide layout mutation
observer is installed; the first eligible geometry read installs only a bounded native dirty sink. The complete contract
and fallback rationale are in [`docs/design/layout-invalidation.md`](../../docs/design/layout-invalidation.md).
And the DOM-side members are explicit `contract.json` bodies calling `Layout/LayoutMembers`,
so **never hand-edit a `.g.cs`**; regenerate with `JINT_DOM_BINDINGS=update`. **The row rule and the number
it is built from, what counts as rendered, the single-line flex rows, the cascade traversal and what it still
needs from `Dom/Views`, the virtual scroll and the members that expose all of it are in
[`../Layout/box-model.md`](../Layout/box-model.md), beside the classes themselves.**

### Navigation is a fetch and a new engine

`Page.NavigateAsync` runs off the page loop and commits onto it, and that split is the design:

- **The fetch is `FetchTransport`, the engine-free layer**, so the page goes on pumping timers and obeying a
  close while the response is on its way — and the engine the new document will run in does not exist yet, so
  there is none for it to be on. `Runtime/DocumentFetch` drives `SendForStreamAsync` (the redirect loop and
  the per-hop policy re-check) and reads the body itself under `BrowserOptions.MaxDocumentBytes`. It therefore
  owes the observer the final response and completion, which only `SendAsync` makes for itself; every caller
  of `SendForStreamAsync` pays that debt through the engine's own `FetchObservation.FinalResponse`, and
  `Runtime/SubresourceFetch`, `Workers/PageModuleLoader` and the engine's `XhrOperation` and
  `EventSourceConnection` are the other four.
  The **first hop's `UrlFilter` is run by the page**, not the transport, which deliberately never runs a host
  filter twice per request.
- **A subresource is `Runtime/SubresourceFetch`**, `DocumentFetch`'s sibling: same transport, same per-hop
  re-check, same jar, bounded by `BrowserOptions.MaxSubresourceBytes` and `SubresourceTimeout`. Two rules
  differ, because a subresource is fetched on someone else's behalf: its credentials mode is `same-origin`
  rather than the `include` a top-level navigation gets, and a status the server calls an error is a failure
  rather than a document to show.
- **The commit is one mailbox request**, in order: unload (`beforeunload`, `pagehide`, `unload`), cancel that
  engine's `CancellationTokenSource`, `PageLoop.ReplaceEngine` (which disposes the old one), parse. **The
  token is what makes abandonment real**: `FetchOperation` and `XhrOperation` read
  `Constraints.Find<CancellationConstraint>()`, so a document's requests die with its engine only because
  `BrowserEngineFactory` registered one linked to the page's own.
- **`WaitUntil` is three signals, not three implementations** — `PageDocument.Load` reports
  `NavigationPhase.Committed`, `DomContentLoaded` and `Loaded`. `Commit` and `DomContentLoaded` race their
  signal against the commit request; `Load` awaits the commit request itself so `_load`, `_mainFrame` and
  `popstate` are published before `NavigateAsync` returns. All three land in one turn while the parse is
  synchronous; the parser driver makes them separate moments.
- **One navigation at a time**, behind a `SemaphoreSlim`. A script's is `Task.Run` plus a page error on
  failure, because the document that script is in is the one being replaced and there is nobody to throw to.
- **A same-document fragment move never leaves the loop.** It neither fetches, replaces the engine nor can
  fail, so there is nothing for the off-loop half to do — and going there anyway is observable:
  `Page.RequestNavigation` used to send an `<a href="#x">` round the thread pool and the gate, which put the
  commit behind every timer already due, so a page that clicked a link and then spun zero-delay timers waiting
  for `hashchange` waited out the whole chain (measured at turn 20 of 20; turn 1 now). It is a job on the
  engine's own queue instead. **The one question it asks is whose document is moving**, and the engine
  answers it: HTML's *navigate to a fragment* is a task on the event loop of the document whose URL changes,
  so it is a same-document move exactly when the request came from the engine the page is showing. Neither
  `_load` being set nor the gate being free is that question — `_load` is null for the whole of a document's
  parse and the gate is held by the navigation that produced it, so gating on either refused the fragment arm
  to every script that runs during its own parse and queued a whole navigation behind the gate instead
  (#3693, and twenty-two rows of `dom/events/Event-dispatch-single-activation-behavior.html`). A commit
  already on its way is ordered by the queue rather than by a refusal: a job posted first runs first, and one
  the commit overtakes dies with the engine it was posted to.

**Everything the network touches is the context's** — `Runtime/PageNetwork`, one per `BrowserContext`: the
client, the composed `UrlFilter` (host filter and `BlockPrivateNetwork` combined once), the `CookieJar` and
the `StoragePartitionProvider`. Two pages of a site therefore share a session and two contexts are two
visitors, and one filter bounds the document, every subresource, `fetch`, `XMLHttpRequest` and a worker's
module loads alike.

### The request log is the protocol's seam too

How `PageNetworkRecorder` serves the `Network` and `Fetch` domains as well as `Page.Requests`, and on which
thread a listener is told, is in [the package file](../DevTools/AGENTS.md#the-request-log-is-the-protocols-seam-too).

### The one observer, and what it is owed

`Runtime/IPageObserver` is the seam the protocol layer hangs off, and **a page has exactly one observer**,
set through `Page.Observe` from the loop thread so that a navigation cannot slip between the registration and
the first call. Everything a client is told about a page is one of its calls; nothing else reads it.

- **`DocumentCreated` is the load-bearing one.** It fires in `LoadInto`, after the engine is built and its
  window installed and **before `ParserDriver.Load`**, on the loop — the only moment at which a watcher can
  replace its engine and re-install what a client added. The init scripts (`Runtime/NewDocumentScripts`: the
  context's, then the page's, which CDP shares) run after it, from `ParserDriver.Run`'s `beforeParse`: the
  empty document exists and is `loading`, and nothing is parsed. Child frames run none.
- **A `loaderId` names one committed document**, minted when the navigation starts so that
  `NavigationStarted` and every `Phase` of that load agree, and carried by a same-document move because the
  document did not change. Each is prefixed per page, so two pages never mint the same.
- **`Phase` is the driver's three, composed with the caller's.** `LoadInto` wraps whatever `onPhase` a
  navigation passed, so a watcher hears `Committed`, `DomContentLoaded` and `Loaded` at exactly the points
  `WaitUntilState` answers at — on the loop, because that is where the driver raises them. Notify the
  observer before completing the caller's phase signal, so its continuation cannot outrun publication.
- **`DialogOpening` runs before the host's own `Page.DialogOpened` handler and `DialogClosed` after it.** A
  watcher answers from a decision it already holds — the page has no thread to block, and the thread a
  protocol client's answer would arrive on is the one inside the script that called `alert` — and the host,
  which owns the page, overrides it.
- **`NetworkIdle` is timed off the loop**, on a timer of the page's own, because a page with nothing
  scheduled never turns its loop and would never notice the quiet. Armed at `Loaded`, cancelled by the next
  navigation or by closing.
- **Nothing an observer is handed may be kept.** A `PageRuntime` belongs to the document that is loading and
  a `DialogEventArgs` to the call that raised it.

### The parser driver has a file of its own

Native `HtmlParserSession` runs cooperatively on the page loop, not on a second parser thread.
Its host requests, bounded drive steps, resource watches, scripts, modules, import maps and stylesheets are
[`Parsing/AGENTS.md`](Parsing/AGENTS.md). A parser yield checks work and continues without running unrelated
tasks; eligible network waits use `ParserBaton.PumpUntil`, while a fetch a *script* triggered never pumps.
Preserve the resource watch's inert-character omission and lazy document/adoption realm capture: Browser
must not add per-node bookkeeping to parsing.
