---
title: "Web APIs"
description: "Give scripts console, timers, fetch, streams and other APIs that browsers have."
---
Web APIs require .NET 10 or later.

```csharp
var engine = new Engine(options => options
    .UseWebApis(WebApiFeatures.Console | WebApiFeatures.Timers)
    .UseConsole(Console.Out));
```

Nothing is installed by default. `UseWebApis()` enables the default non-network, non-persistent set; outbound
networking, storage, caches, script-registered inbound handlers, and workers require separate grants.
Installation is lazy, non-clobbering, and limited to the principal realm.

Jint never starts a thread to run script. Timers, messages, network completions, and worker communication move
only while the owning engine is pumped. Enabling `fetch`, sockets, or event streams gives script the process's
network position: restrict destinations and sizes, partition state per tenant, and apply
[execution constraints](constraints.md). Jint remains an in-process library, not a security boundary.

## Topics

- [Enable Web APIs](web-apis/enabling.md)
- [Console and timers](web-apis/console-and-timers.md)
- [Events and messaging](web-apis/events-and-messaging.md)
- [Encoding, files and streams](web-apis/encoding-files-and-streams.md)
- [Fetch and networking](web-apis/fetch-and-networking.md)
- [Storage and cache](web-apis/storage-and-cache.md)
- [IndexedDB](web-apis/indexeddb.md)
- [Crypto and performance](web-apis/crypto-and-performance.md)
- [Web Locks](web-apis/locks.md)
- [Workers](web-apis/workers.md)
