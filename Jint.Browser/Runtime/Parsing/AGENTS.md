# The parser driver

Governs `Runtime/Parsing/`: how a document and its scripts, modules, styles, images and frames load. The loop, budgets
and navigation are in [Runtime](../AGENTS.md).

## Scheduling

- The parser and script share the page loop. `ParserDriver.NativeSession.cs` drives `HtmlParserSession` in limited steps
  and answers its host requests.
- **A yield of the parser is not a turn of the event loop.** Between two steps, check the constraints and handle resource
  records. Run no other task.
- **A fetch the parser waits for pumps. A fetch that a running script started blocks.** `ParserPump.PumpUntil` runs
  timers and tasks during the wait. Under a running script it would run them in the middle of that script.
- Only a parser's scripts, style sheets with their imports, and frame documents pump. Images never do.
- Each script, module and pumped task takes its own `PageBudget` turn. A navigation has no single time limit.
- **A navigation started by a script stops the load at its next wait**, not between two scripts that are ready. `StopLoad`
  cancels `PageRuntime.LoadToken`. Work takes that token when it starts and asks its own copy afterwards, because the document
  gets a new one and can load again. The document's own token would end its scripts. A stop throws nothing and records no error.
- While a wait pumps, a newer request can replace yours. Compare the request's identity before you use the answer.
- Report a failed pump through the page's recorder.

## Resources

- Resource watches queue records and schedule a drain. `ParserDriver.NativeRecovery.cs` keeps pending records when a drain
  fails. Do not catch and drop there.
- The document watch sets `OmitInertCharacterRecords`, so ordinary text costs nothing. Do not set it for a script's
  `MutationObserver`, which must get every record.
- **The queue keeps the order of the insertions.** A node that comes in empty is handled alone, because what comes into it
  later has records of its own. Only a subtree that comes in as a whole is walked, in shadow-including tree order. A shadow root
  is watched from its attachment on (`WatchParsedShadowRoot`). Load nothing outside of the queue.
- Template content belongs to an inert document. Load nothing from it.
- **Queue `load` when the style sheet or image is installed, not when its bytes arrive.** Otherwise a handler finds no
  `sheet` or size. While `currentScript` is set, delivery waits.
- Image events also wait for the end of tokenization, so that a script after the `<img>` can add its handler. Style sheet
  events do not.
- Open resource events delay the window's `load`, also those of resources that a handler added.
- A `data:` URL uses no socket and writes no request entry. The size limit still holds.
- Images are read for their size only. `loading=lazy` loads at once, because there is no layout. An image over
  `MaxImageRequests`, or any image when it is 0, is recorded and fires nothing.
- This loader ignores `integrity` and `crossorigin`.
- When the viewport or media changes, `ReactToEnvironmentChange` queues a fetch for each source-set image that now selects
  another URL.

## Scripts and readiness

- The state of a script is on the native element (`AlreadyStarted`, `ParserDocument`, `ForceAsync`,
  `PreparationTimeDocument`). Keep no copy: a moved or cloned script would run twice.
- Simpler than in a browser, on purpose: external `defer` and `async` scripts are fetched one after the other and run after
  the parse, in document order. Modules follow them. The first import map counts. A later one is reported.
- A module load started inside an engine job or by a running script completes through its promise. Do not pump there.
  Inserted scripts with `async = false` run in the order of their insertion, so those after such a module wait (`InOrder`),
  until it has started or failed. They are not among the modules that run at the end of the parse.
- The end of a load, in this order: `interactive`, deferred scripts, upgrades, modules, `DOMContentLoaded`, frames and
  resource events, `complete`, `load`, `pageshow`.
- Each event at the end of a load has a turn of its own, for the page (`FinishLoad`) and for a frame (`FinishFrame`). A time
  limit in a listener ends that event only, and `Page.Errors` names it. The memory limit fails the load, because it ends the
  evaluation cycle and drops the queued tasks (`InTurn`).
- No task runs in the rest of a turn that has exceeded the memory limit. A wait for one ends with `PageBudget.CycleEnded`, or
  it never ends.
- A custom element from the parser is upgraded after its insertion, when the session yields `CustomElementReactions`. It is
  not constructed before its attributes exist.

## XML and `DOMParser`

- `DomContentType.IsXml` selects the XML parser. Scripts in an XML document do not run.
- A `DOMParser` document runs no script and loads nothing. Only a syntax error becomes a `parsererror` document.
  Cancellation and limits stay failures.
- An XML parse polls `Engine.Constraints.Check` and charges its memory to the current turn (`BrowserXmlParsing`). The poll
  starts no new budget and pumps nothing.

## Frames

- Check `MaxFrameDocuments` before you create any frame document, `srcdoc` and `about:blank` too.
- **A frame whose fetch fails gets an empty document of an opaque origin and `load`, never `error`.** A page must not learn
  the difference from another origin's document. `Page.Errors` names the cause.
- An error status is a document and is shown. A 204, a 205 and a download are none: the frame keeps its document and fires
  nothing. A URL such as `mailto:` or `javascript:` leaves the document of the frame in
  place, which is `about:blank` for a new frame.
- Read the creator's origin, base URL and sandbox flags before the fetch. A pump can change the owner.
- After the wait, commit nothing if the frame has navigated again or has left its document. A navigation from `location` ends
  the older request in the call (`NavigateFrame`). Its own load starts in a task, and the page's `load` waits for both.
- While a drain waits for a style sheet, the record of a changed `src` waits too. A later `location` navigation marks it as
  done, because the last navigation counts.
- A navigation that brings no document (`mailto:`, one over the limit) ends the older request too (`KeepDocument`).
- **While its first document is fetched, a frame shows an empty `about:blank`** (`IsInitialAboutBlank`), so that a task finds
  a document in it. It gets no realm until a script asks, no `load`, and does not count against `MaxFrameDocuments`. The
  document around it waits for the next one. The next document gets its window when both have the same origin
  (`FrameWindows.KeepInitialWindow`), and every later one a new window. So what is installed on a window asks
  `DomRealm.Document` and does not capture the document.
- **A frame that leaves its document loses its browsing context** (`DestroyChildNavigable`), so nothing in it is fully active
  any more. A frame that comes back, or only moves, loads its document again. Two removals leave no record in time: one out
  of a document that is itself gone (`FrameOwner`), and one by a task that runs while the drain waits for a style sheet.
- In a document that is not fully active no timer, listener, module, scheduler task or idle callback runs (`Realm.IsFullyActive`).
  Its promise jobs do, as HTML says.
  **A timer that serves the whole page is made in `Engine._mainRealm`, not in the running realm**: a script of a frame can be
  the one that starts it.
- Scripts of the same origin run in the child's `RealmScope`, with its own global and constructors (`FrameWindows`). A
  replaced document keeps the realm it was made in. A `sandbox` attribute stops the frame's scripts, whatever it allows.
- The first load of a child ends before the window's `load`. A frame that navigates again (`IsNavigating`) holds the `load` of
  the document around it, so every navigation has to end in a queued `load` of its frame, also one without a document.
- **A frame loads in two steps.** `StartFrame` gives it `about:blank` and sends the request, for all frames of a parser step
  together. `CommitFrame` shows the document and runs its scripts, in the order of arrival. **It never runs in the middle of
  a script, except for the frames that this script inserted**: the pump calls it before it takes a task.
- The parser waits at the end of its step until its frames have loaded, and so does a script that inserts one. A browser
  waits for neither ([divergences](../../Dom/divergences.md)).
- Each document is shown in a turn of its own. When a limit stops the turn that waits, a task shows the documents that are on
  their way (`PostArrivedFrames`), so no frame is lost and none is asked for twice.
- **Between two steps of a parser, start the frames that a stopped turn left, but do not wait for them**
  (`StartLeftFrames`): a task would find the document without its body.

## `document.open` and `document.write`

- During the parse, insert into the active `HtmlScriptFrame`. Do not join the text and parse the document again: nodes
  would lose their identity. `open` in a script of that parse does nothing.
- **`open` on the loaded page keeps the document, the window and the engine**, as HTML says (whatwg/html#3946).
  `OpenDisplayedDocument` removes the listeners, empties the tree and starts a new parse in place.
- `close` queues the deferred scripts and `FinishLoad` as a task that never pumps. It reports through
  `PageRuntime.DocumentPhase`. Playwright's `setContent` waits for that.
- In a script that the new parser runs, all three behave as during the first parse. In a custom element reaction or a
  checkpoint between its steps, `write` only adds input, and `open` and `close` throw `InvalidStateError`.
- All three throw `InvalidStateError` in an XML document.
- In a frame's document, and in the page's own while its parse runs outside a script, `open` and `write` do nothing and
  record a page error. `close` does nothing.
- For any other document, `Dom/DynamicMarkupInsertion` keeps one session across writes. It runs no script and fires no load
  events.
