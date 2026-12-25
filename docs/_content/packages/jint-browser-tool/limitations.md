---
title: "Limitations"
description: "What the command cannot do."
---
The tool has the limits of `Jint.Browser`:

- No screenshots, PDFs or windows, and no real layout.
- No WebGL, media, WebAssembly, service workers or clipboard.
- JavaScript is interpreted, so a script can take longer than in Chrome.

[Limitations of the browser](../jint-browser/limitations.md) has the full list.

Command-specific limits:

- `fetch` and `eval` are one-shot sessions; state does not carry to another invocation.
- `fetch` exposes HTML, text, markdown, or accessibility output—not request-log output.
- `eval` evaluates one expression and does not implicitly await its result.
- `serve` supports a useful subset of CDP, not every Chrome behavior.
- `mcp` uses stdio only.
- CDP is unauthenticated and must not be exposed casually.
- `--main-content` and `--max-length` are invalid with `--dump html`.

Use `fetch` for extraction, `eval` for a focused value, `serve` for a persistent automation client, and `mcp` for a stateful agent session.
