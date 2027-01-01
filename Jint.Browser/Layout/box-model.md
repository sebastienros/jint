# The flat box model: one geometry with Browser-owned invalidation

> **Read this when:** You are touching `Jint.Browser/Layout/` — the row rule, the hit test, the flex rows,
> the cascade traversal, the virtual scroll, or the DOM members that expose any of them.
>
> The rules for the page runtime are in [`../Runtime/AGENTS.md`](../Runtime/AGENTS.md#geometry). Read them first.

### The row rule, and everything derived from it

`Layout/FlatLayout` is the whole of what stands in for a layout engine, and its rule is one sentence: **every
rendered element gets an ordinal in tree order and owns the row `[i·R, (i+1)·R)`, with `R = 16`**. Its box
starts at that row and is `R × (1 + rendered descendants)` tall and the viewport wide, so boxes nest exactly
as the tree does and never straddle. An authored `height` adds to that ([below](#a-definite-height)). Design doc §8 is the statement of intent; this is what was built.

**One model answers both sides, and that is the point.** `Element.getBoundingClientRect`,
`document.elementFromPoint`, `DOM.getBoxModel`, `DOM.getContentQuads`, `DOM.getNodeForLocation` and
`Input.dispatchMouseEvent(x, y)` are all this class, so a client that reads a box, clicks its centre and asks
what was hit is told one consistent story rather than three approximations that disagree. Three consequences
fall out of the row rule and every one of them is load-bearing:

- **The deepest box under a point is hit.** A descendant's rows all come after its ancestor's first one, so the
  centre of a leaf hits the leaf, the centre of a container hits a descendant — as a browser does — and the click
  bubbles back up.
- **The rendered set is HTML's minus what a rendering would have needed.** `<head>` and its subtree, a
  `<script>`, `<style>`, `<template>` or `<noscript>` wherever it sits, and whatever R7's `ElementVisibility`
  calls not rendered — the `hidden` content attribute and `display: none` from the cascade. `aria-hidden`
  deliberately does **not** remove a box, which is why the question asked is `RenderingReasonFor` and not
  `ReasonFor`. An element with no box answers zeros, no client rectangles, and `-32000` rather than a box of
  zeros over the protocol: a client reads zeros as a real box at the origin.
- **An excluded element takes its subtree with it**, which is right for `display: none`.
- **A `display: contents` element has no box, and its children stand in its place** in the box around it
  ([CSS Display 3 §2.5](https://drafts.csswg.org/css-display-3/#box-generation)): they are the items of a flex row or
  grid it is in, and are positioned and sized as that box's own children. So a box's children and the box around an
  element are asked of `SizeQuery` (`Children`, `BoxParent`), never read from the DOM. The value computes to `none` on
  the elements of [Appendix B](https://drafts.csswg.org/css-display-3/#unbox) (`NativeCssQuery.SupportsDisplayContents`).
- **A closed `<details>` has no box for its content**, only for its summary (its first `<summary>` child).
  [HTML's rendering](https://html.spec.whatwg.org/multipage/rendering.html#the-details-and-summary-elements) puts
  that content in a slot with `content-visibility: hidden`: nothing in it is drawn, hit or `checkVisibility()`-visible,
  and the details is as tall as its summary. Chromium still reports the content's geometry; rows cannot, without
  making the closed details as tall as what it hides, so its content answers zeros here.
- **A `visibility: hidden|collapse` box is laid out and never hit**, as [CSS 2 §11.2](https://www.w3.org/TR/CSS2/visufx.html#visibility)
  says: it keeps its rows, its rectangle and its client rectangles, so hiding an editor's caret or a hover
  toolbar moves nothing after it, and a hit test passes through it to the visible box beneath. A
  `visibility: visible` descendant is hit, since visibility is checked box by box. An invisible absolutely
  or fixed positioned box has no box at all: it takes no space in a browser, so showing a hover overlay moves
  nothing either.
  A box whose `pointer-events` computes to `none` (CSS UI 4 §6.2), which its descendants inherit, keeps its
  rows and is never hit either: a press passes through a canvas grid drawn over its toolbox to the toolbox.

**An absolutely or fixed positioned box is as wide as CSS 2 §10.3.7 makes it, and covers its own pixel height.**
Its `width`, else, with both `left` and `right` set, what they leave of its containing block, else its
shrink-to-fit width: the preferred width of its in-flow content (an authored width, a
flex row's items side by side, the widest child, one row for text that is not measured, each with its padding and
border), bounded by the containing block's. A `fit-content`, `min-content` or `max-content` width shrinks to fit whatever the insets
are, as a popover's does. It is clamped by `min-width`/`max-width`, and never less than its own padding and
border. The containing block is the nearest positioned ancestor's padding box, or the viewport for a `fixed` box
or without one, so a narrower or padded parent in between has no say, percentages included. A CodeMirror gutter
is then as wide as its line numbers, not the editor, and an overlay inset from its container's edge leaves what
is beside it to a press. A canvas or a table with both insets set is stretched too, where a browser gives it its
natural width. An `absolute` box with a pixel `height` covers it, up to its parent's bottom — Monaco's lines are
as tall as the editor, so a press below the last line is on them — or less than its row when no box is inside
it. It is out of flow, so its rows are its content's and nothing else moves: growing its parent would feed back
into an editor that sizes its layers from its container. Horizontally it is placed in the same block: `left`
from its left edge, or, with `left: auto`, `right` from its right edge — both inside its border, where `clientLeft`
says its padding box starts — then moved by a transform made of one translation (`translate()`, `translateX()`,
`translate3d()`, or a `matrix()` that only translates), and its content moves with it. With both insets `auto`
it stays where the flow puts it. A menu Popper aligns to the end of a toggle at the viewport's edge opens back
into the viewport, as in a browser. Vertically it keeps its row.

**A column flex container with a definite height shares it with its growing items.** The height its
items' rows leave is shared between the items with a `flex-grow`, in proportion, as is a stretched row item's:
a designer's canvas fills the column a full-height layout gives it. A positioned column takes the rows its pixel height
covers; any other positioned box keeps its content's rows, and its height is laid over them as above.
An absolute box with both `top` and `bottom` set and an `auto` height covers its parent's box.

**A block-level or inline-block box takes its own width.** Its `width`, else its containing block's, clamped by
`min-width` and `max-width` and never less than its own padding and border (CSS 2 §10.3.3), resolved as
`getComputedStyle` resolves them, with a percentage of the containing block's content width. Math that mixes the two — `calc(100% - 200px)`, `min(100%, 40rem)` — is text in a
computed value, and `ResolvedLengths.Pixels`, which every length layout reads goes through, finishes it, no longer
than a browser lays out (2²⁵px). A percentage padding is of the containing block's width as well, not of the box's own
(CSS 2 §8.4): of a grid item's area, and of the positioned ancestor's padding box for an absolutely positioned box.
The box's margins are not applied, so it stays at its parent's left edge. An inline box keeps its parent's width, unless its text is measured (below): `width` does not apply
to it, and there is no inline flow to place it in.

#### A definite height

**An in-flow box is as tall as its [`height`](https://www.w3.org/TR/CSS2/visudet.html#the-height-property) says, or as
its content's rows when those are taller.** The code is in `Layout/FlatLayout.Height.cs`. A height is definite when it
resolves to pixels as `getComputedStyle` resolves it, or is a percentage of a parent whose height is definite; an item
that a definite column grows, or a definite one-line row stretches, is definite as well
([Flexbox §9.8](https://drafts.csswg.org/css-flexbox/#definite-sizes)). An inline box has none, and a percentage of a
positioned box's containing block or of a grid area is `auto`.

A box is always a row taller than its children. So a height that only raised the rows would make a container of 400px,
whose script gives a child the container's height, 416px, then 432px, without end. Each box has two counts instead:

| | What it is |
| --- | --- |
| Intrinsic rows (`ContentRows`, `IntrinsicRows`) | The row rule's count, as if no height in the box were authored |
| Used rows, own height | The larger of the height and the intrinsic rows. A height inside the box never adds to it |
| Used rows, `auto` height (`GrownRows`) | The larger of the intrinsic rows and its in-flow children's used rows: what a child's height adds takes up the box's own row first |
| Height (`HeightOf`, `ExactHeight`) | The exact pixels, unless the content needs more rows |
| Occupied height (`OccupiedHeight`) | The height. For a box as tall as the viewport, what its content needs when that is more |
| Reported height (`ReportedHeight`) | The height. For the root and the body, the occupied height |
| Where the children start (`StartOf`) | At the box's second row when they fit below it, else at its top |
| Children without room (`Squeeze`) | Each keeps its intrinsic rows; what heights add is given in tree order while there is room |

- **Boxes nest in what their parents occupy**, which the hit test needs: a box always has room for the intrinsic rows inside it. The rectangle
  of a squeezed box is what it has room for. `offsetHeight`, `clientHeight`, the computed `height` and a `ResizeObserver`
  answer the height it asks for, as in a browser, where it would overflow.
- **An out-of-flow child adds its intrinsic rows alone**, and moves up as far as it must to end inside its parent.
- **Content can stick out of a box as tall as the viewport** (`IsViewportSized`): one whose height is a percentage, or a
  share of a definite flex container, all the way up to the body, as in `html, body, #root { height: 100% }` and a
  `flex: 1` in that root. What overflows such a box
  [scrolls the viewport](https://drafts.csswg.org/css-overflow-3/#overflow-propagation). So the box *reports* its height,
  and a percentage in it is of that, but it *occupies* what its content needs: its next sibling starts below that, and the
  document is that long. Four 400px sections in such a root are 400px each, in a root of 720px and a document of 1600px.
  A `height: 400px` in such a body stays 400px and bounds what is in it. The body and the root report the document's height.
- **The hit test passes over an element below what it occupies** (`ReachOf`) and hits it inside what it reports, so a click
  on the fourth section hits that section, and one beside it the body.
- **A box with its own height is not stretched** by a row or a grid. An item that a definite flex container sizes does not
  count the heights inside it when the space is shared, so a chart in it can shrink again.
- **Growth without end that CSS does not have is left in two places**, both with a child set to its container's height
  beside other content: an `auto` container whose other content is empty, because that has a row here, and the body itself,
  because it reports the document's height.
- **Boxes above a height move up**: an `auto` box gives up its own row when a height inside it needs it, a row for each
  level of nesting.

Whether anything inside a box has a height decides where its children start. That walks the elements below it up to the first
height (`DefiniteInside`), once, and asks the cascade for each whether a rule or an inline style can give it one
(`MayHaveAuthoredHeight`); only those have their style read. Without a height every box takes the path of the row rule.
Not modelled: `min-height`, `max-height`, vertical padding, `block-size`, the heights of table rows and cells as minima, and
SVG geometry, whose elements own rows like any other.

**Text has a width when the host measures it.** `BrowserOptions.TextMeasurer` answers how large a paragraph is at a
width; `PageText`, one for each document, calls it and nothing else does. `Layout/FlatLayout.Text.cs` collects the text
and asks `PageText`, which checks the page's budget around the call, wraps what the measurer throws, refuses a size that
is negative or not finite, and keeps the answers. Without a measurer no rule below applies, no style is read for
it and no text node is walked. A box's *inline content* is its child text and the text of its
[inline boxes](https://www.w3.org/TR/CSS2/visuren.html#inline-formatting), in tree order, one run for each text node, with
the style `getComputedStyle` answers for the element that holds it. A `<br>` ends a paragraph, and so does a block-level
child, whose siblings are in [anonymous blocks](https://www.w3.org/TR/CSS2/visuren.html#anonymous-block-level); an
inline-block, a replaced element or a float is passed over. The text of a `display: contents` child is its parent's. A
text node of nothing but collapsible white space is left out at
[either end of its line](https://drafts.csswg.org/css-text-3/#white-space-phase-2); inside a line it is passed on, since
it can be the space between two words. Then:

- A box sized from its content counts its text at its max-content width, where it counts one row without a measurer: an
  absolutely positioned box that shrinks to fit, and a flex item with an automatic basis. The item's automatic minimum
  is its min-content width, its longest word
  ([CSS Flexbox §4.5](https://drafts.csswg.org/css-flexbox/#min-size-auto)), and both include its padding and border,
  which shrinking leaves alone ([§9.7](https://drafts.csswg.org/css-flexbox/#resolve-flexible-lengths)). An image, an
  input or another element that does not draw its children's text is still one row wide; a button counts its label.
- Each piece of text directly inside a flex row counts as an item of the row's own width
  ([§4](https://drafts.csswg.org/css-flexbox/#flex-items)) and moves none of the others.
- An inline box, and an `inline-block` with an `auto` width, that hold text and nothing but text and inline boxes shrink to
  fit it ([CSS 2 §10.3.5](https://www.w3.org/TR/CSS2/visudet.html#shrink-to-fit-float)), as does an `inline-flex` row with
  an `auto` width around its items and its text. Every other box keeps the width it has without a measurer: one around a
  block-level box, an image or a form control, those themselves, SVG elements, and a box with nothing to measure.

Padding on an inline box inside a line is not added to the line; the box is only never narrower than that one inline box.
Heights are still rows, a shrunk box still sits in a row of its own at its parent's left edge, `getClientRects()` is one
rectangle and a `Range` measures zeros. No box is kept between reads
([layout invalidation](../../docs/design/layout-invalidation.md)): text properties are not measurement properties, and a
box that shrinks to its text would be a coupling of the rows inside it. The measurer's answers are kept: a document
asks about equal runs at one width once, until it holds 4,096 answers or 4 million characters and starts over.

**A wrapping flex row is collected into lines.** [CSS Flexbox §9.3](https://drafts.csswg.org/css-flexbox/#algo-line-break)
puts items on a line while their hypothetical widths — each one's basis clamped by its min and max widths — and the
`column-gap`s between them fit the row's inner width, so three 32px groups in an 84px line are two on the first line
and one on the second, each at its full width. Each line resolves its lengths on its own, is as tall as its tallest
item, and starts below the one before (above it under `wrap-reverse`, which also puts each line's cross-start edge at
its bottom); a stretched item is as tall as its line and `center` or `flex-end` aligns inside it. `row-gap` and
`align-content` are not modelled: lines touch. **Where the lines break depends on the row's width**, as the height an
`aspect-ratio` gives a box depends on that box's, and a change
outside its subtree — a sibling's basis, an ancestor's sibling hidden — can move the width without invalidating it. So a
wrapping row of two or more items, and a box with an `aspect-ratio` and an `auto` height (one without any width yet
included), is noted when its rows are counted (`SizeMeasurements.NoteWidthDependent`) with its
couplings (`SizeQuery.WidthCouplings`), every place above it through which content outside its subtree reaches its
width: each flex row that is the parent of an inclusive ancestor, whose items share its width by their hypothetical
widths — which follow from an item's own style, and from its items when it is a row itself — each grid that is such
a parent, which places its children by their own styles, and each absolutely positioned inclusive ancestor, which can
shrink to fit everything inside it. Everything else above the row holds its width from its own style and its parent's
or its containing block's width, which only an invalidation of its subtree changes. An invalidation drops the row's count, and the counts up to
the coupling, only when it reaches a coupling: a change to the container's child list, to the own style of its child on
the way down, inside that child when the child is a row in a flex row, or anywhere inside an absolutely positioned
box. Kept rows are indexed by the containers they are coupled through, and an invalidation looks up only the changed
element and its ancestors, deciding at each container once for all its rows: a change that reaches none touches no
row. A change that reaches a flex row through one of its items drops nothing yet: the next query checks that item
once (`SizeQuery.VerifyPendingCouplings`) against what the container's lines were laid out from — first its layout
state, the matched rules that declare a property layout reads and its inline style, each by block, stamp, and the
specificity, scope proximity and encapsulation depth it matched with (`NativeCssQuery.LayoutSourcesOf`), together with
the matched rules that declare a custom property when its layout values substitute a `var()` (`CustomSourcesOf`;
inherited ones come from the container or above) and whether it has content, which unchanged leave its size where it
was; else its size, computed again — and drops the counts coupled through the container only if it moved. A class no rule reads on a
shell's sidebar costs the sidebar's layout state, which its own layout builds anyway. A dropped count is kept with the width it followed from — its parent's content width when it sits in a block or
a column, which needs none of its own styles, else its own, an absolutely positioned row's included — for the next count to take back while that width has not
moved; an invalidation of its subtree or of an ancestor discards it as it would any count, and so does dropping the count
of an absolutely positioned box inside it, or of a row inside such a box, whose containing block can be further out and
move while the outer row's width stays. Every other invalidation
leaves it alone: a class toggled outside a Bootstrap `.row` in a block container, or inside the sidebar of a flex app
shell around it, moves none of the page's rows. A document without one notes nothing.

**Grid items are placed in the column tracks auto-placement gives them.** A grid container whose
`grid-template-columns` resolves to used widths (lengths, percentages, math of the two, `fr`, `minmax(<length-percentage>, <flex>)`,
an integer `repeat()`) places its in-flow items as [CSS Grid 2 §8](https://drafts.csswg.org/css-grid-2/#placement)
does (`Layout/GridPlacement`): definite lines and spans from `grid-row`, `grid-column`, `grid-area` and the longhands,
negative lines counted from the end of the explicit grid, then [§8.5](https://drafts.csswg.org/css-grid-2/#auto-placement-algo)'s
sparse row auto-placement. The cascade keeps those shorthands as authored rather than expanding them, so for each
line the winning declarations of the longhand and the shorthands covering it are compared in cascade order
(`NativeCssQuery.CompareWinners`), as the expanded longhands would compete; a winning `initial`, `unset` or `inherit`
competes too. An item is offset by the tracks and `column-gap`s before its area and is as wide as the tracks it
spans and the gaps between them, so a main column auto-placed beside a sidebar spanning `1 / -1` is in the second
track. A grid row shares vertical space as a flex row does: its items start at one y, it is as tall as its tallest
single-row item, an item spanning rows that are together shorter grows the last of them, and the next row starts
below. A stretching item (`stretch`, or `normal` on an item without a preferred aspect ratio; with one,
[css-align-3](https://drafts.csswg.org/css-align-3/#valdef-align-self-normal) makes `normal` behave as `start`) is
as tall as its area; `center` and `end` move it down inside it. An absolutely positioned child keeps rows of its own
below the grid's, at the content box's left edge, until its insets move it. Not modelled: named lines and
`grid-template-areas` (a named position is `auto`), implicit column tracks (a line or span past the explicit grid
is clamped into it), dense packing (placed as sparse), `order`, `justify-*` (an item fills its area's width), row
track sizes and `row-gap`, and text directly inside the container, which is no anonymous grid item: only element
children take cells, so a span after a label's text is in the first column. A grid whose tracks need content to
size (`auto`, `auto-fill`, line names), or whose `grid-auto-flow` is a column, is laid out as a block: its items
stack at its full width.
Placement is style-only and query-owned; the container's row count is retained like any other and dropped with
any change to it or a child. Every question about a container's children reads its `display` once
(`FlexRow.ArrangementOf`).

**Horizontal flex rows partition their containing width.** `Layout/FlexRow` reads the shared native cascade's
computed display, direction, wrapping, basis, min and max widths, growth, shrinkage, `column-gap` and cross-axis
alignment, and resolves each line's lengths as [§9.7](https://drafts.csswg.org/css-flexbox/#resolve-flexible-lengths)
does, freezing the items that hit a min or max width until none is left. A `column-gap` (`gap`) separates adjacent
items and is taken from the space before it is shared ([CSS Box Alignment §8](https://drafts.csswg.org/css-align-3/#gaps)).
A content-sized row — an item with an automatic basis — is as wide as its in-flow items' hypothetical widths side by
side, its gaps and its own padding and border, so a toolbar group whose buttons have a `min-width` and no `width` is as
wide as those minima, and its automatic minimum keeps its items' min-content contributions side by side (the largest
of them when it wraps): a group is never shrunk below its buttons. While a row is sized from its items its width is
indefinite ([§7.2.3](https://drafts.csswg.org/css-flexbox/#flex-basis-property)): an item whose `flex-basis` is a
percentage or `content` counts its `width` there, else its content, as Edge's does; its percentage `width` does not
resolve, and the percentage in its `min-width` or padding is zero, which leaves `calc(50% + 10px)` its 10px
([CSS Sizing 3 §5.2.1](https://drafts.csswg.org/css-sizing-3/#cyclic-percentage-contribution)),
and each resolves against the width the row then gets, where a `content` basis is the item's content whatever its
`width`. An item's `flex-basis`, `width`, `min-width` and `max-width` size its content box under the initial `content-box`, so its
box adds its horizontal padding and border to them ([CSS Box Sizing 3](https://drafts.csswg.org/css-box-sizing-3/#box-sizing)).
Under `border-box` they size the box, which is still no narrower than its padding and border: a `flex: 1` item starts
from its padding, not from zero, and shrinks by its content alone.
The UA sheet makes a button, a select, a button-like input and a table `border-box`, and in quirks mode every input but
an image and a textarea too ([HTML §15.3.10](https://html.spec.whatwg.org/multipage/rendering.html#form-controls)).
Only a scroll container — either axis `hidden`, `scroll` or `auto` — loses its automatic minimum; `overflow: clip` keeps
it. An absolutely positioned child is not a flex item
([§4.1](https://drafts.csswg.org/css-flexbox/#abspos-items)): it takes no share and no gap, starts at the content
box's main-start edge until its insets move it, and does not widen a content-sized row. Without
a text measurer the synthetic intrinsic size of anything else is a row, and a leaf's own padding is not added to it; margins, main-axis
justification and ordering remain unmodeled. A row shares vertical space instead of stacking full-width controls, so
a trailing button no longer owns its parent's centre. DOM rectangles, hit testing, offsets and resize measurements
use the same boxes.

Mouse input uses `PageLayout.ReadPoint` over the same `SizeQuery.Place` rectangles instead of
constructing every document box. It visits intersecting vertical branches in reverse tree order;
horizontal bounds never prune a subtree because nonshrinking flex children can overflow. A branch not yet measured is
pruned when counting its rows proves it ends above the point, except a box taller than its rows: an absolutely
positioned one, one sized by its parent, one with an aspect ratio, a grid item stretched to its area, and one with a
height of its own or inside it.
The query clamps scroll by the same document extent and is read before the first listener only.
Each mouse phase and the native click's initial target guard start a current read, so focus, press,
CSSOM and handler mutations keep their normal invalidation. Full layout remains the reference for
DOM/protocol box enumeration. This changes neither the rendered set nor pointer/event dispatch.

The native cascade indexes candidate rules by required subject ID, class or type while retaining rule
order, and a rule with none of those by an attribute its subject requires, looked up for every attribute of the
element whatever its case or namespace. Unkeyed rules remain candidates for every element. The native selector matcher still checks
attributes, ancestors and pseudo-class state for each candidate; the index is only a filter.
Native text-valued queries supply inheritance and custom-property resolution with the same work guards.

**CSSOM resolved values use these same synthetic sizes.** Browser's `ResolvedStyle` adapts the
layout-free native computed query on demand ([CSSOM §9](https://drafts.csswg.org/cssom/#resolved-values)).
For a connected current-document HTML box to which width/height apply, every declaration reads the
same `SizeQuery` dimensions as rectangles: an ordinary leaf can answer `1280px`/`16px` even when its
authored dimensions are `40px`/`12px`. Horizontal flex still consumes its own computed width/basis.
Inline boxes, `display:none`/`contents`, and missing boxes retain computed dimensions, `auto` included.
`SizeQuery.IsInline` decides which box is inline, for these, the percentage edges below and `clientLeft` alike:
replaced elements, form controls, `meter` and `progress` are not, and use synthetic boxes, without intrinsic
image or font measurements. Width queries do not measure height or place boxes; height queries request
width only if the existing flex algorithm needs it. Authored inline and rule declarations stay unchanged.

**A percentage margin or padding resolves to pixels where the element has a box**, on all four sides of the
containing block's width that layout takes its padding of (`SizeQuery.ContainingWidth`), and so do the two
shorthands. Padding clamps to zero; margins may be negative. An `auto` margin resolves to zero: margins move no box
here, so a centred block stays at its parent's left edge, where a browser answers half the space beside it. Absolute
lengths request no sizes. An inline element, `display: contents`, an SVG shape and anything not rendered have no
sides of their own and keep the computed value, as in Chromium; so does a pseudo-element, which has no box here.

[CSS Sizing 3 §3.1](https://drafts.csswg.org/css-sizing-3/#min-width) auto minima resolve to zero for
ordinary represented CSS2 boxes with the initial auto aspect ratio, and for elements with no box.
Flex/grid automatic minima remain named dependencies. An aspect-ratio candidate (including an `all` reset) in the existing matched
raw declaration index is a demand-only `V2:aspect-ratio` dependency until that property's producer exists;
there is no second selector scan and no unconditional pending-property read. Min/max percentages and
math stay computed. Native DOM, CSSOM, selector semantics, active browsing-context association/media
and layout witnesses are checked around used-value measurement and serialization; canceled or reentrant stale reads do not
publish a value. Active child documents share the principal runtime for computed reads; unavailable
child geometry never borrows the principal document's boxes. This is an explicit finite headless policy,
not full CSS layout.

**One rectangle uses the same placement as a complete layout.** `SizeQuery.Place` computes ancestor
positions and preceding sibling extents on demand; a complete layout asks it for every element with a box.
`PageLayout.ClientBoxOf` places the requested box first. Its bottom is a lower bound on document height,
so a box covering the current viewport bottom proves the scroll offset remains valid. Otherwise it
counts enough rows to establish the same scroll clamp, reusing rows measured for placement. A zero
offset is already clamped and needs no document-height walk. Partial counts never enter the exact-size cache. Placement measures
ancestor heights only when flex alignment needs them, then requests the chosen rectangle. It does not
position unrelated descendants. A page with fully tracked writers can retain these results until invalidation.

Mouse offsets use that same single-element placement before the first listener can run, after dispatch
has assigned the target. Only the numeric offsets survive the listener. A dispatch without listeners
does no placement, and the first hit-tested input event uses its already measured offsets. Each later
event or script redispatch takes a new measurement because an earlier callback may have changed the DOM.

**`PageLayout` retains measurements under its own mutation revision.** Generated mutators and manual/native
writes suspend reuse on entry and clear it again on exit, so callbacks and failed mutations cannot expose
stale boxes. Media, URL, focus and pointer-press state are independent inputs; scrolling projects current
document-space measurements without rebuilding their cascade. Parsing, native resource attachment, imports,
host customization and unclassified internal callbacks retain query-local behavior. No layout mutation
observer is installed. See [the invalidation contract](../../docs/design/layout-invalidation.md) for the
coverage and fallbacks. `CssCascade.Traversal` shares the style collection and raw parent cascades: calling
`CssCascade.Of` separately for every element rematches every ancestor, which made a nested admin form
expensive at every step of Playwright's actionability checks. Visibility and flex measurements filter the active rule collection to the properties they consume,
including shorthand values and their custom-property dependencies. Native queries own selector matching,
specificity, inheritance and text-value computation. Cached work must retain document, DOM, CSSOM,
selector-state and media witnesses; a mutation or failed witness prevents reuse.
Individual style queries and traversal reads use the native renderless text cascade. Browser interprets
only the values required by its finite geometry policy; it does not restore a typed typography grammar.
Same-turn CSSOM writes, `classList`, control state and media changes invalidate retained layout work
before the next read.

`checkVisibility` is a read, not a layout mutation. `scrollIntoView` changes only the virtual scroll
projection and queues the existing scroll event; it does not discard unchanged document-space boxes.
Their option getters may still execute script, whose actual mutations invalidate the next read.
Scroll alignment measures the target and establishes only enough document height to prove its clamp.
It does not construct unrelated hit-test boxes; actual pointer hit testing still uses the complete
current layout. `offsetTop` and `offsetLeft` place the element and its offset parent — the nearest positioned
ancestor, the table cell or table around a static element, or the body — through the shared size query, without constructing unrelated hit-test boxes. None of these shortcuts bypasses
native input, activation or pointer-target validation.

**A left or right border is inside the box and outside what script measures from.** It is as wide as a browser draws it
(`FlatLayout.BorderWidth`: whole pixels, `medium` when only its style is given). `clientLeft` reports it, `clientWidth`
and `scrollWidth` leave both borders out, and `offsetLeft` starts at the offset parent's padding edge — at the document's
edge within the body — without the translation of a positioned box. Popper adds and subtracts these with rectangles, so
they change together. A mouse event's `offsetX` starts at its target's padding edge too, which the hit test reads with
the box (`HitBox`) before a listener can move it. A top border takes no row: `clientTop` is zero.

**Native measurement data can outlive a query, not its witnesses.** The first eligible geometry read
demand-installs a synchronous native dirty sink; parsing alone installs nothing and creates no layout
observer records. Typed attribute, character, child-list and text-control-state transitions accumulate at most 64 dirty
entries. Unknown writes and overflow discard all retained measurements. Detached attribute values have
no element dependency. The next geometry read processes dirty subtrees under its current budget/token,
following both cached children and current links to evict removed/moved nodes, and invalidating ancestor
row totals. Ordinary ancestor selectors and inherited values propagate down the changed subtree.
For a proven-local child-list edit, only membership, the changed subtree and ancestor totals are
invalidated; existing siblings keep their rendered flags and exact rows. Detached fragment operations
still evict changed subtrees without invalidating unrelated document measurements.

The immutable rule plan classifies the selector dependencies of the rules that can change a measurement:
those declaring a property the flat layout reads, or a custom property its `var()` may substitute. Other
rules restyle without moving a box. Sibling, positional, `:has` and `:empty` dependencies fall back
globally for structural/text changes. An attribute change reaches as far as the positions its name holds:
the changed subtree for a name the subject or an ancestor compound tests; the following siblings' subtrees
too for a name left of a sibling combinator; the changed element's ancestors that carry the anchor's own
key, and their subtrees, for a name inside a descendant- or child-relative `:has()`; everything for a name
inside another `:has()` or a positional pseudo-class's `of` argument. Semantic state has conservative
global fallbacks for every attribute but `class`, `style`, `aria-*` and `data-*`, which no HTML state
reads, and unrecognized programs always fall back. A style-only write cannot change a relational selector
that never observes the style attribute, but still invalidates the target subtree's geometry. Native text-control edits invalidate their subtree, with global fallback
for semantic selectors; moving a focused descendant also invalidates `:focus-within` dependencies.
Focus, Browser-owned semantic revisions, CSSOM, media, sheet membership/order, URL and
document changes retain independent global invalidation. `:popover-open` has a witness of its own, the native
`HtmlPopoverState.Revision` every show and hide advances (the removing steps' too): the UA sheet names it in every
document, so folding it into the control revision would retire every page's boxes on any control-state change.
Custom engine configuration and arbitrary
native callbacks remain unretained.

Native text editing brackets the atomic value/caret commit, not the completed `beforeinput`/`input`
listener dispatch. Reentrant reads during a native write stay fresh; listeners after the commit can
reuse proven-unaffected measurements. Event order, trust and cancellation are unchanged.

Only child snapshots, rendered flags, whether a height is authored inside an element, and exact row counts, used and
intrinsic, cross query boundaries, a count that follows from a width among them
until an invalidation reaches one of its couplings, and after one only while the width it followed from is unchanged. Widths, stretched heights, sizes, flex lines and placement remain query-owned: flex
siblings and following-sibling positions are recomputed. Every new query has a fresh cascade, verification callback and budget/token; the retained
data contains none of those. This is dependency-aware reuse of the flat model, not incremental CSS or
pixel layout.

**The scroll is virtual, and it is the only state.** `Layout/PageLayout` holds a `scrollY` clamped to the
document, and every viewport-relative answer subtracts it; `scrollX` stays zero because horizontal overflow
has no scroll range in this model. `window.scrollTo`/`scrollBy`/`scroll`, `element.scrollIntoView`,
`DOM.scrollIntoViewIfNeeded` and a wheel event all set it, and `window.scrollY`, `pageYOffset` and
`document.scrollingElement.scrollTop` read it. That is what lets a client whose click path insists on "scroll
it into view, then check the box is inside the viewport" — Playwright's does — succeed on a long page. A
change queues one `scroll` at the document per turn, on the engine's own queue.

**Only the scrolling element scrolls**: `scrollTop` on `document.scrollingElement` is the page's offset and
writing it moves the page; on anything else it reads zero and a write is ignored. `scrollIntoView` aligns
the **whole bounding box**, not only its first row: exposing only that row can leave every actionable
descendant outside the viewport. `nearest` leaves a box spanning both viewport edges in place.

**The DOM-side members are declared in `tools/dom-bindings/contract.json`**, with their bodies in `Layout/LayoutMembers`
— `getBoundingClientRect`, `getClientRects`, the `client*`/`scroll*` metrics, `scrollIntoView`, `HTMLElement`'s
`offset*` family, `document.elementFromPoint`/`elementsFromPoint`/`scrollingElement`. **Never hand-edit a
`.g.cs`**; regenerate with `JINT_DOM_BINDINGS=update`. A rectangle is a real `DOMRect` from
`Geometry/GeometryRealm` (an observer entry's is a `DOMRectReadOnly`, as their IDL declares), and
`IntersectionObserver` and `ResizeObserver` entries carry real numbers through the same factory. `Range.getBoundingClientRect`
stays zeros: this model gives an *element* a row, and a range is a pair of positions inside text nothing here
measures.
