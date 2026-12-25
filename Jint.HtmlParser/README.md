# Jint.HtmlParser

Parses, changes and writes HTML, XML and SVG in .NET, and reads CSS syntax. It has a mutable document tree, XPath 1.0,
mutation subscriptions and live ranges. It runs no scripts, loads nothing from the network and does not need Jint.

```bash
dotnet add package Jint.HtmlParser --prerelease
```

With `using Jint.HtmlParser;`:

<!-- snippet: parser-first-document -->
```csharp
var document = MarkupParser.ParseHtml("<main><p>Hello</p></main>");
var body = document.DocumentElement!.LastChild!;
Console.WriteLine(MarkupSerializer.ToHtml(body.FirstChild!));
```
<!-- endSnippet -->

> **Experimental API.** Signatures, behavior and value-type layouts can change between prereleases, so pin the version.
> The package stays a prerelease when Jint 5 is released. The
> [acceptance tracker](https://github.com/sebastienros/jint/blob/main/docs/design/html-parser-completeness.md) shows what
> is open.

Input has no size limit by default. Set `ParseLimits` and pass a cancellation token for input that you do not trust.
Threads can read a tree together only while nothing changes it; see
[Limits and threading](https://sebastienros.github.io/jint/packages/jint-htmlparser/limits-and-threading/).

## Documentation

- [Overview](https://sebastienros.github.io/jint/packages/jint-htmlparser/)
- [Parsing](https://sebastienros.github.io/jint/packages/jint-htmlparser/parsing/)
- [Trees](https://sebastienros.github.io/jint/packages/jint-htmlparser/trees/)
- [CSS syntax and XPath](https://sebastienros.github.io/jint/packages/jint-htmlparser/css-and-xpath/)
- [Serialization](https://sebastienros.github.io/jint/packages/jint-htmlparser/serialization/)
- [Contributing](https://github.com/sebastienros/jint/blob/main/Jint.HtmlParser/CONTRIBUTING.md)

## Requirements

.NET 10 or .NET 11. The package is AOT-compatible.

Licensed under BSD-2-Clause.
