using Jint.Tests.Wpt;

namespace Jint.Tests.Browser.Wpt;

/// <summary>
/// The browser lane's five tables: what is deliberately not vendored, what is vendored and served but is
/// never a case, which documents run as a touch device, how many tests each case must at least produce, and which tests do not pass and why.
/// </summary>
/// <remarks>
/// <para>
/// The vocabulary is the engine lane's — <see cref="WptExclusion"/> and <see cref="WptDivergence"/>, shared
/// through <c>InternalsVisibleTo</c> — because the two lanes run one corpus at one pin and a second set of
/// category names would be a second answer to the same question. Five categories exist for this lane alone
/// and say so on themselves: <see cref="WptDivergence.NeedsLayout"/>,
/// <see cref="WptDivergence.NeedsIframeScripting"/>, <see cref="WptDivergence.NeedsIndexedDb"/>,
/// <see cref="WptDivergence.NeedsTestDriver"/> and <see cref="WptDivergence.NeedsXmlDocuments"/>.
/// </para>
/// <para>
/// The tables are separate from the runner because the runner is a driver and these are an inventory: what
/// changes when a fix lands, a document is vendored or the pin moves is here, and what enforces it is there.
/// <c>Wpt/README.md</c> is the same inventory in prose, with what each defect is.
/// </para>
/// </remarks>
internal static class WptBrowserExclusions
{
    /// <summary>
    /// Upstream documents this lane deliberately does not vendor, as globs over their path in the wpt tree.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Checked against what <i>is</i> vendored, so a re-vendor that pulls one back in without revisiting the
    /// reason fails rather than quietly adding a red document.
    /// </para>
    /// <para>
    /// <b>Almost every row here is a document that cannot produce a per-test report at all</b> — a harness
    /// <c>ERROR</c> or <c>TIMEOUT</c>, or a page the driver's own deadline had to end — which is what puts it
    /// here rather than in <see cref="All"/>: a harness error covers the whole file and no per-test exclusion
    /// can name it. The rest are the globs upstream's own markers and this lane's one-directory rule earn, and
    /// the helper files of documents nothing here runs. Where a reason is a defect rather than a missing
    /// environment, the same defect is also named in <see cref="All"/> by a document that <i>does</i> report,
    /// so nothing is only recorded here.
    /// </para>
    /// </remarks>
    internal static readonly (string Pattern, string Reason)[] NotVendored =
    [
        // The fourth table is FrameBodies, and the two are opposites: a row here is a path the corpus does
        // not hold, and a row there is a path it holds and never runs. Nothing may be in both.
        // ------------------------------------------------------------ dom/events: the whole-directory rules
        // A suite is one directory (WptCorpus.BrowserTestFiles never descends), and these two hold nothing
        // this browser could answer anyway: `scrolling/` is a scroll offset, a scrollend event and a wheel
        // transaction, and `non-cancelable-when-passive/` dispatches touch and wheel input at a rendered box.
        // Both are layout, and Jint.Browser renders nothing.
        ("dom/events/scrolling/*", "a scroll offset and a scrollend event, which need a rendering to scroll"),
        ("dom/events/non-cancelable-when-passive/*", "touch and wheel input dispatched at a rendered box"),

        // Not documents: a `.window.js` is a script wpt wraps in a generated `.window.html`, and this lane
        // generates only the `.any.html` wrapper — see WptServerWrappers for why the worker one is out. A
        // `.worker.js` is a classic worker's top-level script, which the engine lane's table already declines.
        ("dom/events/*.window.js", "a .window.js script, whose generated wrapper this lane does not synthesize"),
        ("dom/events/*.worker.js", "a classic worker's top-level script: importScripts at file scope"),
        ("html/webappapis/scripting/events/*.window.js", "a .window.js script, whose generated wrapper this lane does not synthesize"),
        ("html/webappapis/scripting/events/event-handler-processing-algorithm-error/*", "a frameset, a worker and a second global per file"),
        ("html/webappapis/scripting/processing-model-2/integration-*", "the agent formalism and the job queue: `.any.js` files and four documents that each drive an iframe"),
        ("html/webappapis/scripting/processing-model-2/unhandled-promise-rejections/*", "an iframe, a shared worker, a service worker and a wptserve `.py` handler; the object model itself is `dom/abort/` and `html/webappapis/microtask-queuing/` in the engine lane"),
        ("html/webappapis/scripting/event-loops/*", "not a suite this PR vendors; update-the-rendering, an iframe and a manual test"),

        // Upstream's own markers, declined for the reasons the engine lane's table gives them.
        ("dom/events/*.tentative.html", "tests a proposal the specification has not adopted"),
        ("html/webappapis/scripting/events/*.tentative.html", "tests a proposal the specification has not adopted"),
        ("*-manual.htm", "a manual test: it asks a human to do something"),
        ("*-manual.html", "a manual test: it asks a human to do something"),

        // One origin, so a `.sub.` document reads as same-origin and asserts nothing. The engine lane's table
        // says the same about the `.sub.` files of `fetch/api/basic/`, and Vendor/README.md's serving section argues it.
        ("dom/events/*.sub.html", "wptserve substitution into a *second* origin, which this server does not have"),

        // ------------------------------------------------------------ not vendored, and the cause has gone
        // These four were harness errors because `document.createEvent` did not exist and each of them reaches
        // for it before a test could report. It exists now, so the reason these are not vendored is spent and
        // vendoring them is a change of its own: it moves the census's Documents and Tests columns, which the
        // change that fixes an engine deliberately does not. `keypress-dispatch-crash.html` needed one more
        // thing — `document.implementation.createDocument`, which the former DOM integration's IImplementation does not have
        // at all — and that is answered too now, from `additions` rather than from the former DOM integration.
        ("dom/events/Event-constants.html", "not vendored: it called document.createEvent at file scope, which now exists"),
        ("dom/events/Event-propagation.html", "not vendored: it called document.createEvent at file scope, which now exists"),
        ("dom/events/Event-dispatch-detached-click.html", "not vendored: it called document.createEvent inside its one test, which now exists"),
        ("dom/events/keypress-dispatch-crash.html", "not vendored: it called document.implementation.createDocument at file scope, which now exists"),

        // ------------------------------------------------------------ needs a name this browser does not have
        ("dom/events/Event-stopPropagation-cancel-bubbling.html", "not vendored: it read the legacy global `window.event`, which now exists"),
        ("dom/events/Event-dispatch-click.html", "follows a `javascript:` URL 87 times; a page here loads http, https, about: and data:"),

        // ------------------------------------------------------------ needs a rendering
        ("dom/events/Event-dispatch-on-disabled-elements.html", "five of its nine tests wait for CSS transition and animation events on a disabled control, and nothing animates without a rendering, so the file never completes; its testdriver-driven test is the last one and is never reached"),
        ("dom/events/click-on-absolute-pseudo.html", "reads `event.pseudoTarget` and `element.pseudo('::after')`; there is no pseudo-element model without generated content, and the assertion throws out of the click listener into a harness ERROR"),
        ("dom/events/webkit-animation-*-event.html", "waits for a CSS animation event; nothing animates without a rendering"),
        ("dom/events/webkit-transition-end-event.html", "waits for a CSS transition event; nothing animates without a rendering"),
        ("dom/events/EventListener-invoke-legacy.html", "waits for `animationend` and `transitionend`; nothing animates without a rendering"),
        ("dom/events/Event-timestamp-safe-resolution.html", "asserts that Event.timeStamp is *coarse*; PerformancePrototype records not coarsening as a deliberate divergence, which is why performance-timeline/webtiming-resolution.any.js is out of the engine lane too"),

        // ------------------------------------------------------------ one the corpus found and could not report
        // The one row that is a finding rather than a missing environment: the file's two tests wait for a
        // `focus` event that does not arrive, so it reports nothing and there is no per-test row to record it
        // under. What it would have asserted — that `relatedTarget` is retargeted to the shadow host — is
        // therefore untested here, which is why the reason says so rather than naming a category.
        ("dom/events/shadow-relatedTarget.html", "its two tests wait for a `focus` event that never reaches a capturing listener on the window, so the file reports nothing; focus retargeting across a shadow boundary is untested here as a result"),

        // ------------------------------------------------------------ needs a frame that runs script
        ("dom/events/Event-dispatch-throwing-multiple-globals.html", "needs a second global with a document in it"),
        ("dom/events/Event-timestamp-cross-realm-getter.html", "needs a second global with a document in it"),
        ("dom/events/replace-event-listener-null-browsing-context-crash.html", "a crash reproduction that removes an iframe mid-dispatch"),
        ("html/webappapis/scripting/events/compile-event-handler-settings-objects.html", "reads a handler compiled in an iframe's realm"),
        ("html/webappapis/scripting/events/onerroreventhandler.html", "drives an iframe"),
        ("html/webappapis/scripting/events/onerroreventhandler-frame.html", "the frame the file above loads; upstream keeps it beside the test rather than under resources/"),
        ("html/webappapis/scripting/events/resources/compiled-event-handler-settings-objects-support.html", "the iframe document of a test that is not vendored"),
        ("html/webappapis/scripting/events/resources/open-window.html", "the popup document of a test that is not vendored"),
        ("html/webappapis/scripting/events/resources/event-handler-body.js", "the helper of the idlharness-driven attribute tests below"),
        ("dom/events/resources/event-global-extra-frame.html", "the frame of event-global-extra.window.js, which is a .window.js"),
        ("dom/events/resources/large-dimension-document.sub.html", "a `.sub.` document, for a scrolling test that is not vendored"),

        // ------------------------------------------------------------ needs the WebIDL conformance harness
        // Every one of these opens with `idl_test([...])`, which is /resources/idlharness.js and
        // /resources/WebIDLParser.js — the framework the engine lane declines for the same reason. The failure
        // is `WebIDL2 is not defined` before any of them registers a test.
        ("html/webappapis/scripting/events/event-handler-all-global-events.html", "needs the WebIDL conformance harness"),
        ("html/webappapis/scripting/events/event-handler-attributes-*.html", "needs the WebIDL conformance harness"),

        // ------------------------------------------------------------ needs the timer's string handler
        // `setTimeout("{", 10)`, which TimerFunctions documents declining: compiling the string is `eval` by
        // another name and reachable even where a host disabled string compilation, so it is a TypeError here
        // as it is in Node. The engine lane declines html/webappapis/timers/evil-spec-example.any.js for
        // exactly this, and these four use the form to *raise* the error they are about.
        ("html/webappapis/scripting/processing-model-2/compile-error-in-set*.html", "setTimeout's string handler, which TimerFunctions documents declining"),
        ("html/webappapis/scripting/processing-model-2/runtime-error-in-set*.html", "setTimeout's string handler, which TimerFunctions documents declining"),

        // ------------------------------------------------------------ needs a second origin
        // `location.href.replace('://', '://www1.')` — a host this server is not, so the script never loads
        // and the file's whole subject, the muted "Script error." a cross-origin script reports, cannot arise.
        ("html/webappapis/scripting/processing-model-2/*-cross-origin*.html", "builds a second origin out of its own URL, and there is one origin here"),

        // ------------------------------------------------------------ helpers of documents that are not vendored
        ("html/webappapis/scripting/processing-model-2/support/*-in-set*.js", "the bodies of the string-handler tests above"),
        ("dom/events/resources/prefixed-animation-event-tests.js", "the body of the prefixed animation tests above"),

        // ============================================================ custom-elements
        // The corpus of HTML §4.13, and the shape of what is missing from it is one sentence: **most of it
        // is written against a second global**. `resources/custom-elements-helpers.js` gives it
        // `create_window_in_test`, which loads an iframe and resolves with its window, and `document_types()`,
        // which walks the current document, `new Document()`, `createHTMLDocument()`, an iframe's document and
        // an XHR-fetched one. These were listed when a frame had neither a document nor a window, so a file
        // built on either waited for a load that never came and the harness reported TIMEOUT — a whole-file
        // error no per-test exclusion can name. #3771 gave a frame both, and `create_window_in_test` resolves
        // now (`ChildFrameTests` runs the helper's own shape), so what is missing is the narrower half: the
        // window's constructors are the page's, because a frame shares the page's realm. **Each of these rows
        // is therefore owed a re-derivation**, which takes vendoring the document — that moves the census's
        // Documents and Tests columns and is a change of its own.

        // ------------------------------------------------------------ the whole-directory and marker rules
        ("custom-elements/form-associated/*", "ElementInternals and form association, which this package has no ElementInternals for"),
        ("custom-elements/registries/*", "scoped custom element registries, a second registry per shadow root and per element"),
        ("custom-elements/state/*", "CustomStateSet and its `:state()` selector, which needs a selector engine that knows about it"),
        ("custom-elements/htmlconstructor/*", "both documents build their subject in an iframe; with those out the directory holds nothing"),
        ("custom-elements/reactions/customized-builtins/*", "a directory this PR does not vendor"),
        ("custom-elements/*.tentative.html", "tests a proposal the specification has not adopted"),
        ("custom-elements/reactions/*.tentative.html", "tests a proposal the specification has not adopted"),
        ("custom-elements/*.window.js", "a .window.js script, whose generated wrapper this lane does not synthesize"),
        ("custom-elements/*.xhtml", "an XML document; a page here reads XML now, but a <script> in one does not run, so testharness.js never loads"),
        ("custom-elements/parser/*.xhtml", "an XML document, for the same reason"),
        ("custom-elements/*.svg", "the SVG document a test frames, not a test"),
        ("custom-elements/parser/*.svg", "the SVG document a test frames, not a test"),

        // ------------------------------------------------------------ needs a frame that runs script
        ("custom-elements/Document-createElement.html", "document_types(): every assertion is made in five documents, one of them an iframe's"),
        ("custom-elements/Document-createElement-customized-builtins.html", "document_types(): the same five documents"),
        ("custom-elements/adopted-callback.html", "adopts nodes between an iframe's document and this one"),
        ("custom-elements/append-children-to-new-parent-cycle.html", "builds its cycle in a second window"),
        ("custom-elements/connected-callbacks.html", "document_types(): the same five documents"),
        ("custom-elements/connected-callbacks-html-fragment-parsing.html", "parses its fragments in a second window"),
        ("custom-elements/cross-realm-callback-report-exception.html", "a callback whose realm is an iframe's"),
        ("custom-elements/custom-element-reaction-queue.html", "create_window_in_test"),
        ("custom-elements/disconnected-callbacks.html", "document_types(): the same five documents"),
        ("custom-elements/enqueue-custom-element-callback-reactions-inside-another-callback.html", "create_window_in_test"),
        ("custom-elements/perform-microtask-checkpoint-before-construction.html", "create_window_in_test"),
        ("custom-elements/pseudo-class-defined.html", "create_window_in_test"),
        ("custom-elements/pseudo-class-defined-customized-builtins.html", "create_window_in_test"),
        ("custom-elements/throw-on-dynamic-markup-insertion-counter-construct.html", "create_window_in_test"),
        ("custom-elements/throw-on-dynamic-markup-insertion-counter-reactions.html", "create_window_in_test"),
        ("custom-elements/upgrading.html", "document_types(): the same five documents"),
        ("custom-elements/parser/parser-uses-registry-of-owner-document.html", "parses into a document an iframe owns"),
        ("custom-elements/reactions/Document.html", "create_window_in_test"),
        ("custom-elements/reactions/HTMLAnchorElement.html", "create_window_in_test"),
        ("custom-elements/reactions/HTMLOptionElement.html", "create_window_in_test"),
        ("custom-elements/reactions/HTMLOptionsCollection.html", "create_window_in_test"),
        ("custom-elements/reactions/HTMLOutputElement.html", "create_window_in_test"),
        ("custom-elements/reactions/HTMLSelectElement.html", "create_window_in_test"),
        ("custom-elements/reactions/HTMLTableElement.html", "create_window_in_test"),
        ("custom-elements/reactions/HTMLTableRowElement.html", "create_window_in_test"),
        ("custom-elements/reactions/HTMLTableSectionElement.html", "create_window_in_test"),
        ("custom-elements/reactions/HTMLTitleElement.html", "create_window_in_test"),
        ("custom-elements/reactions/NamedNodeMap.html", "create_window_in_test"),
        ("custom-elements/reactions/Range.html", "create_window_in_test"),
        ("custom-elements/reactions/ShadowRoot.html", "create_window_in_test"),
        ("custom-elements/reactions/with-exceptions.html", "create_window_in_test"),
        ("custom-elements/upgrading/Document-importNode.html", "imports from an iframe's document"),
        ("custom-elements/upgrading/Document-importNode-customized-builtins.html", "imports from an iframe's document"),
        ("custom-elements/upgrading/Node-cloneNode.html", "clones into an iframe's document"),
        ("custom-elements/upgrading/upgrade-custom-element-error-event.html", "create_window_in_test"),
        ("custom-elements/upgrading/upgrading-enqueue-reactions.html", "create_window_in_test"),

        // ------------------------------------------------------------ needs ElementInternals
        // `attachInternals()` is the whole subject of these, and this package has no ElementInternals: a
        // form-associated custom element records the flag and takes part in no entry list. The reference is
        // at file scope in each, so none of them registers a test.
        ("custom-elements/HTMLElement-attachInternals.html", "attachInternals, which this package does not have"),
        ("custom-elements/ElementInternals-accessibility.html", "attachInternals, which this package does not have"),
        ("custom-elements/ElementInternals-role.html", "attachInternals, and get_computed_role is testdriver.js"),
        ("custom-elements/element-internals-aria-element-reflection.html", "attachInternals, which this package does not have"),
        ("custom-elements/element-internals-shadowroot.html", "attachInternals, which this package does not have"),

        // ------------------------------------------------------------ not a testharness document at all
        // A crash test and a print reftest: neither loads testharness.js, so neither can report anything and
        // the driver's own deadline is what ends them.
        ("custom-elements/prevent-extensions-crash.html", "a crash test: it loads no harness and asserts nothing"),
        ("custom-elements/when-defined-reentry-crash.html", "a crash test: it loads no harness and asserts nothing"),
        ("custom-elements/pseudo-class-defined-print.html", "a print reftest, which needs a rendering to compare"),
        ("custom-elements/pseudo-class-defined-print-ref.html", "the reference of the reftest above"),

        // ------------------------------------------------------------ one finding, one whole-file error
        // `CustomElementRegistry.html` is the corpus's largest file and it reaches `customElements.whenDefined`
        // with an invalid name, which HTML makes a rejected promise. The file attaches a handler on the very
        // next line, so a browser raises nothing — and Jint used to report HostPromiseRejectionTracker at the
        // tracker's own cadence rather than at HTML's microtask checkpoint, so `unhandledrejection` fired
        // before the handler existed and testharness made it a file-wide ERROR. That was the engine's cadence
        // rather than anything about custom elements, and sebastienros/jint#3711 fixed it: the engine now
        // notifies from the checkpoint over the promises still unhandled at it, which is what
        // `Engine.NotifyAboutRejectedPromises` is. So this row's cause is spent, exactly like the four above,
        // and vendoring the file is the same change of its own that they are — it moves the census's
        // Documents and Tests columns, which the change that fixes an engine deliberately does not.
        ("custom-elements/CustomElementRegistry.html", "not vendored: an `unhandledrejection` the engine raised at the tracker's cadence made it a file-wide error, and the cadence is HTML's now"),
        // A constructor that constructs a *second* instance of its own name before calling `super()`. HTML has
        // the parser *construct* a custom element, so the nested construction starts with an empty construction
        // stack and makes an element of its own; here the parser creates the element and the driver upgrades
        // it, so the stack is not empty and the nested `super()` takes the element being upgraded. The outer
        // `super()` then finds the already-constructed marker, and the InvalidStateError is reported at the
        // global scope, which testharness makes a file-wide ERROR.
        ("custom-elements/parser/parser-uses-constructed-element.html", "the parser upgrades a custom element where HTML constructs one, so a constructor that constructs its own name before super() takes the element being upgraded"),

        // ============================================================ dom/nodes, dom/collections, dom/lists,
        // dom/traversal, dom/ranges and html/dom — the DOM standard's own corpus, and HTML's DOM half.

        // ------------------------------------------------------------ the whole-directory rule
        // A suite is one directory, because WptCorpus.BrowserTestFiles lists a directory's own files and never
        // descends. None of these is one, and each says what it would need.
        ("dom/nodes/Document-contentType/*", "generated documents, each served with a `.headers` sidecar naming a content type of its own"),
        ("dom/nodes/Document-createElement-namespace-tests/*", "XML and XHTML fixtures the namespace test frames"),
        ("dom/nodes/crashtests/*", "crash reproductions: none loads testharness.js, so none can report"),
        ("dom/nodes/insertion-removing-steps/*", "HTML's insertion and removing steps, which are about a rendering and a form owner"),
        ("dom/nodes/moveBefore/*", "moveBefore(), which this package's Node bindings do not have"),
        ("dom/ranges/crashtests/*", "crash reproductions, which load no harness"),
        ("dom/ranges/tentative/*", "tests a proposal the specification has not adopted"),
        ("dom/traversal/unfinished/*", "upstream's own name for tests it has not finished"),
        ("html/dom/directionality/*", "the directionality algorithm, which needs a rendering to observe"),
        ("html/dom/documents/resource-metadata-management/*", "the resource metadata of a document, which nobody has vendored yet"),
        ("html/dom/elements/*", "the per-element documents, which this change does not vendor"),
        ("html/dom/partial-updates/*", "a rendering: each compares what a partial update painted"),
        ("html/dom/render-blocking/*", "render-blocking, which needs a rendering to block"),

        // ------------------------------------------------------------ html/browsers/browsing-the-web/history-traversal
        ("html/browsers/browsing-the-web/history-traversal/*context_name*.html", "window.name over navigations and windows, which nobody has vendored yet"),
        ("html/browsers/browsing-the-web/history-traversal/window-name-*.html", "window.name over navigations and windows, which nobody has vendored yet"),
        ("html/browsers/browsing-the-web/history-traversal/history-traversal-*.html", "traverses the history of a frame, which has none of its own here (Jint.Browser/Dom/divergences.md)"),

        // ------------------------------------------------------------ html/browsers/history/the-location-interface
        ("html/browsers/history/the-location-interface/*.sub.html", "wptserve substitution into a *second* origin, which this server does not have"),
        ("html/browsers/history/the-location-interface/location-*.html", "the members of Location and what its setters parse, which nobody has vendored yet"),
        ("html/browsers/history/the-location-interface/same-hash.html", "scrolls to a fragment inside a frame, where a move to a fragment loads the document again (Jint.Browser/Dom/divergences.md)"),

        // ------------------------------------------------------------ html/semantics/scripting-1/the-script-element/module/dynamic-import
        // What is here asks for the base URL of an import(). The two documents of the first row report nothing: the TypeError of
        // the string handler reaches the harness. Their siblings with inline scripts report, and are cases.
        ("html/semantics/scripting-1/the-script-element/module/dynamic-import/string-compilation-base-url-external-*.html", "setTimeout's string handler, which TimerFunctions documents declining"),
        ("html/semantics/scripting-1/the-script-element/module/dynamic-import/*nonce*", "the nonce of a content security policy, which nobody has vendored yet"),
        ("html/semantics/scripting-1/the-script-element/module/dynamic-import/*.sub.html", "wptserve substitution into a *second* origin, which this server does not have"),
        ("html/semantics/scripting-1/the-script-element/module/dynamic-import/*.tentative.html", "upstream marks it tentative: what it asserts is not in a standard yet"),

        // ------------------------------------------------------------ html/browsers/the-window-object/named-access-on-the-window-object
        ("html/browsers/the-window-object/named-access-on-the-window-object/*.sub.html", "wptserve substitution into a *second* origin, which this server does not have"),
        ("html/browsers/the-window-object/named-access-on-the-window-object/*.window.js", "a .window.js script, whose generated wrapper this lane does not synthesize"),

        // ------------------------------------------------------------ html/dom/documents/dom-tree-accessors
        // Only the named getter of Document is here. Its document about built-in members that names do not hide is a
        // `.tentative.html`, which the marker below covers: Web IDL's [LegacyOverrideBuiltIns] says the opposite.
        ("html/dom/documents/dom-tree-accessors/Document.*", "body, currentScript and getElementsByClassName of a document, which nobody has vendored yet"),
        ("html/dom/documents/dom-tree-accessors/Element.*", "getElementsByClassName of an element, which nobody has vendored yet"),
        ("html/dom/documents/dom-tree-accessors/document.*", "the title, head and collections of a document, which nobody has vendored yet"),
        ("html/dom/documents/dom-tree-accessors/*-crash.html", "a crash test: it loads no harness and asserts nothing"),

        // ------------------------------------------------------------ not a document, and upstream's markers
        ("dom/nodes/*.window.js", "a .window.js script, whose generated wrapper this lane does not synthesize"),
        ("dom/collections/*.window.js", "a .window.js script, whose generated wrapper this lane does not synthesize"),
        ("dom/traversal/*.window.js", "a .window.js script, whose generated wrapper this lane does not synthesize"),
        ("html/dom/*.tentative.html", "tests a proposal the specification has not adopted"),
        ("dom/nodes/*.sub.html", "wptserve substitution into a *second* origin, which this server does not have"),
        ("html/dom/*.sub.html", "wptserve substitution into a *second* origin, which this server does not have"),

        // ------------------------------------------------------------ an XML document
        // The server answers `.xhtml` with application/xhtml+xml and `.svg` with image/svg+xml, and a page
        // here reads both with the XML parser now. What has not moved is the other half: the former DOM integration's XML
        // parser prepares no script element, so a document that loads `testharness.js` through a
        // <script src> registers nothing and reports nothing — which is a not-vendored reason and never an
        // exclusion. WptDivergence.NeedsXmlDocuments has no rows left; README.md says what its rows became.
        ("dom/nodes/*.xhtml", "an XML document; a <script> in one does not run here, so testharness.js never loads"),
        ("dom/nodes/*.xht", "an XML document, in upstream's older spelling"),
        ("dom/nodes/*.svg", "an SVG document a test frames, not a test"),
        ("dom/nodes/*-xml.xml", "an XML fixture of a document that is not vendored"),
        ("dom/nodes/Node-isEqualNode-iframe*.xml", "the two XML frames of a test that is not vendored"),
        ("dom/nodes/getElementsByClassName-1*.xml", "two XML fixtures of documents that are not vendored"),

        // ------------------------------------------------------------ needs the WebIDL conformance harness
        ("html/dom/idlharness.https.html", "idl_test([...]), which the engine lane declines for the same reason"),
        ("html/dom/usvstring-reflection.https.html", "needs webrtc/RTCPeerConnection-helper.js and a real RTCPeerConnection to reflect a USVString off"),

        // ------------------------------------------------------------ HTML's reflection suite
        // **All ten generated documents are cases**, 56,660 assertions, because HTML §2.6.1's reflection
        // algorithms are implemented (Jint.Browser/Dom/ReflectedAttribute.cs) and the bodies in
        // contract.json state, per member, which of them it takes. Nine of the ten pass whole; the 16 rows
        // the tenth still needs are not reflection at all but the dependency — <style>'s `media`, which
        // The former CSS integration refuses from inside setAttribute.
        //
        // The issue that vendored them is #3770, and what kept them out was never that they are slow: the
        // whole set runs in about 22 s, the largest (reflection-embedded.html, 8,922 tests) in 7.3 s, well
        // inside the driver's 30 s deadline. It was the artefact — the smallest table of patterns covering
        // 22,028 failures was over four thousand rows, every one of them saying the same thing — and the
        // answer was to write the attribute tables one family at a time instead.
        //
        // Two files here are not part of that and stay out.
        ("html/dom/reflection-original.html", "the same suite in the aggregating spelling, which reports only failures rather than one test per assertion — a second answer to what reflection-*.html already say"),
        ("html/dom/elements-aria-enumerated.js", "the attribute table of aria-attribute-reflection-enumerated.tentative.html, which tests a proposal the specification has not adopted"),

        // ------------------------------------------------------------ not a testharness document at all
        ("dom/nodes/*crash.html", "a crash reproduction: it loads no harness and asserts nothing"),
        ("dom/collections/*crash.html", "a crash reproduction: it loads no harness and asserts nothing"),
        ("dom/ranges/*crash.html", "a crash reproduction: it loads no harness and asserts nothing"),
        ("dom/nodes/remove-from-shadow-host-and-adopt-into-iframe.html", "a reftest, which needs a rendering to compare"),
        ("dom/nodes/remove-from-shadow-host-and-adopt-into-iframe-ref.html", "the reference of the reftest above"),

        // ------------------------------------------------------------ a helper document upstream keeps beside its test
        // A document directly under a suite is a case (WptCorpus.BrowserTestFiles), so a helper vendored there
        // would have to report and none of these can: they are frames and fragments. Their tests are in the
        // group below, for the reason a frame is never given an engine here.
        ("dom/nodes/Node-parentNode-iframe.html", "the frame of Node-parentNode.html"),
        ("dom/nodes/getElementsByClassNameFrame.htm", "the frame of getElementsByClassName-31.htm"),
        ("dom/nodes/query-target-in-load-event.part.html", "the fragment query-target-in-load-event.html loads"),
        ("dom/ranges/Range-test-iframe.html", "the iframe body five Range documents evaluate their endpoints in"),
        ("dom/traversal/support/TreeWalker-acceptNode-filter-cross-realm-null-browsing-context-subframe.html", "the subframe of a test that is not vendored"),

        // ------------------------------------------------------------ a frame that runs script
        // Listed when a frame had neither a document nor a window, so an `iframe.onload` never arrived and a
        // file that waits for one reported TIMEOUT — a harness error covering the whole file. #3771 gave a
        // frame a document and a window and `load` fires now, so **the reason on each of these rows is owed a
        // re-derivation**; it takes vendoring the document, which moves the census's Documents and Tests
        // columns and is a change of its own.
        ("dom/nodes/Comment-constructor.html", "its last test waits for an iframe's load; the other fifteen do report, and all fifteen fail because `new Comment()` is an illegal constructor"),
        ("dom/nodes/Text-constructor.html", "the same file for Text, and the same refusal in its fifteen reported tests"),
        ("dom/nodes/Document-URL.html", "waits for an iframe that follows a redirect"),
        ("dom/nodes/Document-characterSet-normalization-1.html", "builds one iframe per encoding label and waits for each"),
        ("dom/nodes/Document-characterSet-normalization-2.html", "the same, for the second half of the label table"),
        ("dom/nodes/Document-createElement-namespace.html", "an iframe per XML fixture, each of which has to run script"),
        ("dom/nodes/MutationObserver-cross-realm-callback-report-exception.html", "a callback whose realm is an iframe's"),
        ("dom/nodes/Node-parentNode.html", "its four reported tests pass and the fifth waits for a frame"),
        ("dom/nodes/Node-baseURI.html", "its four reported tests pass and the rest wait for an iframe's base URL"),
        ("dom/nodes/attach-shadow-realm-after-adoption.html", "reads `customElements` off an iframe's window at file scope"),
        ("dom/nodes/create-element-realm-after-adoption.html", "the same window, at file scope"),
        ("dom/nodes/getElementsByClassName-31.htm", "waits for getElementsByClassNameFrame.htm"),
        ("dom/nodes/query-target-in-load-event.html", "waits for the fragment it loads in a frame"),
        ("dom/traversal/TreeWalker-acceptNode-filter-cross-realm-null-browsing-context.html", "needs a frame it can then remove, so that the filter's realm has no browsing context"),

        // ------------------------------------------------------------ a member reached at file scope
        // Each of these asks for a member the bindings do not have before it has registered a test, so the
        // harness reports ERROR for the whole file. The member itself is the exclusion table's business and is
        // named there test by test by a document that does report; what is different here is only *when* it is
        // reached.
        //
        // **Thirty-one of them are here for a reason that has been spent**: `dom/common.js`, the shared
        // fixture builder of the Range and traversal suites, calls `createCDATASection` at file scope and
        // `document.implementation.createDocument` two lines later, and both exist now. Vendoring them is a
        // change of its own — it moves the census's Documents and Tests columns, which the change that fixes
        // an engine deliberately does not — which is the same standing this table already gives the four
        // `dom/events/` documents that were waiting on `document.createEvent`.
        ("dom/ranges/Range-mutations-*.html", "not vendored: dom/common.js called document.createCDATASection at file scope, which now exists"),
        ("dom/ranges/Range-cloneContents.html", "not vendored: it called createCDATASection through dom/common.js at file scope, which now exists"),
        ("dom/ranges/Range-cloneRange.html", "not vendored: it called createCDATASection through dom/common.js at file scope, which now exists"),
        ("dom/ranges/Range-collapse.html", "not vendored: it called createCDATASection through dom/common.js at file scope, which now exists"),
        ("dom/ranges/Range-commonAncestorContainer.html", "not vendored: it called createCDATASection through dom/common.js at file scope, which now exists"),
        ("dom/ranges/Range-compareBoundaryPoints.html", "not vendored: it called createCDATASection through dom/common.js at file scope, which now exists"),
        ("dom/ranges/Range-comparePoint.html", "not vendored: it called createCDATASection through dom/common.js at file scope, which now exists"),
        ("dom/ranges/Range-deleteContents.html", "not vendored: it called createCDATASection through dom/common.js at file scope, which now exists"),
        ("dom/ranges/Range-extractContents.html", "not vendored: it called createCDATASection through dom/common.js at file scope, which now exists"),
        ("dom/ranges/Range-insertNode.html", "not vendored: it called createCDATASection through dom/common.js at file scope, which now exists"),
        ("dom/ranges/Range-intersectsNode.html", "not vendored: it called createCDATASection through dom/common.js at file scope, which now exists"),
        ("dom/ranges/Range-isPointInRange.html", "not vendored: it called createCDATASection through dom/common.js at file scope, which now exists"),
        ("dom/ranges/Range-selectNode.html", "not vendored: it called createCDATASection through dom/common.js at file scope, which now exists"),
        ("dom/ranges/Range-set.html", "not vendored: it called createCDATASection through dom/common.js at file scope, which now exists"),
        ("dom/ranges/Range-surroundContents.html", "not vendored: it called createCDATASection through dom/common.js at file scope, which now exists"),
        ("dom/traversal/NodeIterator.html", "not vendored: it called createCDATASection through dom/common.js at file scope, which now exists"),
        ("dom/traversal/NodeIterator-removal.html", "not vendored: it called createCDATASection through dom/common.js at file scope, which now exists"),
        ("dom/traversal/TreeWalker.html", "not vendored: it called createCDATASection through dom/common.js at file scope, which now exists"),
        ("dom/nodes/Node-compareDocumentPosition.html", "not vendored: it called createCDATASection at file scope, which now exists"),
        ("dom/nodes/Node-contains.html", "not vendored: it called createCDATASection at file scope, which now exists"),
        ("dom/nodes/Node-properties.html", "not vendored: it called createCDATASection at file scope, which now exists"),
        ("dom/nodes/MutationObserver-textContent.html", "not vendored: it called createCDATASection in a promise whose rejection testharness makes a file-wide error; the member now exists"),
        ("dom/nodes/Document-createAttribute.html", "not vendored: it called document.implementation.createDocument at file scope, which now exists"),
        ("dom/nodes/DocumentType-remove.html", "not vendored: it called document.implementation.createDocument at file scope, which now exists"),
        ("dom/nodes/Node-textContent.html", "not vendored: it called document.implementation.createDocument at file scope, which now exists"),
        ("dom/nodes/append-on-Document.html", "not vendored: it called document.implementation.createDocument at file scope, which now exists"),
        ("dom/nodes/prepend-on-Document.html", "not vendored: it called document.implementation.createDocument at file scope, which now exists"),
        ("dom/nodes/Node-lookupNamespaceURI.html", "setAttributeNode at file scope, after seventy-two of its tests have reported"),
        ("html/dom/aria-element-reflection-labelledby.html", "reads firstElementChild off a null shadow root in a promise, which testharness makes a file-wide error"),

        // ------------------------------------------------------------ one file each
        ("dom/collections/domstringmap-supported-property-names.html", "a SyntaxError escapes its third test at file scope and no `error` event carries it to the harness, so the file reports three of its five and then times out"),
        ("dom/nodes/MutationObserver-attributes.html", "thirty-four of its tests report and one waits forever for a record the observer never delivers"),
        ("dom/nodes/MutationObserver-childList.html", "the same, after thirty-eight"),

        // ============================================================ html/semantics/selectors/pseudo-classes
        // HTML §4.16.3's own suite. Four of its files are out, and none of the reasons is a defect.
        ("html/semantics/selectors/pseudo-classes/autofill.html", "its two assertions are test_valid_selector, which is /css/support/parsing-testcommon.js - a helper root this corpus does not vendor - so the file throws at file scope and reports nothing at all"),
        ("html/semantics/selectors/pseudo-classes/*.window.js", "a .window.js script, whose generated wrapper this lane does not synthesize"),
        ("html/semantics/selectors/pseudo-classes/indeterminate-radio-group.html", "a reftest: it loads no testharness.js and is judged against a reference rendering, which this browser has no way to produce"),
        ("html/semantics/selectors/pseudo-classes/indeterminate-radio-group-ref.html", "the reference of the reftest above"),

        // ============================================================ console, domxpath, domparsing, css/geometry
        ("console/*.tentative.html", "tests a proposal the specification has not adopted"),
        ("domxpath/*.tentative.html", "tests a proposal the specification has not adopted"),
        ("domxpath/*-crash.html", "a crash test: it loads no harness and asserts nothing"),
        ("domxpath/xml_xpath_runner.html", "reads xhr.responseXML at setup to register its tests; XMLHttpRequest lives in Jint/WebApi and has no responseXML, so the load handler throws a whole-file harness ERROR"),
        ("domxpath/xml_xpath_tests.xml", "the XML payload of xml_xpath_runner.html above"),
        ("domparsing/tentative/*", "tests a proposal the specification has not adopted"),
        ("domparsing/*-crash.html", "a crash test: it loads no harness and asserts nothing"),
        ("domparsing/*.xhtml", "an XML document; a page here reads XML now, but a <script> in one does not run, so testharness.js never loads"),
        ("domparsing/*.sub.html", "wptserve substitution into a *second* origin, which this server does not have"),
        ("domparsing/DOMParser-parseFromString-encoding.html", "asserts inside setup() that <meta charset=\"windows-1252\"> changes document.characterSet, throwing a whole-file harness ERROR before any test runs"),
        ("css/geometry/*.worker.js", "a classic worker's top-level script: importScripts at file scope"),

        // ============================================================ html/semantics/forms/the-form-element
        ("html/semantics/forms/the-form-element/*-crash.html", "a crash test: it loads no harness and asserts nothing"),
        ("html/semantics/forms/the-form-element/form-action-submission*.html", "each test submits a form inside a child frame and waits for the frame's next document to call its parent; child-frame navigation is unsupported (Jint.Browser/Dom/divergences.md), so the submission moves the whole page and the file reports nothing"),
        ("html/semantics/forms/the-form-element/resources/*", "the frames of the two submission documents above"),
        ("html/semantics/forms/the-form-element/form-requestsubmit.html", "one test submits a form into a child frame and waits for its load; child-frame navigation is unsupported (Jint.Browser/Dom/divergences.md), so the submission moves the whole page and the file reports nothing. Events/FormSubmissionReentrancyTests has its reentrancy tests"),
    ];

    /// <summary>
    /// Documents this lane vendors and serves and never runs: the body a case loads into a frame.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>A document directly under a suite is a case</b> — that is <c>WptCorpus.BrowserTestFiles</c>, which
    /// never descends, so a helper lives under <c>resources/</c> or <c>support/</c> and a case does not.
    /// Upstream does not always agree: <c>ParentNode-querySelector-All-content.html</c> sits beside the three
    /// documents that load it, and it is a fixture with no <c>testharness.js</c> in it, so running it as a
    /// case is a page that registers nothing and times out. Before this table the only two answers were
    /// exactly those — run it and time out, or leave it out of the corpus and lose every case that loads it.
    /// </para>
    /// <para>
    /// <b>So the third answer is this one, and its rule is a two-sided one like every other table here:</b> a
    /// row must name a document the corpus really holds, under a suite this lane claims, and no row may also
    /// be a <see cref="NotVendored"/> pattern — a path cannot both be absent and be served.
    /// <c>WptBrowserTestRunner.EveryVendoredDocumentIsAccountedFor</c> is what holds all three.
    /// </para>
    /// <para>
    /// It takes no <see cref="MinimumTests"/> entry and appears in no census column, because neither counts
    /// anything about a document that reports nothing. What holds it to its job is the case that loads it:
    /// the three selector documents fail loudly if the frame they wait for never arrives.
    /// </para>
    /// </remarks>
    internal static readonly (string Path, string Reason)[] FrameBodies =
    [
        ("dom/nodes/ParentNode-querySelector-All-content.html", "the fixture Element-matches.html, Element-webkitMatchesSelector.html and ParentNode-querySelector-All.html each load into a frame and run their whole table against"),
        ("html/semantics/selectors/pseudo-classes/focus-iframe.html", "the frame focus.html loads to assert that :focus does not match a focused element inside it"),
        ("html/browsers/the-window-object/named-access-on-the-window-object/cross-global-support.html", "the frame whose element cross-global-npo.html reads from every object of the frame's prototype chain"),
        ("html/browsers/the-window-object/named-access-on-the-window-object/test.html", "the frameset named-objects.html loads into a frame"),
    ];

    /// <summary>
    /// The documents this lane opens on a <b>touch device</b>, because what they are about needs one.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>An environment, not an exclusion.</b> Touch detection is a client's decision here
    /// (<c>Jint.Browser/Runtime/TouchEmulation</c>), so a page is not a touch device unless somebody says so
    /// — and a document that guards its rows with
    /// <c>assert_implements_optional('ontouchstart' in document)</c> is asking exactly that question. Left
    /// alone it declines and reports <c>PRECONDITION_FAILED</c>, which is a row that measures nothing; run on
    /// a touch device it reports what it is really about. This is the lane's counterpart of upstream's own
    /// per-test preferences, and it is the same page seam a client has:
    /// <c>Page.SetTouchEmulationAsync</c>, applied before the navigation so the document parses in it.
    /// </para>
    /// <para>
    /// <b>Its rule is the two-sided one every table here has:</b> a row must name a document that is a case
    /// of a suite this lane claims, and — because a document run in the wrong environment is worse than one
    /// nobody configured — the row is only worth having while the document's rows really need it, which the
    /// exclusion discipline enforces from the other side: turn the emulation off and the six rows this
    /// retires go back to <c>PRECONDITION_FAILED</c> with nothing naming them, and the run fails.
    /// <c>WptBrowserTestRunner.EveryVendoredDocumentIsAccountedFor</c> holds the first half.
    /// </para>
    /// </remarks>
    internal static readonly (string Path, string Reason)[] TouchDocuments =
    [
        ("dom/nodes/Document-createEvent.https.html", "its six TouchEvent rows are guarded by assert_implements_optional(\"ontouchstart\" in document), which is the question touch emulation answers"),
    ];

    /// <summary>Whether this lane opens <paramref name="path"/> as a touch device.</summary>
    internal static bool NeedsTouchEmulation(string path)
    {
        foreach (var (document, _) in TouchDocuments)
        {
            if (string.Equals(document, path, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// How many tests each case must at least report, so a document that quietly stopped registering fails
    /// rather than passing with nothing in it.
    /// </summary>
    /// <remarks>
    /// Exact counts rather than floors, because every one of them was measured: a document registers its cases
    /// as its scripts run, and one that registers fewer has met something the driver should hear about.
    /// <c>EventTarget-dispatchEvent.html</c> is the reason this is not decorative — it reported <b>one</b> of
    /// its twenty-five until <c>dom/nodes/Document-createEvent.js</c>, the helper it loads by absolute path,
    /// was vendored beside it.
    /// </remarks>
    internal static readonly Dictionary<string, int> MinimumTests = new(StringComparer.Ordinal)
    {
        ["html/semantics/embedded-content/the-img-element/Image-constructor.html"] = 5,
        ["html/semantics/embedded-content/the-img-element/nonexistent-image.html"] = 1,
        ["html/semantics/embedded-content/the-img-element/img-picture-ancestor.html"] = 4,
        ["html/semantics/embedded-content/the-img-element/update-the-source-set.html"] = 89,
        ["custom-elements/CustomElementRegistry-constructor-and-callbacks-are-held-strongly.html"] = 5,
        ["html/infrastructure/common-dom-interfaces/collections/htmlallcollection.html"] = 41,
        ["html/obsolete/requirements-for-implementations/other-elements-attributes-and-apis/document-all.html"] = 2,
        ["custom-elements/CustomElementRegistry-getName.html"] = 4,
        ["custom-elements/Document-createElementNS-customized-builtins.html"] = 3,
        ["custom-elements/Document-createElementNS-prefix-timing.html"] = 3,
        ["custom-elements/Document-createElementNS.html"] = 4,
        ["custom-elements/HTMLElement-constructor-customized-builtins.html"] = 2,
        ["custom-elements/HTMLElement-constructor.html"] = 12,
        ["custom-elements/attribute-changed-callback.html"] = 13,
        ["custom-elements/builtin-coverage.html"] = 444,
        ["custom-elements/connected-callbacks-template.html"] = 1,
        ["custom-elements/customized-built-in-constructor-exceptions.html"] = 5,
        ["custom-elements/historical.html"] = 3,
        ["custom-elements/microtasks-and-constructors.html"] = 5,
        ["custom-elements/overwritten-customElements-global.html"] = 4,
        ["custom-elements/parser/parser-constructs-custom-element-in-document-write.html"] = 2,
        ["custom-elements/parser/parser-constructs-custom-element-synchronously.html"] = 1,
        ["custom-elements/parser/parser-constructs-custom-elements-with-is.html"] = 2,
        ["custom-elements/parser/parser-constructs-custom-elements.html"] = 2,
        ["custom-elements/parser/parser-custom-element-in-foreign-content.html"] = 1,
        ["custom-elements/parser/parser-fallsback-to-unknown-element.html"] = 4,
        ["custom-elements/parser/parser-sets-attributes-and-children.html"] = 5,
        ["custom-elements/parser/serializing-html-fragments-customized-builtins.html"] = 3,
        ["custom-elements/range-and-constructors.html"] = 2,
        ["custom-elements/reaction-timing.html"] = 3,
        ["custom-elements/reactions/Animation.html"] = 3,
        ["custom-elements/reactions/AriaMixin-element-attributes.html"] = 16,
        ["custom-elements/reactions/AriaMixin-string-attributes.html"] = 80,
        ["custom-elements/reactions/Attr.html"] = 2,
        ["custom-elements/reactions/CSSStyleDeclaration.html"] = 30,
        ["custom-elements/reactions/ChildNode.html"] = 7,
        ["custom-elements/reactions/DOMStringMap.html"] = 8,
        ["custom-elements/reactions/DOMTokenList.html"] = 19,
        ["custom-elements/reactions/Element.html"] = 47,
        ["custom-elements/reactions/ElementContentEditable.html"] = 2,
        ["custom-elements/reactions/HTMLElement.html"] = 22,
        ["custom-elements/reactions/Node.html"] = 14,
        ["custom-elements/reactions/ParentNode.html"] = 4,
        ["custom-elements/reactions/Selection.html"] = 1,
        ["custom-elements/upgrading/Node-cloneNode-customized-builtins.html"] = 1,
        ["custom-elements/upgrading/upgrading-parser-created-element.html"] = 6,
        ["dom/collections/HTMLCollection-as-prototype.html"] = 2,
        ["dom/collections/HTMLCollection-delete.html"] = 4,
        ["dom/collections/HTMLCollection-empty-name.html"] = 7,
        ["dom/collections/HTMLCollection-iterator.html"] = 6,
        ["dom/collections/HTMLCollection-own-props.html"] = 8,
        ["dom/collections/HTMLCollection-supported-property-indices.html"] = 7,
        ["dom/collections/HTMLCollection-supported-property-names.html"] = 6,
        ["dom/collections/namednodemap-supported-property-names.html"] = 3,
        ["dom/events/AddEventListenerOptions-once.any.html"] = 4,
        ["dom/events/AddEventListenerOptions-passive.any.html"] = 5,
        ["dom/events/AddEventListenerOptions-signal.any.html"] = 11,
        ["dom/events/Body-FrameSet-Event-Handlers.html"] = 48,
        ["dom/events/CustomEvent.html"] = 3,
        ["dom/events/Event-cancelBubble.html"] = 8,
        ["dom/events/Event-constructors.any.html"] = 14,
        ["dom/events/Event-defaultPrevented-after-dispatch.html"] = 2,
        ["dom/events/Event-defaultPrevented.html"] = 8,
        ["dom/events/Event-dispatch-bubble-canceled.html"] = 1,
        ["dom/events/Event-dispatch-bubbles-false.html"] = 5,
        ["dom/events/Event-dispatch-bubbles-true.html"] = 5,
        ["dom/events/Event-dispatch-detached-input-and-change.html"] = 12,
        ["dom/events/Event-dispatch-handlers-changed.html"] = 1,
        ["dom/events/Event-dispatch-multiple-cancelBubble.html"] = 1,
        ["dom/events/Event-dispatch-multiple-stopPropagation.html"] = 1,
        ["dom/events/Event-dispatch-omitted-capture.html"] = 1,
        ["dom/events/Event-dispatch-order-at-target.html"] = 1,
        ["dom/events/Event-dispatch-order.html"] = 1,
        ["dom/events/Event-dispatch-other-document.html"] = 1,
        ["dom/events/Event-dispatch-propagation-stopped.html"] = 1,
        ["dom/events/Event-dispatch-redispatch.html"] = 4,
        ["dom/events/Event-dispatch-reenter.html"] = 1,
        ["dom/events/Event-dispatch-single-activation-behavior.html"] = 132,
        ["dom/events/Event-dispatch-target-moved.html"] = 1,
        ["dom/events/Event-dispatch-target-removed.html"] = 1,
        ["dom/events/Event-dispatch-throwing.html"] = 2,
        ["dom/events/Event-init-while-dispatching.html"] = 5,
        ["dom/events/Event-initEvent.html"] = 12,
        ["dom/events/Event-isTrusted.any.html"] = 1,
        ["dom/events/Event-returnValue.html"] = 7,
        ["dom/events/Event-stopImmediatePropagation.html"] = 1,
        ["dom/events/Event-subclasses-constructors.html"] = 49,
        ["dom/events/Event-timestamp-high-resolution.html"] = 4,
        ["dom/events/Event-type-empty.html"] = 2,
        ["dom/events/Event-type.html"] = 3,
        ["dom/events/EventListener-handleEvent-cross-realm.html"] = 5,
        ["dom/events/EventListener-handleEvent.html"] = 6,
        ["dom/events/EventListenerOptions-capture.html"] = 4,
        ["dom/events/EventTarget-add-listener-platform-object.html"] = 1,
        ["dom/events/EventTarget-add-remove-listener.any.html"] = 1,
        ["dom/events/EventTarget-addEventListener.any.html"] = 1,
        ["dom/events/EventTarget-constructible.any.html"] = 3,
        ["dom/events/EventTarget-dispatchEvent-returnvalue.html"] = 2,
        ["dom/events/EventTarget-dispatchEvent.html"] = 25,
        ["dom/events/EventTarget-removeEventListener.any.html"] = 1,
        ["dom/events/EventTarget-this-of-listener.html"] = 6,
        ["dom/events/KeyEvent-initKeyEvent.html"] = 3,
        ["dom/events/event-disabled-dynamic.html"] = 1,
        ["dom/events/event-global-is-still-set-when-coercing-beforeunload-result.html"] = 1,
        ["dom/events/event-global-is-still-set-when-reporting-exception-onerror.html"] = 1,
        ["dom/events/event-global.html"] = 8,
        ["dom/events/event-handler-attribute-replace-preserves-passive.html"] = 2,
        ["dom/events/event-src-element-nullable.html"] = 1,
        ["dom/events/focus-event-document-move.html"] = 1,
        // Three variants, three cases: the file reads `location.search` and hangs its two tests
        // off the target the query names.
        ["dom/events/handler-count.html?document"] = 2,
        ["dom/events/handler-count.html?element"] = 2,
        ["dom/events/handler-count.html?window"] = 2,
        ["dom/events/label-default-action.html"] = 1,
        ["dom/events/mouse-event-retarget.html"] = 1,
        ["dom/events/no-focus-events-at-clicking-editable-content-in-link.html"] = 2,
        ["dom/events/passive-by-default.html"] = 100,
        ["dom/events/pointer-event-document-move.html"] = 1,
        ["dom/events/preventDefault-during-activation-behavior.html"] = 1,
        ["dom/events/remove-all-listeners.html"] = 2,
        ["dom/events/window-composed-path.html"] = 1,
        ["dom/events/window-event-restored-after-throwing-onerror.html"] = 1,
        ["dom/lists/DOMTokenList-Iterable.html"] = 6,
        ["dom/lists/DOMTokenList-coverage-for-attributes.html"] = 175,
        ["dom/lists/DOMTokenList-iteration.html"] = 6,
        ["dom/lists/DOMTokenList-stringifier.html"] = 1,
        ["dom/lists/DOMTokenList-value.html"] = 1,
        ["dom/nodes/Attr-prefix.html"] = 6,
        ["dom/nodes/CharacterData-appendChild.html"] = 9,
        ["dom/nodes/CharacterData-appendData.html"] = 14,
        ["dom/nodes/CharacterData-data.html"] = 16,
        ["dom/nodes/CharacterData-deleteData.html"] = 18,
        ["dom/nodes/CharacterData-insertData.html"] = 18,
        ["dom/nodes/CharacterData-remove.html"] = 12,
        ["dom/nodes/CharacterData-replaceData.html"] = 34,
        ["dom/nodes/CharacterData-substringData.html"] = 28,
        ["dom/nodes/CharacterData-surrogates.html"] = 8,
        ["dom/nodes/ChildNode-after.html"] = 45,
        ["dom/nodes/ChildNode-before.html"] = 45,
        ["dom/nodes/ChildNode-replaceWith.html"] = 33,
        ["dom/nodes/DOMImplementation-createDocument.html"] = 434,
        ["dom/nodes/DOMImplementation-createDocumentType.html"] = 82,
        ["dom/nodes/DOMImplementation-createHTMLDocument-with-saved-implementation.html"] = 1,
        ["dom/nodes/DOMImplementation-createHTMLDocument.html"] = 13,
        ["dom/nodes/DOMImplementation-hasFeature.html"] = 137,
        ["dom/nodes/Document-adoptNode.html"] = 4,
        ["dom/nodes/Document-constructor.html"] = 5,
        ["dom/nodes/Document-createCDATASection.html"] = 1,
        ["dom/nodes/Document-createComment.html"] = 6,
        ["dom/nodes/Document-createElement.html"] = 147,
        ["dom/nodes/Document-createElementNS.html"] = 596,
        ["dom/nodes/Document-createEvent.https.html"] = 279,
        ["dom/nodes/Document-createProcessingInstruction.html"] = 12,
        ["dom/nodes/Document-createTextNode.html"] = 6,
        ["dom/nodes/Document-createTreeWalker.html"] = 5,
        ["dom/nodes/Document-doctype.html"] = 2,
        ["dom/nodes/Document-getElementById.html"] = 18,
        ["dom/nodes/Document-getElementsByClassName.html"] = 1,
        ["dom/nodes/Document-getElementsByTagName.html"] = 18,
        ["dom/nodes/Document-getElementsByTagNameNS.html"] = 14,
        ["dom/nodes/Document-implementation.html"] = 2,
        ["dom/nodes/Document-importNode.html"] = 5,
        ["dom/nodes/DocumentFragment-constructor.html"] = 2,
        ["dom/nodes/DocumentFragment-getElementById.html"] = 5,
        ["dom/nodes/DocumentFragment-querySelectorAll-after-modification.html"] = 1,
        ["dom/nodes/NodeList-static-length-getter-tampered-1.html"] = 1,
        ["dom/nodes/NodeList-static-length-getter-tampered-2.html"] = 1,
        ["dom/nodes/NodeList-static-length-getter-tampered-3.html"] = 1,
        ["dom/nodes/NodeList-static-length-getter-tampered-indexOf-1.html"] = 1,
        ["dom/nodes/NodeList-static-length-getter-tampered-indexOf-2.html"] = 1,
        ["dom/nodes/NodeList-static-length-getter-tampered-indexOf-3.html"] = 1,
        ["dom/nodes/DocumentType-literal.html"] = 1,
        ["dom/nodes/Element-childElement-null.html"] = 1,
        ["dom/nodes/Element-childElementCount-dynamic-add.html"] = 1,
        ["dom/nodes/Element-childElementCount-dynamic-remove.html"] = 1,
        ["dom/nodes/Element-childElementCount-nochild.html"] = 1,
        ["dom/nodes/Element-childElementCount.html"] = 1,
        ["dom/nodes/Element-children.html"] = 2,
        ["dom/nodes/Element-classlist.html"] = 1420,
        ["dom/nodes/Element-closest.html"] = 29,
        ["dom/nodes/Element-firstElementChild-namespace.html"] = 1,
        ["dom/nodes/Element-firstElementChild.html"] = 1,
        ["dom/nodes/Element-getElementsByClassName.html"] = 3,
        ["dom/nodes/Element-getElementsByTagName-change-document-HTMLNess.html"] = 1,
        ["dom/nodes/Element-getElementsByTagName.html"] = 19,
        ["dom/nodes/Element-getElementsByTagNameNS.html"] = 16,
        ["dom/nodes/Element-hasAttribute.html"] = 2,
        ["dom/nodes/Element-hasAttributes.html"] = 2,
        ["dom/nodes/Element-insertAdjacentElement.html"] = 6,
        ["dom/nodes/Element-insertAdjacentText.html"] = 6,
        ["dom/nodes/Element-lastElementChild.html"] = 1,
        ["dom/nodes/Element-matches-namespaced-elements.html"] = 6,
        ["dom/nodes/Element-matches.html"] = 669,
        ["dom/nodes/ParentNode-querySelector-All.html"] = 1975,
        ["dom/nodes/Element-nextElementSibling.html"] = 1,
        ["dom/nodes/Element-previousElementSibling.html"] = 1,
        ["dom/nodes/Element-remove.html"] = 4,
        ["dom/nodes/Element-removeAttribute.html"] = 2,
        ["dom/nodes/Element-removeAttributeNS.html"] = 1,
        ["dom/nodes/Element-setAttribute-crbug-1138487.html"] = 1,
        ["dom/nodes/Element-setAttribute.html"] = 2,
        ["dom/nodes/Element-siblingElement-null.html"] = 1,
        ["dom/nodes/Element-tagName.html"] = 6,
        ["dom/nodes/Element-webkitMatchesSelector.html"] = 669,
        ["dom/nodes/MutationObserver-callback-arguments.html"] = 1,
        ["dom/nodes/MutationObserver-characterData.html"] = 23,
        ["dom/nodes/MutationObserver-disconnect.html"] = 2,
        ["dom/nodes/MutationObserver-document.html"] = 4,
        ["dom/nodes/MutationObserver-inner-outer.html"] = 3,
        ["dom/nodes/MutationObserver-sanity.html"] = 16,
        ["dom/nodes/MutationObserver-takeRecords.html"] = 3,
        ["dom/nodes/Node-appendChild.html"] = 11,
        ["dom/nodes/Node-childNodes-cache-2.html"] = 1,
        ["dom/nodes/Node-childNodes-cache.html"] = 1,
        ["dom/nodes/Node-childNodes.html"] = 6,
        ["dom/nodes/Node-cloneNode-XMLDocument.html"] = 1,
        ["dom/nodes/Node-cloneNode-document-with-doctype.html"] = 3,
        ["dom/nodes/Node-cloneNode-svg.html"] = 4,
        ["dom/nodes/Node-cloneNode.html"] = 135,
        ["dom/nodes/Node-constants.html"] = 8,
        ["dom/nodes/Node-insertBefore.html"] = 40,
        ["dom/nodes/Node-isConnected-shadow-dom.html"] = 2,
        ["dom/nodes/Node-isConnected.html"] = 2,
        ["dom/nodes/Node-isEqualNode.html"] = 9,
        ["dom/nodes/Node-isSameNode.html"] = 9,
        ["dom/nodes/Node-mutation-adoptNode.html"] = 2,
        ["dom/nodes/Node-nodeName.html"] = 6,
        ["dom/nodes/Node-nodeValue.html"] = 7,
        ["dom/nodes/Node-normalize.html"] = 4,
        ["dom/nodes/Node-parentElement.html"] = 12,
        ["dom/nodes/Node-removeChild.html"] = 28,
        ["dom/nodes/Node-replaceChild.html"] = 29,
        ["dom/nodes/NodeList-Iterable.html"] = 8,
        ["dom/nodes/ParentNode-append.html"] = 25,
        ["dom/nodes/ParentNode-children.html"] = 1,
        ["dom/nodes/ParentNode-prepend.html"] = 22,
        ["dom/nodes/ParentNode-querySelector-case-insensitive.html"] = 2,
        ["dom/nodes/ParentNode-querySelector-escapes.html"] = 68,
        ["dom/nodes/ParentNode-querySelector-scope.html"] = 4,
        ["dom/nodes/ParentNode-querySelectorAll-removed-elements.html"] = 1,
        ["dom/nodes/ParentNode-querySelectors-exclusive.html"] = 1,
        ["dom/nodes/ParentNode-querySelectors-namespaces.html"] = 1,
        ["dom/nodes/ParentNode-querySelectors-space-and-dash-attribute-value.html"] = 2,
        ["dom/nodes/ParentNode-replaceChildren.html"] = 31,
        ["dom/nodes/Text-splitText.html"] = 6,
        ["dom/nodes/Text-wholeText.html"] = 1,
        ["dom/nodes/attributes-namednodemap.html"] = 8,
        ["dom/nodes/attributes.html"] = 67,
        ["dom/nodes/case.html"] = 285,
        ["dom/nodes/getElementsByClassName-01.htm"] = 1,
        ["dom/nodes/getElementsByClassName-02.htm"] = 1,
        ["dom/nodes/getElementsByClassName-03.htm"] = 1,
        ["dom/nodes/getElementsByClassName-04.htm"] = 1,
        ["dom/nodes/getElementsByClassName-05.htm"] = 1,
        ["dom/nodes/getElementsByClassName-06.htm"] = 1,
        ["dom/nodes/getElementsByClassName-07.htm"] = 1,
        ["dom/nodes/getElementsByClassName-08.htm"] = 1,
        ["dom/nodes/getElementsByClassName-09.htm"] = 1,
        ["dom/nodes/getElementsByClassName-12.htm"] = 1,
        ["dom/nodes/getElementsByClassName-13.htm"] = 1,
        ["dom/nodes/getElementsByClassName-14.htm"] = 2,
        ["dom/nodes/getElementsByClassName-15.htm"] = 1,
        ["dom/nodes/getElementsByClassName-16.htm"] = 1,
        ["dom/nodes/getElementsByClassName-17.htm"] = 1,
        ["dom/nodes/getElementsByClassName-18.htm"] = 1,
        ["dom/nodes/getElementsByClassName-19.htm"] = 1,
        ["dom/nodes/getElementsByClassName-20.htm"] = 1,
        ["dom/nodes/getElementsByClassName-21.htm"] = 1,
        ["dom/nodes/getElementsByClassName-22.htm"] = 1,
        ["dom/nodes/getElementsByClassName-23.htm"] = 1,
        ["dom/nodes/getElementsByClassName-24.htm"] = 1,
        ["dom/nodes/getElementsByClassName-25.htm"] = 1,
        ["dom/nodes/getElementsByClassName-26.htm"] = 1,
        ["dom/nodes/getElementsByClassName-27.htm"] = 1,
        ["dom/nodes/getElementsByClassName-28.htm"] = 1,
        ["dom/nodes/getElementsByClassName-29.htm"] = 1,
        ["dom/nodes/getElementsByClassName-30.htm"] = 1,
        ["dom/nodes/getElementsByClassName-32.html"] = 4,
        ["dom/nodes/getElementsByClassName-empty-set.html"] = 3,
        ["dom/nodes/getElementsByClassName-whitespace-class-names.html"] = 26,
        ["dom/nodes/insert-adjacent.html"] = 14,
        ["dom/nodes/name-validation.html"] = 5,
        ["dom/nodes/node-creation-realm.html"] = 13,
        ["dom/nodes/node-realm-adoption-after-frame-removal.html"] = 3,
        ["dom/nodes/node-realm-mixed-across-adoption.html"] = 4,
        ["dom/nodes/node-realm-preserved-across-adoption.html"] = 5,
        ["dom/nodes/node-realm-preserved-across-frameless-adoption.html"] = 4,
        ["dom/nodes/processing-instruction-attributes.html"] = 140,
        ["dom/nodes/querySelector-empty-id.html"] = 1,
        ["dom/nodes/querySelector-id-nth-child.html"] = 2,
        ["dom/nodes/querySelector-mixed-case.html"] = 1,
        ["dom/nodes/remove-next-sibling-during-replace-with.html"] = 1,
        ["dom/nodes/remove-unscopable.html"] = 6,
        ["dom/nodes/rootNode.html"] = 5,
        ["dom/nodes/svg-template-querySelector.html"] = 3,
        ["dom/ranges/Range-adopt-test.html"] = 4,
        ["dom/ranges/Range-attribute-nodes.html"] = 26,
        ["dom/ranges/Range-attributes.html"] = 1,
        ["dom/ranges/Range-cloneContents-in-ShadowRoot.html"] = 4,
        ["dom/ranges/Range-commonAncestorContainer-2.html"] = 6,
        ["dom/ranges/Range-comparePoint-2.html"] = 3,
        ["dom/ranges/Range-constructor.html"] = 1,
        ["dom/ranges/Range-deleteContents-in-ShadowRoot.html"] = 4,
        ["dom/ranges/Range-detach.html"] = 1,
        ["dom/ranges/Range-extractContents-dynamic-end.html"] = 1,
        ["dom/ranges/Range-extractContents-in-ShadowRoot.html"] = 4,
        ["dom/ranges/Range-in-shadow-after-the-shadow-removed.html?mode=closed"] = 2,
        ["dom/ranges/Range-in-shadow-after-the-shadow-removed.html?mode=open"] = 2,
        ["dom/ranges/Range-intersectsNode-2.html"] = 1,
        ["dom/ranges/Range-intersectsNode-binding.html"] = 1,
        ["dom/ranges/Range-intersectsNode-shadow.html"] = 1,
        ["dom/ranges/Range-stringifier.html"] = 1,
        ["dom/ranges/StaticRange-constructor.html"] = 17,
        ["dom/traversal/NodeFilter-constants.html"] = 2,
        ["dom/traversal/NodeIterator-removal-during-filtering.html"] = 4,
        ["dom/traversal/TreeWalker-acceptNode-filter-cross-realm.html"] = 5,
        ["dom/traversal/TreeWalker-acceptNode-filter.html"] = 12,
        ["dom/traversal/TreeWalker-basic.html"] = 6,
        ["dom/traversal/TreeWalker-currentNode.html"] = 4,
        ["dom/traversal/TreeWalker-previousNodeLastChildReject.html"] = 1,
        ["dom/traversal/TreeWalker-previousSiblingLastChildSkip.html"] = 1,
        ["dom/traversal/TreeWalker-realm.html"] = 2,
        ["dom/traversal/TreeWalker-traversal-reject.html"] = 6,
        ["dom/traversal/TreeWalker-traversal-skip-most.html"] = 2,
        ["dom/traversal/TreeWalker-traversal-skip.html"] = 6,
        ["dom/traversal/TreeWalker-walking-outside-a-tree.html"] = 1,
        ["html/browsers/browsing-the-web/history-traversal/PopStateEvent.html"] = 5,
        ["html/browsers/browsing-the-web/history-traversal/event-order/after-load-hash-twice.html"] = 1,
        ["html/browsers/browsing-the-web/history-traversal/event-order/after-load-hash.html"] = 1,
        ["html/browsers/browsing-the-web/history-traversal/event-order/after-load-pushState.html"] = 1,
        ["html/browsers/browsing-the-web/history-traversal/event-order/after-load-replaceState.html"] = 1,
        ["html/browsers/browsing-the-web/history-traversal/event-order/before-load-hash-twice.html"] = 1,
        ["html/browsers/browsing-the-web/history-traversal/event-order/before-load-hash.html"] = 1,
        ["html/browsers/browsing-the-web/history-traversal/event-order/before-load-pushState.html"] = 1,
        ["html/browsers/browsing-the-web/history-traversal/event-order/before-load-replaceState.html"] = 1,
        ["html/browsers/browsing-the-web/history-traversal/event-order/pushState-inside-popstate.html"] = 1,
        ["html/browsers/browsing-the-web/history-traversal/event-order/same-document-traverse-immediate.html"] = 1,
        ["html/browsers/browsing-the-web/history-traversal/event-order/same-document-traverse-wait.html"] = 1,
        ["html/browsers/browsing-the-web/history-traversal/hash-empty-string.html"] = 3,
        ["html/browsers/browsing-the-web/history-traversal/hashchange-same-fragment-does-not-fire.html"] = 1,
        ["html/browsers/browsing-the-web/history-traversal/hashchange_event.html"] = 1,
        ["html/browsers/browsing-the-web/history-traversal/popstate_event.html"] = 1,
        ["html/browsers/history/the-location-interface/location_hash_set_empty_string.html"] = 1,
        ["html/browsers/history/the-location-interface/location_hashchange_infinite_loop.html"] = 1,
        ["html/browsers/the-window-object/named-access-on-the-window-object/basics.html"] = 6,
        ["html/browsers/the-window-object/named-access-on-the-window-object/changing.html"] = 5,
        ["html/browsers/the-window-object/named-access-on-the-window-object/cross-global-npo.html"] = 1,
        ["html/browsers/the-window-object/named-access-on-the-window-object/doc-no-window.html"] = 1,
        ["html/browsers/the-window-object/named-access-on-the-window-object/existing-prop.html"] = 4,
        ["html/browsers/the-window-object/named-access-on-the-window-object/multi-match.html"] = 1,
        ["html/browsers/the-window-object/named-access-on-the-window-object/name-attribute-elements.html"] = 3,
        ["html/browsers/the-window-object/named-access-on-the-window-object/named-objects.html"] = 6,
        ["html/browsers/the-window-object/named-access-on-the-window-object/nested-context.html"] = 2,
        ["html/browsers/the-window-object/named-access-on-the-window-object/prototype.html"] = 4,
        ["html/browsers/the-window-object/named-access-on-the-window-object/removing.html"] = 2,
        ["html/browsers/the-window-object/named-access-on-the-window-object/strict-mode-redefine-readonly-property.html"] = 1,
        ["html/browsers/the-window-object/named-access-on-the-window-object/window-named-properties.html"] = 7,
        ["html/browsers/the-window-object/named-access-on-the-window-object/window-null-names.html"] = 1,
        ["html/dom/access-key-label.html"] = 2,
        ["html/dom/aria-attribute-reflection.html"] = 41,
        ["html/dom/aria-element-reflection-disconnected.html"] = 2,
        ["html/dom/aria-element-reflection.html"] = 27,
        ["html/dom/documents/dom-tree-accessors/nameditem-01.html"] = 7,
        ["html/dom/documents/dom-tree-accessors/nameditem-02.html"] = 12,
        ["html/dom/documents/dom-tree-accessors/nameditem-03.html"] = 1,
        ["html/dom/documents/dom-tree-accessors/nameditem-04.html"] = 12,
        ["html/dom/documents/dom-tree-accessors/nameditem-05.html"] = 12,
        ["html/dom/documents/dom-tree-accessors/nameditem-06.html"] = 9,
        ["html/dom/documents/dom-tree-accessors/nameditem-07.html"] = 11,
        ["html/dom/documents/dom-tree-accessors/nameditem-08.html"] = 2,
        ["html/dom/documents/dom-tree-accessors/nameditem-img-name-added-cached-list.html"] = 1,
        ["html/dom/documents/dom-tree-accessors/nameditem-img-name-added.html"] = 1,
        ["html/dom/documents/dom-tree-accessors/nameditem-img-name-dynamic.html"] = 1,
        ["html/dom/documents/dom-tree-accessors/nameditem-img-name-removed.html"] = 1,
        ["html/dom/documents/dom-tree-accessors/nameditem-names.html"] = 16,
        ["html/dom/documents/dom-tree-accessors/nameditem-tree-order.html"] = 1,
        ["html/dom/historical.html"] = 13,
        ["html/dom/reflection-embedded.html"] = 8922,
        ["html/dom/reflection-forms-weekmonth.html"] = 1579,
        ["html/dom/reflection-forms.html"] = 8271,
        ["html/dom/reflection-grouping.html"] = 5358,
        ["html/dom/reflection-metadata.html"] = 3110,
        ["html/dom/reflection-misc.html"] = 4877,
        ["html/dom/reflection-obsolete.html"] = 2621,
        ["html/dom/reflection-sections.html"] = 5604,
        ["html/dom/reflection-tabular.html"] = 6116,
        ["html/dom/reflection-text.html"] = 10202,
        ["html/webappapis/scripting/events/body-onload.html"] = 1,
        ["html/webappapis/scripting/events/compile-event-handler-lexical-scopes-form-owner.html"] = 4,
        ["html/webappapis/scripting/events/compile-event-handler-symbol-unscopables.html"] = 3,
        ["html/webappapis/scripting/events/event-handler-handleEvent-ignored.html"] = 2,
        ["html/webappapis/scripting/events/event-handler-javascript.html"] = 1,
        ["html/webappapis/scripting/events/event-handler-non-content-document-idl-attributes.html"] = 6,
        ["html/webappapis/scripting/events/event-handler-onresize.html"] = 3,
        ["html/webappapis/scripting/events/event-handler-processing-algorithm.html"] = 7,
        ["html/webappapis/scripting/events/event-handler-sourcetext.html"] = 5,
        ["html/webappapis/scripting/events/eventhandler-cancellation.html"] = 1,
        ["html/webappapis/scripting/events/inline-event-handler-ordering.html"] = 3,
        ["html/webappapis/scripting/events/uncompiled_event_handler_with_scripting_disabled.html"] = 1,
        ["html/webappapis/scripting/processing-model-2/addEventListener.html"] = 1,
        ["html/webappapis/scripting/processing-model-2/body-onerror-compile-error-data-url.html"] = 2,
        ["html/webappapis/scripting/processing-model-2/body-onerror-compile-error.html"] = 2,
        ["html/webappapis/scripting/processing-model-2/body-onerror-runtime-error.html"] = 2,
        ["html/webappapis/scripting/processing-model-2/compile-error-data-url.html"] = 2,
        ["html/webappapis/scripting/processing-model-2/compile-error-in-attribute.html"] = 2,
        ["html/webappapis/scripting/processing-model-2/compile-error-in-body-onerror.html"] = 1,
        ["html/webappapis/scripting/processing-model-2/compile-error-same-origin-with-hash.html"] = 2,
        ["html/webappapis/scripting/processing-model-2/compile-error-same-origin.html"] = 2,
        ["html/webappapis/scripting/processing-model-2/compile-error.html"] = 2,
        ["html/webappapis/scripting/processing-model-2/runtime-error-data-url.html"] = 2,
        ["html/webappapis/scripting/processing-model-2/runtime-error-in-attribute.html"] = 2,
        ["html/webappapis/scripting/processing-model-2/runtime-error-in-body-onerror.html"] = 1,
        ["html/webappapis/scripting/processing-model-2/runtime-error-in-window-onerror.html"] = 1,
        ["html/webappapis/scripting/processing-model-2/runtime-error-same-origin-with-hash.html"] = 2,
        ["html/webappapis/scripting/processing-model-2/runtime-error-same-origin.html"] = 2,
        ["html/webappapis/scripting/processing-model-2/runtime-error.html"] = 2,
        ["html/webappapis/scripting/processing-model-2/window-onerror-parse-error.html"] = 1,
        ["html/webappapis/scripting/processing-model-2/window-onerror-runtime-error-throw.html"] = 1,
        ["html/webappapis/scripting/processing-model-2/window-onerror-runtime-error.html"] = 1,
        ["html/webappapis/scripting/processing-model-2/window-onerror-with-cross-frame-event-listeners-1.html"] = 1,
        ["html/webappapis/scripting/processing-model-2/window-onerror-with-cross-frame-event-listeners-2.html"] = 1,
        ["html/webappapis/scripting/processing-model-2/window-onerror-with-cross-frame-event-listeners-3.html"] = 1,
        ["html/webappapis/scripting/processing-model-2/window-onerror-with-cross-frame-event-listeners-4.html"] = 1,
        ["html/webappapis/scripting/processing-model-2/window-onerror-with-cross-frame-event-listeners-5.html"] = 1,
        ["html/semantics/forms/the-form-element/form-action-reflection-with-base-url.html"] = 3,
        ["html/semantics/forms/the-form-element/form-action-reflection.html"] = 3,
        ["html/semantics/forms/the-form-element/form-action.html"] = 1,
        ["html/semantics/forms/the-form-element/form-autocomplete.html"] = 67,
        ["html/semantics/forms/the-form-element/form-checkvalidity.html"] = 1,
        ["html/semantics/forms/the-form-element/form-elements-filter.html"] = 2,
        ["html/semantics/forms/the-form-element/form-elements-interfaces-01.html"] = 3,
        ["html/semantics/forms/the-form-element/form-elements-matches.html"] = 2,
        ["html/semantics/forms/the-form-element/form-elements-nameditem-01.html"] = 3,
        ["html/semantics/forms/the-form-element/form-elements-nameditem-02.html"] = 1,
        ["html/semantics/forms/the-form-element/form-elements-sameobject.html"] = 1,
        ["html/semantics/forms/the-form-element/form-indexed-element-shadow.html"] = 1,
        ["html/semantics/forms/the-form-element/form-indexed-element.html"] = 2,
        ["html/semantics/forms/the-form-element/form-length.html"] = 1,
        ["html/semantics/forms/the-form-element/form-nameditem.html"] = 17,
        ["html/semantics/scripting-1/the-script-element/module/dynamic-import/code-cache-base-url.html"] = 6,
        ["html/semantics/scripting-1/the-script-element/module/dynamic-import/inline-event-handler.html"] = 1,
        ["html/semantics/scripting-1/the-script-element/module/dynamic-import/string-compilation-base-url-inline-classic.html"] = 5,
        ["html/semantics/scripting-1/the-script-element/module/dynamic-import/string-compilation-base-url-inline-module.html"] = 5,
        ["html/semantics/selectors/pseudo-classes/active-disabled.html"] = 5,
        ["html/semantics/selectors/pseudo-classes/checked.html"] = 3,
        ["html/semantics/selectors/pseudo-classes/checked-type-change.html"] = 1,
        ["html/semantics/selectors/pseudo-classes/default.html"] = 2,
        ["html/semantics/selectors/pseudo-classes/dir.html"] = 3,
        ["html/semantics/selectors/pseudo-classes/dir-dynamic.html"] = 4,
        ["html/semantics/selectors/pseudo-classes/dir-html-input-dynamic-text.html"] = 1,
        ["html/semantics/selectors/pseudo-classes/dir01.html"] = 1,
        ["html/semantics/selectors/pseudo-classes/disabled.html"] = 7,
        ["html/semantics/selectors/pseudo-classes/enabled.html"] = 1,
        ["html/semantics/selectors/pseudo-classes/focus.html"] = 5,
        ["html/semantics/selectors/pseudo-classes/focus-autofocus.html"] = 1,
        ["html/semantics/selectors/pseudo-classes/indeterminate.html"] = 6,
        ["html/semantics/selectors/pseudo-classes/indeterminate-radio.html"] = 1,
        ["html/semantics/selectors/pseudo-classes/indeterminate-type-change.html"] = 1,
        ["html/semantics/selectors/pseudo-classes/inrange-outofrange.html"] = 6,
        ["html/semantics/selectors/pseudo-classes/inrange-outofrange-time-reversed.html"] = 4,
        ["html/semantics/selectors/pseudo-classes/inrange-outofrange-type-change.html"] = 2,
        ["html/semantics/selectors/pseudo-classes/invalid-after-clone.html"] = 1,
        ["html/semantics/selectors/pseudo-classes/link.html"] = 1,
        ["html/semantics/selectors/pseudo-classes/placeholder-shown-type-change.html"] = 1,
        ["html/semantics/selectors/pseudo-classes/readwrite-readonly.html"] = 25,
        ["html/semantics/selectors/pseudo-classes/readwrite-readonly-type-change.html"] = 1,
        ["html/semantics/selectors/pseudo-classes/required-optional.html"] = 6,
        ["html/semantics/selectors/pseudo-classes/required-optional-hidden.html"] = 1,
        ["html/semantics/selectors/pseudo-classes/valid-invalid.html"] = 30,
        ["html/semantics/selectors/pseudo-classes/valid-invalid-fieldset-disconnected.html"] = 2,
        ["console/console-count-logging.html"] = 1,
        ["console/console-countReset-logging.html"] = 1,
        ["console/console-is-a-namespace.any.html"] = 4,
        ["console/console-label-conversion.any.html"] = 10,
        ["console/console-log-large-array.any.html"] = 1,
        ["console/console-log-symbol.any.html"] = 1,
        ["console/console-namespace-object-class-string.any.html"] = 4,
        ["console/console-number-format-specifiers-symbol.html"] = 1,
        ["console/console-tests-historical.any.html"] = 3,
        ["console/console-timing-logging.html"] = 1,
        ["css/geometry/DOMMatrix-001.html"] = 138,
        ["css/geometry/DOMMatrix-002.html"] = 13,
        ["css/geometry/DOMMatrix-003.html"] = 24,
        ["css/geometry/DOMMatrix-a-f-alias.html"] = 36,
        ["css/geometry/DOMMatrix-attributes.html"] = 22,
        ["css/geometry/DOMMatrix-invert-invertible.html"] = 6,
        ["css/geometry/DOMMatrix-invert-non-invertible.html"] = 2,
        ["css/geometry/DOMMatrix-invert-preserves-2d.html"] = 2,
        ["css/geometry/DOMMatrix-invertSelf.html"] = 4,
        ["css/geometry/DOMMatrix-newobject.html"] = 30,
        ["css/geometry/DOMMatrix-stringifier.html"] = 78,
        ["css/geometry/DOMMatrix2DInit-validate-fixup.html"] = 112,
        ["css/geometry/DOMMatrixInit-validate-fixup.html"] = 91,
        ["css/geometry/DOMPoint-001.html"] = 16,
        ["css/geometry/DOMPoint-002.html"] = 40,
        ["css/geometry/DOMQuad-001.html"] = 33,
        ["css/geometry/DOMQuad-002.html"] = 17,
        ["css/geometry/DOMQuad-nan.html"] = 8,
        ["css/geometry/DOMRect-001.html"] = 30,
        ["css/geometry/DOMRect-002.html"] = 32,
        ["css/geometry/DOMRect-nan.html"] = 8,
        ["css/geometry/DOMRectList.html"] = 5,
        ["css/geometry/WebKitCSSMatrix.html"] = 3,
        ["css/geometry/historical.html"] = 39,
        ["css/geometry/spec-examples.html"] = 7,
        ["css/geometry/structured-serialization.html"] = 31,
        ["domparsing/DOMParser-parseFromString-html.html"] = 10,
        ["domparsing/DOMParser-parseFromString-stylesheets.html"] = 6,
        ["domparsing/DOMParser-parseFromString-url-base-pushstate.html"] = 45,
        ["domparsing/DOMParser-parseFromString-url-base.html"] = 45,
        ["domparsing/DOMParser-parseFromString-url-moretests.html"] = 21,
        ["domparsing/DOMParser-parseFromString-url-pushstate.html"] = 45,
        ["domparsing/DOMParser-parseFromString-url.html"] = 45,
        ["domparsing/DOMParser-parseFromString-xml-doctype.html"] = 3,
        ["domparsing/DOMParser-parseFromString-xml-internal-subset.html"] = 1,
        ["domparsing/DOMParser-parseFromString-xml-parsererror.html"] = 23,
        ["domparsing/DOMParser-parseFromString-xml-scripting-support-disabled.html"] = 7,
        ["domparsing/DOMParser-parseFromString-xml.html"] = 20,
        ["domparsing/XMLSerializer-serializeToString.html"] = 33,
        ["domparsing/createContextualFragment.html"] = 35,
        ["domparsing/domparser-spurious-attributes.html"] = 2,
        ["domparsing/innerhtml-04.html"] = 1,
        ["domparsing/innerhtml-06.html"] = 1,
        ["domparsing/innerhtml-07.html"] = 5,
        ["domparsing/innerhtml-08.html"] = 2,
        ["domparsing/innerhtml-li-autoclosing.html"] = 7,
        ["domparsing/insert-adjacent.html"] = 4,
        ["domparsing/insert_adjacent_html.html"] = 31,
        ["domparsing/outerhtml-01.html"] = 1,
        ["domparsing/outerhtml-02.html"] = 5,
        ["domparsing/style_attribute_html.html"] = 4,
        ["domparsing/xml-parse-serialize-roundtrip.html"] = 2,
        ["domparsing/xmldomparser.html"] = 1,
        ["domxpath/booleans.html"] = 7,
        ["domxpath/elements-are-parents-of-their-attributes.html"] = 2,
        ["domxpath/evaluator-constructor.html"] = 2,
        ["domxpath/fn-concat.html"] = 1,
        ["domxpath/fn-contains.html"] = 1,
        ["domxpath/fn-id.html"] = 8,
        ["domxpath/fn-lang.html"] = 7,
        ["domxpath/fn-normalize-space.html"] = 2,
        ["domxpath/fn-starts-with.html"] = 1,
        ["domxpath/fn-substring-after.html"] = 1,
        ["domxpath/fn-substring-before.html"] = 1,
        ["domxpath/fn-substring.html"] = 1,
        ["domxpath/fn-translate.html"] = 1,
        ["domxpath/lexical-structure.html"] = 2,
        ["domxpath/node-set-tree-order.html"] = 1,
        ["domxpath/node-sets.html"] = 1,
        ["domxpath/numbers.html"] = 5,
        ["domxpath/predicates.html"] = 1,
        ["domxpath/resolver-callback-interface.html"] = 10,
        ["domxpath/resolver-non-string-result.html"] = 6,
        ["domxpath/result-iterateNext.html"] = 7,
        ["domxpath/text-html-attributes.html"] = 15,
        ["domxpath/text-html-elements.html"] = 11,
        ["domxpath/xpath-shadow-dom.html"] = 2,
        ["domxpath/xpathevaluatorbase-creatensresolver.html"] = 4,
        ["webidl/ecmascript-binding/global-immutable-prototype.any.html"] = 2,
        ["webidl/ecmascript-binding/window-named-properties-object.html"] = 13,
        ["webidl/ecmascript-binding/legacy-platform-object/DefineOwnProperty.html"] = 4,
        ["webidl/ecmascript-binding/legacy-platform-object/GetOwnProperty.html"] = 3,
        ["webidl/ecmascript-binding/legacy-platform-object/OwnPropertyKeys.html"] = 5,
        ["webidl/ecmascript-binding/legacy-platform-object/Set.html"] = 11,
    };

    // ---------------------------------------------------------------- 7. a bubbling `submit` the file counts as an activation
    private static readonly WptExclusion[] _7ABubblingSubmitTheFileCountsAsAnActivation =
    [
        // `Event-dispatch-single-activation-behavior.html` builds 132 nesting shapes and asserts that exactly
        // one activation behaviour runs. Its instrumentation is the *handler* — `<form onsubmit="activated(this)">`
        // — and for eight of the shapes that cannot tell an activation behaviour from an ordinary bubble:
        // the child form is a descendant of the parent form (the file appends it into the parent's `<input>`),
        // and https://html.spec.whatwg.org/multipage/form-control-infrastructure.html#concept-form-submit
        // fires `submit` "with the bubbles and cancelable attributes initialized to true", as
        // https://html.spec.whatwg.org/multipage/forms.html#dom-form-reset does `reset`. So the parent's
        // handler runs because the child's event reached it, and no implementation may stop it.
        //
        // The shape of the eight says the same thing from the other side: they are exactly the pairs whose
        // two forms listen for the *same* event. A submitting child inside a resetting parent passes, because
        // the parent has no `onsubmit` for the bubble to find.
        new("dom/events/Event-dispatch-single-activation-behavior.html", "When clicking child <FORM><BUTTON type=reset></BUTTON></FORM> of parent <FORM><INPUT type=reset></INPUT></FORM>, only child should be activated.", WptDivergence.AssertsWhatNothingRequires),
        new("dom/events/Event-dispatch-single-activation-behavior.html", "When clicking child <FORM><BUTTON type=submit></BUTTON></FORM> of parent <FORM><INPUT type=image></INPUT></FORM>, only child should be activated.", WptDivergence.AssertsWhatNothingRequires),
        new("dom/events/Event-dispatch-single-activation-behavior.html", "When clicking child <FORM><BUTTON type=submit></BUTTON></FORM> of parent <FORM><INPUT type=submit></INPUT></FORM>, only child should be activated.", WptDivergence.AssertsWhatNothingRequires),
        new("dom/events/Event-dispatch-single-activation-behavior.html", "When clicking child <FORM><INPUT type=image></INPUT></FORM> of parent <FORM><BUTTON type=submit></BUTTON></FORM>, only child should be activated.", WptDivergence.AssertsWhatNothingRequires),
        new("dom/events/Event-dispatch-single-activation-behavior.html", "When clicking child <FORM><INPUT type=image></INPUT></FORM> of parent <FORM><INPUT type=submit></INPUT></FORM>, only child should be activated.", WptDivergence.AssertsWhatNothingRequires),
        new("dom/events/Event-dispatch-single-activation-behavior.html", "When clicking child <FORM><INPUT type=reset></INPUT></FORM> of parent <FORM><BUTTON type=reset></BUTTON></FORM>, only child should be activated.", WptDivergence.AssertsWhatNothingRequires),
        new("dom/events/Event-dispatch-single-activation-behavior.html", "When clicking child <FORM><INPUT type=submit></INPUT></FORM> of parent <FORM><BUTTON type=submit></BUTTON></FORM>, only child should be activated.", WptDivergence.AssertsWhatNothingRequires),
        new("dom/events/Event-dispatch-single-activation-behavior.html", "When clicking child <FORM><INPUT type=submit></INPUT></FORM> of parent <FORM><INPUT type=image></INPUT></FORM>, only child should be activated.", WptDivergence.AssertsWhatNothingRequires),
    ];

    // ---------------------------------------------------------------- a frame that runs script
    private static readonly WptExclusion[] _aFrameThatRunsScriptCustomElements =
    [
        // https://html.spec.whatwg.org/multipage/nav-history-apis.html#window: each of these needs a second
        // *realm* with a document in it — a cross-realm listener, a `beforeunload` result coerced in the
        // frame's realm, an exception reported in the realm of the listener that threw. A frame has a window
        // and a document since #3771 and still no realm of its own, so nothing in it runs.
        //
        // Named access on the window is what these files used to meet first, and it is implemented now
        // (Runtime/WindowNamedProperties); the frame is what is left, and no fix short of one moves them.
        //
        // The five `window-onerror-with-cross-frame-event-listeners-*` files meet something before the realm,
        // and the run says so: `new frames[0].Function(...)` reads a member of `undefined`, because their
        // frames are `<iframe>` with no `src`. A frame with no source is never asked for here — the resource
        // loader answers a request the former DOM integration makes, and it makes none — so it has no document and therefore
        // no window, where HTML gives every nested browsing context an initial `about:blank` document. That is
        // a gap of its own and not this category; opening a document into a context nobody navigated is not
        // something the former DOM integration's public surface does.
        new("dom/events/event-global-is-still-set-when-coercing-beforeunload-result.html", "*", WptDivergence.NeedsIframeScripting),
    ];

    // ---------------------------------------------------------------- a rendering
    private static readonly WptExclusion[] _aRendering =
    [
        // `MouseEvent.offsetX` against a `body { margin: 8px }`, which is a used value and not a computed
        // one. Named access now carries it as far as the assertion, which is where no fix short of campaign
        // item C4's flat renderer moves it.
        new("dom/events/mouse-event-retarget.html", "*", WptDivergence.NeedsLayout),

        // The only supplied keyframe is at offset 1. Discrete commitStyles at time 0 has no earlier
        // value to write: these need the synthetic underlying-style keyframe and interpolation.
        new("custom-elements/reactions/Animation.html", "Animation.animate must enqueue an attributeChanged reaction when it adds the observed style attribute", WptDivergence.NeedsLayout),
        new("custom-elements/reactions/Animation.html", "Animation.animate must enqueue an attributeChanged reaction when it mutates the observed style attribute", WptDivergence.NeedsLayout),

        // ================================================================ custom-elements
        // What the custom element corpus found. Every one of these is a defect somebody owes a fix for:
        // `Wpt/README.md` groups them by cause and names each, and the groups below are that list in the
        // order the README gives it.
    ];

    // ---------------------------------------------------------------- the registry, the constructor and the two creation members
    private static readonly WptExclusion[] _theRegistryTheConstructorAndTheTwoCreationMembers =
    [
        // DOM's create-an-element sets the namespace prefix on the element the constructor produced, after
        // it returns; the former DOM integration's `Prefix` has no setter, so the element is created carrying it instead and
        // a constructor reading `this.prefix` sees it one step early. That is the whole of what is left of
        // this document — its third test, which is about the prefix not leaking between two constructions,
        // passes. `Dom/divergences.md` records the trade, and the alternative was an element that lost its
        // prefix and its qualified `tagName` for good.
        new("custom-elements/Document-createElementNS-prefix-timing.html", "Autonomous custom element prefix is set after constructor returns", WptDivergence.NeedsTriage),
        new("custom-elements/Document-createElementNS-prefix-timing.html", "Reentrant construction does not leak prefix between instances", WptDivergence.NeedsTriage),

        new("custom-elements/HTMLElement-constructor-customized-builtins.html", "*", WptDivergence.NeedsTriage),

        // The eight rows of attribute-changed-callback.html that the whole-document entry used to cover are
        // green: create_attribute_changed_callback_log reads the value back with getAttributeNS(null, name),
        // which now answers the attribute rather than looking for a namespace spelled "null". These five are
        // what is left, and each is a different defect.
        new("custom-elements/attribute-changed-callback.html", "setAttributeNS and removeAttributeNS must enqueue and invoke attributeChangedCallback", WptDivergence.NeedsTriage),
        new("custom-elements/attribute-changed-callback.html", "setAttributeNode and removeAttributeNS must enqueue and invoke attributeChangedCallback for an SVG attribute", WptDivergence.NeedsTriage),
    ];

    // ---------------------------------------------------------------- the callbacks and when they run
    // Native parsing still upgrades elements at a later Browser handoff instead of constructing them
    // synchronously at the create-an-element-for-the-token step with the required checkpoint.
    private static readonly WptExclusion[] _theCallbacksAndWhenTheyRun =
    [
        new("custom-elements/microtasks-and-constructors.html", "Microtasks evaluate immediately when the stack is empty inside the parser, causing the checks on no attributes to fail", WptDivergence.NeedsTriage),
    ];

    // ---------------------------------------------------------------- the parser
    private static readonly WptExclusion[] _theParser =
    [
        new("custom-elements/parser/parser-constructs-custom-element-synchronously.html", "*", WptDivergence.NeedsTriage),
        new("custom-elements/parser/parser-fallsback-to-unknown-element.html", "*", WptDivergence.NeedsTriage),
        new("custom-elements/parser/parser-sets-attributes-and-children.html", "HTML parser must set the attributes or append children before calling constructor", WptDivergence.NeedsTriage),
    ];

    // ---------------------------------------------------------------- one [CEReactions] member per file
    private static readonly WptExclusion[] _oneCEReactionsMemberPerFile =
    [
        // The native mutation bridge handles the other twelve rows; these need CSS grammars or aliases.
        new("custom-elements/reactions/CSSStyleDeclaration.html", "A dashed property (border-width)*", WptDivergence.NeedsTriage),
        new("custom-elements/reactions/CSSStyleDeclaration.html", "A webkit prefixed camel case attribute (webkitFilter)*", WptDivergence.NeedsTriage),
        new("custom-elements/reactions/CSSStyleDeclaration.html", "A webkit prefixed dashed property (-webkit-filter)*", WptDivergence.NeedsTriage),
        new("custom-elements/reactions/ChildNode.html", "after on ChildNode must enqueue a disconnected reaction, an adopted reaction, and a connected reaction when the custom element was in another document", WptDivergence.NeedsTriage),
        new("custom-elements/reactions/ChildNode.html", "before on ChildNode must enqueue a disconnected reaction, an adopted reaction, and a connected reaction when the custom element was in another document", WptDivergence.NeedsTriage),
        new("custom-elements/reactions/ChildNode.html", "replaceWith on ChildNode must enqueue a disconnected reaction, an adopted reaction, and a connected reaction when the custom element was in another document", WptDivergence.NeedsTriage),
        new("custom-elements/reactions/Element.html", "insertAdjacentElement on Element must enqueue a disconnected reaction, an adopted reaction, and a connected reaction when the custom element was in another document", WptDivergence.NeedsTriage),
        new("custom-elements/reactions/Element.html", "insertAdjacentHTML on Element must enqueue a attributeChanged reaction for a newly constructed custom element", WptDivergence.NeedsTriage),
        new("custom-elements/reactions/Element.html", "insertAdjacentHTML on Element must enqueue a connected reaction for a newly constructed custom element", WptDivergence.NeedsTriage),
        new("custom-elements/reactions/HTMLElement.html", "outerText on HTMLElement must enqueue a disconnected reaction", WptDivergence.NeedsTriage),
        new("custom-elements/reactions/Node.html", "appendChild on ChildNode must enqueue a disconnected reaction, an adopted reaction, and a connected reaction when the custom element was in another document", WptDivergence.NeedsTriage),
        new("custom-elements/reactions/Node.html", "insertBefore on ChildNode must enqueue a disconnected reaction, an adopted reaction, and a connected reaction when the custom element was in another document", WptDivergence.NeedsTriage),
        new("custom-elements/reactions/Node.html", "replaceChild on ChildNode must enqueue a disconnected reaction, an adopted reaction, and a connected reaction when the custom element was in another document", WptDivergence.NeedsTriage),
        new("custom-elements/reactions/ParentNode.html", "append on ParentNode must enqueue a disconnected reaction, an adopted reaction, and a connected reaction when the custom element was in another document", WptDivergence.NeedsTriage),
        new("custom-elements/reactions/ParentNode.html", "prepend on ParentNode must enqueue a disconnected reaction, an adopted reaction, and a connected reaction when the custom element was in another document", WptDivergence.NeedsTriage),
    ];

    // ---------------------------------------------------------------- a frame that runs script
    private static readonly WptExclusion[] _aFrameThatRunsScript =
    [
        // Neither of the two creation documents is about a frame any more. The frame has a window, and
        // `application/xhtml+xml` reaches the XML parser now, so the two blanket `NeedsXmlDocuments` rows
        // that stood here — 244 rows between them — are gone, and #3950's element-creation fix means
        // nothing of either file needs naming in their place. What is left of this cause really is a frame,
        // a second global. The `TextEvent` rows that looked the interface up by name and found nothing went
        // when UI Events' legacy `TextEvent` interface was built.
        new("dom/nodes/node-realm-mixed-across-adoption.html", "Custom element parsed into an adopted container uses the node-document realm and registry", WptDivergence.NeedsIframeScripting),
    ];

    // ---------------------------------------------------------------- a relList on a MathML <a> that no standard defines
    private static readonly WptExclusion[] _aRelListOnAMathMLAThatNoStandardDefines =
    [
        // The SVG half of this pair is gone: SVG 2 16.2 gives SVGAElement a rel/relList pair
        // (https://svgwg.org/svg2-draft/linking.html#InterfaceSVGAElement) and DomManualInterfaces declares
        // the interface by local name over the former DOM integration's bare SvgElement, so
        // "a.relList in http://www.w3.org/2000/svg namespace should be DOMTokenList." passes.
        //
        // The MathML half is the test's own divergence, which is why it is AssertsWhatNothingRequires and
        // not debt. MathML Core's only interface is MathMLElement (https://w3c.github.io/mathml-core/#dom-and-javascript),
        // which includes GlobalEventHandlers, HTMLOrSVGElement and ElementCSSInlineStyle and declares no
        // rel and no relList; nothing else defines a member on a MathML <a> either. The file's own
        // testAttr() lists the MathML namespace beside the SVG one and asserts a DOMTokenList for both, so
        // it asks for a member no specification requires of anybody -- and on wpt.fyi the only browser with
        // recorded results for this file is 174 of 175, one row short, with every other row of the file
        // passing here. Answering it would mean this package inventing a MathML member.
        new("dom/lists/DOMTokenList-coverage-for-attributes.html", "a.relList in http://www.w3.org/1998*", WptDivergence.AssertsWhatNothingRequires),
    ];

    // ---------------------------------------------------------------- a member of a DOM interface the bindings do not have
    private static readonly WptExclusion[] _aMemberOfADOMInterfaceTheBindingsDoNotHave =
    [
        // The XML fixture parses only a PI, with no document element: ill-formed XML. HTML §8.5.1
        // https://html.spec.whatwg.org/multipage/dynamic-markup-insertion.html#dom-domparser-parsefromstring
        // requires an empty error document followed by a parsererror element, not a preserved first PI.
        // Name validation also passes on parsererror elements, so only the ten PI-dependent rows belong here.
        new("dom/nodes/processing-instruction-attributes.html", "check attribute value:*source: \"xml-parser\")", WptDivergence.AssertsWhatNothingRequires),
        new("dom/nodes/processing-instruction-attributes.html", "Processing instruction attribute mutation from xml-parser", WptDivergence.AssertsWhatNothingRequires),
        new("dom/nodes/processing-instruction-attributes.html", "Processing instruction attribute parsing allows _ in attribute names from xml-parser", WptDivergence.AssertsWhatNothingRequires),
        new("dom/nodes/processing-instruction-attributes.html", "Processing instruction toggleAttribute from xml-parser", WptDivergence.AssertsWhatNothingRequires),
        new("dom/nodes/processing-instruction-attributes.html", "Processing instruction attributes with xml-stylesheet from xml-parser", WptDivergence.AssertsWhatNothingRequires),
    ];

    // ---------------------------------------------------------------- two refusals the bindings do not make
    private static readonly WptExclusion[] _twoRefusalsTheBindingsDoNotMake =
    [
        // What is left of the element-creation cause once #3950 emptied it: two refusals about *insertion*,
        // grouped here because the same pull request that named the name-creation rows named these beside
        // them. Neither is about a name.
        new("dom/nodes/Node-insertBefore.html", "*, must throw TypeError.", WptDivergence.NeedsTriage),
    ];

    // ---------------------------------------------------------------- the Selectors-API table and selector-only element states
    private static readonly WptExclusion[] _theSelectorsAPITableAndSelectorOnlyElementStates =
    [
        // The pinned Selectors 3 table excludes a whitespace-only p. Selectors 4 explicitly includes it:
        // https://drafts.csswg.org/selectors/#the-empty-pseudo. Keep the modern native semantics.
        new("dom/nodes/ParentNode-querySelector-All.html", "*.querySelectorAll: :empty pseudo-class selector, matching empty p elements: #pseudo-empty p:empty", WptDivergence.AssertsWhatNothingRequires),
        new("dom/nodes/ParentNode-querySelector-All.html", "*.querySelectorAll: :empty pseudo-class selector, matching all empty elements: #pseudo-empty :empty", WptDivergence.AssertsWhatNothingRequires),
    ];

    // ---------------------------------------------------------------- MutationObserver's records
    private static readonly WptExclusion[] _mutationObserverSRecords =
    [
        // The pinned fixture still expects HTML's former bogus-comment spelling "?processing data?".
        // HTML's processing-instruction state now produces a PI whose data is "data".
        // https://html.spec.whatwg.org/multipage/parsing.html#processing-instruction-state
        new("dom/nodes/MutationObserver-characterData.html", "characterData ProcessingInstruction: data mutations", WptDivergence.AssertsWhatNothingRequires),
    ];

    // ---------------------------------------------------------------- one assertion each
    private static readonly WptExclusion[] _oneAssertionEach =
    [
        // The historical element remains reachable, but float still has no native grammar/computation.
        new("html/dom/historical.html", "*styled", WptDivergence.NeedsTriage),
        // HTML permits no assigned access key; this browser has no access-key mapping. A valid hint
        // alone does not require a nonempty label: https://html.spec.whatwg.org/#assigned-access-key.
        new("html/dom/access-key-label.html", "Returns non empty string when accesskey is valid", WptDivergence.AssertsWhatNothingRequires),
    ];

    // ---------------------------------------------------------------- an embed or object inside another one
    private static readonly WptExclusion[] _anEmbedOrObjectInsideAnotherOne =
    [
        // An embed or object used to name the document only while it was "exposed", which one inside an object is not.
        // https://html.spec.whatwg.org/multipage/dom.html#dom-document-nameditem-filter has no such condition any more, and
        // upstream took these three tests out four days after the pin (web-platform-tests/wpt commit 422f0eb5ba).
        new("html/dom/documents/dom-tree-accessors/nameditem-names.html", "An embed name does not appears in a document's property names if the embed is inside another embed.", WptDivergence.AssertsWhatNothingRequires),
        new("html/dom/documents/dom-tree-accessors/nameditem-names.html", "An object name does not appear in a document's property names if the object is inside another object.", WptDivergence.AssertsWhatNothingRequires),
        new("html/dom/documents/dom-tree-accessors/nameditem-names.html", "An object id does not appear in a document's property names if the object is inside another object.", WptDivergence.AssertsWhatNothingRequires),
    ];

    // ---------------------------------------------------------------- the pseudo-classes suite: a cloned constraint state
    private static readonly WptExclusion[] _thePseudoClassesSuiteAClonedConstraintState =
    [
        // What is left of the :valid/:invalid group once the pair asks whether the element is a candidate for
        // constraint validation and answers a fieldset from its descendants. This row is neither: the file
        // types into a control and sets maxLength to 0, and HTML §4.10.5.5's "suffering from being too long"
        // is conditional on the element's *dirty value flag*, which cloneNode has to copy along with the
        // value. the former DOM integration's HtmlTextFormControlElement clones the custom validity error and not that flag,
        // so the clone reports valid where the original does not. element.validity says the same, so it is a
        // constraint-validation state rather than anything a selector can decide.
        new("html/semantics/selectors/pseudo-classes/invalid-after-clone.html", "Cloned invalid inputs / textareas with interactive changes get their validity state copied correctly", WptDivergence.NeedsTriage),
    ];

    // ---------------------------------------------------------------- console: WebDriver BiDi log subscription
    private static readonly WptExclusion[] _consoleWebDriverBiDiLogSubscription =
    [
        // https://w3c.github.io/webdriver-bidi/#module-log: these four documents subscribe to BiDi's
        // `log.entryAdded` through testdriver-vendor.js, which deliberately leaves the BiDi surface
        // unimplemented.
        new("console/console-count-logging.html", "*", WptDivergence.NeedsTestDriver),
        new("console/console-countReset-logging.html", "*", WptDivergence.NeedsTestDriver),
        new("console/console-number-format-specifiers-symbol.html", "*", WptDivergence.NeedsTestDriver),
        new("console/console-timing-logging.html", "*", WptDivergence.NeedsTestDriver),
    ];

    // ---------------------------------------------------------------- domxpath: HTML case-folding, id() and namespace resolution
    private static readonly WptExclusion[] _domXPathHtmlCaseFoldingIdAndNamespaceResolution =
    [
        // DOM §7 https://dom.spec.whatwg.org/#xpath: HTML local-name/attribute case-folding edge cases,
        // id() over detached XML roots, XPathResult invalidation on DOM mutation, and XPathNSResolver
        // coercion / NAMESPACE_ERR ordering.
        new("domxpath/fn-id.html", "id(\"test1\"): <root><div id=\"test1\">Match</div></root>", WptDivergence.NeedsTriage),
        new("domxpath/fn-id.html", "id(\"test1 test2\"): <root><div id=\"test1\">First</div><div id=\"test2\">Second</div></root>", WptDivergence.NeedsTriage),
        new("domxpath/fn-id.html", "id(\"duplicate\"): <root><div id=\"duplicate\">First</div><div id=\"duplicate\">Second</div></root>", WptDivergence.NeedsTriage),
        new("domxpath/fn-id.html", "id(\"test-1\"): <root><div id=\"test-1\">Match</div></root>", WptDivergence.NeedsTriage),
        new("domxpath/fn-id.html", "id(\" test1 \"): <root><div id=\"test1\">Match</div></root>", WptDivergence.NeedsTriage),
        new("domxpath/resolver-callback-interface.html", "callable resolver: abrupt completion from Call", WptDivergence.NeedsTriage),
        new("domxpath/resolver-callback-interface.html", "object resolver: abrupt completion from Get", WptDivergence.NeedsTriage),
        new("domxpath/resolver-callback-interface.html", "object resolver: 'lookupNamespaceURI' is thruthy and not callable", WptDivergence.NeedsTriage),
        new("domxpath/resolver-callback-interface.html", "object resolver: 'lookupNamespaceURI' is falsy and not callable", WptDivergence.NeedsTriage),
        new("domxpath/resolver-non-string-result.html", "undefined", WptDivergence.NeedsTriage),
        new("domxpath/resolver-non-string-result.html", "null", WptDivergence.NeedsTriage),
        new("domxpath/resolver-non-string-result.html", "symbol", WptDivergence.NeedsTriage),
        new("domxpath/resolver-non-string-result.html", "object coercion (abrupt completion)", WptDivergence.NeedsTriage),
        new("domxpath/result-iterateNext.html", "Calling iterateNext after having modified the DOM should throw an exception.", WptDivergence.NeedsTriage),
        new("domxpath/result-iterateNext.html", "Calling iterateNext after having modified the DOM should throw an exception even if the iterator is exhausted.", WptDivergence.NeedsTriage),
        new("domxpath/text-html-attributes.html", "Select html element based on attribute mixed case", WptDivergence.NeedsTriage),
        new("domxpath/text-html-attributes.html", "Select HTML element with non-ascii attribute 3", WptDivergence.NeedsTriage),
        new("domxpath/text-html-attributes.html", "Select both HTML and SVG elements based on mixed case attribute", WptDivergence.NeedsTriage),
        new("domxpath/text-html-attributes.html", "svg element with XLink attribute", WptDivergence.NeedsTriage),
        new("domxpath/text-html-elements.html", "HTML elements namespace prefix", WptDivergence.NeedsTriage),
        new("domxpath/text-html-elements.html", "HTML elements mixed use of prefix", WptDivergence.NeedsTriage),
        new("domxpath/text-html-elements.html", "SVG elements no namespace prefix", WptDivergence.NeedsTriage),
        new("domxpath/text-html-elements.html", "SVG elements namespace prefix", WptDivergence.NeedsTriage),
        new("domxpath/text-html-elements.html", "HTML elements mixed case", WptDivergence.NeedsTriage),
        new("domxpath/text-html-elements.html", "Non-ascii HTML element3", WptDivergence.NeedsTriage),
        new("domxpath/text-html-elements.html", "Throw with invalid prefix", WptDivergence.NeedsTriage),
        new("domxpath/xpathevaluatorbase-creatensresolver.html", "createNSResolver() resultant object should not add support of 'xml' prefix. (HTMLDocument)", WptDivergence.NeedsTriage),
        new("domxpath/xpathevaluatorbase-creatensresolver.html", "createNSResolver() resultant object should not add support of 'xml' prefix. (XPathEvaluator)", WptDivergence.NeedsTriage),
    ];

    // ---------------------------------------------------------------- domparsing: a frame's global has no DOMParser
    private static readonly WptExclusion[] _domParsingAFrameGlobalHasNoDomParser =
    [
        // Cross-frame DOMParser URL tests construct `frames[0].DOMParser` / `child.DOMParser`. The frame runs
        // its script, but `ViewInstaller` defines `DOMParser` on the page's own global only, so the frame's
        // has none; every same-frame `created normally` and `Parent window` assertion passes.
        new("domparsing/DOMParser-parseFromString-url-base-pushstate.html", "*: created using *", WptDivergence.NeedsTriage),
        new("domparsing/DOMParser-parseFromString-url-base.html", "*: created using *", WptDivergence.NeedsTriage),
        new("domparsing/DOMParser-parseFromString-url-moretests.html", "Child window (*)", WptDivergence.NeedsTriage),
        new("domparsing/DOMParser-parseFromString-url-moretests.html", "Parent window with child method (*)", WptDivergence.NeedsTriage),
        new("domparsing/DOMParser-parseFromString-url-moretests.html", "Child window with parent method (*)", WptDivergence.NeedsTriage),
        new("domparsing/DOMParser-parseFromString-url-moretests.html", "DOMParser: Document's url", WptDivergence.NeedsTriage),
        new("domparsing/DOMParser-parseFromString-url-pushstate.html", "*: created using *", WptDivergence.NeedsTriage),
        new("domparsing/DOMParser-parseFromString-url.html", "*: created using *", WptDivergence.NeedsTriage),
    ];

    // ---------------------------------------------------------------- domparsing: parsererror is not the document element
    private static readonly WptExclusion[] _domParsingParserErrorIsNotTheDocumentElement =
    [
        // HTML https://html.spec.whatwg.org/multipage/dynamic-markup-insertion.html#dom-domparser-parsefromstring
        // requires a `parsererror` element in `http://www.mozilla.org/newlayout/xml/parsererror.xml`, appended
        // to the error document itself, which is what these four rows assert. `JsDomParser.ErrorDocument` has
        // the namespace but nests the element under `html/body`, so `documentElement` is `html`.
        new("domparsing/DOMParser-parseFromString-xml.html", "Should return an error document for XML wellformedness errors in type *", WptDivergence.NeedsTriage),
    ];

    // ---------------------------------------------------------------- domparsing: DOMParser, XMLSerializer and fragment parsing
    private static readonly WptExclusion[] _domParsingDomParserXmlSerializerAndFragmentParsing =
    [
        // HTML §8.5 / DOM Parsing https://w3c.github.io/DOM-Parsing/: Range.createContextualFragment,
        // ASCII case-insensitive insertAdjacentHTML positions, [LegacyNullToEmptyString] on
        // innerHTML/outerHTML, DOMParser styleSheets and XMLDocument brand, and XMLSerializer namespace
        // prefix generation edge cases.
        new("domparsing/DOMParser-parseFromString-stylesheets.html", "DOMParser-created document should have accessible styleSheets collection with one style element", WptDivergence.NeedsTriage),
        new("domparsing/DOMParser-parseFromString-stylesheets.html", "DOMParser-created document styleSheets should contain CSSStyleSheet objects", WptDivergence.NeedsTriage),
        new("domparsing/DOMParser-parseFromString-stylesheets.html", "DOMParser-created document styleSheets should have accessible cssRules", WptDivergence.NeedsTriage),
        new("domparsing/DOMParser-parseFromString-stylesheets.html", "DOMParser-created document should expose multiple style elements in styleSheets", WptDivergence.NeedsTriage),
        new("domparsing/DOMParser-parseFromString-stylesheets.html", "DOMParser-created document with full HTML structure should have accessible styleSheets", WptDivergence.NeedsTriage),
        new("domparsing/DOMParser-parseFromString-xml-parsererror.html", "A lone surrogate is replaced with U+FFFD", WptDivergence.NeedsTriage),
        new("domparsing/DOMParser-parseFromString-xml-scripting-support-disabled.html", "parseFromString as HTML, append importNode result", WptDivergence.NeedsTriage),
        new("domparsing/DOMParser-parseFromString-xml-scripting-support-disabled.html", "parseFromString as XML, svg script, appendChild", WptDivergence.NeedsTriage),
        new("domparsing/DOMParser-parseFromString-xml-scripting-support-disabled.html", "parseFromString as XML, svg script, append importNode result", WptDivergence.NeedsTriage),
        new("domparsing/DOMParser-parseFromString-xml-scripting-support-disabled.html", "parseFromString as XML, svg script, append importNode result, but with namespace prefix", WptDivergence.NeedsTriage),
        new("domparsing/DOMParser-parseFromString-xml.html", "XMLDocument interface for *", WptDivergence.NeedsTriage),
        new("domparsing/XMLSerializer-serializeToString.html", "Drop inconsistent xmlns=\"...\" by matching on local name", WptDivergence.NeedsTriage),
        new("domparsing/XMLSerializer-serializeToString.html", "Check if an attribute with namespace and no prefix is serialized with the nearest-declared prefix even if the prefix is assigned to another namespace.", WptDivergence.NeedsTriage),
        new("domparsing/XMLSerializer-serializeToString.html", "Check if the prefix of an attribute is NOT preserved in a case where neither its prefix nor its namespace URI is not already used.", WptDivergence.NeedsTriage),
        new("domparsing/XMLSerializer-serializeToString.html", "Check if attribute serialization takes into account of the same prefix declared in an ancestor element", WptDivergence.NeedsTriage),
        new("domparsing/XMLSerializer-serializeToString.html", "Check if \"ns1\" is generated even if the element already has xmlns:ns1.", WptDivergence.NeedsTriage),
        new("domparsing/XMLSerializer-serializeToString.html", "Check if a prefix bound to an empty namespace URI (\"no namespace\") serialize", WptDivergence.NeedsTriage),
        new("domparsing/createContextualFragment.html", "Must not throw INVALID_STATE_ERR for a detached node.", WptDivergence.NeedsTriage),
        new("domparsing/createContextualFragment.html", "Simple test with paragraphs", WptDivergence.NeedsTriage),
        new("domparsing/createContextualFragment.html", "Don't auto-create <body> when applied to <html>", WptDivergence.NeedsTriage),
        new("domparsing/createContextualFragment.html", "<script>s should be run when appended to the document (but not before)", WptDivergence.NeedsTriage),
        new("domparsing/createContextualFragment.html", "createContextualFragment should work even when the context is <area>", WptDivergence.NeedsTriage),
        new("domparsing/createContextualFragment.html", "createContextualFragment should work even when the context is <base>", WptDivergence.NeedsTriage),
        new("domparsing/createContextualFragment.html", "createContextualFragment should work even when the context is <basefont>", WptDivergence.NeedsTriage),
        new("domparsing/createContextualFragment.html", "createContextualFragment should work even when the context is <bgsound>", WptDivergence.NeedsTriage),
        new("domparsing/createContextualFragment.html", "createContextualFragment should work even when the context is <br>", WptDivergence.NeedsTriage),
        new("domparsing/createContextualFragment.html", "createContextualFragment should work even when the context is <col>", WptDivergence.NeedsTriage),
        new("domparsing/createContextualFragment.html", "createContextualFragment should work even when the context is <embed>", WptDivergence.NeedsTriage),
        new("domparsing/createContextualFragment.html", "createContextualFragment should work even when the context is <frame>", WptDivergence.NeedsTriage),
        new("domparsing/createContextualFragment.html", "createContextualFragment should work even when the context is <hr>", WptDivergence.NeedsTriage),
        new("domparsing/createContextualFragment.html", "createContextualFragment should work even when the context is <img>", WptDivergence.NeedsTriage),
        new("domparsing/createContextualFragment.html", "createContextualFragment should work even when the context is <input>", WptDivergence.NeedsTriage),
        new("domparsing/createContextualFragment.html", "createContextualFragment should work even when the context is <keygen>", WptDivergence.NeedsTriage),
        new("domparsing/createContextualFragment.html", "createContextualFragment should work even when the context is <link>", WptDivergence.NeedsTriage),
        new("domparsing/createContextualFragment.html", "createContextualFragment should work even when the context is <meta>", WptDivergence.NeedsTriage),
        new("domparsing/createContextualFragment.html", "createContextualFragment should work even when the context is <param>", WptDivergence.NeedsTriage),
        new("domparsing/createContextualFragment.html", "createContextualFragment should work even when the context is <source>", WptDivergence.NeedsTriage),
        new("domparsing/createContextualFragment.html", "createContextualFragment should work even when the context is <track>", WptDivergence.NeedsTriage),
        new("domparsing/createContextualFragment.html", "createContextualFragment should work even when the context is <wbr>", WptDivergence.NeedsTriage),
        new("domparsing/createContextualFragment.html", "createContextualFragment should work even when the context is <menuitem>", WptDivergence.NeedsTriage),
        new("domparsing/createContextualFragment.html", "createContextualFragment should work even when the context is <image>", WptDivergence.NeedsTriage),
        new("domparsing/createContextualFragment.html", "<html> and <body> must work the same, 1", WptDivergence.NeedsTriage),
        new("domparsing/createContextualFragment.html", "<html> and <body> must work the same, 2", WptDivergence.NeedsTriage),
        new("domparsing/createContextualFragment.html", "Implicit <body> creation", WptDivergence.NeedsTriage),
        new("domparsing/createContextualFragment.html", "Namespace generally shouldn't matter", WptDivergence.NeedsTriage),
        new("domparsing/createContextualFragment.html", "<html> in a different namespace shouldn't be special", WptDivergence.NeedsTriage),
        new("domparsing/createContextualFragment.html", "SVG namespace shouldn't be special", WptDivergence.NeedsTriage),
        new("domparsing/createContextualFragment.html", "null should be stringified", WptDivergence.NeedsTriage),
        new("domparsing/createContextualFragment.html", "undefined should be stringified", WptDivergence.NeedsTriage),
        new("domparsing/createContextualFragment.html", "Text nodes shouldn't be special", WptDivergence.NeedsTriage),
        new("domparsing/createContextualFragment.html", "Non-Element parent should not be special", WptDivergence.NeedsTriage),
        new("domparsing/innerhtml-07.html", "innerHTML and string conversion: null.", WptDivergence.NeedsTriage),
        new("domparsing/insert_adjacent_html.html", "beforeBegin content without next sibling", WptDivergence.NeedsTriage),
        new("domparsing/insert_adjacent_html.html", "Afterbegin content without next sibling", WptDivergence.NeedsTriage),
        new("domparsing/insert_adjacent_html.html", "BeforeEnd content without next sibling", WptDivergence.NeedsTriage),
        new("domparsing/insert_adjacent_html.html", "beforeBegin content again, with next sibling", WptDivergence.NeedsTriage),
        new("domparsing/insert_adjacent_html.html", "Afterbegin content again, with next sibling", WptDivergence.NeedsTriage),
        new("domparsing/insert_adjacent_html.html", "BeforeEnd content again, with next sibling", WptDivergence.NeedsTriage),
        new("domparsing/insert_adjacent_html.html", "Should throw when inserting with invalid position string", WptDivergence.NeedsTriage),
        new("domparsing/insert_adjacent_html.html", "Inserting after being and before end should order things correctly", WptDivergence.NeedsTriage),
        new("domparsing/insert_adjacent_html.html", "beforeBegin child node not in tree but has parent", WptDivergence.NeedsTriage),
        new("domparsing/insert_adjacent_html.html", "Afterbegin child node not in tree but has parent", WptDivergence.NeedsTriage),
        new("domparsing/insert_adjacent_html.html", "BeforeEnd child node not in tree but has parent", WptDivergence.NeedsTriage),
        new("domparsing/insert_adjacent_html.html", "afterend child node not in tree but has parent", WptDivergence.NeedsTriage),
        new("domparsing/insert_adjacent_html.html", "beforeBegin content2 without next sibling", WptDivergence.NeedsTriage),
        new("domparsing/insert_adjacent_html.html", "Afterbegin content2 without next sibling", WptDivergence.NeedsTriage),
        new("domparsing/insert_adjacent_html.html", "BeforeEnd content2 without next sibling", WptDivergence.NeedsTriage),
        new("domparsing/insert_adjacent_html.html", "beforeBegin content2 test again, now that there's a next sibling", WptDivergence.NeedsTriage),
        new("domparsing/insert_adjacent_html.html", "Afterbegin content2 test again, now that there's a next sibling", WptDivergence.NeedsTriage),
        new("domparsing/insert_adjacent_html.html", "BeforeEnd content2 test again, now that there's a next sibling", WptDivergence.NeedsTriage),
        new("domparsing/insert_adjacent_html.html", "A text node inserted via insertAdjacentHTML should not be merged with a sibling text node.", WptDivergence.NeedsTriage),
        new("domparsing/outerhtml-02.html", "outerHTML and string conversion: null.", WptDivergence.NeedsTriage),
        new("domparsing/style_attribute_html.html", "Parsing of invalid style attribute", WptDivergence.NeedsTriage),
    ];

    // ---------------------------------------------------------------- css/geometry: calc() transforms, DOMRectList and structured clone
    private static readonly WptExclusion[] _cssGeometryCalcTransformsDomRectListAndStructuredClone =
    [
        // Geometry Interfaces 1 https://drafts.fxtf.org/geometry/: calc() inside DOMMatrix CSS transform
        // strings, legacy DOMRectList exposure, and structured serialization of geometry objects.
        new("css/geometry/DOMMatrix-001.html", "new DOMMatrix(\"scale(2) translateX(calc(2 \\* 2.5px)) translateY(5px)\")", WptDivergence.NeedsTriage),
        new("css/geometry/DOMMatrix-001.html", "new DOMMatrixReadOnly(\"scale(2) translateX(calc(2 \\* 2.5px)) translateY(5px)\")", WptDivergence.NeedsTriage),
        new("css/geometry/DOMRectList.html", "DOMRectList is exposed", WptDivergence.NeedsTriage),
        new("css/geometry/DOMRectList.html", "DOMRectList is not [LegacyArrayClass]", WptDivergence.NeedsTriage),
        new("css/geometry/DOMRectList.html", "DOMRectList item()", WptDivergence.NeedsTriage),
        new("css/geometry/structured-serialization.html", "* clone:*", WptDivergence.NeedsTriage),
    ];

    // ---------------------------------------------------------------- webidl: the frames of a window on its named properties object
    private static readonly WptExclusion[] _webIdlTheFramesOfAWindowOnItsNamedPropertiesObject =
    [
        // HTML has window[0] on the WindowProxy: https://html.spec.whatwg.org/multipage/nav-history-apis.html#windowproxy-getownproperty.
        // There is none here, so the named properties object answers the frame at an index. A read through the window
        // cannot tell. These tests read the object itself, where the names decide alone.
        new("webidl/ecmascript-binding/window-named-properties-object.html", "[[GetOwnProperty]] (named property visibility algorithm)", WptDivergence.NeedsTriage),
        new("webidl/ecmascript-binding/window-named-properties-object.html", "[[Get]] (named property visibility algorithm)", WptDivergence.NeedsTriage),
        new("webidl/ecmascript-binding/window-named-properties-object.html", "[[Set]] (direct)", WptDivergence.NeedsTriage),
    ];

    // ---------------------------------------------------------------- dynamic import: the string handler of a timer
    private static readonly WptExclusion[] _dynamicImportTheStringHandlerOfATimer =
    [
        // The other four tests of each document make their code with eval, the Function constructor or a handler attribute.
        new("html/semantics/scripting-1/the-script-element/module/dynamic-import/string-compilation-base-url-inline-classic.html", "setTimeout should successfully import", WptDivergence.NeedsTimerStringHandler),
        new("html/semantics/scripting-1/the-script-element/module/dynamic-import/string-compilation-base-url-inline-module.html", "setTimeout should successfully import", WptDivergence.NeedsTimerStringHandler),
    ];

    /// <summary>The causes this corpus found, each one the exclusions that are it.</summary>
    /// <remarks>
    /// A cause was a comment until it became a value a run could count. Its unique name is the hidden key
    /// used by the corresponding README row; the row's prose remains hand-written.
    /// </remarks>
    internal static readonly WptCause[] Causes =
    [
        new("7. a bubbling `submit` the file counts as an activation", _7ABubblingSubmitTheFileCountsAsAnActivation),
        new("a frame that runs script: custom elements", _aFrameThatRunsScriptCustomElements),
        new("a rendering", _aRendering),
        new("the registry, the constructor and the two creation members", _theRegistryTheConstructorAndTheTwoCreationMembers),
        new("the callbacks and when they run", _theCallbacksAndWhenTheyRun),
        new("the parser", _theParser),
        new("one [CEReactions] member per file", _oneCEReactionsMemberPerFile),
        new("a frame that runs script", _aFrameThatRunsScript),
        new("a relList on a MathML <a> that no standard defines", _aRelListOnAMathMLAThatNoStandardDefines),
        new("a member of a DOM interface the bindings do not have", _aMemberOfADOMInterfaceTheBindingsDoNotHave),
        new("two refusals the bindings do not make", _twoRefusalsTheBindingsDoNotMake),
        new("the Selectors-API table and selector-only element states", _theSelectorsAPITableAndSelectorOnlyElementStates),
        new("MutationObserver's records", _mutationObserverSRecords),
        new("one assertion each", _oneAssertionEach),
        new("an embed or object inside another one", _anEmbedOrObjectInsideAnotherOne),
        new("the pseudo-classes suite: a cloned constraint state", _thePseudoClassesSuiteAClonedConstraintState),
        new("console: WebDriver BiDi log subscription", _consoleWebDriverBiDiLogSubscription),
        new("domxpath: HTML case-folding, id() and namespace resolution", _domXPathHtmlCaseFoldingIdAndNamespaceResolution),
        new("domparsing: a frame's global has no DOMParser", _domParsingAFrameGlobalHasNoDomParser),
        new("domparsing: parsererror is not the document element", _domParsingParserErrorIsNotTheDocumentElement),
        new("domparsing: DOMParser, XMLSerializer and fragment parsing", _domParsingDomParserXmlSerializerAndFragmentParsing),
        new("css/geometry: calc() transforms, DOMRectList and structured clone", _cssGeometryCalcTransformsDomRectListAndStructuredClone),
        new("webidl: the frames of a window on its named properties object", _webIdlTheFramesOfAWindowOnItsNamedPropertiesObject),
        new("dynamic import: the string handler of a timer", _dynamicImportTheStringHandlerOfATimer),
    ];

    /// <summary>
    /// Every test that does not pass, with the category it belongs to.
    /// </summary>
    /// <remarks>
    /// <para>
    /// An entry must match at least one failing test and no passing one, so a fix, a rename or a corpus bump
    /// makes the run fail until this table is brought back in line — which is what makes a <c>*</c> safe to
    /// write. A file whose every test fails for one cause is one row; a file where some pass is named test by
    /// test, or by a glob over a family the file generates.
    /// </para>
    /// <para>
    /// <b><see cref="WptDivergence.NeedsTriage"/> records bounded causes, not a count of exclusion rows.</b> The eleven
    /// defects this lane first recorded were filed as
    /// https://github.com/sebastienros/jint/issues/3686 to 3695 and are fixed; what is left is named in
    /// <c>Wpt/README.md</c>, one section per cause, and every one of them is bounded — a member the former DOM integration
    /// reflects wrong, an <c>@@unscopables</c> object the binding does not emit, and a form-associated custom
    /// element.
    /// </para>
    /// <para>
    /// <b>The DOM suites made it much bigger, and every one of those causes is bounded.</b> They hold 226
    /// documents and 65,228 tests, of which 293 do not pass -- three figures <c>Wpt/README.md</c> generates
    /// and checks rather than states, and whose split <c>Wpt/README.md</c>'s "What the DOM corpus says about
    /// this browser" gives as thirteen causes with the count each accounts for. Ten families were filed as
    /// https://github.com/sebastienros/jint/issues/3765 to 3774 and one was already open as
    /// https://github.com/sebastienros/jint/issues/3712, so a row here that is not one of
    /// <see cref="WptDivergence.NeedsIframeScripting"/> or <see cref="WptDivergence.NeedsXmlDocuments"/> is a
    /// numbered debt rather than an unread one.
    /// </para>
    /// <para>
    /// <b>The Selectors-API table adds one bounded group.</b> Its 88 failing rows cover the selector-error
    /// contract, no-namespace selectors and <c>::slotted</c>. The
    /// runner still proves each pattern matches a failure and no passing test.
    /// </para>
    /// </remarks>
    internal static readonly WptExclusion[] All = Flatten();

    private static WptExclusion[] Flatten()
    {
        var all = new List<WptExclusion>();

        foreach (var cause in Causes)
        {
            all.AddRange(cause.Exclusions);
        }

        return all.ToArray();
    }

}
