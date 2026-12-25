---
title: "DevTools Protocol"
description: "Connect Chrome DevTools, Puppeteer or Playwright to your browser."
---
```csharp
using Jint.Browser;
using Jint.DevTools;

await using var browser = new Browser();
await using var server = new DevToolsServer(
    new DevToolsServerOptions { Port = 9222 });

await server.AddBrowser(browser);
server.Start();
```

:::caution[No password]
Any client that reaches the port can run scripts in the pages and use their network access. Keep the default host `127.0.0.1`; see [Security](../jint-devtools/security.md).
:::

A server has one browser.

Playwright waits for two animation frames before every click, so a browser published for it is faster with a short `BrowserOptions.AnimationFrameInterval`; [Performance](performance.md) has the setting and what it costs.

Puppeteer and Playwright attach with their **connect** APIs, not launch APIs. Existing and newly opened pages become CDP page targets; target commands can create contexts and pages.

The implementation covers the page, DOM, input, network, fetch interception, storage, accessibility, and selected emulation paths needed by supported clients. Unsupported protocol commands report protocol errors rather than silently succeeding.

`DOM.setFileInputFiles` — the command behind Playwright's `setInputFiles` and Puppeteer's `uploadFile` — selects files by path on the machine the server is running on. The bytes are read when the command runs, so the page keeps them whatever happens to the file afterwards, and a path that names no readable file is a protocol error rather than an empty selection.

## Block and intercept requests

These commands compare addresses as Chrome does. The first matching entry decides, and every redirect is checked again.

| Command | Pattern | Effect |
| --- | --- | --- |
| `Network.emulateNetworkConditionsByRule` | `URLPattern` text, absolute, case-sensitive | An offline match fails with `net::ERR_INTERNET_DISCONNECTED`. PuppeteerSharp's `BlockList` and `Allowlist` use it |
| `Network.setBlockedURLs`, `urlPatterns` | The same. `block: false` lets a request through | A blocked request fails with `net::ERR_BLOCKED_BY_CLIENT` |
| `Network.setBlockedURLs`, `urls` | `*` is any text. `tracker.js` matches every address that contains it | The same, for requests that no `urlPatterns` entry matches |
| `Fetch.enable`, `urlPattern` | The whole address without its fragment. `*` is any text, `?` at most one character, `\` makes the next character literal | The request pauses |

- A `URLPattern` that is relative, cannot be parsed or contains a regular expression group is refused with `-32602`, and the old rules stay.
- `Fetch.enable` without `patterns` pauses every request, and with `patterns: []` none.
- `request.url` has no fragment; `request.urlFragment` has it.
- With `handleAuthRequests`, a `401` pauses as `Fetch.authRequired`. `Fetch.continueWithAuth` can answer Basic authentication only.

## Read a page without pixels

The custom `Jint` domain provides DOM-based answers where a graphical browser would provide pixels:

- `Jint.getMarkdown`
- `Jint.getText`
- `Jint.getAccessibilitySnapshot`

`Page.MarkdownAsync`, `TextAsync`, and `AccessibilitySnapshotAsync` use the same extractors in-process.

Screenshot and PDF commands fail explicitly because this browser has no renderer. Isolated worlds are aliases for the document's single realm, not security boundaries.
