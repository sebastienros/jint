---
title: "Text measuring"
description: "Give text a width, with the fonts of your process."
---
`Jint.Browser` has no fonts, so text is one row high and a box around it is as wide as its parent. If you draw what a page describes, or its scripts place things beside their text, set a `TextMeasurer`:

<!-- snippet: browser-text-measurer -->
```csharp
await using var browser = new Browser(new BrowserOptions
{
    TextMeasurer = new FixedWidthMeasurer(),
});
var page = await browser.NewPageAsync();
await page.SetContentAsync("<a href='/' id=home>Home</a>");

Console.WriteLine((await page.BoundingBoxAsync("#home"))?.Width); // 38.4
```
<!-- endSnippet -->

Links, labels, flex items and popups are then as wide as their text. Heights stay rows of 16 pixels, nothing is placed inside a line, and `measureText` of a canvas keeps its estimate.

## Write a measurer

This one gives each character the same width. Yours asks a font library:

<!-- snippet: browser-text-measurer-class -->
```csharp
public sealed class FixedWidthMeasurer : TextMeasurer
{
    public override TextSize Measure(ReadOnlySpan<TextRun> runs, double availableWidth)
    {
        double widest = 0, line = 0, word = 0, space = 0, lineHeight = 0;
        var lines = 1;
        foreach (var run in runs)
        {
            var advance = run.Style.FontSize * 0.6;
            lineHeight = Math.Max(lineHeight, run.Style.FontSize * 1.2);
            foreach (var character in run.Text)
            {
                if (character is ' ' or '\t' or '\r' or '\n')
                {
                    EndWord();
                    space = advance;
                }
                else
                {
                    word += advance;
                }
            }
        }

        EndWord();
        return new TextSize(widest, lines * lineHeight);

        void EndWord()
        {
            if (word == 0) return;
            if (line > 0 && line + space + word > availableWidth)
            {
                lines++;
                line = 0;
            }

            line += (line > 0 ? space : 0) + word;
            widest = Math.Max(widest, line);
            word = 0;
        }
    }
}
```
<!-- endSnippet -->

`Measure` gets one paragraph: a run for each text node, with the style of the element that holds it. It returns the width of the widest line and the height of all lines, in CSS pixels.

| `availableWidth` | Break lines |
| --- | --- |
| A number | Where the text passes it. A word that is longer stays whole |
| `double.PositiveInfinity` | Only where the text forces it |
| `0` | Wherever a line can break |

The text is as the document has it. White space, `text-transform` and the rest of the style are yours to apply.

## Read a style

Each value is what `getComputedStyle` answers for the element.

| Property | Value |
| --- | --- |
| `FontFamily` | The list as written: `Arial, "Helvetica Neue", sans-serif` |
| `FontSize` | CSS pixels |
| `FontWeight` | A number from 1 to 1000 |
| `FontStyle` | `normal`, `italic` or `oblique`, which can have an angle |
| `LineHeight` | `normal`, a multiple of the font size, or pixels: `24px` |
| `LetterSpacing` | `normal` or pixels |
| `WordSpacing` | Pixels or a percentage |
| `WhiteSpace` | `normal`, `nowrap`, `pre`, `pre-wrap`, `pre-line` or `break-spaces`. Rarely a combination that has no name: `break-spaces nowrap` |
| `TextTransform` | `none`, or the keywords as written |
| `Direction` | `ltr` or `rtl` |

A page can write a value that is not resolved, such as `calc(1px + 2%)`. Use the default of the property for a value you cannot read, and do not throw. The defaults are those of `new TextStyle()`.

## Rules

- **Expect several threads.** Each page calls the measurer on its own thread. `AsyncLocal` values of your code are not there.
- **Do not call the page you measure for**, and do not close its context or browser: the page waits for `Measure`. Such a call fails with an `InvalidOperationException`. A wait for another thread that makes one never returns.
- **Give the same answer each time.** A document keeps the answers. A font that the page loads is not passed on.
- **Limit your own work.** The text comes from the page, and `MaxTaskDuration` cannot interrupt `Measure`.

## When it fails

An exception, or a size that is negative or not finite, becomes an `InvalidOperationException` that names your measurer. The original is its `InnerException`. Scripts cannot catch it.

| Who read the size | What you see |
| --- | --- |
| `EvaluateAsync`, or a `Page` member such as `ClickAsync` | The call throws |
| A script, timer or listener of the page, or a `ResizeObserver` | An entry in `Page.Errors`. The page goes on |
| A DevTools command | An error reply |
