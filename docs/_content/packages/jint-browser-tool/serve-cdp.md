---
title: "Serve CDP"
description: "Let Puppeteer, Playwright or Chrome DevTools connect."
---
Start a Chrome DevTools Protocol endpoint:

```bash
jint-browser serve --host 127.0.0.1 --port 9222
```

`--port 0` requests an available port; the banner prints the selected HTTP and WebSocket endpoints. The server starts with one blank page so clients that enumerate targets immediately see a browser-like target set.

Connect rather than launch:

```js
const browser = await puppeteer.connect({
  browserURL: "http://127.0.0.1:9222"
});
const page = await browser.newPage();
await page.goto("https://example.org/");
```

Playwright clients use `ConnectOverCDPAsync` or the equivalent API. No browser executable or `playwright install` step is needed for the served browser.

The endpoint is unauthenticated, as CDP endpoints normally are. A client can execute page JavaScript and access anything pages can reach. Keep the default loopback binding unless network-level controls protect the endpoint.

A web page open in a local browser cannot connect: `serve` refuses other `Host` names and any `Origin` with `403`, [as Chrome does](../jint-devtools/security.md#which-requests-are-refused). Puppeteer and Playwright are not affected. Both options can be repeated:

- `--allow-origin <origin>` accepts a client that runs in a web page; `*` accepts every origin.
- `--allow-host <name>` accepts a host name, without a port.

## Options

| Option | Meaning | Default |
| --- | --- | --- |
| `--host`, `--port` | Address of the endpoint; port `0` takes a free one | `127.0.0.1`, `9222` |
| `--allow-origin`, `--allow-host` | Accept other clients | |
| `--max-task-duration` | Longest page turn; `0` is unlimited | `2m`, or the limit of `--untrusted` |
| `--memory-limit` | Allocation in one page turn | Unlimited |
| `--animation-frame-interval` | Time from `requestAnimationFrame` to its frame. Playwright waits for two before a click | `1ms` |
| `--user-agent` | User agent of the pages | |
| `--no-images` | Load no images | |
| `--untrusted`, `--block-private-network`, `--allow-private-network` | See [Untrusted content](untrusted-content.md) | |
| `--http-cache…` | See [Cache responses](requests-and-state.md#cache-responses) | |

A script that takes longer than the limit ends with `Task exceeded MaxTaskDuration (2m)`, and the page stays usable.

The command runs until interrupted. It cannot serve screenshot or PDF operations because the underlying browser has no renderer; those calls return explicit protocol errors.
