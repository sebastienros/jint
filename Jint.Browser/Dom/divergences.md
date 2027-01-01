# Native DOM binding boundaries and corrections

This register describes the current `Jint.HtmlParser` / `Jint.Browser` boundary, not defects measured in
the former DOM dependencies. The ownership and scope rules are in
[`Jint.Browser/AGENTS.md`](../AGENTS.md). AngleSharp is retained only for comparison benchmarks.

**The old dependency defect table is not a native conformance inventory.** Its package-version outcomes,
assembly-access limitations and workaround recipes no longer establish current behavior. Do not infer that
every historical case passes simply because the dependency was removed: use the native implementation,
the relevant Browser regression tests and the current WPT exclusions. A new entry needs a spec reference,
a reproducible case and a verified implementation boundary.

### Current boundaries

JavaScript URLs follow [HTML's special navigation case](https://html.spec.whatwg.org/multipage/browsing-the-web.html#the-javascript:-url-special-case):
click cancellation prevents execution, non-string completion preserves the document, and string completion
replaces it as HTML at the existing URL. `Events/PageInputTests` covers execution, cancellation and replacement.
Picker filling uses native temporal-value sanitization and user provenance without inventing a text selection;
`Events/PageInputTests` and native `InputValueComponentTests` cover form values, trusted events and refusal.
Child Location navigation uses the existing bounded frame loader, with `Parsing/FrameScriptTests` covering
parent/source-attribute preservation and supersession. A new frame with a `javascript:`, `mailto:` or `tel:` URL
keeps its empty document and fires `load`. For `mailto:` and `tel:` that goes beyond HTML, which
[hands the URL to other software](https://html.spec.whatwg.org/multipage/browsing-the-web.html#hand-off-to-external-software)
and fires nothing (`Parsing/ChildFrameTests`). Child history, component setters and a stable WindowProxy
identity after the first document of a frame remain unsupported. `Element.scroll`, `scrollTo` and `scrollBy` use the existing virtual viewport
range; non-scrolling elements still have no overflow range, and smooth scrolling is immediate.

SVG 2's [element hierarchy](https://svgwg.org/svg2-draft/types.html#DOMInterfacesForSVGElements)
is recorded in the generated contract; `SVGAElement` retains its manual shape and now inherits
`SVGGraphicsElement`. Value interfaces use hand-written shared shapes, with live-reflection state
in `SvgRealm`'s weak per-element table, not on native nodes. On-demand native readers cache by attribute
string; base-value mutation serializes through the normal native mutation boundary. Animated views
are read-only mirrors, without SMIL. SVG DOM lists retain item identity by index when source text changes,
detach removed items, and clone already-associated items when inserting.

`getBBox` derives basic shapes from attributes or falls back to synthetic layout/zero; it ignores stroke,
clipping, markers and transforms. Outline lengths ignore rectangle corner rounding, approximate ellipses
with 256 segments, and return zero for paths. `getPointAtLength` uses that same outline model.
`getCTM`/`getScreenCTM` compose ancestor transform attributes without CSS transforms or viewport fitting.
Text lengths are zero; character counts use Unicode code points. No rendering, SMIL, path parser or
`fe*` filter primitives are claimed. `Dom/SvgDomTests` and the native `SvgParserTests` pin these boundaries;
the [package limitations](../../docs/_content/packages/jint-browser/limitations.md) list the deferred APIs.

| Surface | Current implementation and remaining boundary |
| --- | --- |
| Binding generation | `contract.json` explicitly records the JavaScript projection. `BindingContract` reads it and `Emitter` writes the C#. |
| Identity and adoption | `DomRealm` shares a weak wrapper cache per engine and constructor/prototype state per realm. `Document.AdoptionObserver` records an associated document's native node/attribute creation realm before ownership changes; first access otherwise uses the document realm. There is no eager parser-node branding pass and no separate Browser DOM store. |
| Labels | [HTML labels](https://html.spec.whatwg.org/multipage/forms.html#dom-lfe-labels) uses one weakly associated live native list per built-in labelable control and the existing per-engine wrapper cache. `LabelAssociationTests` pins identity/expandos across form-owner and hidden-state changes; `NativeLabelTests` pins duplicate IDs, root/adoption changes, traversal work and invocation cancellation. Length counts without materializing matches; indexed reads stop at their match. Counts still scan the current ordinary tree, without a mutation cache. |
| Token lists | [DOM ordered-set serialization](https://dom.spec.whatwg.org/#concept-ordered-set-serializer) writes one space between tokens. Mutations serialize into one exact-sized string with bounded, charged copies, then validate the native source proof before publishing. Direct attribute writes remain live; no-op add/remove still run DOM's update steps. `NativeTokenMemberWorkTests` covers cancellation at every warm mutation checkpoint and reentrant native writes during serialization. Supported-token validation remains unsupported. |
| DOM queries | `DomSelectors` calls native `SelectorCompiler` / `SelectorMatcher`, with Browser focus, press, hover, target and control facts. [`:hover`](https://html.spec.whatwg.org/multipage/semantics-other.html#selector-hover) is the element the last trusted mouse event hit, its flat-tree ancestors and a hovered label's control; a touch tap and a scroll under a stationary pointer do not move it, removing the hovered element leaves nothing hovered until the next mouse event, and no boundary events (`mouseover`/`mouseenter`) fire. `Parsing/PagePseudoClassSelectorTests` covers selectors and the cascade. Empty-tree calls still compile the selector. `querySelectorAll` is projected through `DomStaticNodeList`; it is not a live collection. |
| Form ownership | `HtmlFormOwner.Of` uses native `HtmlFormState.GetOwner`. Submission inventories walk tree order with that same owner; `form.elements` applies its listed-control filter and excludes image inputs. Do not substitute the latter for the former. |
| User validity | A submission, a committed change and a reset set and clear the [user validity](https://html.spec.whatwg.org/multipage/form-control-infrastructure.html#user-validity) behind `:user-valid` and `:user-invalid` where HTML says so. **A user's click on a checkbox or a radio button sets it too**, before `input` fires. The text of HTML has no such step ([whatwg/html#13297](https://github.com/whatwg/html/issues/13297)), but Chromium, Firefox and WebKit do it and web-platform-tests expects it. A script's `click()` does not set it, as in Chromium. **Text that is typed and deleted again before the blur does not set it**, because the [focus update steps](https://html.spec.whatwg.org/multipage/interaction.html#focus-update-steps) compare the value with the one at the focus; Chromium, Firefox and `css/selectors/user-invalid.html` set it there ([whatwg/html#10013](https://github.com/whatwg/html/issues/10013)). `Forms/UserValidityTests` covers this. |
| Click on a radio button | A button that is checked before the click and still is after its listeners fires `click` and no more, and gets no user validity. Any other click fires `input` and `change`. The [activation behavior](https://html.spec.whatwg.org/multipage/input.html#radio-button-state-(type=radio)) in the text of HTML fires both events in any case. Chromium and WebKit compare the two states, so they are also silent when a listener unchecks a button that the click checked. Firefox asks only whether the button was unchecked before, so it is also silent when a listener unchecks a checked one. This follows HTML in both cases. `radio-click-events.html` of web-platform-tests expects the click alone at a button that stays checked. `Events/RadioClickTests` covers it. |
| Autofill value | `autocomplete` of an `input`, a `select` and a `textarea` answers in ASCII lower case throughout. The [autofill processing model](https://html.spec.whatwg.org/multipage/form-control-infrastructure.html#autofill-processing-model) keeps the page's spelling of the field and of the credential: "Let *IDL value* have the same value as *field*", which is a token of the attribute. An editor of the standard calls that a bug and a regression of 2022, with lower case as the proposed fix: the last paragraph of [whatwg/html#13028](https://github.com/whatwg/html/issues/13028), which is mainly about another fault (the field name of `email webauthn` is `webauthn`), and [#11036](https://github.com/whatwg/html/issues/11036). `form-autocomplete.html` expects lower case, Chrome and Safari pass it whole, and Firefox answers so for each name it knows. Once the text changes, this is no divergence and the row goes. `Dom/NativeHtmlSemanticBindingTests` covers the three controls. |
| Names of a form | `DomIndexedNodeObject` follows Web IDL's [legacy platform object](https://webidl.spec.whatwg.org/#js-legacy-platform-objects) for the [form](https://html.spec.whatwg.org/multipage/forms.html#the-form-element): index, own property, name, prototype. A name does not enumerate, cannot be defined or deleted, and an assignment looks past it to an inherited setter. The form stays extensible: `Object.freeze(form)` throws. `Dom/FormNamedPropertyTests` compares it with a model. |
| Names of a document | The [named getter of `Document`](https://html.spec.whatwg.org/multipage/dom.html#dom-document-nameditem) answers `document.login` through the same `DomIndexedNodeObject`: own property, name, prototype, with names that enumerate and no indices, so `document[42]` is a name too. An `<object>` or `<embed>` inside another one counts, as in the text since August 2026; the web-platform tests at the pin still ask for the older rule. `document.location` is an own property of each document that no name hides. Two differences: a frame of another origin answers its element, because it has no window here, and a shared name answers one kept `HTMLCollection` instead of a new one for each read, as browsers do. `Dom/DocumentNamedPropertyTests` compares it with a model. |
| Names of the window | `Runtime/WindowNamedProperties` is Web IDL's [named properties object](https://webidl.spec.whatwg.org/#named-properties-object) behind `Window.prototype`: a name is found there and never listed, and nothing can be defined, deleted, closed or put behind it. What a name answers follows [HTML](https://html.spec.whatwg.org/multipage/nav-history-apis.html#named-access-on-the-window-object), except that a frame whose window script cannot reach answers its element. A property of the window or of `Window.prototype` does not hide the element from this object, as in the browsers and against the text of [Web IDL](https://webidl.spec.whatwg.org/#dfn-named-property-visibility). This object also answers `window[0]`, which HTML does on the `WindowProxy`: a read of the object itself finds a frame at its index where a property of the chain hides the name. `Runtime/WindowNamedPropertiesTests` covers it. |
| List of a shared name | A name that several controls of a form have gives one `RadioNodeList` for as long as reads find it shared: `form.d`, `form.elements.d` and `form.elements.namedItem('d')` are the same object. HTML says to [create a new one](https://html.spec.whatwg.org/multipage/common-dom-interfaces.html#dom-htmlformcontrolscollection-nameditem) for each `namedItem()`; Chromium and Firefox hand out the kept one everywhere. The list of `img` elements that `form.d` gives when no control has the name is another object. `Dom/RadioNodeListIdentityTests` covers it. |
| Options by index | `select[n] = option` and `select.options[n] = option` run [HTML's setter](https://html.spec.whatwg.org/multipage/common-dom-interfaces.html#dom-htmloptionscollection-setter), except that an index is ignored when it is past the end and is 100,000 or more. HTML has that limit for `length` only; without it one assignment asks for four billion options. Chromium and WebKit ignore the same indices; Firefox accepts 100,000 and throws above it. `Dom/SelectIndexedSetterTests` covers it. |
| Mutation delivery | Native `MutationSubscription` records reach `MutationObserverLane`, which delivers script callbacks at a microtask checkpoint. Resource and custom-element subscriptions are separate trusted consumers; their pending callbacks record/schedule work rather than running script inside mutation. The resource-only `OmitInertCharacterRecords` flag must never filter script observers. |
| CSS and geometry | Native syntax/selectors and a text cascade feed `Styling/NativeCssQuery`. The cascade does not compute colors, math or units; `ResolvedStyle` absolutizes lengths and reduces math without a layout (see below), and uses synthetic box width/height (an inline box keeps the computed value, as CSSOM says) and origins — a box's border box, so a `content-box` flex item's resolved `width` is its `width` plus its horizontal padding and border, where a browser reports the content width; colors, including gradient color stops in image-valued properties, serialize as sRGB; a grid container's explicit `px`/`%`/`fr` column tracks (with an integer `repeat()`) partition its synthetic width, so a block answers e.g. `640px 640px` for `1fr 1fr` where Chromium subtracts the body margin and answers `632px 632px`; other track lists (`minmax()`, `auto`, line names, `auto-fill`), `grid-template-rows` and `url()` absolutization keep their computed text. Over those same tracks, grid items are placed by line numbers, spans and sparse row auto-placement ([CSS Grid 2 §8.5](https://drafts.csswg.org/css-grid-2/#auto-placement-algo)); named lines and areas, implicit columns, dense packing, `order`, column flow and anonymous grid items for text directly inside the container are not, as [the box model](../Layout/box-model.md) states. Flex rows collect their items into lines by their hypothetical widths and `column-gap` ([CSS Flexbox §9.3](https://drafts.csswg.org/css-flexbox/#algo-line-break)) and resolve each line's lengths ([§9.7](https://drafts.csswg.org/css-flexbox/#resolve-flexible-lengths)), and a content-sized row is as wide as its items' min/max-clamped widths and gaps: an item is one row wide unless its styles or its own items say otherwise, so a button's label never widens it. With a `BrowserOptions.TextMeasurer` text has a width: it widens flex items and absolutely positioned boxes, and an inline box, an `inline-block` or an `inline-flex` row of text shrinks to fit it ([CSS 2 §10.3.5](https://www.w3.org/TR/CSS2/visudet.html#shrink-to-fit-float)), on a row of its own rather than in a line; heights stay rows. `Layout/TextWidthTests` covers it. An in-flow box is as tall as its definite [`height`](https://www.w3.org/TR/CSS2/visudet.html#the-height-property), or as its content's rows when those are taller, where a browser lets the content overflow; children without room for their heights have shorter rectangles but report their `offsetHeight`, and only a box whose height is a percentage of the viewport, or a flex share of one, all the way up keeps that height while its content sticks out, which takes up room in the document (the root and the body report the document's height). `Layout/DefiniteHeightTests` covers it; `min-height`, `max-height`, vertical padding, `row-gap`, `align-content`, margins, `justify-content` and `order` are not modelled. `display: contents` also applies to SVG's `a`, `switch` and `textPath`, as [CSS Display 3](https://drafts.csswg.org/css-display-3/#unbox-svg) says, where Chromium computes `none`. Other reads return text. Every catalog property has a camel-cased `CSSStyleDeclaration` accessor ([CSSOM §6.7.1](https://drafts.csswg.org/cssom/#dom-cssstyledeclaration-camel-cased-attribute)); webkit-cased and dashed attributes are not generated. This is an intentional LightPanda-parity boundary. See [the cascade boundary](../Styling/AGENTS.md). |
| Keyboard text | [UI Events key strings](https://www.w3.org/TR/uievents-key/#key-string) recognize supplementary Unicode scalars as printable keys rather than named keys. `Events/PageInputTests` covers trusted typing into text controls and contenteditable, UTF-16 caret offsets and canceled key/input events. Contenteditable editing remains limited to the single-text-node model described in [the events file](../Events/AGENTS.md#keyboard-and-editing). |
| Focusability | [HTML focusable areas](https://html.spec.whatwg.org/multipage/interaction.html#focusable-area) admit only elements [being rendered](https://html.spec.whatwg.org/multipage/rendering.html#being-rendered), answered from the cascade over the flat tree (a shadow host's child through its assigned slot, and not at all without one): `display: none` on the element or an ancestor, a metadata ancestor, `hidden=until-found` on an ancestor, a closed `<details>` around it unless it is in the summary, and the element's own `visibility: hidden\|collapse` exclude it from `focus()`, <kbd>Tab</kbd>, `Page.FillAsync` and `Page.TypeAsync`. `display: contents` delegates rendering and keeps the element, except on the form controls and replaced elements it computes to `none` on ([CSS Display 3, Appendix B](https://drafts.csswg.org/css-display-3/#unbox)); an `<area>`'s own `display: none` does not count. Past either end of the sequence focus leaves the document (Chromium's behaviour) before wrapping; `document.hasFocus()` stays the page's focus state. `Events/InputDispatcherTests` covers the order and `focus()`. Not modelled: HTML's focus fixup, so an element hidden after it took focus stays `activeElement` until focus moves, and <kbd>Tab</kbd> goes on from its place in the tree. The order holds no element of a shadow tree or of a frame: from focus in one of them, <kbd>Tab</kbd> goes on from the host or the frame. |
| Button keyboard activation | [UI Events keyboard defaults](https://w3c.github.io/uievents/#event-type-keydown) activate focused HTML buttons and button-state inputs through trusted clicks: Enter on keydown, Space on keyup after an uncanceled press. Focus changes abandon pending Space activation. `Events/InputDispatcherTests` covers ordering, cancellation and repeated/released keys; `Events/PageInputTests` verifies submitter identity, listener synchronization and actual POST name/value serialization. Keyboard activation does not change the synthetic pointer geometry. |
| Inert subtrees | [HTML's `inert` attribute](https://html.spec.whatwg.org/multipage/interaction.html#the-inert-attribute) makes the element and its flat-tree descendants unfocusable — and an inert `<iframe>` the document inside it — for `element.focus()`, `Page.FocusAsync`/`PressAsync(target, key)`, autofocus, click focus and <kbd>Tab</kbd> order; `Page.FillAsync`/`TypeAsync`/`SelectAsync` refuse such a target, and the accessibility snapshot does not report it `focusable`. Rendering (`display: none`, `hidden`, `visibility`) is the Focusability row's. The `HTMLElement.inert` IDL attribute is not bound yet: scripts toggle the content attribute. A focused element whose ancestor later becomes inert keeps focus until something moves it (HTML's focus fixup is not run, as for a control that becomes disabled). Inert nodes still receive dispatched pointer events and no modal `<dialog>` makes the rest of the document inert. `Events/PageFocusTests` covers these paths. |
| Image reuse | [HTML available images](https://html.spec.whatwg.org/multipage/images.html#list-of-available-images) retains completed header dimensions by selected URL and CORS attribute mode within each native document, without retaining bodies or sharing entries across navigation/frames. Reuse still counts against the image-attempt ceiling and queues each new element’s load event. Failed loads remain retryable. This is document-local image availability, not an HTTP cache; CORS/referrer attribute enforcement and in-flight request sharing remain unsupported. |
| Canvas | [HTML 2D canvas](https://html.spec.whatwg.org/multipage/canvas.html#2dcontext) has stateful no-op contexts, Path2D, gradients, patterns, ImageData and window-scoped OffscreenCanvas. Hand-written shared shapes follow Geometry; a per-realm weak element table owns contexts, with dimension-only native subscriptions created on demand. No pixels, taint, path hit-testing or font shaping: reads are transparent black and PNG exports are blank, including alpha-disabled contexts. Metrics use half an em per code point plus spacing, with 0.8/0.2 em ascent/descent. Colors support named/hex/RGB/HSL/HWB only; currentColor is black, filters omit URL/drop-shadow, and negotiation stays sRGB/unorm8. Float16 ImageData, workers, structured clone/transfer, ImageBitmap, capture and transferControlToOffscreen are omitted. Encoding and ImageData allocation cap at 16,777,216 pixels; PNG rows stream through zlib without a raster allocation. `Dom/CanvasTests` pins state, conversions, PNG bytes and asynchronous delivery; see the [package limitations](../../docs/_content/packages/jint-browser/limitations.md). |
| Web Animations | [Web Animations Level 1](https://drafts.csswg.org/web-animations-1/) timing, document timelines, playback promises/events and keyframes run on the page's 16 ms frame lane before rAF. Effects do not enter the computed-style cascade; stylesheets create no CSS animations/transitions. `commitStyles()` writes discrete values on connected HTML/SVG targets, without interpolation or additive composition. Keyframe values remain CSS text, and pseudo-elements are limited to supported simple selectors. `Animations/WebAnimationsTests` covers playback, replacement, discrete commits and quiescence. |
| Media | Stylesheets use native CSS media evaluation; `matchMedia` uses `Runtime/MediaQuery`'s subset. Both read page media inputs, but their supported grammars are not identical. |
| Forced colors | With `forced-colors: active` emulated, `Styling/NativeCssQuery.ForcedColors` applies [CSS Color Adjustment 1 §3.1](https://drafts.csswg.org/css-color-adjust-1/#forced-colors-properties) at computed-value time to elements (and pseudo-elements) whose inherited `forced-color-adjust` is `auto` (#4641): `background-image` keeps a list with any `url()` layer whole, gradients included, and is otherwise `none` (Chromium's reading); `box-shadow` and `text-shadow` are `none`, `color-scheme` is `light dark`, `accent-color` and `scrollbar-color` are `auto`. `none` and `preserve-parent-color` opt out; an opted-out child still inherits its parent's forced value, as in Chromium. **The `<color>` properties are not forced**: `color`, `background-color`, border, outline and other colors keep their cascaded value where Chromium answers the system colors (`CanvasText`, `Canvas` with the original alpha, ...), the UA sheet has no forced-colors rules (`LinkText`, `ButtonText`), and `accent-color` is forced even when it names a system color, which Chromium keeps. `Views/ForcedColorsComputedStyleTests` pins this. |
| XPath | Native XPath preserves namespaces. `BrowserXPathNavigator` deliberately hides namespaces and the namespace axis so unprefixed names match HTML. Prefixed name tests therefore do not match through that Browser cursor. Node sets are snapshots and `invalidIteratorState` remains false; native guards still reject mutation during evaluation. |
| Intersection/resize | Intersection reports a target once, fully intersecting. [IntersectionObserver v2](https://w3c.github.io/IntersectionObserver/#intersection-observer-interface) `delay` and `trackVisibility` follow headless Chromium rather than the draft: `delay` converts as a restricted `double` truncated toward zero (the draft says `long`), and `trackVisibility` with a `delay` under 100 is a `NotSupportedError`; both are reflected but change nothing, since delivery is once. `IntersectionObserverEntry.isVisible` is not exposed: without paint, occlusion, opacity or transforms, neither `true` nor `false` would be an honest answer to a page that asked for visibility tracking. `Observers/ViewportObserverTests` pins the conversion order and the checks. Resize tracks the synthetic flat model and defers callback-induced changes to another task, rather than implementing a rendering engine's resize loop. |
| Cookie Store | [Cookie Store](https://cookiestore.spec.whatwg.org/#process-cookie-changes) is window-only, without secure-context exposure gating or service-worker subscriptions. `set()` and `delete()` on non-loopback HTTP pages reject with `SecurityError` without changing the jar; HTTPS and HTTP loopback writes remain supported. Ancestor secure-context checks are not implemented. Listener-gated snapshots detect net jar changes at page-turn/nested-rendering boundaries and idle wakes, then queue one event per interval; intermediate and identical rewrites are not observable. Results follow the spec's name/value-only dictionary rather than Chrome's extended objects. SameSite/partitioned and a public suffix list are not represented by the default jar. `Navigation/CookieStoreTests` covers operations, events, shared HttpOnly protection and the unused-API cost. See the [package limitations](../../docs/_content/packages/jint-browser/limitations.md). |
| Cache Storage | [Service Workers' caches attribute](https://w3c.github.io/ServiceWorker/#self-caches) uses the context's origin partition, including dedicated workers and creator-inherited blank documents. HTTPS/loopback origins are granted; insecure contexts have no attribute and secure opaque content throws `SecurityError`. `Storage/CacheStorageTests` covers isolation, quotas, retained deleted handles and concurrent page writes. Custom partitions can decline the API; CDP cache clearing is not implemented. |
| IndexedDB | [IndexedDB](https://w3c.github.io/IndexedDB/) uses context-owned, origin-partitioned in-memory storage, including plain HTTP and dedicated workers. Opaque origins reject storage access. Durability hints do not flush to disk; there is no public provider, eviction or CDP storage clearing, and IDB 3.1 additions are omitted. Per-origin quotas and the 100 MiB context aggregate bound committed IndexedDB plus built-in localStorage and live caches across origins. Custom local/cache partitions, session storage, cookies, empty partition maps and peak allocations are excluded. `Storage/ContextStorageQuotaTests` covers concurrent origins, shared API accounting, atomic abort and deletion release. `Storage/IndexedDbTests` covers navigation, isolation, cross-page events, workers and quota rollback. |
| Resource/navigation timing | [Mark resource timing](https://w3c.github.io/resource-timing/#dfn-mark-resource-timing) and [Navigation Timing](https://w3c.github.io/navigation-timing/#sec-PerformanceNavigationTiming) use engine-owned entries and loop-side delivery of transport facts. `Navigation/ResourceTimingTests` covers subresource initiators, frame isolation, TAO and document milestones. DNS/connect phases collapse, TLS/redirect/unload phases are unavailable, Server Timing is empty, and body sizes may be decompressed-size estimates. No speculative fetches or child navigation entries are invented; see the [package limitations](../../docs/_content/packages/jint-browser/limitations.md). |
| Navigation API | [HTML Navigation API](https://html.spec.whatwg.org/multipage/nav-history-apis.html#navigation-api) uses the page's existing `SessionHistory`, with engine-free keys, IDs, origin and serialized state. `Navigation/NavigationApiTests` covers interception/ordering, rejection, disposal, native paths, reload and cross-document identity/origin filtering. Precommit handlers throw `NotSupportedError`; child navigation/history services, visual transitions, persisted scroll restoration and download management are outside the current runtime. Focus reset compares the current focus with the pre-interception focus, rather than tracking every intervening focus change. See the [package limitations](../../docs/_content/packages/jint-browser/limitations.md). |
| Navigation during a load | [Navigate](https://html.spec.whatwg.org/multipage/browsing-the-web.html#navigate) aborts the active document. Here only a document that still loads is aborted, at its next wait for a request; one that has loaded keeps its requests until the commit. A URL for other software (`mailto:`, `tel:`, an unknown scheme) aborts nothing, as in browsers. `EventSource`, `WebSocket` and media go on until the commit. A form navigates at once instead of in [a task of its own](https://html.spec.whatwg.org/multipage/form-control-infrastructure.html#plan-to-navigate); a `location` behind it in the same script is dropped, so the form wins there too. `window.stop()` does nothing. `Navigation/StopLoadTests` covers it. |
| Init scripts | `Page`/`BrowserContext.AddInitScriptAsync` and CDP `Page.addScriptToEvaluateOnNewDocument` share `Runtime/NewDocumentScripts`, run in the main frame's new document once it exists (`readyState` `loading`) and before the parser, each as its own classic-script turn. Unlike Playwright's `addInitScript`, **child frames run none**; a `document.write`/`open` from one is refused and recorded, and `worldName`/`runImmediately` are ignored. `Runtime/InitScriptTests` covers order, timing, arguments and errors. |
| Popups and targets | [Window open steps](https://html.spec.whatwg.org/multipage/nav-history-apis.html#window-open-steps) and [choosing a navigable](https://html.spec.whatwg.org/multipage/document-sequences.html#the-rules-for-choosing-a-navigable) create/reuse context pages, including link/form targets and POST bodies. `Popups/WindowOpenTests` covers pending identity, messaging, referrers, close and CDP discovery. Each page has its own engine, so [cross-origin WindowProxy semantics](https://html.spec.whatwg.org/multipage/nav-history-apis.html#windowproxy-getownproperty) apply even to same-origin pages. New auxiliary contexts are refused at `BrowserOptions.MaxPages` / `BrowserContextOptions.MaxPages`: open pages and pending creations share one context cap, `window.open` returns null, and link/form targets do nothing. Named reuse remains allowed at capacity. Trusted contexts default to unlimited; `ForUntrustedContent` defaults to 16 and replaces zero / int.MaxValue with a finite cap. Host `NewPageAsync` fails with `InvalidOperationException` at capacity; closing or failed initialization releases its slot. No UI features. Named lookup checks [HTML familiarity](https://html.spec.whatwg.org/multipage/document-sequences.html#familiar-with) using current immutable origins and the target’s opener chain, including pending popups and opaque origin identity. Unfamiliar names create a separate popup or return null at capacity; they expose no proxy to the existing target. [Allowed-by-sandboxing navigation](https://html.spec.whatwg.org/multipage/browsing-the-web.html#allowed-to-navigate) permits cross-origin navigation among the modeled unsandboxed top-level pages, including through an already acquired proxy after disowning. Full browsing-context groups, COOP and child-frame navigation/sandbox policy remain unsupported. Cross-page transfer lists throw `DataCloneError`. Named child frames retain a recorded same-page fallback, also one that `BrowserOptions.MaxFrameDocuments` left without a document. |
| Dedicated workers | [HTML run a worker](https://html.spec.whatwg.org/multipage/workers.html#run-a-worker) runs classic global scripts or explicit modules with the existing port lifecycle and budgets. Browser's provider supports same-origin HTTP(S) classic entry scripts, JavaScript MIME validation, worker-thread `importScripts` and response-URL-relative fetching. Classic/module globals expose readonly WorkerLocation from the final response URL and navigator locale snapshots. Normal termination/navigation cancellation is not a script failure; real startup/runtime errors retain their channels. Blob/data entry scripts and CDP worker targets remain unsupported. Other providers retain their module-only contract. `Workers/WorkerTests` covers global semantics, early messages, redirected bootstrap and error channels. |
| Fetch progress | [Fetch response bodies](https://fetch.spec.whatwg.org/#concept-response-body) use byte streams with 64 KiB read-ahead plus at most one transport chunk, without marking `bodyUsed`. Small unread finite responses can finish; larger unread bodies backpressure and remain active. `Extraction/PageContentTests` and `FetchStreamTests` cover unread HTML network idle, retained bytes, backpressure and cancellation. |
| Shared workers | [HTML SharedWorker](https://html.spec.whatwg.org/multipage/workers.html#shared-workers-and-the-sharedworker-interface) uses a locked context registry keyed by constructor origin, resolved URL and name, with opaque owners isolated. Top-level pages using the default worker provider can connect; child-frame/worker exposure, custom providers, data/blob scripts and CDP worker targets are absent. Each shared worker owns a bounded network log rather than a page request log; its client factory receives the worker engine. Startup uses creator referrer settings; subsequent requests use the worker script response URL and Referrer-Policy, independent of owner navigation/closure. Pump failures report to current owners. Immediate last-document termination also applies to `extendedLifetime`; port closing alone retains ownership. `Workers/SharedWorkerTests` covers sharing, lifecycle, error channels, interfaces and budgets; see the [worker guide](../../docs/_content/guide/web-apis/workers.md). |
| Dictionary conversion | [WebIDL dictionary conversion](https://webidl.spec.whatwg.org/#es-dictionary) reads members in lexicographic order, inherited dictionaries first, and every hand-written event, observer, range and messaging dictionary does. `Dom/BrowserWebIdlDictionaryOrderTests` pins the order against Chromium's getter log. Members Jint does not implement are not read: `sourceCapabilities`, `movementX`/`movementY` (reported as zero), `region`, the Pointer Events angle/coalesced/predicted/device members, `wheelDeltaX`/`wheelDeltaY`, `dataTransfer`/`targetRanges` on `InputEventInit`, `userActivation`, `includeUserActivation` and `delegate`. Unlike Chromium, `which` and the four UI Events modifiers Chromium dropped (`modifierFnLock`, `modifierHyper`, `modifierSuper`, `modifierSymbolLock`) are still read. |
| Automation state reads | `Page.IsCheckedAsync` and `WaitForCheckedAsync` answer a native checkbox's [checkedness](https://html.spec.whatwg.org/multipage/input.html#concept-fe-checked), which `indeterminate` does not change (Playwright's `toBeChecked` agrees), whereas the accessibility snapshot reports such a checkbox as `mixed`. [`aria-checked`](https://w3c.github.io/aria/#aria-checked) is read only for an explicit role that takes it, and `mixed` answers null rather than either state. `IsFocusedAsync` is the focused element itself, not the shadow host `document.activeElement` retargets to. `PageStateTests` pins all three. |
| Selection | `JsSelection` has one range; anchor/start and focus/end do not preserve backward direction. |
| Pickers | [`showPicker()`](https://html.spec.whatwg.org/multipage/input.html#dom-input-showpicker) of an `input` and a `select` opens no picker, because there is no user interface: it runs HTML's refusals and then does nothing, except that a file input asks for the file chooser as a click does. It never throws `NotAllowedError`. That is for a page without transient activation, which is not recorded here: a client that runs script stands in for a user, as `Runtime/WindowOpen` has it for popups. `Forms/ShowPickerTests` covers it. |
| Popovers | [HTML §6.12](https://html.spec.whatwg.org/multipage/popover.html) is implemented for `auto` and `manual` popovers in `Dom/BrowserPopovers`, following its algorithms except where this row says otherwise: the IDL members and `popovertarget` activation, `beforetoggle` and the coalesced, queued `toggle` with their `source`, the auto stack through DOM and invoker ancestry, light dismiss on a trusted press and release (a tap included), Escape as the close request, focus return, and the attribute-change and removing steps. The visibility state, opened mode and top layer are native (`HtmlPopoverState`), because `:popover-open` and the removing steps are. **`hint` behaves as `auto`**: there is no separate hint stack or hint stack parent. **The top layer is not a paint order.** An open popover is the `position: fixed` box HTML's UA rule makes it, so in the flat model it keeps its row in tree order, starts at the viewport's left edge from `inset: 0`, is not centred by `margin: auto` and covers nothing; a click on it lands on its own items. **Anchor positioning** (`position-anchor`, `anchor()`, the implicit anchor element) is not computed, so an anchored popover is placed the same way. **Removing the `popover` attribute from a showing popover hides it**, with `beforetoggle`, `toggle` and focus return, as browsers do; the literal attribute change steps call the hide popover algorithm, whose validity check throws `NotSupportedError` for an element in the No Popover state, so as written the popover would stay showing. **[Close-watcher grouping](https://html.spec.whatwg.org/multipage/interaction.html#close-watcher-infrastructure) is not modelled**: every auto popover is its own close watcher, and one <kbd>Escape</kbd> hides only the topmost. HTML puts the watchers of popovers shown without a user activation between them — by script, one after another — into one group, and one close request closes the whole group, so where a page shows `a` and then a nested `b` by script, one Escape closes both in a browser and only `b` here, leaving `a` open until a second Escape. Popovers opened by trusted clicks each start a group and close one per Escape in both. The close request reaches no `cancel` event and no `<dialog>` close watcher. `command`/`commandfor` invokers run no popover command, there is no popover focus navigation from the invoker, `::backdrop` does not parse, a `<dialog>` that is also a popover is not refused by `show()`, and the UA rule's `Canvas`/`CanvasText` colours are left out as `<dialog>`'s are. `Dom/PopoverTests` and `DevTools/PlaywrightPopoverTests` cover this. |
| Custom elements | Browser drains native arrivals at completed mutation and parser-reaction boundaries. Parsed elements are upgraded, not synchronously constructed before their attributes exist. Recording `formAssociated` does not implement `ElementInternals` submission. |
| Script loading | External async/defer classics currently fetch sequentially and run after tokenization in encounter order. Same-origin, script-enabled child documents run classic/module scripts with document-local module/import maps and queued-navigation completion; cross-origin and sandboxed scripting remain refused. `Parsing/FrameScriptTests` covers external callback modules, graph isolation, nested readiness and same-page message source identity. These are Browser scheduling boundaries, not tokenizer limitations. |
| Frame loading | [HTML](https://html.spec.whatwg.org/multipage/iframe-embed-object.html#process-the-iframe-attributes) loads a frame while the parser or the script that inserted it goes on. **Here both wait**: a script behind a frame, and the next line of the script that inserted one, find it loaded. The frames of one parser step load side by side and run their scripts in the order of their answers. A frame that loads while another one waits for a script or a style sheet holds that one until its own parser is done. `Runtime/FrameArrivalTests` and `Runtime/FrameLoadOrderTests` cover the order. |
| Dynamic markup | The native session owns parser-time insertion. Secondary documents retain one incremental session across writes. The page's own loaded document takes HTML's open steps in place — same document, window and engine, a script-created parser that runs written scripts, and `close()` ending in `DOMContentLoaded`/`load` (`DocumentHostHookTests`). Listener erasure covers the document and window, not removed descendants a script kept; the URL update is not needed because only the document's own window reaches it. A frame's document, and the page's while its navigation parse runs outside a script, still decline and record; XML refuses it. See [the driver](../Runtime/Parsing/AGENTS.md#documentopen-and-documentwrite). |

The [LightPanda headless target](https://github.com/lightpanda-io/browser) does not require a rendering
engine. Real layout, full CSS computation beyond automation needs, exotic at-rules, DTD-entity edge cases
and exact `document.write` insertion-point corner cases may remain outside scope. This is a scope policy,
not a claim that the native parser lacks all support for those features.

### Mouse drag and drop

A mouse drag that starts on a draggable element (`draggable="true"`, an `img`, an `a` with `href`) runs the
[drag-and-drop processing model](https://html.spec.whatwg.org/multipage/dnd.html#drag-and-drop-processing-model)
once the pointer moves 4 CSS pixels: `dragstart`, `drag` at each move, `dragenter`/`dragleave` when the element
under the pointer changes, `dragover`, then `drop` where the last `dragover` was cancelled (else `dragleave`)
and `dragend`, with no `mouseup` or `click`. Two boundaries differ from the standard's text. The current target
is always the element under the pointer, as in Blink and Gecko, rather than the body when its `dragenter` was
not cancelled. The drag data store is never switched to protected or read-only mode, so every listener can read
and write it. There is no drag feedback image and no `drag` event between moves.
`PageAutomationTests.AMouseDragOnADraggableElementRunsTheDragAndDropModel` covers the sequence.

### Unsupported media features

Media features the native parser recognizes but does not evaluate (`color-gamut`, `dynamic-range`,
`update`, `scan`, `overflow-block`, `device-width` and the others in its pending list) make a stylesheet or
`@import` media list never match, as [Media Queries 4](https://drafts.csswg.org/mediaqueries-4/#evaluating)
requires for a feature the user agent does not support. That list's `mediaText` then serializes as `not all`
rather than its source. Previously the parser's incomplete-grammar exception escaped every style read on the page.

### Modern attribute factories and setters (#3950)

[DOM's attribute factories](https://dom.spec.whatwg.org/#dom-document-createattribute) and
[element attribute setters](https://dom.spec.whatwg.org/#dom-element-setattribute) operate on the actual
native document and element. `DomHostHooks` performs WebIDL argument conversion and calls
`Document.CreateAttribute`, `CreateAttributeNS`, `Element.SetAttribute` and `SetAttributeNS`.
`QualifiedName` owns the native name/namespace checks and HTML ASCII normalization.

There is no constant-name surrogate attribute, field rewriting or external qualified-name validator to
bypass. Keep conversion order in the binding and DOM validation/attribute identity in the native library.
`NameValidationTests` and `NullableStringWriteTests` cover the Browser projection.

### Modern element factories (#3950)

[DOM element creation](https://dom.spec.whatwg.org/#dom-document-createelement) uses
`Document.CreateElement` / `CreateElementNS`; `DomElementFactory` delegates directly.
The native factory chooses namespace from document kind/content type, normalizes HTML names and validates
qualified names. Browser `CustomElementCreation` adds the registry/construction behavior.

Native storage uses `Element`; Browser selects its WebIDL brand from namespace/local name and custom
element state. No external element factory, substitute `AnyNamespaceElement`, reflection or parallel tree
is involved. Clone/import and adoption must retain native identity rules and creation-realm ownership.

### Doctype creation through the native parser factory (#3950)

[`DOMImplementation.createDocumentType`](https://dom.spec.whatwg.org/#dom-domimplementation-createdocumenttype)
converts all three arguments once, in order, then validates DOM's doctype-name predicate.
`DomDocumentTypeFactory` calls `implementation.Document.CreateDocumentType` with the unchanged strings.
It does not round-trip through HTML text or manufacture a scratch node to discover the owner document.

The resulting native `DocumentType` carries the supplied name/public/system identifiers through insertion,
cloning and adoption. `DocumentTypeFactoryTests` exercises the name and identifier boundaries.

### ProcessingInstruction construction

[DOM's `ProcessingInstruction` constructor](https://dom.spec.whatwg.org/#dom-processinginstruction-processinginstruction)
is explicitly enabled by `DomConstructors`, with a required target and optional data.
It calls the native document factory directly; `document.createProcessingInstruction` reaches that same
factory through `DomProcessingInstructions`. Native validation includes supplementary XML Name characters and checks data;
there is no tokenizer-payload rewrite, scratch document or special astral-name adoption path.
`DomConstructorTests` and `NameValidationTests` cover the projection.

### HTML attribute serialization

[HTML serialization](https://html.spec.whatwg.org/multipage/parsing.html#escapingString) is native.
`HtmlScalarSerializer` escapes `&`, nonbreaking space, `<`, `>` and attribute quotes.
`DomHtmlMarkupFormatter` chooses native `HtmlMarkupSerializer` for HTML and `XmlMarkupSerializer` for XML,
passing cancellation and engine checks; it is not an override of an external formatter.

Keep traversal, template contents, raw-text policy and attribute naming in the native serializer.
`HtmlSerializationTests` covers Browser markup surfaces.

### ProcessingInstruction attributes

[DOM's seven attribute-map operations](https://dom.spec.whatwg.org/#interface-processinginstruction)
use the PI's own native ordered map in `ProcessingInstruction.Attributes.cs`.
`DomProcessingInstructionAttributes` supplies WebIDL conversion and bounded-work callbacks, not a Browser
conditional-weak-table map.

Native reads lazily parse data. Attribute writes retain the map while serializing it into character data;
ordinary data edits invalidate that map through native mutation. This also applies to raw native callers:
there is no Browser-only same-value notification workaround. Keep range repair and mutation delivery with
the native operation. `ProcessingInstructionAttributeTests` and `ProcessingInstructionRangeTests` exercise
the binding, copies and ranges; historical external-browser counts are not a current pass/fail census.

### Renderless CSS and shadow hosts

Typed colors/math/transforms/typography, container queries, registrations and keyframe models
are removed by design for [LightPanda parity](../../Jint.HtmlParser/CONTRIBUTING.md#renderless-css-boundary).
Their at-rules, and page/namespace/counter-style rules, expose only CSSRule and round-trip cssText.
They never affect the cascade. No removed rule interface is installed.

[`@scope`](https://drafts.csswg.org/css-cascade-6/#scoped-styles) is a `CSSScopeRule` whose `start`/`end`
(and `cssText`) keep the validated author text, not a re-serialized selector list. Scoped rules match only subjects between a root and its limits, nested `@scope` included, and
scope proximity orders them after specificity, counting generational hops only. Bare declarations directly
in an `@scope` body (Cascade 6 §3.5.6) are dropped, and a scoped rule never styles its shadow host.

[Nested grouping at-rules](https://drafts.csswg.org/css-nesting-1/#nesting-at-rules)
inside style rules (`@media`, `@supports`, `@layer`, `@scope`) also remain opaque CSSRule objects.
Their complete text is retained and an optional native parse diagnostic records
`css/unsupported-nested-at-rule`; their contents do not cascade. Supported declarations
around them and other rules still apply, including during `getComputedStyle` and `innerText` reads.

Visibility, layout, `font-size`, `font-weight`, `font-style`, `font-stretch`, `line-height`, `letter-spacing`,
`word-spacing` and `text-transform` declarations use a small token grammar gate before entering the cascade; invalid
keywords, primitive lengths/numbers and shorthand arity cannot replace earlier valid declarations.
CSS-wide keywords and custom text remain accepted. Ordinary var() values defer validity until
substitution; invalid results use inheritance/initial defaulting, without falling back to an earlier
winner. Inline-only extraction uses the same declaration filtering and importance.
See [CSS Cascade §4.1](https://drafts.csswg.org/css-cascade-5/#declared) and
[CSS Variables §3.1](https://drafts.csswg.org/css-variables-1/#invalid-variables).
Recognized math/sizing functions retain text without full argument validation or evaluation; other
catalog properties still accept nonempty text. Only the layout shorthands plus `background`, `background-position`,
`border`, `border-{top,right,bottom,left}`, `border-color` and `white-space` expand
([CSS Backgrounds §2.11, §4.4-§4.5](https://drafts.csswg.org/css-backgrounds-3/#background)). Their components are
classified by token shape (anything that is not a width, style, position, size, box, repeat or image is taken as the
color) and keep declared text; `border` does not reset `border-image`, and an omitted border width is `medium`
text, not `3px`. `animation` and `transition` expand too
([CSS Animations §3.9](https://drafts.csswg.org/css-animations-1/#animation),
[CSS Transitions §2.5](https://drafts.csswg.org/css-transitions-1/#transition-shorthand-property)): each longhand holds
one comma-separated item per layer, and the shorthand serializes in Chromium's component order, shortest form.
`animation` sets only its eight Level 1 longhands, not the reset-only `animation-timeline`/`animation-range-*`, and
an unset `animation-duration` is Chromium's `0s`, not Level 2's `auto`. The computed `<time>` longhands are in
seconds (`300ms` reads `0.3s`), but easing functions stay text (`step-start` is not `steps(1, start)`), and a
computed shorthand repeats shorter longhand lists to the layer count. A shorthand holding `var()` keeps its text on every longhand until the cascade substitutes and
expands it ([CSS Variables §3.2](https://drafts.csswg.org/css-variables-1/#variables-in-shorthands)); its specified
longhands read as empty. `mask` (and its legacy alias `-webkit-mask`) expands the same way into its eight
longhands ([CSS Masking §7.9](https://drafts.csswg.org/css-masking-1/#the-mask)) but does not reset `mask-border`;
`-webkit-mask`, `-webkit-mask-{image,position,size,repeat,origin,clip}` are
[legacy name aliases](https://compat.spec.whatwg.org/#css-properties) of the unprefixed properties, while
`-webkit-mask-composite` and its legacy compositing operators are not supported. The resolved `mask-position`
turns keywords into percentages and an offset from the right or bottom edge into `100%` minus it (a `calc()`
for a length), as Chromium does; a math-function offset from those edges keeps declared text, since nothing folds
it, and `background-position-x`/`-y` still report declared text. `font` sets its seven longhands and resets six more
([CSS Fonts §2.7](https://drafts.csswg.org/css-fonts-4/#font-prop)). `font-variant` is one longhand here, since its
sub-properties are not in the catalog, and a `font-stretch` in percent leaves `font` empty. A system font keyword
(`caption`, `menu`) sets the initial values and the family `system-ui`, because a headless browser has no user
preferences. Named/generic CSSOM accessors still share one
store, receiver checks, null removal, readonly computed views and live invalidation.
CSS.supports checks known/custom names and nonempty values; it is not proof of a value grammar.
Custom properties inherit raw text; small bounded textual var() substitution supports ordinary values.
Whitespace keywords remain usable by text extraction. The cascade keeps colors as declared text; only the
CSSOM resolved value (`getComputedStyle`) and DevTools' computed style serialize absolute sRGB colors and
`currentcolor` as `rgb()`/`rgba()`. A computed shorthand such as `background` or `border-color`, and system
colors, stay declared text. A `transform` in absolute units resolves to one `matrix()`/`matrix3d()`; one needing
a box (percentages, math over percentages) stays text.
The resolved value, and DevTools' computed style, absolutize lengths ([CSS Values 4 §6](https://drafts.csswg.org/css-values-4/#lengths), #4615):
`Dom/Views/ResolvedLengths` turns font- and viewport-relative and absolute units into `px` from the computed
`font-size` chain, the root's `font-size` and the page viewport, and reduces `calc()`/`min()`/`max()`/`clamp()`
once `var()` is substituted, clamping at zero for properties that refuse negatives. Fonts are not measured, so
`ex`/`ch` take the 0.5em fallback where Chromium measures the font (Times: `1ex` ≈ 0.45em), container units
take their small-viewport fallback, and `lh`, `cap`, angles and times keep their text. A percentage stays a
percentage, and a sum mixing one with a length keeps its `calc()` text with its units absolutized, for layout to
resolve against the box it is of. The exceptions are `font-size` and `line-height`, where it is relative to a font
size, and in the resolved value the margins and paddings of an element with a box, which
[the box model](../Layout/box-model.md) states. An inherited value is absolutized where it was
declared; the catalog marks only some properties inherited. `font-size`'s absolute keywords use Chromium's table; `monospace`'s
13px default is not modeled, so `code` and `pre` are 16px where Chromium has 13px. A computed `font-weight` is a number,
with `bolder` and `lighter` stepping from the inherited one ([CSS Fonts §2.2](https://drafts.csswg.org/css-fonts-4/#font-weight-prop)),
while `font-stretch` keeps its keyword where Chromium has a percentage. The built-in style sheet has the fonts of
[HTML §15.3](https://html.spec.whatwg.org/multipage/rendering.html#non-replaced-elements), but not its margins, its
`vertical-align` or its `text-align`. `<font>` sets no font, and form controls inherit the page's font where Chromium
gives them 13.3333px Arial, which the standard does not ask for. `transform-origin`/`perspective-origin` resolve keywords and percentages against the
synthetic box (`Dom/Views/ResolvedOrigin`); a pseudo-element, which has no box, uses its own absolute
`width`/`height`, and a component that needs a dimension neither supplies keeps the value's text.
`getComputedStyle(element, '::before' | '::after')` (and the legacy `:before`/`:after`) answers from the
rules whose subject is that [pseudo-element](https://drafts.csswg.org/css-pseudo-4/#treelike), inheriting
from the originating element; `content: normal` computes to `none` there. Pseudo-elements have no box, so
their width/height stay computed values, and other pseudo-element arguments still answer for the element.

The native selector VM implements [shadow stylesheet `:host` and
`:host(...)`](https://drafts.csswg.org/css-shadow-1/#host-selector), including featureless hosts and the
normal-context functional argument. Browser cascade ordering compares encapsulation contexts before
specificity, reversing that order for important declarations. This does not make DOM queries cross shadow
boundaries or match hosts. `SelectorHostTests` and `NativeCssHostTests` cover these cases;
`:host-context()` and `:unchecked` remain unsupported and are rejected during selector compilation.
DOM queries expose a catchable `SyntaxError`, including on empty trees; forgiving `:is()` / `:where()`
lists discard these branches, following [Selectors error handling](https://drafts.csswg.org/selectors/#invalid).
`UnsupportedSelectorTests` covers script catches through the public page API.

### Sanitizer: sanitize after parsing, not while parsing

`Sanitizer`, `setHTML`, `setHTMLUnsafe`, `getHTML` and `Document.parseHTML` / `parseHTMLUnsafe` implement the
merged [HTML sanitization algorithm](https://html.spec.whatwg.org/multipage/dynamic-markup-insertion.html#sanitize):
the fragment is parsed completely and then `Jint.HtmlParser/Sanitization/HtmlSanitizer` walks it. The
configuration algorithms (canonicalize, valid, modifiers, `removeUnsafe`, `get()` ordering) are native too;
`Dom/Views/JsSanitizer.cs` is only the WebIDL conversion.

The open [whatwg/html#12756](https://github.com/whatwg/html/pull/12756) ("Sanitize while parsing", backed by
all three engines and already reflected in upstream WPT) moves sanitization into the tree builder. Until that
lands and the native tree builder gains a sanitizer hook, these are known differences:

- Text nodes separated by a removed element are **not** coalesced (`<div>a<script>b</script>c` leaves two
  text nodes, `"a"` and `"c"`).
- A removed `is` attribute, or a removed or replaced element, has already created its customized built-in or
  custom element during parsing.
- A declarative shadow root whose `<template>` or `shadowroot*` attribute is later removed has already been
  attached, with the options the removed attributes gave it.
- Replace-with-children around adoption-agency and foster-parenting recoveries hoists children from where
  the unsanitized tree put them.

Also outside the current boundary: `sethtml-xml-document` cases need `attachShadow` in XML documents, and the
`sanitizer-svg-animate` / `sanitizer-inert-document` cases need SVG animation and image loading.

### Geometry interfaces

`DOMPointReadOnly`, `DOMPoint`, `DOMRectReadOnly`, `DOMRect`, `DOMQuad`, `DOMMatrixReadOnly` and `DOMMatrix`
(`Geometry/`) follow [Geometry Interfaces Level 1](https://drafts.fxtf.org/geometry/), with these known
differences:

- `getClientRects()` answers an `Array` of `DOMRect`s rather than a `DOMRectList`: the indices and `length`
  are there, `item()` is not.
- A class extending one of these interfaces gets the base prototype from `super()`: hand-written interface
  objects ignore `new.target`, as every other one in this package does.
- A `DOMMatrix` string initializer is read by the native `CssTransformList`, which refuses `calc()` and other
  math functions even where they would resolve to an absolute length.

XML entity replacement work (XML 1.0 [§4.4](https://www.w3.org/TR/xml/#entproc)) is capped at
10,000,000 UTF-16 units by default. Browser XML navigation, `DOMParser` and XML fragments also cap
input and atomic tokens by `MemoryLimit / 2` units when a finite memory budget is configured;
entity work uses the smaller of that ceiling and the default. Parser limits are resource failures,
not XML syntax errors or `parsererror` documents. Allocation constraints can fail before these ceilings.
Standalone parser callers can explicitly select `ParseLimits.Unbounded` for trusted XML.

### Viewport changes (#4622)

`Page.SetViewportAsync`, `SetViewportSizeAsync` and `Emulation.setDeviceMetricsOverride` share
`EmulationState.SetViewport`. With no rendering loop, HTML's
[update the rendering](https://html.spec.whatwg.org/multipage/webappapis.html#update-the-rendering) work
runs synchronously when the viewport changes, not at the next frame. It keeps that algorithm's order: window
`resize`, `visualViewport` `resize`, then `MediaQueryList` `change`. Only a width or height change counts as
a resize. [Reacting to environment changes](https://html.spec.whatwg.org/multipage/images.html#img-environment-changes)
runs after every change, for the principal document's `<img>` elements (shadow trees included) that select
from a `srcset` or a `<picture>`. Each image that now selects another URL queues a task to fetch it, and the
viewport change does not wait for that task. An image whose earlier selection named nothing is included. A
fetch that fails leaves the image broken instead of keeping the previous one. Child frames' images are not
selected again. `Runtime/ViewportResizeTests` pins this behaviour.

### Automatic HTTP cache

The context-owned private cache stores only complete `200 GET` responses, with explicit freshness and
conditional validation. HEAD, redirects, partial responses and caller conditions pass through; heuristic
freshness, background revalidation and concurrent-miss coalescing are absent. Disk mode persists a bounded
memory cache. Fetch accepts cache modes and enforces `same-origin`; CORS is described below. See
[the cache policy](../../docs/_content/guide/browser-http-cache.md).

### The same-origin policy for script's own requests

Page and worker script is held to the Fetch Standard's
[forbidden request-header](https://fetch.spec.whatwg.org/#forbidden-request-header) and
[forbidden response-header name](https://fetch.spec.whatwg.org/#forbidden-response-header-name) lists
(`fetch`, `Request`, `Response`, `XMLHttpRequest`): it can neither set `Host`/`Cookie`/`Origin` nor read a
`Set-Cookie`. A `fetch`, `XMLHttpRequest` or `EventSource` that leaves the document's origin follows the
[CORS protocol](https://fetch.spec.whatwg.org/#http-cors-protocol): it sends `Origin`, is preflighted when a
simple form could not have sent it, is refused unless every response it reaches passes the CORS check, and
is read through the CORS filter (safelisted and `Access-Control-Expose-Headers` names only, `type: "cors"`).
A `no-cors` request keeps only no-CORS-safelisted headers and methods and answers an opaque response.
`Jint.Tests.Browser/Navigation/CorsTests` and `ForbiddenHeaderTests` cover it. What is not modelled:

- **No preflight cache**: a preflighted request is asked about every time.
- **`SameSite` is not represented by the jar**, so a credentialed cross-site request (`credentials:
  "include"`, `withCredentials`) still carries cookies. CORS stops the page *reading* the answer; it does
  not stop a simple cross-site POST reaching the server, exactly as in a browser without `SameSite`.
- **Only script's requests and module scripts are CORS-checked.** A module script - a page's
  `<script type=module>` or `import()`, and a worker's `import` - is fetched in `cors` mode with the
  document's credentials, so a cross-origin one needs `Access-Control-Allow-Origin`. Classic scripts,
  `importScripts`, stylesheets, images and other subresources are this package's own loads and take no CORS
  mode; the `crossorigin` attribute is not enforced.
- **A host answer is not CORS-checked.** A `Page.RouteAsync` or DevTools `Fetch.fulfillRequest` answer is
  the host speaking, not the other origin, so it needs no `Access-Control-Allow-Origin`; it is still read
  through the filter the request was tainted with.
- **Resource Timing is not filtered** for a cross-origin entry (no `Timing-Allow-Origin` handling), and
  `redirect: "manual"` hands script the redirect response rather than an `opaqueredirect` one.
