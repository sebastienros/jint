---
title: "Supported features"
description: "The web platform features that a page can use."
---
Features marked **partly** have an entry in [Limitations](limitations.md).

## Documents

| Feature | Support |
| --- | --- |
| Addresses | `http:`, `https:`, `data:text/html`, `about:blank`, and markup you supply |
| Scripts | Inline and external, `defer`, `async`, modules, import maps, `import()`, `document.write` while parsing |
| DOM | Custom elements, shadow DOM, templates, ranges, selection, `DOMParser`, `XMLSerializer` |
| Child frames | Partly: same-origin scripts, modules and `postMessage` |
| Style sheets | CSSOM, `@import`, the cascade, and `@media` with the emulated viewport and preferences |
| Images | Partly: size, `load` and `error`, `srcset`, `sizes`, `<picture>`, `img.decode()` |
| Fonts | Partly: `FontFace` and `document.fonts` |
| Geometry | `DOMRect`, `DOMPoint`, `DOMQuad`, `DOMMatrix` |
| Web Animations | Partly: `element.animate()`, timelines, promises and events |
| Sanitizer API | `Sanitizer`, `setHTML`, `setHTMLUnsafe`, `getHTML`, `Document.parseHTML`, `Document.parseHTMLUnsafe` |
| Popover API | Partly: `popover`, `popovertarget`, light dismiss, Escape, `beforetoggle` and `toggle` |
| 2D canvas | Partly: `getContext('2d')`, `OffscreenCanvas`, `Path2D` and `ImageData`, so that chart scripts run. No pixels |
| SVG DOM | Partly: element types, live attributes, lists, `getBBox`, `getCTM`. No pixels |

The sanitizer [runs after parsing](https://github.com/sebastienros/jint/blob/main/Jint.Browser/Dom/divergences.md#sanitizer-sanitize-after-parsing-not-while-parsing), not during it.

## Scripts and events

| Feature | Support |
| --- | --- |
| Tasks | Timers, promises, microtasks, `requestAnimationFrame` |
| Events | Mouse, pointer, keyboard, touch, focus, input, form, drag, history and page events. No clipboard events |
| Observers | `MutationObserver`; partly `IntersectionObserver` and `ResizeObserver` |
| Workers | `Worker`, classic and module; partly `SharedWorker` |
| Navigator and screen | `userAgentData`, `permissions`, `Notification`, `screen`, `visualViewport`; partly |
| Passkeys | WebAuthn, with a [virtual authenticator](input-and-forms.md#sign-in-with-a-passkey) that you add |

## Navigation

| Feature | Support |
| --- | --- |
| Session history | `history`, `location`, fragments, back and forward |
| Navigation API | Partly: `window.navigation`, entries with state, `intercept()`, result promises |
| Popups | Partly: `window.open` and `target`, opener, names, `noopener`, `postMessage`, `close()` |
| Forms | Validation, `FormData`, GET and POST, submit buttons |

`Page.NavigateAsync`, `Page.ReloadAsync` and the matching DevTools commands act like the address bar: the page gets no `navigate` event and cannot cancel them.

A popup raises `Page.Popup`, away from the page's thread, and joins `BrowserContext.Pages`. `Page.Opener` is the page that opened it.

## Network and storage

| Feature | Support |
| --- | --- |
| Requests | `fetch`, `XMLHttpRequest`, `WebSocket`, `EventSource`, `Blob`, `FileReader` |
| Cookies | `document.cookie`; partly `cookieStore`. Both share one jar with requests and DevTools |
| Web storage | `localStorage` for an origin in a context, `sessionStorage` for a page |
| IndexedDB | Partly: shared by the pages and dedicated workers of an origin in a context, also on plain HTTP |
| Cache Storage | Partly: `caches` on HTTPS and `localhost`, also in dedicated workers |
| Timing | Partly: Resource Timing with a buffer of 250 entries, and Navigation Timing |

[Network and storage](network-and-storage.md) has the rules for other origins and the limits.

## Automation

| Feature | Support |
| --- | --- |
| Find elements | [CSS, `ref=`, and Playwright's role, label and text locators](dom-and-evaluation.md#name-an-element) |
| Act on them | [Click, type, press, select, drag, tap, submit](input-and-forms.md) |
| Read the page | [Markdown, text, HTML, accessibility snapshot](extraction.md) |
| Watch the page | [Requests and responses](network-and-storage.md#request-log), [console, errors and dialogs](events-and-workers.md) |
| Other clients | [Puppeteer, Playwright and Chrome DevTools](devtools.md) |

[Browser compatibility](../../reference/browser-compatibility.md) has the measured results of the web platform tests.
