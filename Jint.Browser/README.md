# Jint.Browser

A headless browser inside your .NET process, built on [Jint](https://github.com/sebastienros/jint) and Jint.HtmlParser.
It loads pages, runs their JavaScript, follows links and forms, and keeps cookies and storage. There is no browser to
install. It does not draw: there are no screenshots, PDFs or windows.

```bash
dotnet add package Jint.Browser --prerelease
```

With `using Jint.Browser;`:

<!-- snippet: package-browser-first-page -->
```csharp
await using var browser = new Browser();
var page = await browser.NewPageAsync();

await page.NavigateAsync("https://example.org/");
Console.WriteLine(await page.MarkdownAsync());
```
<!-- endSnippet -->

Puppeteer, PuppeteerSharp and Playwright can connect to it through
[Jint.DevTools](https://sebastienros.github.io/jint/packages/jint-devtools/). There is also a
[command line](https://sebastienros.github.io/jint/packages/jint-browser-tool/) and a
[server for AI agents](https://sebastienros.github.io/jint/packages/jint-browser-mcp/).

> **A page runs with the network access of your process.** Read
> [Untrusted content](https://sebastienros.github.io/jint/packages/jint-browser/untrusted-content/) before you load pages that you do not trust.

## Documentation

- [Getting started](https://sebastienros.github.io/jint/packages/jint-browser/getting-started/)
- [Supported features](https://sebastienros.github.io/jint/packages/jint-browser/supported-features/) and [limitations](https://sebastienros.github.io/jint/packages/jint-browser/limitations/)
- [DevTools Protocol](https://sebastienros.github.io/jint/packages/jint-browser/devtools/)
- [Budgets for time, memory and requests](https://sebastienros.github.io/jint/packages/jint-browser/budgets/)
- [HTTP caching](https://sebastienros.github.io/jint/guide/browser-http-cache/)

## Requirements

.NET 10 or later. The library is not trim- or AOT-compatible.

Licensed under BSD-2-Clause.
