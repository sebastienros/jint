---
title: "Browser HTTP cache"
description: "Let the pages and workers of a browser context reuse HTTP responses."
---
The cache is off by default. Turn it on for a context of [Jint.Browser](../packages/jint-browser/network-and-storage.md):

```csharp
var options = new BrowserContextOptions();
options.HttpCache.Storage = BrowserHttpCacheStorage.Memory;

await using var context = await browser.NewContextAsync(options);
```

| Option of `HttpCache` | Default | Meaning |
| --- | --- | --- |
| `Storage` | `Disabled` | `Disabled`, `Memory` or `Disk` |
| `MaxBytes` | 64 MiB | All responses, with their metadata and those still loading |
| `MaxEntries` | 1024 | Number of responses |
| `MaxEntryBytes` | 4 MiB | One body. A larger one reaches the page but is not stored |
| `TimeProvider` | `TimeProvider.System` | The clock for freshness, for tests |

Limits must be positive. A full cache drops the responses used least recently. The options are copied when the
context is created.

`context.ClearHttpCache()` empties the cache. It is separate from `CacheStorage`, which scripts use.

## Keep the cache on disk

```csharp
options.HttpCache.Storage = BrowserHttpCacheStorage.Disk;
options.HttpCache.Directory = "/var/cache/my-app";
options.HttpCache.PartitionKey = "visitor-42";
```

- `PartitionKey` names one visitor. The stored responses can contain that visitor's private data, so never use a key
  for two visitors, and protect the directory.
- One context at a time can use a partition. A second one fails.
- Entries are read back into memory, within the same limits. A crash can lose the latest ones.
- For a cache that is deleted with the context, set `Temporary = true` without a key. `Directory` is then optional.
- If the directory cannot be used, creating the context throws. If a later write fails, the cache goes on in memory.
  If a deletion fails, the exception reaches you.

## Know what is stored

The cache follows [RFC 9111](https://www.rfc-editor.org/rfc/rfc9111.html) for a private cache.

| Rule | Details |
| --- | --- |
| Stored | Complete `200` responses to `GET` without a body |
| Not stored | Other statuses and methods, redirects, ranges, event streams, `no-store`, `Vary: *` |
| Fresh | By `max-age`, or `Expires`. Nothing is guessed when both are missing |
| Checked again | Stale responses and `no-cache`, with `ETag` or `Last-Modified` |
| Kept apart | By URL, origin, credentials mode, `Vary` headers, cookies and authorization |
| Removed | All variants of a URL after a successful unsafe request, such as `POST` |
| Never used | For an opaque origin, or a URL with a user name or password |

A stored `Set-Cookie` is not applied again. Two requests for the same missing response both go to the server.

## Use your own HttpClient

- Set the client on the context. A context with both a cache and an `HttpClientFactory` per engine is refused.
- The cache does not see credentials that a custom handler adds or changes. Keep them the same for the whole
  context, or leave the cache off.

## Control it from a script

`fetch` accepts the `cache` option:

| Mode | Reads the cache | Goes to the server |
| --- | --- | --- |
| `default` | If fresh | Otherwise |
| `no-store` | No, and stores nothing | Always |
| `reload` | No, but stores the response | Always |
| `no-cache` | After a check | Always |
| `force-cache` | Also if stale | If nothing is stored |
| `only-if-cached` | Also if stale | Never: it fails instead, and needs `mode: 'same-origin'` |

A response can forbid reuse of a stale copy, for example with `must-revalidate`.

## See what came from the cache

Entries of `Page.Requests` have `FromCache`, `Revalidated` and `TransferredBodyLength`, which is zero for a reused
body. DevTools clients get `Network.requestServedFromCache`, and can use `Network.setCacheDisabled` and
`Network.clearBrowserCache`. `Page.reload` ignores its `ignoreCache` argument.

## Use it without writing code

```sh
jint-browser fetch https://example.com --http-cache memory
jint-browser serve --http-cache-dir ./http-cache --http-cache-partition visitor-42
jint-browser mcp --http-cache-temporary --http-cache-max-bytes 32mb
```

With `serve`, the default context uses the partition, and other contexts use temporary ones. The
[page of the tool](../packages/jint-browser-tool/requests-and-state.md#cache-responses) lists all options.

For contexts that a DevTools client creates, set the options in `BrowserOptions.ConfigureContext`. For an MCP server,
use `BrowserAgentOptions.HttpCache`.
