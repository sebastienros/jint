# Text measuring hook for Jint.Browser

Tracking: [discussion #4385](https://github.com/sebastienros/jint/discussions/4385).

Through `BrowserOptions.TextMeasurer` the host says how big a piece of text is when it is wrapped at a width.
Jint.Browser uses the answer to size boxes. `FlatLayout` still owns the boxes, hit testing and the layout model.

A browser without a measurer keeps every box it has today.

The hook comes in two parts: widths, merged as #5301, then heights. The second is reviewed against this page.

## Who builds what

| Change | Who | When |
| --- | --- | --- |
| Fonts in the cascade | Maintainers | Merged, #5219 |
| Invalid declarations of the text and font properties a measurer reads are dropped | Maintainers | Merged, #5298 |
| `getComputedStyle` answers the computed width and height of an inline box | Maintainers | Merged, #5299 |
| A step at the end of a turn that throws no longer stops the page from answering | Maintainers | Merged, #5300 |
| The hook, and widths | Contributor | Merged, #5301 |
| `white-space` is expanded into `white-space-collapse` and `text-wrap-mode`, and follows from them | Maintainers | Merged, #5314 |
| Heights | Contributor | Next |
| A call back into `Page` from a measurer fails with a named exception | Maintainers | In review, #5327 |
| A definite `height` on ordinary blocks: its own change, not part of the hook | Maintainers | Independent |
| Table rows; measurements kept between reads; canvas and SVG text | Agreed separately | Later |

## The public API

```csharp
namespace Jint.Browser;

public abstract class TextMeasurer
{
    protected TextMeasurer() { }

    /// The size of the runs, laid out as one paragraph wrapped at availableWidth.
    public abstract TextSize Measure(ReadOnlySpan<TextRun> runs, double availableWidth);
}

public readonly record struct TextRun(string Text, TextStyle Style);

public readonly record struct TextSize(double Width, double Height);

public sealed record TextStyle
{
    public string FontFamily { get; init; } = "serif";
    public double FontSize { get; init; } = 16;         // the computed font-size, in CSS pixels
    public string FontWeight { get; init; } = "400";
    public string FontStyle { get; init; } = "normal";
    public string LineHeight { get; init; } = "normal";
    public string LetterSpacing { get; init; } = "normal";
    public string WordSpacing { get; init; } = "0px";
    public string WhiteSpace { get; init; } = "normal";
    public string TextTransform { get; init; } = "none";
    public string Direction { get; init; } = "ltr";
}

public sealed class BrowserOptions
{
    public TextMeasurer? TextMeasurer { get; set; }     // null by default
}
```

Each public type and the option has XML documentation, in the style of [`docs/xml-doc-style.md`](../xml-doc-style.md).
The API baseline is `Jint.Tests.Browser/Verify/PublicApiTest.verified.txt`.

### Notes on the API

- **Runs.** A paragraph with a link or a bold word is one piece of text in several styles. So the hook gets runs: each
  is a string with the style of the element that holds it. Plain text is one run.
- **`availableWidth`** is the width to wrap at. `double.PositiveInfinity` asks for the max-content size (only forced
  breaks). `0` asks for the min-content size (a break at every opportunity). CSS Sizing 3 defines the two this way. A
  line that cannot break may be wider than the width.
- **The result.** `Width` is the widest line and `Height` the height of all lines, in CSS pixels. Ascent and descent are
  not needed: the flat model aligns nothing on a baseline.
- **`TextStyle`** holds values and no node, because the public API hands out no DOM node. It is immutable and compares
  by value, so a host can use it as a cache key and build one in its own tests. Another property later is a property, a
  default and a test.
- **An abstract class**, as `StoragePartitionProvider` is, so that a member can be added later without breaking a host.
  The metrics of one line, which canvas `measureText` needs, would be such a member.

### What each `TextStyle` value can hold

Each string is what `getComputedStyle(element)` answers for that property, from the same code. A host parses these
strings, so the table says what each can hold. `TextStyleTests` pins every row against `getComputedStyle`.

| Property | What the measurer gets |
| --- | --- |
| `FontFamily` | The family list as written: `Arial, "Helvetica Neue", sans-serif` |
| `FontSize` | CSS pixels, never negative. `em`, `%`, `rem` and the keywords are resolved |
| `FontWeight` | A number from 1 to 1000, as text. `bold` and `bolder` are resolved |
| `FontStyle` | `normal`, `italic`, or `oblique` with an optional angle, written as the page wrote it: `oblique 14deg` |
| `LineHeight` | `normal`, a number (a multiple of `FontSize`), or a length in `px` |
| `LetterSpacing` | `normal`, or a length in `px` |
| `WordSpacing` | A length in `px`, or a percentage |
| `WhiteSpace` | `normal`, `nowrap`, `pre`, `pre-wrap`, `pre-line` or `break-spaces`; for a combination without a name the two longhands, such as `break-spaces nowrap` |
| `TextTransform` | `none`, or the keywords as written |
| `Direction` | `ltr` or `rtl` |

The table needs the grammar check of #5298 (`CssLayoutValues.Checks`), which covers `font-weight`, `font-style`,
`letter-spacing`, `word-spacing` and `text-transform`. Without it, `letter-spacing: banana` reaches the host as text.

**A value the measurer cannot read is the default.** The cascade does not fold every math function: a weight of
`sqrt(160000)` or a spacing of `calc(1px + 2%)` reaches the measurer as written. A measurer treats such a value as the
default of its property, and must not throw for it.

## The contract

### What a measurer must do

- **Thread.** It is called on a page's own thread, synchronously, while something reads geometry: a script, a `Page`
  call, a protocol command, or a `ResizeObserver` at the end of a task. Each page has a thread, so one measurer is
  called from several threads at once.
- **No ambient state.** A page's thread starts without the host's execution context, so `AsyncLocal` values are not
  there.
- **No way back in.** It must not call the `Page` it measures for, nor close its context or browser: the page waits for
  the measurer. Such a call fails with an `InvalidOperationException` (#5327). One made on another thread is not noticed,
  and waiting for it never ends.
- **Pure, with a fixed set of fonts.** The same arguments give the same size for as long as the browser lives. Jint
  caches answers. A font that the page loads is not passed to the measurer.
- **Bounded by the host.** Jint cannot interrupt the call, and not every call runs inside a task's `MaxTaskDuration`.
  The text comes from the page, so the measurer must bound its own work.

### What Jint does around a call

- **The measurer is read once per document.** `PageLayout` takes it when the document's engine is built, as
  `BrowserOptions` documents for every option. Answers are cached, so one document never sees two measurers.
- **The deadline is checked before and after each call**, directly (`Engine.Constraints.Check()`, as the canvas does).
  The query's own checkpoint does a full check only on every 256th call, so it is not enough.
- **A bad size is refused.** A size that is negative or not finite fails with an `InvalidOperationException` instead of
  being laid out. A very large one is clamped: a width to the longest length the layout reads ($2^{25}$px,
  `ResolvedLengths`), and a height to the rows that `DefiniteRows` allows an `aspect-ratio`.
- **Every exception from `Measure` is wrapped** in an `InvalidOperationException` that names the measurer's type, with
  the original as its inner exception. It is never swallowed. Without the wrapper, script could catch an
  `ArgumentException` or a `NotSupportedException` (`DomFailures.Guard`), and a `TimeoutException` would be recorded as
  the page's budget running out.

### What a failing measurer does

One test pins each row.

| The geometry is read by | The host sees |
| --- | --- |
| Script, through `EvaluateAsync` | The task faults. Script cannot catch it |
| Script in a task of the page: an inline script, a timer, a listener | An entry in `Page.Errors`. The page goes on |
| A `Page` member, such as a click | The task faults |
| A protocol command | An error reply, `-32000`, with the message |
| The `ResizeObserver` check at the end of a turn | An entry in `Page.Errors`, each turn |
| A `ResizeObserver` delivery, which is a task of its own | An entry in `Page.Errors`. That delivery is lost |

> [!NOTE]
> The page keeps answering after a step of a turn has thrown: #5300 gives each step its own guard. So a measurer that
> fails in the observer check costs its entry in `Page.Errors` and nothing else. The hook's observer test asserts that a
> wait still ends in time. `Page.Errors` keeps the newest `BrowserOptions.MaxRecordedEvents` entries, so a measurer that
> fails on every turn pushes older errors out.

## One seam between the layout and the host

`FlatLayout.SizeQuery` collects a box's text (`Layout/FlatLayout.Text.cs`) and asks `Layout/PageText.cs` for the size of
each segment at a width. `PageText` is kept by `PageLayout`, one for each document. It calls the host, checks what comes
back and keeps the answers. Nothing else in the package calls `Measure`.

```mermaid
flowchart LR
  R["A geometry read:<br/>script, Page, protocol, observer"] --> Q["SizeQuery<br/>in FlatLayout"]
  Q -->|"a box sized from its content,<br/>or the rows of a box"| C["The box's inline content:<br/>segments of runs"]
  C --> K{"Answer kept for<br/>these runs and width?"}
  K -->|yes| S["TextSize"]
  K -->|no| M["TextMeasurer.Measure<br/>host code"]
  M --> V["Checked: finite, not negative;<br/>deadline; exception wrapped"]
  V --> S
  S --> Q
```

**Every size query must reach this class.** Queries are created in two places: `PageLayout` (`CreateUnretainedSizes`,
`CreateSizes`) and `NativeCssReadContext.MeasureSizes`, which `getComputedStyle` reads through. A measurer handed to
only one of them makes `getComputedStyle(box).width` and `box.getBoundingClientRect().width` disagree for a shrunk
inline-block. So both hand the query the `PageText` of the page. A test compares the two reads.

**Without a measurer the field is null.** Each entry point tests it first: no style read, no walk over text.

## A box's inline content

One function walks a box's child nodes in tree order, through `display: contents` children and into inline boxes. It
answers both what is measured and whether the box may shrink.

| It meets | It does |
| --- | --- |
| A text node | Adds a run: the text as it is in the DOM, and the `TextStyle` of the element that holds it |
| `<br>`, or a block-level child box in flow | Ends the segment. Segments are measured one by one |
| An inline box (`display: inline`, not replaced) | Goes into it |
| An inline-block, an inline flex or grid box, a replaced element, a form control | Skips it, and notes that the box holds more than text |
| An absolutely positioned box, an element without a box | Skips it |

- **White space.** The host applies `white-space`. Jint only drops a run of nothing but spaces, tabs and line breaks
  when it is at the start or the end of its segment and its `white-space` collapses them. Inside a segment it stays.
  Dropping it there would join `<a>Home</a> <a>About</a>` into one word that cannot wrap.
- **A segment without runs is no segment.** A box without a segment holds no text.
- **A replaced element or a form control has no inline content.** The text in a `<textarea>` is its value.

The specifications behind the walk:

- A block-level box between text puts the text before and after it in separate anonymous blocks
  ([CSS 2 §9.2.1.1](https://www.w3.org/TR/CSS2/visuren.html#anonymous-block-level)).
- Collapsible white space at the start and at the end of a line is removed
  ([CSS Text 3 §4.1.2](https://drafts.csswg.org/css-text-3/#white-space-phase-2)).
- Each run of text directly inside a flex container is an anonymous flex item
  ([Flexbox §4](https://drafts.csswg.org/css-flexbox/#flex-items)).

The three answers are:

- **max-content width:** the widest segment, measured at $+\infty$;
- **min-content width:** the widest segment, measured at $0$;
- **height at a width:** the sum of the segments' heights.

## Widths

This part is merged: `Layout/FlatLayout.Text.cs` and `Layout/PageText.cs`.

Only a box that **holds text, and nothing but text and inline boxes**, shrinks to fit. A box without text keeps its
width. Otherwise `<button><i class="icon"></i></button>` would be zero wide, and no click could hit it.

| Rule | Where in `FlatLayout.SizeQuery` | Change |
| --- | --- | --- |
| Text counts where a box is sized from its content | `PreferredContentWidth` | The widest of the children and the box's text, in place of one row |
| A flex item with an automatic basis | `ContentBasis`, `MinContent` | An item that is no row: its content width, with its padding and border, as a row item has today |
| Bare text in a flex row | `ContentBasisCore`, `MinContentCore` | Each segment counts as one more item. `CreateLines` is untouched, so no item moves (Flexbox §4) |
| An inline-block with an auto width | `BlockWidth` | Starts from its fit width, then `min-width` and `max-width` as today |
| An inline box | `WidthOf`, where it falls back to the parent's width | Its fit width |
| An `inline-flex` row with an auto width | `BlockWidth` | As wide as its items and its text, no wider than its container |

The fit width is the shrink-to-fit width of [CSS 2 §10.3.5](https://www.w3.org/TR/CSS2/visudet.html#float-width), which
§10.3.9 gives an inline-block with an auto width. It is worked out on the content box, and the box adds its own padding
and border:

$$
\text{fit} = \min(\max(\text{min-content},\ \text{available}),\ \text{max-content})
$$

`available` is the content width of the box's parent, less the box's own padding and border. CSS gives an inline box
no `width` (§10.3.1); in the flat model its box is as wide as its content, by the same formula.

- **Every other box keeps today's width.** That includes an inline box with a block-level child, such as a custom
  element around an app (CSS 2 §9.2.1.1), a box with an image or a form control inside, those elements themselves, and
  SVG elements.
- **The max-content and min-content walks are one function**, with the size asked for as a parameter, not two copies.
- **Text properties are not added to `NativeCssQuery.LayoutProperties`.** They are read from the element's full style.
  That list decides which rules can move a kept measurement, and with a measurer nothing is kept. Adding seven
  properties to it would make more rules count as layout rules on every page, also without a measurer.
- **`PageLayout` keeps no measurements between reads while a measurer is set.** `CanReuse`, `CaptureBoxSnapshot` and
  `IsBoxSnapshotCurrent` answer as they do for `ConfigureEngine`, through one shared test.
- **`TryGetCollectionVersion` stays as it is.** It is about DOM collections.

## Heights

This is the next pull request.

Text rows apply to a box in normal flow. A flex row, a column and a grid keep their one own row.

$$
\text{rows} = \max(\text{text rows},\ 1 + \text{rows of inline children}) + \text{rows of block children}
$$

- **An inline child** is a child box in flow whose `display` is `inline`, `inline-block`, `inline-flex` or
  `inline-grid`. Every other child box is a block child.
- **Text rows** are the box's text height at its content width plus 1/64px, rounded up to 16px rows. The 1/64px is the
  tolerance of `FlexRow.Lines`: padding added and taken away again can land just under the measured width and add a
  line.
- **Three places count rows** and share one helper for this formula: `CountRows`, `ContentRows` and `HeightUpTo`. The
  floor of `DefiniteRows` is applied after it, as today.
- **Children are placed as today**, from the box's second row. The rows that text adds are at the bottom of the box, so
  every box still nests in its parent. The hit test relies on that.

Without text the formula gives today's count.

## Cost and the kept answers

- **Kept per page**, by the runs (text and style) and the width. Bounded to 4,096 entries and 4 million characters, and
  emptied when full. Released with the document.
- **Kept per query:** the collected content and the `TextStyle` of each element. Resolving an inherited value walks the
  ancestors on every read, so it is done once per element.
- **A number is required.** Every read is a new query while a measurer is set, so a box far down a long document
  measures the text above it on each read. The heights pull request adds a row to `BrowserLayoutBenchmark` for a long
  article, with a measurer.
- **The rows without a measurer must not move.** The maintainers run the paired comparison of them.

## Tests

The tests go in `Jint.Tests.Browser/Layout/`, with a measurer that needs no font. Each character is half its font size
wide, and a line is `LineHeight` high. It breaks at spaces and collapses white space. It counts its calls, and it can be
told to throw or to answer a bad size. It is also the example the docs page shows.

### The hook and widths

- Each row of the [inline content table](#a-boxs-inline-content) and of the [widths table](#widths).
- Each box that must keep its width: one with a block child, an image or an input inside, and one without text.
- A click on the centre of a shrunk box hits that box.
- A text change and a font change, each followed by a read in the same turn.
- Without a measurer: a span is as wide as its container, and the text class is never created.
- For a shrunk inline-block, `getComputedStyle(box).width` equals the width of its box.
- Each row of the [failure table](#what-a-failing-measurer-does).
- A size that is negative, `NaN` or infinite.
- A second read that asks the host nothing.

### Heights

- A wrapped paragraph: its box, the hit test and `scrollIntoView` agree, and so do the document height and the scroll
  clamp.
- A paragraph with links has the rows the formula gives.
- A flex row with text keeps its one row.

## Docs the pull requests update

- `docs/_content/packages/jint-browser/`: a page for hosts, with the contract and the example measurer, and a line in
  `limitations.md`.
- [`Layout/box-model.md`](../../Jint.Browser/Layout/box-model.md) and
  [`Dom/divergences.md`](../../Jint.Browser/Dom/divergences.md).
- The list of fallbacks in [the layout invalidation contract](layout-invalidation.md): a set measurer is one.
- **No file in `docs/_data/changes/`.** That list is for applications on 4.x, and 4.x has no `Jint.Browser`.

## What this does not give

Scripts see boxes closer to the ones the host draws, not equal to them.

- **No inline flow.** A span is as wide as its text, but it sits in a row of its own at its container's left edge, not
  inside a line. `getClientRects()` stays one rectangle, and a `Range` still measures zeros.
- **Heights stay rows of 16px.** Three lines of 24px take five rows. There are no margins and no vertical padding.
- **An ordinary block ignores an authored `height`.** A chart container with `height: 400px` reports its rows, unless
  it is a flex column or absolutely positioned. A definite `height` comes as its own change, not with the hook.
- **A short line with many inline children is too tall.** `<p>By <a>Ann</a> in <a>News</a></p>` takes three rows: one
  for the paragraph and one for each link.
- **Canvas and SVG text keep their estimates.** `measureText` assumes half an em per character, and
  `getComputedTextLength` answers zero.
- **`dir="auto"` computes no direction.**

## What may come later, without breaking a host

| Later need | How it arrives |
| --- | --- |
| Another input: language, `overflow-wrap`, `word-break` | A `TextStyle` property with a default. The cascade must compute it first: these three are known by name only today |
| Line metrics, for canvas `measureText` and SVG text | A virtual member on `TextMeasurer` with a default |
| A baseline or a line count in the answer | An init property on `TextSize` |
| The block's own line height, `text-indent` | A virtual overload that takes the paragraph and calls `Measure` by default |
| A measurer per context | `BrowserContextOptions.TextMeasurer`, resolved once as the viewport is |
| Measurements kept between reads | Text properties count as layout properties only while a measurer is set; shrink-to-fit boxes become width couplings |

## Before you start

Read [`Jint.Browser/AGENTS.md`](../../Jint.Browser/AGENTS.md), [`Runtime/AGENTS.md`](../../Jint.Browser/Runtime/AGENTS.md),
[`Styling/AGENTS.md`](../../Jint.Browser/Styling/AGENTS.md) and
[`Layout/box-model.md`](../../Jint.Browser/Layout/box-model.md). They hold the rules for this code.

The rule that matters most here: **compute no box outside `FlatLayout`**.

Name the specification section each rule implements, as the existing ones do.
