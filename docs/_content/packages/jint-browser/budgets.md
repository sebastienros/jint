---
title: "Budgets"
description: "Limit what a page may use, in time, memory, requests and downloads."
---
```csharp
var options = new BrowserOptions
{
    MaxTaskDuration = TimeSpan.FromSeconds(2),
    MemoryLimit = 128 * 1024 * 1024,
    MaxDomNodes = 100_000,
    MaxDocumentBytes = 8 * 1024 * 1024,
};
```

| Option | Default | Scope |
| --- | ---: | --- |
| `MaxTaskDuration` | 5 s | One turn |
| `MemoryLimit` | Unlimited | Managed allocation in one turn |
| `MaxPages` | Unlimited | Pages open in one context; 16 for untrusted content |
| `MaxActiveTimers` | 1,000 | One page engine |
| `MaxResponseBytes` | 32 MiB | One script `fetch`/XHR response |
| `FetchTimeout` | 30 s | One script fetch redirect chain |
| `MaxDocumentBytes` | 32 MiB | One navigation document |
| `MaxSubresourceBytes` | 8 MiB | One script, module, style, or frame resource |
| `SubresourceTimeout` | 30 s | One subresource |
| `MaxDomNodes` | Unlimited | Document nodes and projected wrappers |
| `MaxFrameDocuments` | 16 | Child-frame documents created per load |
| `MaxImageRequests` | 1,000 | Image requests started per document; `0` fetches none |
| `MaxRedirects` | 20 | One redirect chain |

A turn is one posted page call, one task with its microtasks (such as a timer callback), or one inline script. Parsing XML counts too, in a navigation, `DOMParser` or `innerHTML`.

A call such as `EvaluateAsync` also runs the tasks that are due when its script ends. Together they get `MaxTaskDuration` once more (5 s without a limit), and the page runs the rest after the call. So on a page whose tasks never end, such as a `hashchange` listener that changes the hash again, a call returns its value too, but up to `MaxTaskDuration` after its script has ended, plus the time of the task that runs at that moment.

A call of yours over its budget throws `TimeoutException` or `MemoryLimitExceededException`. A script or callback of the page becomes a `PageErrorKind.BudgetExceeded` in `Page.Errors`. The page stays usable in both cases. A turn over `MemoryLimit` also ends everything the page has pending: its timers and every `then` and `await` that has not run yet. Reload the page if it depends on them. While a page loads, a listener of its `load` over that limit, or one of the other events at the end of a load, also in a frame, fails the navigation with `MemoryLimitExceededException`.

`MaxFrameDocuments` counts every document a frame gets, also `about:blank` and `srcdoc`. A frame that the page moves or puts back loads its document again, and that counts too. The empty document that a frame shows while it loads does not. A frame with a `javascript:`, `mailto:` or `tel:` URL shows an empty document for good, so it counts: raise the limit for a page that makes a new `javascript:` frame for each upload. Over the limit a frame has no document: one frame that is moved more than 15 times ends without one at the default of 16.

The engine limits that `ForUntrustedContent` or `ConfigureEngine` set, `LimitStatements` and `LimitExecutionTime`, start again for each turn and for each call into the engine.

`NavigationOptions.Timeout` limits a whole navigation. [Storage limits](network-and-storage.md#storage-limits) are separate.

## Wait until the network is idle

`WaitForIdleAsync` and `WaitForNetworkIdleAsync` take a timeout of their own. Network idle counts running requests, not timers or animation frames.

A response that the script never reads can keep the network busy: only its first 64 KiB are read ahead. A larger one stays active until the script reads or cancels it.
