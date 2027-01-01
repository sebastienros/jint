---
title: "Network and storage"
description: "Filter, cache, watch and answer requests, and limit what pages store."
---
Each `BrowserContext` has its own cookies, storage and network rules. Set them when you create it:

```csharp
var context = await browser.NewContextAsync(new BrowserContextOptions
{
    HttpClient = client,
    UrlFilter = uri => uri.Host.EndsWith(".example.org", StringComparison.Ordinal),
    BlockPrivateNetwork = true,
});
```

- `UrlFilter` is your allow-list. It runs for the first address and for every redirect, so turn off automatic redirects in an `HttpClientHandler` of your own.
- `BlockPrivateNetwork` is a coarse extra defense; see [Untrusted content](untrusted-content.md).

## Request log

`Page.Requests` lists the documents, scripts, other resources, `fetch` and `XMLHttpRequest` calls of the page, across navigations:

```csharp
foreach (var request in page.Requests)
{
    Console.WriteLine($"{request.Method} {request.Url} {request.Status}");
}
```

- `BrowserOptions.MaxRecordedEvents` limits the list to 1,000 entries by default.
- `Status` is `0` while a request runs. `NotFetchedReason` explains a request that was never sent, such as one for a video or one that `UrlFilter` refused.
- `FromCache`, `Revalidated` and `TransferredBodyLength` show what came from the [HTTP cache](#http-caching).
- Bodies and request headers are not kept. Use a route to record them.

## Wait for a response

Start to wait before the action that sends the request:

```csharp
var saved = page.WaitForResponseAsync(
    r => r.Url.EndsWith("/api/save", StringComparison.Ordinal), TimeSpan.FromSeconds(5));
await page.ClickAsync("#save");
PageRequest? response = await saved; // null at the timeout
```

A request counts when its headers have arrived, when it failed, or when it was never sent.

## Routing requests

Answer a request yourself, refuse it, or send it on:

```csharp
await context.RouteAsync(
    uri => uri.AbsolutePath.EndsWith("/track.js", StringComparison.Ordinal),
    request => request.FulfillAsync(contentType: "application/javascript", body: "window.__stubbed = true"));

await page.RouteAsync(uri => uri.Host == "analytics.example.org", request => request.AbortAsync("blockedbyclient"));

await page.RouteAsync(_ => true, async request =>
{
    Console.WriteLine($"{request.ResourceType} {request.Method} {request.Url}");
    await request.ContinueAsync();
});
```

- Routes see documents, frames, scripts, styles, images, fonts, script requests and the requests of workers, and every redirect again.
- Routes of the page come before those of the context, the newest first. A handler that returns without a decision passes the request to the next route.
- `UrlFilter` runs before the routes, and again on an address that `ContinueAsync` changes.
- A handler that throws fails the request. A decision after the handler has finished throws.
- `UnrouteAsync` removes the routes of a predicate.

:::caution[Do not wait for the page in a handler]
Handlers run on a thread-pool thread and may block. A handler that waits for its own page can deadlock, because the page may be waiting for that request.
:::

## Requests to other origins

Scripts of pages and workers follow the browser rules. An engine without `Jint.Browser` does not.

| Rule | Effect |
| --- | --- |
| CORS | A `fetch`, `XMLHttpRequest`, `EventSource` or module script from another origin fails unless that server sends `Access-Control-Allow-Origin`. Other methods and headers than those of a simple form are asked for first, with `OPTIONS` |
| Readable headers | Only the safe ones, and those in `Access-Control-Expose-Headers` |
| `mode: "no-cors"` | The response is opaque: status 0, without headers or body |
| Forbidden request headers | `Host`, `Cookie`, `Origin`, `Referer`, `Sec-…` and similar names are dropped without an error |
| `Set-Cookie` | Never visible to a script. The cookie jar, the request log and DevTools have it |

Documents, classic scripts, styles and images are not checked. To let a page read a server that sends no CORS headers, answer the request in a route. A route can also set a forbidden header.

## HTTP caching

HTTP caching is off by default. Set `BrowserContextOptions.HttpCache.Storage` to `BrowserHttpCacheStorage.Memory` or `Disk` before you create the context. Its pages and workers share the cache, and `context.ClearHttpCache()` empties it. Disk mode needs a directory and an identity for the visitor, or `Temporary = true`.

See [Browser HTTP caching](../../guide/browser-http-cache.md) for the rules, the limits and data on disk.

## Storage limits

| Option | Limits | Default |
| --- | --- | ---: |
| `BrowserOptions.MaxIndexedDbBytes` | IndexedDB of one origin | 50 MiB |
| `BrowserOptions.MaxCacheStorageBytes` | Cache Storage of one origin | 5 MiB |
| `MaxTotalStorageBytes`, of the browser or a context | IndexedDB, `localStorage` and Cache Storage of all origins of a context | 100 MiB |

A write over a limit fails with `QuotaExceededError` and changes nothing. An IndexedDB upgrade over the limit fails with `AbortError`. Deleting data frees the space; a deleted cache counts until no script holds it.

`long.MaxValue` removes the total limit, except under `ForUntrustedContent()`, which keeps 100 MiB. Cookies, `sessionStorage` and temporary copies do not count.

`CookieJar` and `StoragePartition` of the context options replace the cookie jar, and the store for `localStorage` and `caches`. A partition of your own sets its own limits.
