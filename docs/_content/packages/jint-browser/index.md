---
title: "Jint.Browser"
description: "A headless browser inside your .NET process, for automation, tests and reading pages."
---
It loads pages, runs their JavaScript, follows links and forms, and keeps cookies and storage. There is no browser to install. It **does not draw**: there are no screenshots, PDFs or windows.

```bash
dotnet add package Jint.Browser
```

[View Jint.Browser on NuGet.org](https://www.nuget.org/packages/Jint.Browser)

With `using Jint.Browser;` in scope:

<!-- snippet: package-browser-first-page -->
```csharp
await using var browser = new Browser();
var page = await browser.NewPageAsync();

await page.NavigateAsync("https://example.org/");
Console.WriteLine(await page.MarkdownAsync());
```
<!-- endSnippet -->

The package needs .NET 10 or later. The library is not trim- or AOT-compatible.

## Choose a topic

- [Getting started](getting-started.md)
- [Lifecycle](lifecycle.md)
- [Navigation](navigation.md)
- [DOM and evaluation](dom-and-evaluation.md)
- [Input and forms](input-and-forms.md)
- [Network and storage](network-and-storage.md)
- [Extraction](extraction.md)
- [Events and workers](events-and-workers.md)
- [DevTools Protocol](devtools.md)
- [Performance](performance.md)
- [Budgets](budgets.md)
- [Untrusted content](untrusted-content.md)
- [Supported features](supported-features.md)
- [Limitations](limitations.md)
