# Layout invalidation contract

Tracking: [#3698](https://github.com/sebastienros/jint/issues/3698).

## Status

`PageLayout` implements Browser-owned invalidation over the native DOM and CSSOM. It may retain its
lazy size query, cascade and complete layout across unchanged reads when Jint controls the writers.
It does not install a layout `MutationObserver`.

The public `Page` API normally keeps native DOM/CSSOM objects internal. Generated mutators and the
manual Browser algorithms are therefore usable interception points. The native-write reproducers from
the earlier audit establish a limitation of a general external observer, not an impossibility of
instrumenting the Browser's own calls. Arbitrary host/native integrations retain query-local behavior.

PRs #3888, #3908, #3927 and #4066 are merged. Query-local geometry and captured mouse offsets remain the
fallback and the event contract. A mouse event retains captured numbers, not a live cache entry.

## Required contract

A cache belongs to one `PageRuntime` and must be released with its document. It must be invalidated
**synchronously before the next geometry read**, including a read in the same script, listener, parser
callback or custom-element reaction. The producer must publish a change before re-entrant script can
read geometry. Invalidating only at a microtask checkpoint, task boundary or navigation phase is wrong.

The complete identity has independent inputs:

| Input | Changes that must be observed | Test obligation |
| --- | --- | --- |
| Document/tree generation | Insert, remove, replace, move, adopt, shadow/slot changes where the model consumes them | Read, mutate through each supported API, read again in the same turn; old and new documents both stop reusing affected state after adoption |
| Parser/resource lifecycle | HTML construction and resumption, `document.open` / `document.write`, CSS parsing, imported-sheet load completion | A script can read geometry, yield to construction, and read a different tree with the same dependency version; prevent reuse across that boundary |
| Attribute/text generation | Qualified and namespaced attributes, attribute nodes/maps, token-list writes, character data, text replacement | Include `classList`, `setAttributeNS`, `Attr.value`, `textContent` and direct dependency operations |
| Stylesheet generation | Sheet attachment/removal, load completion, nested rule insertion/removal, selector changes, declaration/CSS text changes, media lists, disabled sheets | Warm geometry, change CSSOM without changing DOM, immediately read fresh geometry |
| Environment generation | Viewport, media type/preferences, render-device inputs, document URL where matching depends on it | Same-turn resize/media changes and fragment navigation invalidate matching |
| Selector-state generation | Focus, hover/active, checkedness/selectedness, validity and any other non-attribute state the native matcher consumes | Change state without an attribute mutation and compare to a fresh query |
| Scroll | Scroll position and clamp after content shrinkage | Share document-space boxes only if viewport projection and scroll clamping stay current |

A generation must never wrap into a still-live identity. Saturation must disable reuse or replace the
identity and drop retained entries. Equality is permission to reuse only when **every** input is covered;
unknown state must fall back to a fresh query. No hash of DOM serialization is a substitute: it is linear,
can collide and omits rendering state.

## Browser-owned integration

`PageLayout.BeginMutation()` returns an allocation-free scope. The outermost scope invalidates on entry
and exit, including exceptional exits. Geometry queried while a scope is open is always fresh and is not
retained. This covers argument conversions, custom-element reactions, event callbacks and operations
that change some state before throwing. Extra invalidation for no-ops is allowed. `Version` is an opaque,
saturating page-local revision; reaching its limit disables reuse instead of wrapping.

Retiring a query does not necessarily discard its native measurements. A demand-installed synchronous
`Document.MutationSignal` supplies typed dirty targets, independently of mutation-observer delivery.
At most 64 distinct changes are summarized before a budgeted read; unknown writes and overflow discard
all data. Current rule-plan selector dependencies decide how far a change reaches: the changed subtree,
the following siblings' subtrees, the `:has()` anchors among the changed element's ancestors, or everything.
Subtrees follow old child snapshots as well as current links, and ancestor row totals are removed.
When selectors prove a child-list edit local, unaffected siblings retain rendering and exact row
measurements; membership and changed subtrees do not. Text-control state is explicit native evidence,
not an attribute mutation, and semantic selector dependencies retain their global fallback.
Only what each element adds to the box tree, exact row counts, the children of each box and whether an element or anything
inside it has an authored height (`SizeMeasurements.Heights`) are retained. A box that a height makes taller has two row
counts, with and without it, which are kept and dropped together. A count with a height follows from the styles of the box,
its subtree and its ancestors, which a percentage is of, and a change to an ancestor's style invalidates the subtree. The
retained answer about heights follows from the element's subtree, as its rows do, and is dropped with them, except that a
moved width leaves it. A change to an
element or its child list drops the children of the box around it, which is above a `display: contents` parent
(`SizeMeasurements.InvalidateHolders`). The row count of a wrapping flex row, and of a
box whose height comes from its `aspect-ratio`, depends on
its width, which a change outside its subtree can move only through its couplings (`SizeQuery.WidthCouplings`): a flex
row or grid that is the parent of one of its inclusive ancestors — through its child list, its children's own styles,
and the content of an item that is a row itself — and an absolutely positioned inclusive ancestor, through anything
inside it. An invalidation that reaches one drops the count and the counts up to it first
(`SizeMeasurements.NoteWidthDependent`); any other leaves it. Rows are indexed by container, so
an invalidation looks up only the changed element's ancestors. One that reaches a flex row through an item, whose size
the container's lines were laid out from, is checked by the next query instead — by the item's layout state (each
matched rule's block, stamp, specificity and scope proximity), the rules declaring the custom properties its layout
values substitute, and its content, then if those moved by its size — and only a moved size drops the counts. The dropped count is kept with the widths it
followed from (`SizeQuery.WidthBasis`: its parent's content width, or the row's own and its content's), and the next count takes it back only while they are unchanged; an invalidation of the
row's subtree or of an ancestor discards it, and so does dropping a count that follows from an absolutely positioned box
inside the row, whose width its containing block decides. Cascade/work/token ownership,
widths, definite and stretched heights, complete sizes and placement are always fresh after a write. See
[`Layout/box-model.md`](https://github.com/sebastienros/jint/blob/main/Jint.Browser/Layout/box-model.md) for the dependency boundaries.

The binding generator emits `DomFailures.GuardMutation` for every setter and for operations outside an
explicit list of reads. Unknown/new operations default to invalidation. Both guard variants share the
existing exception translation and preserve shaped prototypes. Hand-written reflected/ARIA setters,
named-property writes/deletes, file-input synchronization, selection deletion, input editing, activation
and its rollback, form reset and protocol DOM edits enter the same scope. A new native write must do so
as well. Nested wrappers are covered by their own mutating members; DOM expandos are ordinary JS state.
Native text editing scopes its atomic value/caret commit. Its `beforeinput` and post-commit `input`
listeners are not unfinished native writes: their own mutations remain tracked, and they may reuse
unaffected measurements without changing event ordering or cancellation.

The page checks document identity, media environment and native document URL before reusing anything,
and focus, pointer-press and hover state when a rule can observe them: the rule plan records which of
`:focus`/`:focus-visible`/`:focus-within`, `:active` and `:hover` any selector names, pseudo-element branches
included, and an unread plan or an unknown selector counts as all three. Without that, every automation
click retired measurements twice, on press and on release, for documents whose rules never mention `:active`.
Measurements are retired only for the ones named by rules that can change a measurement; a rule such as
Bootstrap's `.btn:active`, which recolours a button, retires the query alone.
The shared `getComputedStyle` traversal applies the same test, and has witnesses of its own
([below](#the-computed-style-traversal)). Replacing the document releases retained work immediately. Sizes and
placement stay in document coordinates; scroll projection and content-shrink clamping remain current.
A complete layout can share the retained size query and cascade, but never causes a single-rectangle
request to eagerly lay out unrelated descendants.

The following paths deliberately keep the existing fresh-query behavior:

- HTML construction, including parser callbacks and resumptions. The whole initial load is suspended;
  generated markup setters and document rewrites enter mutation scopes too. No layout sink is installed
  merely for parsing, and no revision is reset after construction.
- Any `BrowserOptions.ConfigureEngine` registration. It can install native writers, converters or services
  that bypass Browser bindings. Even a customization that happens to be read-only takes this conservative
  fallback; no public host contract is restricted or replaced by an implicit invalidation obligation.
- A `BrowserOptions.TextMeasurer`. A box can then follow from properties that no retained measurement tracks, such as
  `font-size` and `letter-spacing`, and from text anywhere inside it. Only its answers are kept, by text, style and width.
- `Page.RunOnLoopAsync` callbacks. This internal escape hatch can run arbitrary native writes, so its whole
  callback is suspended. Public `Page.EvaluateAsync` goes through the tracked script bindings instead.
- Active CSS rule-usage coverage for this document. Recomputing preserves coverage observations, including
  when tracking starts after geometry has already been warmed. Other documents' trackers do not disable it.

These are performance fallbacks, not refusals of functionality. They can be narrowed when an explicit
boundary and regression test prove the relevant native writes are observable. Private reflection and a
second DOM store are unnecessary.

The original native-call audit remains relevant to a host that wants unrestricted native writes plus
persistent caching. Such a host needs native dependency versions or a cooperative mutation boundary;
that stronger contract is not silently assumed for the default Browser API.

External sheets and imports use resource revisions and recursive CSSOM snapshots, rather than a permanent
reuse ban. Their attachment, source, order, scope and media changes also replace the immutable rule plan,
preventing retained native measurements from crossing a changed style environment.

## The computed-style traversal

`CssCascade.Traversal.Current` shares one traversal per document across script reads. A mutation scope says only
that a writer *might* have run, and every generated mutator opens one, so witnessing the traversal with `Version`
retired every computed style of the document for `document.createElement`, `createTextNode`, `createComment`, a
`focus()` no rule names and an `innerHTML = ''` on an empty element. The traversal is instead witnessed by what a style can
observe, and `PageLayout.StyleRevision` covers only what no witness can see: it advances for `Invalidate`,
`DisableReuse`, an unknown scope (`BeginMutation(unknown: true)`, which may run any native writer) and the close of an
outermost scope inside which a traversal was built, because that traversal may have read what the scope was still
writing. Saturation declines reuse. `Version` and the measurement retention above are untouched.

| A style observes | A change to it is witnessed by |
| --- | --- |
| Tree shape, `:empty`, `:nth-*`, `:has()`, sibling combinators, slot assignment | `Document.MutationStamp`, advanced synchronously by every native tree write (a write inside a detached subtree advances it too) |
| Attributes, `class`, `id`, `lang`, `dir`, `href` (`:link`, `:any-link`), `:enabled`/`:disabled`, `:required`, `:read-only`/`:read-write`, `:default`, `:open` | the same stamp |
| Control state: `:checked`, `:indeterminate`, `:placeholder-shown`, `:in-range`, `:valid`/`:invalid`, `:user-valid`/`:user-invalid` and the value behind them, option selectedness | the same stamp (`NativeMutationKind.ControlState`) |
| Custom validity, popover state (`:popover-open`), `designMode`, file-input lists | `BrowserSelectorSemanticRevision`, which `NativeCssQuery` reads from the control-fact factory |
| Inline declarations, CSSOM rule and declaration edits, `Animation.commitStyles` | `CssMutationStamp` of each demanded block and the process epoch |
| Sheets, `disabled`, media lists, `<style>` text, `@import`, `<link>` completion | the sheet revision snapshot and the resource stamp |
| `:focus`, `:focus-within`, `:focus-visible`, `:hover`, `:active` | the traversal's own witness, filtered by which of them the rules name (an unread plan counts as all) |
| `:target`, the document URL | the traversal's URL and target witness |
| Viewport, media type and preferences, and the width and height resolved from them | `PageRuntime.Media` |
| The displayed document, a frame's active document | the traversal's browsing-context witness |
| `:defined`, `:state()`, `:modal`, `:fullscreen`, `:local-link` | not supported pseudo-classes: a rule naming one is invalid and no state can reach the cascade |

Supporting one of the last row's pseudo-classes, or adding a writer of state the matcher reads, therefore owes a
witness in this table, not a mutation scope. `StyleInvalidationTests` reads before and after every row in one script
turn, and `StyleReuseTests` pins what a scope that changes none of it keeps.

## Validation and completion

1. Exercise every Browser-owned producer, including no-op and failed writes, native algorithms,
   reentrant callbacks, nested CSSOM and cross-document moves. Verify parsing and unknown native writers
   keep fresh-query behavior. Optional upstream producers need their own dependency tests.
2. Add consumer tests comparing warmed reads with fresh-query geometry for every row above, on net8.0
   and net10.0 in fresh Release builds. Include independent pages and document replacement.
3. Demonstrate reuse for unchanged reads with operation counts; demonstrate that mutation-only pages
   allocate no layout observer records. Follow `Jint.Benchmark/AGENTS.md` for timing claims.
4. Validate event offsets for synthetic events, later input events, movement/detachment, scrolling,
   callback-object getters and redispatch. Only captured numbers may survive a callback unless the
   full revision contract is active.
5. Update `Runtime/AGENTS.md`, `Layout/box-model.md` and this status only when the implementation and its
   tests justify relaxing query-local lifetimes. Link merged PRs in #3698 before closing it.
