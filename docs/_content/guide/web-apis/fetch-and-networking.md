---
title: "Fetch and networking"
description: "Let scripts make requests, and decide where to."
---
Outbound networking is never part of `UseWebApis()`. Grant it explicitly and define a policy:

```csharp
var engine = new Engine(options => options.UseFetch(fetch =>
{
    fetch.AllowedSchemes.Remove("http");
    fetch.UrlFilter = uri =>
        uri.Host.EndsWith(".example.org", StringComparison.OrdinalIgnoreCase);
    fetch.MaxResponseBytes = 1_048_576;
    fetch.MaxConcurrentRequests = 4;
    fetch.Timeout = TimeSpan.FromSeconds(5);
    fetch.HttpClient = httpClient;
}));
```

`fetch` exposes the host process's network position. Restrict destinations, response size, concurrency, and
time. The defaults allow HTTP and HTTPS, cap a decompressed response at 32 MiB, allow 10 concurrent requests,
and use a 30-second timeout; only the host can provide a meaningful destination allowlist.

Jint handles redirects so `AllowedSchemes` and `UrlFilter` are checked on every hop. If you provide an
`HttpClient`, disable its automatic redirects or they can bypass those checks. Filters, cookie jars, and
observers may run on transport threads: they must be thread-safe, non-blocking, and must never touch the engine
or a `JsValue`.

Jint refuses the ports of the Fetch Standard's [port blocking](https://fetch.spec.whatwg.org/#port-blocking) list,
such as ssh (22), smtp (25) and X11 (6000), for `fetch`, `XMLHttpRequest`, event streams, WebSockets and every
redirect. The default ports 80 and 443 are not listed. The script sees the network error of the API it used. Your
observer's `OnFailed` (`OnClosed` for a socket) names the port and the setting, and so does the exception behind a
rejected `fetch`. As in the standard, the refusal comes before anything answers, so an observer or a route of
`Jint.Browser` is not asked. To reach such a port:

```csharp
var engine = new Engine(options => options.UseFetch(fetch => fetch.BlockBadPorts = false));
```

`Jint.Browser` follows the same setting for a page's loads and workers: set it with `BrowserOptions.ConfigureEngine`.
A page's `Errors` say why a load of its own was refused, and its `Requests` list a refused subresource. Its script is
told only that the load failed.

`blob:` and `data:` URLs never reach the transport: the engine answers them itself, so `AllowedSchemes`,
`UrlFilter`, the concurrency cap and an observer never see them, and they work however the scheme list is
narrowed. `MaxResponseBytes` still bounds a decoded `data:` body, and a redirect to either scheme is refused.

Fetch bodies are streams, and network progress reaches script only while the engine
is pumped. `MaxResponseBytes` applies after decompression and may error the body stream after headers have
already resolved the fetch promise.

Network response bodies permit bounded read-ahead: up to a 64 KiB queue plus at most one transport chunk.
A small body can therefore finish before script reads it; a larger unread body backpressures the transport.
Read-ahead neither locks the stream nor marks `bodyUsed`, and the consumer still receives every byte.

A request with `integrity` is checked as [Subresource Integrity](https://w3c.github.io/webappsec-subresource-integrity/)
says, with SHA-256, SHA-384 and SHA-512. Its response is not streamed from the network: Jint reads the whole body,
within `MaxResponseBytes` and `Timeout`, before `fetch` resolves, so no byte reaches the script unchecked. A body
that does not match, and a response without a body, is the `TypeError` of a network error. Your observer's `OnFailed`
and the exception behind the rejection say why. Such a body is held whole, and its length counts toward
`LimitMemory`.

## Set the headers and cookies of requests

These options of `Options.WebApi` apply to `fetch`, `XMLHttpRequest` and event streams:

| Option | Effect |
| --- | --- |
| `Fetch.BaseUrl` | Relative URLs work. Without it they are a `TypeError` |
| `Fetch.UserAgent` | The `User-Agent` header, `Jint/<version>` by default. `null` sends none |
| `Navigator.UserAgent` | What `navigator.userAgent` returns. `engine.WebApi.UserAgent` changes it later |
| `Fetch.Referrer`, `Fetch.ReferrerPolicy` | The `Referer` header |
| `Fetch.Origin` | The `Origin` header, except for `GET` and `HEAD` |
| `Fetch.CookieJar` | Sends and stores cookies, for example with `new CookieContainerCookieJar()`. Off by default |

Use one cookie jar for each tenant or session.

## Watch and change requests

Set `Options.WebApi.Fetch.Observer` to a `FetchObserver` of your own. It sees `fetch`, `XMLHttpRequest` and `EventSource`:

```csharp
sealed class Observer : FetchObserver
{
    public override void OnResponse(ObservedFetchResponse response)
        => Console.WriteLine($"{response.Url} {response.Status} {response.Timing?.TimeToHeaders}");
}
```

| Override | To |
| --- | --- |
| `OnRequestAsync` | Answer, change or refuse a request before it is sent |
| `OnResponse` | See each response, also redirects. `Timing` is `null` if you answered the request yourself |
| `OnResponseAsync` | Replace the final response, or change its status and headers |
| `OnInterceptedResponseAsync` | The same, and read the body with `TryReadBodyAsync` within a memory budget of yours. The script still gets the whole body |
| `OnAuthRequiredAsync` | Give a user name and password, for `Basic` only and once for each request |
| `OnData`, `OnCompleted`, `OnFailed` | Follow the body and the end |
| `OnRefused` | See a request that your settings refused before it was sent, with its address. Without an override, `OnFailed` is called |

`TryReadBodyAsync` waits for the whole body, at most until `Fetch.Timeout`. It returns `null` when the body is larger than
your budget.

`request.Initiator` says which API made the request. Each reconnection of an `EventSource` is a new request.

For sockets, set `Options.WebApi.Fetch.WebSocketObserver`. It sees the creation, the handshake and the end, and cannot change them. Both
observers are a preview: add `JINT0002` to `NoWarn`.

## Other transports

Event streams and sockets are separate grants. All use the options of fetch:

```csharp
var engine = new Engine(options => options
    .UseFetch(network => network.UrlFilter = IsAllowed)
    .UseXmlHttpRequest()
    .UseEventSource()
    .UseWebSocket());
```

`UseXmlHttpRequest` does not grant the network. Its requests fail with a `NetworkError` until you also add `UseFetch` or
set an `HttpClient` or `HttpClientFactory`. A synchronous request blocks the thread, at most for `Fetch.Timeout`.

`responseXML` is `null` unless you set `Options.WebApi.Xhr.DocumentParser`. It is called for XML, and for HTML when
`responseType` is `"document"`.

Enable only what the script needs. Event streams reconnect through scheduled work; XHR progress and WebSocket
events also require pumping. Apply the same destination and tenant isolation rules to every transport.

XHR answers `blob:` and `data:` URLs as `fetch` does, and so does an event stream: the engine replays the
`data:` URL's decoded body or the blob's bytes, bounded by `MaxResponseBytes`, every reconnection time, without
the policy, the concurrency cap or an observer ever seeing it. Revoking a `blob:` URL ends its replay: the next
reconnection fails the connection.

## Hosting an inbound fetch handler

An engine can turn an `HttpRequestMessage` into an `HttpResponseMessage` without granting outbound networking:

```csharp
var engine = new Engine(options => options.UseWebApis(
    WebApiFeatures.Events | WebApiFeatures.Url | WebApiFeatures.Files));

engine.Execute("globalThis.handle = request => new Response('ok')");
engine.WebApi.SetFetchHandler(engine.GetValue("handle"));

using var response = await engine.WebApi.InvokeFetchHandlerAsync(
    new HttpRequestMessage(HttpMethod.Get, "https://example.org/"));
```

`SetFetchHandler` also accepts an object with a callable `fetch` member or a module namespace with a matching
default export. `WebApiFeatures.FetchEvents` is a distinct grant that lets script register an
`addEventListener("fetch", ...)` route; it does not enable outbound `fetch`.

A token passed to `InvokeFetchHandlerAsync` aborts `request.signal` and stops the handler the way it stops
[`EvaluateAsync`](../async.md); one already cancelled cancels the call before the handler runs. To let a handler
see an aborted signal and still answer, use `InvokeFetchHandler(request, token)` and pump its operation.

### Answer with a stream

A handler may answer with a body that is a stream, as `return fetch(url)` or `new Response(readable)` do. The content of
the response then has no length, and each read takes one chunk from the script's stream.

```csharp
using var response = await engine.WebApi.InvokeFetchHandlerAsync(request, context.RequestAborted);
await response.Content.CopyToAsync(context.Response.Body, context.RequestAborted);
engine.Advanced.RestoreGlobalSnapshot(snapshot); // the body is sent, so the engine can serve another request
```

After `InvokeFetchHandler` a read does not run the engine, so pump until the copy has finished:

```csharp
var copy = operation.GetResult().Content.CopyToAsync(destination);
while (!copy.IsCompleted)
{
    engine.Constraints.Reset(); // or a long body shares one budget between all its pumps
    engine.Tasks.ProcessTasks();
}

await copy;
```

- The engine works for this request until the body has ended or the response is disposed. Restore, retire or dispose
  the engine only after that: a later read of an unsent body throws `InvalidOperationException`.
- The body can be read once, and only asynchronously. `ReadAsStream()` and `Read` throw `NotSupportedException`.
- Dispose the response when you stop early. That cancels the stream, and an outbound `fetch` behind it. After
  `InvokeFetchHandler`, or while another call is using the engine, this happens on the engine's next turn.
- After `InvokeFetchHandlerAsync` each read has fresh [constraints](../constraints.md), and `PromiseTimeout` bounds its
  wait. After `InvokeFetchHandler` a read is a job of your pump, and jobs share one budget until the next call, so a
  long body can reach `LimitStatements`: call `engine.Constraints.Reset()` before `engine.Tasks.ProcessTasks()`.
- `LimitMemory` holds from one chunk to the next, not over the whole body, and a chunk and the copy made of it for you
  have to fit in it together. For a bound over the whole body, `Begin` and `End` the `MemoryLimitConstraint` around
  the reads: while it is armed, no chunk starts a budget over.
- `Fetch.Timeout` and `MaxResponseBytes` still apply to a fetched body.
- The token of `InvokeFetchHandlerAsync` covers the body too: once it fires, a read throws `OperationCanceledException`
  with it, whatever token the read has. After `InvokeFetchHandler` a read ends only with its own token.
- `request.signal` follows the host's token until the body ends.
- A read throws `PromiseRejectedException` when the stream fails, or gives a chunk that is not a `Uint8Array`.
- When a limit ends `pull()`, an awaited read throws the exception of the limit. In the polled shape it surfaces from
  `ProcessTasks()`, and the waiting read fails too.
- A body that the script has read or locked fails the invocation. The handler can answer with `response.clone()`.

Handler failures remain exceptions—the host decides how they map to HTTP. Apply
[constraints](../constraints.md), do not share an engine between concurrent requests, and restore a pooled
engine's snapshot between tenants. Ordinary constraints bound the initial engine entry, while later pump turns
are new entries; use `OperationDeadlineConstraint` to bound the whole request. For a host-owned thread, use
`InvokeFetchHandler` and pump its operation instead of the async convenience method.
