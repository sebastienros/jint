# Agent instructions: fetch, cookies and the observers

Governs `Jint/WebApi/Fetch/` and the settings in `Options.WebApi.Fetch`. The rules for all web APIs are in
[`Jint/WebApi/AGENTS.md`](../AGENTS.md).

`XMLHttpRequest`, `EventSource` and the page loads of `Jint.Browser` use this transport too, so a change here reaches all of
them.

### Settings

- **`BaseUrl`, `Referrer`, `ReferrerPolicy`, `Origin`, `CookieJar` and `Observer` are off by default.** They make `fetch` behave
  like the fetch of a document.
- **Ask `WebApiEngineState.ApiBaseUrl(realm)` and `ClientReferrer(realm)`, on the engine thread.** Do not read the setting: in a
  browser the base URL changes while the page runs.
- **`UserAgent` is on by default**, so that the header agrees with `navigator.userAgent`. It is part of `FetchPolicy`, because
  every kind of request reads it.
- **CORS and the list of forbidden headers are enforced only for a browser host**, with the internal `EnforceCors` and
  `EnforceForbiddenHeaders`. Another host has no origin. The observer, the cookie jar and the cache still see the whole response.

### Redirects

- **`Referer`, `Origin` and `Cookie` are computed again for every hop, in `FetchTransport.Append` only.** A header that the script
  set itself stays (`WebApiFetchDocumentTests`).
- **CORS is decided for every hop too**, because a redirect starts the algorithm again.
- **What an observer changed in a request applies to that hop only.** It is asked again for the next one.

### Cookies

- **Parse `Set-Cookie` here.** `CookieContainer.SetCookies` splits at commas, which breaks an `Expires` date.
- **Set `Domain` and `Path` on a `Cookie` only when the header carried them.** Even an empty string makes the container refuse the
  cookie. Leave `Version` alone.
- **Drop a cookie that the container refuses, without an error.** The standard says so.
- **`SameSite` is not decided here.** The jar does not know the top-level page, so a host that does has to enforce it.

### The observer

- **A callback may run on any thread and gets no engine type** (`TheObserverSurfaceMentionsNoEngineType`). `FetchObservation`
  leaves out an exception that carries a value of the engine. A refusal before the transport is reported on the engine
  thread, the rest on a transport thread.
- **`FetchObservation` makes sure that exactly one of `OnCompleted`, `OnFailed` and `OnRefused` fires.** Do not check it at the
  call sites.
- **A notification that throws is ignored. A callback that decides and throws fails the request.**
- **`OnResponseAsync` is asked in `SendForStreamAsync`**, once, for the last response. Every kind of request passes there.
- **A refusal before the first hop goes through `FetchObservation.Refused`, for every kind of request.** No `OnRequestAsync` came
  before it, so `OnFailed` alone would not say which request it was, and a page's log would lose it (`WebApiFetchRefusalTests`).

### `blob:` and `data:`

- **They are answered on the engine thread and never reach the transport.** No filter, no limit on open requests and no observer
  sees them.
- **`data:` still obeys `MaxResponseBytes`**, on the decoded body. For `EventSource`, so does `blob:`.
- **A redirect to either scheme is refused.**
- **`EventSource` asks for a `blob:` URL again on every connection**, so a revoked URL ends it.

### Authentication

- **Every scheme is reported to `OnAuthRequiredAsync`, and only `Basic` can be answered.** Credentials for another scheme are
  refused with an error, not dropped.
- **One retry for each request.** It does not count as a redirect. A `407` is the proxy's and is not reported.

### `WebSocket`

- **A socket has its own observer, `WebSocketObserver`, and is not an open request.** A page with a socket would otherwise never
  be idle.
- **That observer only watches.** `ClientWebSocket` sends the handshake itself, so nothing here can answer it.

### Reading a body while the observer decides

- **Whatever `TryReadBodyAsync` took is replayed to the script.** `Fulfill` and `Fail` discard it, because nobody receives it
  (`WebApiFetchResponseBodyTests`).
- **Charge the budget before the buffer grows.** After a refusal, every later read of that response is refused too.
- **Keep three answers apart**: an empty body, `null` for a refused budget, and an exception for a failed transfer.
- **Do not hand out a `Stream`.** Its bytes would not be counted.
