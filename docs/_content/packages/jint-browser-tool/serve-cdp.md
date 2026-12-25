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

Like Chrome, `serve` refuses with `403` a request whose `Host` header is not an IP address, `localhost` or the `--host` name, and a request that carries an `Origin` header, so a web page open in a local browser cannot reach the endpoint by opening a WebSocket to it or by DNS rebinding. Puppeteer, Playwright and other protocol clients send no `Origin` and are unaffected. To admit a client that runs in a web page, pass `--allow-origin <origin>` (repeatable; `*` admits any origin). To admit a host name clients use to reach the server, pass `--allow-host <name>` (repeatable, no port).

Browser options accepted by `serve` include `--untrusted`, `--user-agent`, per-turn time and memory budgets, and private-network switches.

The command runs until interrupted. It cannot serve screenshot or PDF operations because the underlying browser has no renderer; those calls return explicit protocol errors.
