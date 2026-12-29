---
title: "Encoding, files and streams"
description: "Give scripts text encoders, blobs, compression and streams, and connect streams to .NET."
---
## Encoding and file objects

`WebApiFeatures.Encoding` provides UTF-8 `TextEncoder` and the Encoding Standard's `TextDecoder` labels. Seven
legacy multibyte encodings—Big5, EUC-JP, EUC-KR, GBK, gb18030, ISO-2022-JP, and Shift_JIS—are recognized but
reported as unsupported. `WebApiFeatures.Base64` adds `atob` and `btoa`.

`WebApiFeatures.Files` adds `Blob`, `File`, `FormData`, `FileReader`, and the event interfaces. `FileReader` needs a pump
before its result is there. `FileReaderSync` does not exist.

<div data-playground>

```js
const reader = new FileReader();
reader.onload = () => console.log(reader.result); // data:text/plain;base64,aGVsbG8=
reader.readAsDataURL(new Blob(["hello"], { type: "text/plain" }));
```

</div>

Blob URLs are available when both files and URLs are enabled:

```javascript
const blob = new Blob(['hello'], { type: 'text/plain' });
const url = URL.createObjectURL(blob);
URL.revokeObjectURL(url);
```

When a network interface is also enabled, fetching a blob URL is answered from this store without using the
network. The store retains the blob until revocation or a global snapshot restore, so long-lived scripts should
always revoke URLs.

## Streams

`WebApiFeatures.Streams` provides readable, writable, transform, byte, BYOB, queuing, piping, teeing, and async
iteration APIs. Callbacks and promise reactions run on the engine thread; Jint starts no stream thread.
Readable, writable, and transform streams are transferable through structured clone rather than serializable.
Both engines must be pumped for a transferred stream to move data. When one of them is disposed or its global
snapshot is restored, the stream in the other engine fails with a `TypeError` once the chunks that have arrived are
read. A `read()` or a `write()` that waits is told of it also when nothing else refers to the stream. A wait for
`closed` alone does not keep a stream alive, and neither does a `pipeTo()` into a transferred stream while its source has
nothing more to give. So keep the stream, its reader or its writer for as long as you wait.

Text transform streams require both `Encoding` and `Streams`. Compression transform streams require both
`Compression` and `Streams`; naming only one half installs neither interface.

Compression supports `gzip`, `deflate` (the ZLIB wrapper), `deflate-raw`, and `brotli`. The .NET 11 asset uses
incremental codecs that reject truncated members, trailing bytes, and concatenated gzip members with a
`TypeError`. The .NET 10 asset retains its stream-based decoder: it detects corrupt input and empty streams,
but can accept truncation, ignore trailing bytes, and decode multiple gzip members.

## Bridging `System.IO.Stream`

```csharp
var engine = new Engine(options =>
    options.UseWebApis(WebApiFeatures.Streams | WebApiFeatures.Encoding));

using var source = File.OpenRead("input.txt");
engine.SetValue("input", engine.WebApi.CreateReadableStream(
    source,
    new HostReadableStreamOptions { LeaveOpen = true }));

var length = await engine.EvaluateAsync("""
    (async () => {
      const reader = input.getReader();
      let total = 0;
      for (;;) {
        const { value, done } = await reader.read();
        if (done) return total;
        total += value.byteLength;
      }
    })()
    """);
```

`CreateReadableStream` and `CreateWritableStream` bridge host streams with backpressure. By default the bridge
owns and closes the host stream; set `LeaveOpen` when the host retains ownership. Do not access a stream
concurrently after handing it to script.

For the opposite direction, use `StartReadableStreamCopy` when the host owns the pump loop, or
`CopyReadableStreamAsync` when an awaitable operation should drive turns. There is intentionally no adapter that
exposes a script `ReadableStream` as a synchronous `System.IO.Stream`, because arbitrary callers could then
enter the engine from the wrong thread.

See [Events and messaging](events-and-messaging.md) for cross-engine transfers and
[Fetch and networking](fetch-and-networking.md) for response body streams.
