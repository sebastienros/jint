---
title: "Jint.HtmlParser"
description: "Parse, change and write HTML, XML, SVG and CSS syntax in .NET, without running scripts."
---
The package has a mutable DOM, XPath 1.0, mutation subscriptions, live ranges and HTML/XML serialization. It targets
.NET 10 and .NET 11 and does not depend on the Jint JavaScript engine.

Parsing is inert: it does not execute scripts, fetch resources, load CSS imports or resolve external XML
entities. Use [Jint.Browser](../jint-browser/index.md) when you need JavaScript, navigation or a page event loop.
The standalone parser does not compute styles or render a page.

## Install

Follow [Using Jint 5 Preview Packages](../../guide/preview-packages.md) to register the development feed:

```bash
dotnet add package Jint.HtmlParser --prerelease
```

:::caution[Experimental API]
Signatures, behavior and value-type layouts can change between prereleases, so pin the version. The package stays a
prerelease when Jint 5 is released, with a version such as `5.0.0-experimental-0`. The
[acceptance tracker](https://github.com/sebastienros/jint/blob/main/docs/design/html-parser-completeness.md) shows what is open.
:::

## Parse your first document

The main APIs and native tree types are in `Jint.HtmlParser`. Add `using Jint.HtmlParser;`:

<!-- snippet: parser-first-document -->
```csharp
var document = MarkupParser.ParseHtml("<main><p>Hello</p></main>");
var body = document.DocumentElement!.LastChild!;
Console.WriteLine(MarkupSerializer.ToHtml(body.FirstChild!));
```
<!-- endSnippet -->

This prints `<main><p>Hello</p></main>`. HTML parsing creates the implied `html`, `head` and `body`
structure, so the first body child is the `main` element. Parsing a script element would retain its text
without executing it.

## Choose an API

| Task | Entry point | Guide |
| --- | --- | --- |
| Parse HTML, XML, SVG or contextual fragments | `MarkupParser` | [Parsing](parsing.md) |
| Create, traverse, mutate, observe or select a range in a tree | `Document`, `Node`, `Element`, `DomRange` | [Trees](trees.md) |
| Inspect CSS syntax or query a tree with XPath | `MarkupParser.ParseCss*`, `NativeXPath` | [CSS syntax and XPath](css-and-xpath.md) |
| Emit HTML or XML, with optional shadow roots | `MarkupSerializer` | [Serialization](serialization.md) |
| Bound work, collect diagnostics and coordinate readers | `ParseLimits`, cancellation tokens | [Limits and threading](limits-and-threading.md) |

The package is AOT-compatible. See [Native AOT and trimming](../../reference/native-aot.md).
