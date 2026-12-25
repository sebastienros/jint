---
title: "Requests and state"
description: "Send headers and cookies, cache responses, and keep a session."
---
```bash
jint-browser fetch https://example.org/account \
  --header 'Authorization: Bearer token' \
  --cookie theme=dark
```

Each `fetch` or `eval` starts a new browser. Its cookies and storage are gone when the command ends.

Headers apply to every request unless the page or browser supplies that request's own value. A `User-Agent` header becomes the page's user agent, keeping `navigator.userAgent` and network requests consistent.

For a persistent browsing session, use:

- [`serve`](serve-cdp.md) and inspect requests, cookies, storage, and history through a CDP client.
- [`mcp`](serve-mcp.md), whose `network_requests`, `cookies`, `set_cookie`, back, forward, and reload tools expose session state.

## Load no images

Images are loaded so that a page can read their size and gets `load` events. `--no-images` loads none, for `fetch`, `eval` and `serve`. The elements then fire neither `load` nor `error`.

## Cache responses

HTTP caching is off by default. `fetch`, `eval`, `serve` and `mcp` accept the same options:

```bash
jint-browser fetch https://example.org/ --http-cache memory
jint-browser serve --http-cache-dir ./http-cache --http-cache-partition visitor-42
jint-browser mcp --http-cache-temporary --http-cache-max-bytes 32mb
```

| Option | Meaning | Default |
| --- | --- | --- |
| `--http-cache` | `disabled`, `memory` or `disk` | `disabled` |
| `--http-cache-dir` | Directory on disk; selects `disk` | |
| `--http-cache-partition` | Identity of the visitor. Needed to keep the cache on disk | |
| `--http-cache-temporary` | A directory that is deleted at the end; not together with an identity | |
| `--http-cache-max-bytes` | Size of the cache | `64mb` |
| `--http-cache-max-entries` | Number of responses | `1024` |
| `--http-cache-max-entry-bytes` | Size of one response | `4mb` |

Use another identity for each visitor, because a cached response can be private. With `serve`, the identity belongs to the default context; other contexts get a cache of their own.

A limit without a cache, a wrong combination or a directory that cannot be used exits with code `1`. See [Browser HTTP caching](../../guide/browser-http-cache.md) for the rules.
