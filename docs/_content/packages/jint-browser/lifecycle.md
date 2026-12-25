---
title: "Browser, context, and page lifecycle"
description: "A browser has contexts, a context has pages, and each keeps a part of the state."
---
The ownership tree is:

```mermaid title="Who owns what"
flowchart TD
  accDescr: A browser has contexts. Each context has its own cookies and localStorage, and has pages. Each page has its own document, sessionStorage, engine and thread.
  B[Browser] --> C1["BrowserContext<br>cookies, localStorage"]
  B --> C2["Another context<br>shares nothing"]
  C1 --> P1["Page<br>document, engine"]
  C1 --> P2["Page<br>same cookies"]
```

`Browser.NewPageAsync()` uses the default context. Use separate contexts for isolated sessions:

```csharp
await using var browser = new Browser();
await using var alice = await browser.NewContextAsync();
await using var bob = await browser.NewContextAsync();

var alicePage = await alice.NewPageAsync();
var bobPage = await bob.NewPageAsync();
```

Pages in one context share cookies and origin-partitioned `localStorage`. Different contexts share neither. `sessionStorage` belongs to a page.

Each page starts on `about:blank`. A top-level navigation creates a new Jint engine and document on the same page thread. The previous document receives `beforeunload`, `pagehide`, and `unload`; pending document work is cancelled and the old engine is disposed. Page-level history, request history, and emulation state survive the engine swap.

Closing a page stops its workers and thread. Closing a context closes all its pages. Closing the browser closes every context. Calls made after closure fail rather than hanging.

```csharp
await page.CloseAsync();
Console.WriteLine(page.IsClosed);
```

Prefer `await using` or explicit `CloseAsync()` so shutdown waits for page and worker threads to finish.
