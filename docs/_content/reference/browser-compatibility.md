---
title: "Browser Compatibility"
description: "What Jint.Browser supports, and its result in the web platform tests."
---
## Measured conformance

The gated in-process browser corpus passes **9,691 of 11,541 web-platform-tests (84.0%)** across 341 documents
and nine synthesized wrappers. This is the repository's selected vendored corpus, not a whole-browser score.
The separate nightly
[upstream WPT scoreboard](https://github.com/sebastienros/jint/blob/wpt-scoreboard/docs/wpt-scoreboard.md)
runs a broader set with the upstream runner and is informational rather than a merge gate.

## What works

| Included | Not included |
| --- | --- |
| HTML parsing, scripts, DOM and CSSOM | Layout as a browser draws it, screenshots, PDF |
| Navigation, history, forms, cookies and storage, IndexedDB in memory | Canvas output, WebGL, audio and video |
| `fetch`, XHR, WebSocket, EventSource, workers | WebAssembly, service workers, browser extensions |
| Keyboard, mouse and touch input | Positions and sizes that match a real browser |
| Accessibility, text, HTML and Markdown extraction | |
| Chrome DevTools Protocol | |

What is missing fails with an error, so scripts can test for a feature.
[Supported features](../packages/jint-browser/supported-features.md) and
[Limitations](../packages/jint-browser/limitations.md) have the details.
