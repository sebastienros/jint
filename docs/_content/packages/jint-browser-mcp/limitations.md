---
title: "Limitations"
description: "What an agent cannot do with this browser."
---
The server has the limits of `Jint.Browser`:

- No screenshots, PDFs or windows, and no real layout.
- No WebGL, media, WebAssembly, service workers or clipboard.
- `hover` sends no `mouseenter`, so some menus stay closed.

[Limitations of the browser](../jint-browser/limitations.md) has the full list.

Protocol and tool limits:

- The packaged command supports stdio only.
- `AddJintBrowser` is one process-level session and must not be reused unchanged for a shared HTTP service.
- Snapshots are capped at 40,000 characters by default.
- No tool for drag and drop.
- `wait_for` accepts a selector or a text, not both and not a JavaScript condition.
- `evaluate` runs one host-supplied expression; page code still cannot call `eval` or `new Function` under the default untrusted profile.
- Cookie enumeration requires the default enumerable cookie jar.
- Element references expire on navigation.
- Tools cover one page per agent session.
- Network results are summaries, not complete request/response archives.

Use snapshots rather than asking for images, take a fresh accessibility snapshot after actions that navigate, and treat `done: false` as a recoverable miss rather than a transport failure.
