---
title: "Workers"
description: "Let scripts start workers. Each has an engine of its own, on a thread or loop that you provide."
---
`UseWebApis()` does not enable workers. Add `UseWorkers` with a `WorkerProvider` that you write:

```csharp
var engine = new Engine(options => options
    .UseWebApis()
    .UseWorkers(workerProvider));

engine.Execute("""
    const worker = new Worker('./worker.js', { type: 'module' });
    worker.postMessage({ value: 42 });
    worker.onmessage = event => console.log(event.data);
    """);
```

```mermaid title="Two engines that exchange messages"
sequenceDiagram
  accDescr: When a script creates a worker, the parent engine asks your WorkerProvider for an engine. The provider returns a new engine, or null to refuse. It then runs that engine on a thread or loop of its own. Each message is copied. It is delivered when the thread of the receiving engine pumps it.
  participant P as Parent
  participant H as Provider
  participant W as Worker
  P->>H: new Worker(…)
  H-->>P: Engine, or null
  H->>W: runs it
  P->>W: postMessage: a copy
  Note over W: at next pump
  W->>P: postMessage: a copy
  Note over P: at next pump
```

The provider returns `null` to refuse a worker, which gives the script a `SecurityError`. Without a provider there is no
`Worker` global. Jint never starts a thread itself.

## Write a provider

- Build the options from `WorkerRequest.CreateDefaultOptions()`. They keep the limits of the parent and the connection to
  its cancellation. Network, storage and nested workers are left out: add what the worker needs.
- Set the module loader of the worker. Without `Jint.Browser`, only module workers are supported.
- If you use [`Jint.Localization`](../../packages/jint-localization/index.md), call `options.UseLocalization()` again.
- If you use a `TimeProvider`, set `options.Constraints.TimeProvider` again. A worker starts with the system clock.
- Stop the pump when the connection ends, and dispose the engine on its own thread.
- Make the provider thread-safe: its methods can be called from different threads.

`CreateDefaultOptions` is not a security boundary. Apply your own hardening again, as in
[Untrusted code](../untrusted-code.md).

| Option of `Options.WebApi.Workers` | Default |
| --- | --- |
| `MaxWorkers` | 16 for each parent engine |
| `MaxQueuedMessages` | 16,384 in each direction |

Messages are structured clones. Buffers, ports and streams can be transferred.

A worker ends through `worker.terminate()`, `close()` in the worker, a failure, or when the parent is disposed, retired or
restored from a snapshot.

## Dedicated workers in Jint.Browser

The provider of [Jint.Browser](../../packages/jint-browser/events-and-workers.md) supports both types of script:

| | Classic, the default | Module |
| --- | --- | --- |
| Start | `new Worker(url)` | `new Worker(url, { type: 'module' })` |
| Loads more code with | `importScripts` | `import` |
| Strict mode | Only if the script asks for it | Always |

- A classic script must be HTTP or HTTPS, of the same origin after redirects, and have a JavaScript MIME type. `data:`
  and `blob:` URLs do not work.
- URLs in the worker are relative to the final address of its script. `self.location` returns that address.
- Messages sent early wait until the first script has run.
- If the script cannot be loaded or parsed, the worker object gets an `error` event and the worker ends. An exception
  later also gives an `error` event, but the worker continues.
- The network filter, the size limit, the timeout and the budgets of the browser apply.
- `navigator.language` and `navigator.languages` have the values of the page at the time the worker was created.

## Shared workers in Jint.Browser

The pages of one `BrowserContext` can share a worker. It needs `WebApiFeatures.Workers` and the default provider, and
works only in top-level pages:

```javascript
const worker = new SharedWorker('./shared.js', { name: 'counter' });
worker.onerror = () => console.log('Shared worker could not start');
worker.port.onmessage = event => console.log(event.data);
worker.port.postMessage('increment');
```

The script `shared.js` keeps its state between connections:

```javascript
let count = 0;
onconnect = event => {
    const port = event.ports[0];
    port.onmessage = () => port.postMessage(++count);
};
```

- **Same worker:** two pages get the same worker if origin, script URL and name are equal. If the type, the credentials
  or `extendedLifetime` differ, the new object gets an `error` event instead.
- **Ports:** assigning `onmessage` starts a port. With `addEventListener`, call `port.start()`.
- **URLs:** another origin throws `SecurityError`. `data:` and `blob:` URLs do not work.
- **Errors:** an uncaught exception goes to `onerror` in the worker, not to the pages.
- **End:** the worker ends as soon as its last page is closed or has navigated away, also with `extendedLifetime`, or
  when it calls `close()`.
- **Limits:** `MaxWorkers` counts shared workers separately, for each context. `MaxQueuedMessages` applies to each port
  and direction.
- **Settings:** network and diagnostics settings come from the page that created the worker.

`Page.Workers` counts only dedicated workers. DevTools clients do not see either kind as a target. Service workers do
not exist.
