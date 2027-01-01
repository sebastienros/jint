---
title: "Limitations"
description: "What does not work because nothing is drawn, and what to use instead."
---
`Jint.Browser` runs pages but does not draw them.

| You need | Here | Use instead |
| --- | --- | --- |
| Screenshots, PDF, a window | Not available; DevTools commands for them fail | [Text, Markdown or an accessibility snapshot](extraction.md) |
| Real positions and sizes | Computed boxes; text has no width and does not wrap, unless [you measure it](#layout-and-style) | [`IsVisibleAsync` and locators](dom-and-evaluation.md) |
| Canvas and WebGL | A 2D context that draws nothing; no WebGL or WebGPU | The data that the page draws |
| Audio and video | Not loaded | `Page.Requests` lists the address |
| WebAssembly, service workers, clipboard | Not available | |
| Content Security Policy | Not enforced | [`UrlFilter`](network-and-storage.md) and [the untrusted profile](untrusted-content.md) |
| File downloads | Not saved; the page stays, and `Page.Errors` names the download | `HttpClient` |
| A file picker | Never opens | [`SetInputFilesAsync`](input-and-forms.md) |

Do not use a position or a size from this browser as proof of what a user sees. Test for a feature in scripts, and expect `NotSupportedException` or a protocol error for what is missing.

The [divergence register](https://github.com/sebastienros/jint/blob/main/Jint.Browser/Dom/divergences.md) lists the smaller differences from the standards.

## Layout and style

- Each element is a row in document order. Only flex rows and grid containers place elements side by side.
- Text is one row high, and a box around it is as wide as its parent. Set [`BrowserOptions.TextMeasurer`](text-measuring.md) to give text a width: links, labels, flex items and popups are then as wide as their text. The height of text stays a row of 16 pixels, and nothing is placed inside a line.
- A box with a `height` is that tall, so a chart can size itself from its container. Content that needs more rows makes the box taller instead of overflowing it, because only the page scrolls. A box as tall as the viewport, such as `#root { height: 100% }`, keeps its height, and the page is as long as its content. `min-height`, `max-height` and vertical padding have no effect, and each SVG element takes a row.
- Clicks, scrolling, `IntersectionObserver` and `ResizeObserver` use these boxes. `IntersectionObserver` reports an element once, as fully visible.
- An open popover does not cover the page, and CSS anchor positioning is not computed. `popover="hint"` works as `auto`. `command` buttons do nothing.
- Web Animations run, but never change the computed style. Style sheets start no animations or transitions.

## Images, fonts and graphics

| Feature | Limit |
| --- | --- |
| Images | Only the file header is read, for the size. PNG, JPEG, GIF, WebP, BMP, ICO and SVG work; another format fires `error`. `loading="lazy"` loads at once |
| Fonts | The file is checked, not decoded. `@font-face` adds nothing to `document.fonts`, and `local()` is never found |
| 2D canvas | `getImageData` returns transparent black, `toDataURL` a blank PNG, and hit tests `false`. Text width is estimated at 0.5 em per character |
| Canvas size | More than 16,777,216 pixels cannot be encoded, and `ImageData` throws `RangeError` |
| Canvas in workers | No `OffscreenCanvas`, `ImageBitmap` or transfer |
| SVG | Shapes have sizes from their attributes. Paths and text have length zero, there is no SMIL animation, and hit tests return `false` |

Set `BrowserOptions.MaxImageRequests` to `0` to load no images.

## Input

- `mouseenter`, `mouseover` and the matching pointer events are never sent. A menu that opens on them stays closed; one that listens to `mousemove` or uses `:hover` works.
- Drag and drop works with the [coordinate mouse](input-and-forms.md#drag-with-the-mouse) only.
- In a `contenteditable` element, text can be typed, but Enter does not create a block.

## Frames, windows and history

| Feature | Limit |
| --- | --- |
| Child frames | Same-origin scripts run. A frame has no session history, no Navigation API and no init scripts. Read `contentWindow` again after a navigation |
| Popups | Each has its own engine, so script cannot read its `document`, even on the same origin. `postMessage` works, without transfers. No popup is blocked; `MaxPages` limits their number |
| `window.close()` | Works only in a page that a script or a link opened |
| Navigation API | `precommitHandler` throws `NotSupportedError`. No view transitions, and no restored scroll position |
| Back and forward | The page is loaded again; there is no back/forward cache |
| `window.stop()` | Does nothing |

## Workers

`Worker` and `SharedWorker` load their scripts over HTTP(S) only, not from `data:` or `blob:` addresses. DevTools clients do not see them.

`SharedWorker` exists only in top-level pages, with the default worker provider. It ends when its last page closes or navigates, even with `extendedLifetime`. `Page.Workers` does not count it.

`Options.WebApi.Workers.MaxWorkers` limits the dedicated workers of a parent, and separately the shared workers of a context. `MaxQueuedMessages` limits each queue. See [Workers](../../guide/web-apis/workers.md).

## Storage and cookies

- **IndexedDB is in memory only.** Its data is lost when the context closes. `getAllRecords` and the newer options of `getAll` are missing.
- **Cache Storage** is in memory by default and exists only on HTTPS and `localhost`.
- DevTools cannot clear either of them.
- **`SameSite` and `Partitioned` cookies are not enforced**, and there is no public suffix list. A cross-site request with credentials sends cookies, so a forged POST can reach a server.
- `cookieStore` returns only `name` and `value`. On plain HTTP, except `localhost`, its `set()` and `delete()` reject with `SecurityError`.
- A `CookieJar` of your own must hide `HttpOnly` cookies from scripts itself.

[Storage limits](network-and-storage.md#storage-limits) has the quotas.

## Permissions and device features

| API | Answer |
| --- | --- |
| `navigator.permissions.query` | Always `prompt` |
| `Notification` | Permission is `default`; showing one fires `error` |
| `navigator.storage` | A quota of 1 GiB and no usage, whatever your limits are |
| `screen.orientation.lock` | Rejects with `NotSupportedError` |
| `registerProtocolHandler` | Checks its arguments and does nothing |
| `navigator.userAgentData` | No brands when you set your own user agent. `Sec-CH-UA` headers are never sent |

## Timing

Resource timing has no DNS, connect, TLS or redirect times: those are zero, or equal to `fetchStart`. `serverTiming` is empty. A cross-origin response hides its details unless it sends `Timing-Allow-Origin`. A `fetch` gets its entry when the body is read or cancelled.

## Tools and publishing

- Puppeteer and Playwright work for the [supported commands](devtools.md), not for every feature. An isolated world is the page's own world and protects nothing.
- The library is not trim- or AOT-compatible. The [`jint-browser` tool](../jint-browser-tool/index.md) is published as Native AOT.
