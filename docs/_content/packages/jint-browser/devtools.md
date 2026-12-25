---
title: "DevTools Protocol"
description: "Connect Chrome DevTools, Puppeteer or Playwright to your browser."
---
Publish a browser through `Jint.DevTools`:

```csharp
using Jint.Browser;
using Jint.DevTools;

await using var browser = new Browser();
await using var server = new DevToolsServer(
    new DevToolsServerOptions { Port = 9222 });

await server.AddBrowser(browser);
server.Start();
```

Playwright waits for two animation frames before every click, so a browser published for it is faster with a short `BrowserOptions.AnimationFrameInterval`; [Automation Performance](performance.md) has the setting and what it costs.

Puppeteer and Playwright attach with their **connect** APIs, not launch APIs. Existing and newly opened pages become CDP page targets; target commands can create contexts and pages.

The implementation covers the page, DOM, input, network, fetch interception, storage, accessibility, and selected emulation paths needed by supported clients. Unsupported protocol commands report protocol errors rather than silently succeeding.

`DOM.setFileInputFiles` — the command behind Playwright's `setInputFiles` and Puppeteer's `uploadFile` — selects files by path on the machine the server is running on. The bytes are read when the command runs, so the page keeps them whatever happens to the file afterwards, and a path that names no readable file is a protocol error rather than an empty selection.

With `Fetch.enable`'s `handleAuthRequests`, a `401` pauses as `Fetch.authRequired`, and
`Fetch.continueWithAuth` answers it. Basic credentials are supported; other schemes are reported and
credentials offered for them are refused with an error naming the scheme.

The custom `Jint` domain provides DOM-based answers where a graphical browser would provide pixels:

- `Jint.getMarkdown`
- `Jint.getText`
- `Jint.getAccessibilitySnapshot`

`Page.MarkdownAsync`, `TextAsync`, and `AccessibilitySnapshotAsync` use the same extractors in-process.

There is one browser per server. The CDP endpoint is unauthenticated: any client that reaches it can execute page script and access what its pages can access. Bind to loopback unless a separately secured environment requires otherwise.

Screenshot and PDF commands fail explicitly because this browser has no renderer. Isolated worlds are aliases for the document's single realm, not security boundaries.
