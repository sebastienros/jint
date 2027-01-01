#if NET8_0_OR_GREATER
#nullable enable

using System.Reflection;
using System.Text;

namespace Jint.Tests.Wpt;

/// <summary>
/// Runs the vendored web-platform-tests suites — URL, URL Pattern, Encoding, Web Cryptography, Streams,
/// Compression, File API, High Resolution Time, User Timing, HTML's workers, timers, microtask queuing and
/// structured clone, DOM events and aborting, and the network-free half of the Fetch object model — one
/// theory case per <c>.any.js</c> file, under the harness shim in <c>Prelude/testharness-shim.js</c>.
/// </summary>
/// <remarks>
/// <para>
/// <b>The exclusion table is the point of the driver.</b> A test that does not pass has to be named in
/// <see cref="_exclusions"/> with the category it belongs to, and every entry there must match at least one
/// failing test and no passing one — so an entry that has started passing fails the run, and so does one
/// that matches nothing at all, which is what a renamed or deleted case looks like. That is the test262
/// harness's discipline: a fix cannot leave a permanent exemption behind, and neither can a corpus bump.
/// </para>
/// <para>
/// This is https://github.com/sebastienros/jint/issues/3104: the shim, then a corpus at a time. Failures are
/// expected and found; the ones that are not a missing feature are parked under
/// <see cref="WptDivergence.NeedsTriage"/> rather than fixed there, so that the change which first runs a
/// suite is not also the change that moves the engine. The four the URL and Encoding suites found were fixed
/// by https://github.com/sebastienros/jint/issues/3121, and both the WebCryptoAPI corpus found are fixed too:
/// the point at which <c>SubtleCrypto</c> copies its caller's bytes by
/// https://github.com/sebastienros/jint/issues/3179, and ECDH's mismatched-curve error by
/// https://github.com/sebastienros/jint/issues/3180, the one the File API corpus filed by
/// https://github.com/sebastienros/jint/issues/3209 — an <c>Array.prototype.values</c>/<c>keys</c>/
/// <c>entries</c> defect with no web API in it at all — all five the streams corpus filed by
/// https://github.com/sebastienros/jint/issues/3195, the ones groups 3 and 4 of
/// https://github.com/sebastienros/jint/issues/3185 recorded by
/// https://github.com/sebastienros/jint/issues/3212, and the one the workers corpus found — a <c>self</c>
/// installed against <c>Window</c>'s definition for every global including a worker's — by
/// https://github.com/sebastienros/jint/issues/3224. <b>The category is empty, and its emptiness is the
/// signal</b>: its last entry — an empty <c>FormData</c> body, which no browser serializes to nothing either
/// — was never a defect, and https://github.com/sebastienros/jint/issues/3261 moved it to
/// <see cref="WptDivergence.AssertsWhatNothingRequires"/>, the category for a test that asserts what nothing
/// requires of anybody. <c>Vendor/README.md</c> analyses each. It held one entry again for a while — the
/// <c>XMLHttpRequest</c> text response's missing BOM sniff, which <c>encoding/unsupported-encodings.any.js</c>
/// found once the <c>data:</c> arm of scheme fetch let it run (https://github.com/sebastienros/jint/issues/4270)
/// — and https://github.com/sebastienros/jint/issues/4282 fixed it, so it is empty again.
/// </para>
/// <para>
/// <b>A corpus with sub-directories is one suite per directory</b> rather than one for the lot, because
/// <see cref="WptCorpus.TestFiles"/> lists a directory's own files and never descends. That is deliberate: a
/// suite is a theory, a theory is a line in a test report, and thirty-five of them tell a reader which
/// operation went red where a dozen would not. <c>compression/</c>, <c>urlpattern/</c>, <c>hr-time/</c> and
/// <c>user-timing/</c> have a single directory apiece and are therefore one suite apiece.
/// </para>
/// <para>
/// <b>The <c>workers/</c> corpus runs in a lane of its own</b>: its files are the body of a real module
/// worker rather than a script in the driver's engine, because every one of them carries
/// <c>// META: global=worker</c> and would otherwise assert nothing about a worker. See
/// <see cref="WptHarness.RunsInAWorker"/> for how the lane is chosen, <see cref="WptWorkerProvider"/> for the
/// provider and the cooperative pump, and <c>Vendor/README.md</c> for the twenty upstream files the lane
/// still cannot reach.
/// </para>
/// </remarks>
public class WptTestRunner
{
    /// <summary>
    /// Upstream files that are deliberately not vendored, as globs over their path in the wpt tree. Checked
    /// against what <i>is</i> vendored, so a re-vendor that pulls one back in without revisiting the reason
    /// fails rather than silently adding a red suite. <c>Vendor/README.md</c> carries the same table in
    /// prose, with the reason for each.
    /// </summary>
    private static readonly (string Pattern, string Reason)[] _notVendored =
    [
        // idlharness needs /resources/idlharness.js and /resources/WebIDLParser.js — a WebIDL conformance
        // framework of its own, an order of magnitude larger than the shim, and testing a layer Jint's
        // source-generated built-ins do not have. The star before ".any.js" is what reaches WebCryptoAPI's
        // "idlharness.https.any.js" and "idlharness.tentative.https.any.js" as well as the bare spelling the
        // url and encoding suites use.
        ("*/idlharness*.any.js", "needs the WebIDL conformance harness"),

        // The legacy multi-byte decoders, which a sibling change implements:
        // https://github.com/sebastienros/jint/issues/3106. The single-byte families that used to sit here are
        // implemented, and their two files are vendored now — single-byte-decoder.any.js keeps its
        // XMLHttpRequest half excluded per test, because that half asks a wptserve handler to generate the
        // bytes and their charset.
        ("encoding/legacy-mb-*", "legacy multi-byte decoders, issue #3106"),
        ("encoding/iso-2022-jp-decoder.any.js", "legacy multi-byte decoder, issue #3106"),
        ("encoding/replacement-encodings.any.js", "the replacement encoding, issue #3106; also needs XMLHttpRequest"),

        // IdnaTestV2 is a 314 kB conformance corpus for UTS-46 alone. Jint's Idna builds on IdnMapping and
        // documents where that diverges (VerifyDnsLength, CheckHyphens, ICU version skew); running the
        // corpus is an IDNA triage in its own right rather than part of standing the harness up.
        ("url/IdnaTestV2*.any.js", "UTS-46 conformance corpus, its own triage"),

        // ---------------------------------------------------------------- WebCryptoAPI
        // Upstream marks a file ".tentative" when it tests a proposal the specification has not adopted —
        // ML-KEM, ML-DSA, KMAC, cSHAKE, SHA-3, TurboSHAKE, KangarooTwelve, AES-OCB, ChaCha20-Poly1305,
        // Argon2, Ed448/X448. Jint registers what https://w3c.github.io/webcrypto/#algorithm-overview lists
        // and nothing else, so every one of these would be a red file saying only that.
        ("*.tentative.https.any.js", "tests a proposal the specification has not adopted"),

        // Curve25519. The BCL ships neither X25519 nor Ed25519 — there is no ECCurve for them and no
        // primitive to build on — so the files dedicated to those curves are out of scope for a crypto layer
        // written against it. The rows that sit inside a file which is otherwise about something else are
        // excluded one by one instead, under WptDivergence.NeedsCurve25519.
        ("*_Ed25519.https.any.js", "Ed25519: the BCL ships no Curve25519 primitive"),
        ("*_X25519.https.any.js", "X25519: the BCL ships no Curve25519 primitive"),
        ("*/eddsa*", "Ed25519 and Ed448 signatures"),
        ("*/cfrg_curves*", "X25519 and X448 key agreement"),
        ("*/okp_importKey*", "Ed25519/X25519/Ed448/X448 key import"),
        ("*/argon2*", "Argon2, a proposal"),

        // Whole directories, each for one reason. `serialization/` round-trips a CryptoKey through
        // structuredClone, which is the HTML serialization steps for a platform object rather than anything
        // crypto.subtle does; `encap_decap/` is the ML-KEM proposal; `secure_context/` is a .sub.html test
        // for a browsing context; `crashtests/` are regression reproductions rather than assertions; and
        // `tools/` is the corpus's own Python generator.
        ("WebCryptoAPI/serialization/*", "structured-clone of a CryptoKey, not a crypto.subtle operation"),
        ("WebCryptoAPI/encap_decap/*", "ML-KEM key encapsulation, a proposal"),
        ("WebCryptoAPI/secure_context/*", "a .sub.html test for a browsing context"),
        ("WebCryptoAPI/import_export/crashtests/*", "a crashtest rather than an assertion"),
        ("WebCryptoAPI/tools/*", "the corpus's own generator, not a test"),

        // ---------------------------------------------------------------- streams
        // The transferable-streams directory is vendored now that transferring a stream works
        // (https://github.com/sebastienros/jint/issues/3199), but only the one .any.js file it has. The two
        // .window.js tests drive an iframe and a MessagePort helper page, and resources/ is the iframe,
        // worker, shared-worker and service-worker plumbing they and the directory's .html files load — all
        // of it a browsing context, which is what the blanket ".any.js only" rule already excludes; these two
        // rows say so by name because the directory would otherwise look half-vendored by accident.
        ("streams/transferable/*.window.js", "drives an iframe and a worker; there is no browsing context here"),
        ("streams/transferable/resources/*", "the iframe, worker and service-worker pages those tests load"),

        // Upstream's ".tentative" marker again, this time without the ".https." the WebCryptoAPI files carry:
        // the owning-type readable streams, a proposal the Streams Standard has not adopted.
        ("*.tentative.any.js", "tests a proposal the specification has not adopted"),

        // Crash reproductions rather than assertions, the same reason WebCryptoAPI's crashtests are out.
        ("streams/*/crashtests/*", "a crashtest rather than an assertion"),

        // ---------------------------------------------------------------- compression
        // Both fetch a binary fixture out of wpt's `/media/` directory — a 384 kB WebM and, for the second,
        // a WebVTT file as well — and read it back with `response.arrayBuffer()` / `response.bytes()`. The
        // shim's `fetch` is a *text* reader over the vendored tree (see its header), so neither the transport
        // nor the accessor exists here, and vendoring a third of a megabyte of video to compress it would be
        // a strange thing for this corpus to carry. compression-stream.any.js additionally calls `fetch` at
        // file scope, so its failure could not even be a per-test one.
        ("compression/compression-output-length.any.js", "fetches a 384 kB binary media fixture from the wpt server"),
        ("compression/compression-stream.any.js", "fetches binary media fixtures from the wpt server, at file scope"),

        // On targets before .NET 11, the file writes a member plus one trailing byte and never closes the writer, so the second
        // `reader.read()` settles only if the trailing byte errors the stream. It does not here — that is the
        // second of the two divergences DecompressionCodec documents (see WptDivergence.NeedsIncrementalInflater)
        // — so the read waits for input that cannot arrive and the *file* stalls rather than any test failing.
        // A stalled run is a harness error for the whole file, which no per-test exclusion can name. The
        // divergence itself is still asserted, by decompression-corrupt-input.any.js's six excluded rows.
        ("compression/decompression-extra-input.any.js",
            "hangs on the trailing-byte divergence before .NET 11 rather than failing a test"),

        // ---------------------------------------------------------------- urlpattern
        // Byte-identical to urlpattern.any.js — upstream ships both so a browser runs the corpus over http
        // and over https, and Jint has no scheme to be served over. Vendoring it would run the same 370 cases
        // twice and assert nothing the first run did not.
        ("urlpattern/urlpattern.https.any.js", "byte-identical to urlpattern.any.js, which is vendored"),

        // ---------------------------------------------------------------- FileAPI
        // All four POST a FormData to wptserve's `/fetch/api/resources/echo-content.py` and assert on the
        // multipart body that comes back, so they need the fetch object model, an outbound request and the
        // server's own Python handler. Serializing a FormData as multipart/form-data is a fetch body's job
        // and arrives with that feature; WebApiFeatures.Default never includes it.
        ("FileAPI/file/send-file-formdata*.any.js", "posts multipart/form-data to wptserve's echo-content.py"),

        // The FileAPI/url files that are not .any.js: a `.window.js` needs a browsing context, and the rest
        // are documents. Between them they are the two things a blob URL has here and Jint does not — an
        // origin to serialize into the URL, and a lifetime tied to a document being unloaded.
        ("FileAPI/url/*.window.js", "needs a browsing context"),
        ("FileAPI/url/*.html", "needs a document, an iframe or a second global"),

        // FileReaderSync, which FileReaderPrototype documents declining: it is
        // [Exposed=(DedicatedWorker,SharedWorker)] and exists to let a worker block its thread on I/O a
        // window may not block on, and a Blob here is already in memory — so the synchronous interface would
        // be a second spelling of blob.text() and blob.arrayBuffer() whose only distinguishing feature is
        // being unavailable on the main thread. It is a .worker.js file, so the corpus would not reach it in
        // any case.
        ("FileAPI/FileReaderSync.worker.js", "FileReaderSync is declined; see FileReaderPrototype"),

        // ---------------------------------------------------------------- workers
        // Twenty-one files that look like the most runnable thing in the directory and are the least: every
        // single one opens with `importScripts("/resources/testharness.js")` at file scope. A .worker.js is a
        // *classic* worker's top-level script, and Jint runs module workers only — importScripts is present and
        // throws a TypeError, which is the module-worker step the specification itself prescribes. So the file
        // throws before registering a test, and a harness error is for the whole file rather than something a
        // per-test exclusion can name. What they assert about the worker global is asserted instead by the
        // vendored `.any.js` files beside them and by Jint.Tests/Runtime/WebApi/WorkerMechanismTests.cs.
        ("workers/*.worker.js", "a classic worker's top-level script: importScripts at file scope"),

        // SharedWorker and its global, which Jint does not have — the design records it as still open, needing
        // a cross-engine name registry. `global=sharedworker` files cannot even be run in the worker lane:
        // there is no shared worker to be the global of.
        ("workers/SharedWorker-*.any.js", "SharedWorker is not implemented"),
        ("workers/semantics/interface-objects/*", "global=sharedworker, and the .worker.js pair above"),

        // Upstream's own tutorial directory, and it teaches wpt rather than testing an engine: general.any.js
        // is two tests, the second of which asserts
        // `location.pathname === "/workers/examples/general.any.worker.js"` — the path of the glue script the
        // wpt server generates for a `.any.js` file. There is no server here to generate one. onconnect.any.js
        // beside it is global=sharedworker.
        ("workers/examples/*", "upstream's tutorial: asserts the wpt server's own generated glue, and a SharedWorker"),

        // `.sub.` is server-side substitution: wptserve rewrites {{host}}/{{ports[…]}} into a *second* origin
        // before serving the file. WptServer performs the substitution now — see WptServerFiles — but it has
        // one loopback origin to substitute, so these read as same-origin and assert nothing.
        // Worker-location.sub.any.js additionally asserts every member of a WorkerLocation, which is the
        // declined feature below.
        ("workers/Worker-location.sub.any.js", "needs a second origin substituted into it, and a WorkerLocation"),
        ("workers/interfaces/WorkerUtils/importScripts/*", "classic-worker importScripts, most of it .sub. as well"),
        ("workers/importscripts_mime*.any.js", "classic-worker importScripts, over server-chosen MIME types"),

        // The only file in the directory whose whole assertion is `location === location`. The harness shim
        // installs a stub `location` of its own — `/common/subset-tests.js` reads `location.search` to pick a
        // shard — so a vendored copy would pass against the shim while Jint deliberately has no WorkerLocation
        // at all (the worker's script name is its Module.Location). A test that can only assert the harness is
        // worse than no test, which is why this is a not-vendored row and not an exclusion.
        ("workers/interfaces/WorkerGlobalScope/location/*", "would assert the shim's own stub location"),

        // The module-worker corpus is vendored now: sebastienros/jint#3195 gave the worker global a real
        // DedicatedWorkerGlobalScope prototype chain, so the sniff every one of the nine fixtures opens with —
        // `if ('DedicatedWorkerGlobalScope' in self && self instanceof DedicatedWorkerGlobalScope)` — takes the
        // branch that installs its onmessage handler, and the file answers instead of hanging. What stays out
        // is only what needs a wpt server. Two of the nine cases name one of these, and reach the test's own
        // onerror path rather than stalling, so they are named individually in the exclusion table.
        ("workers/modules/*.sub.js", "needs wptserve substitution for a cross-origin import"),
        ("workers/modules/resources/*.py", "a wptserve handler: a redirect, a credentials echo, a referrer echo"),
        ("workers/modules/resources/static-import-redirect-worker.js", "imports through redirect.py, a wptserve handler"),

        // The rest of the directory. `.window.js` and `.html` are a browsing context, the shared-worker files
        // need a SharedWorker, and the blob-url and data-url siblings need URL.createObjectURL and a data:
        // module loader on top of that.
        ("workers/modules/*.window.js", "drives a window; there is no browsing context here"),
        ("workers/modules/shared-worker-*", "SharedWorker is not implemented"),
        ("workers/modules/dedicated-worker-import-blob-url.any.js", "needs URL.createObjectURL"),
        ("workers/modules/dedicated-worker-import-data-url.any.js", "needs a data: module loader"),
        ("workers/modules/resources/*data-url*", "needs a data: module loader"),
        ("workers/modules/resources/*block-cross-origin*", "needs a second origin"),
        ("workers/modules/resources/*credentials-checker*", "needs a wptserve credentials handler"),
        ("workers/modules/resources/*referrer-checker*", "needs a wptserve referrer handler"),

        // ------------------------------------------- hr-time, user-timing and the performance timeline
        // Every row is about resource timing: the file opens by calling setResourceTimingBufferSize(0) so that
        // a later fetch counts as a dropped entry, and each of its five tests then asserts a
        // droppedEntriesCount that only a resource entry can produce. The observer's own dropped-entry
        // plumbing is implemented and exercised by WebApiPerformanceObserverTests instead, over a mark buffer
        // driven past its cap.
        ("performance-timeline/droppedentriescount.any.js", "needs resource timing and setResourceTimingBufferSize"),

        // Two of its three tests read `self.location.protocol` and `self.location.host` and expect the
        // resource entry for testharness.js itself; there is no document to have fetched one.
        ("performance-timeline/case-sensitivity.any.js",
            "needs resource timing entries and a document location; user-timing/case-sensitivity.any.js asserts the same case rule over marks"),

        // It asserts that two consecutive readings differ by at least 5 microseconds, which is an assertion
        // that the clock is *coarse*. PerformancePrototype records the opposite as a deliberate divergence:
        // an embedded engine has no cross-origin data to protect, so the readings are whatever the host's
        // TimeProvider gives — on Windows a 100-nanosecond Stopwatch tick — and how far apart two of them
        // land would depend on how long an interpreted call happened to take.
        ("performance-timeline/webtiming-resolution.any.js", "asserts a coarsened clock, which PerformancePrototype declines"),

        // ---------------------------------------------------------------- html/webappapis
        // setTimeout's string handler, which TimerFunctions documents declining: compiling the string is eval
        // by another name and reachable even where a host disabled string compilation, so it is a TypeError
        // here as it is in Node. This file's whole subject is that form, and it uses it at file scope.
        ("html/webappapis/timers/evil-spec-example.any.js",
            "setTimeout's string handler, which TimerFunctions declines"),

        // ---------------------------------------------------------------- fetch
        // request/ used to be out in its entirety, for one reason: every file in it builds its Request from a
        // *relative* url — "", "./", "../resources/…" — and there was no API base URL to resolve one against.
        // Options.WebApi.Fetch.BaseUrl is that URL, the driver hands every server-lane engine the one its own
        // server really serves the file at, and twelve of the directory's files are now vendored. What is left
        // is out for the feature each one is actually about.
        ("fetch/api/request/request-cache*", "an HTTP cache, and the `cache` init member RequestConstructor documents accepting and ignoring"),
        ("fetch/api/request/request-headers.any.js", "the forbidden request-header names, which HeadersGuard documents declining to enforce"),
        ("fetch/api/request/request-init-priority.any.js", "the `priority` init member, accepted and ignored like `mode` and `cache`"),
        ("fetch/api/request/request-keepalive*", "the `keepalive` init member, and get-host-info substitution at file scope"),
        ("fetch/api/request/request-reset-attributes.https.html", "a document, and the browser request members this engine has not"),
        ("fetch/api/request/url-encoding.html", "a document"),
        ("fetch/api/request/*.sub.html", "wptserve substitutes a second origin into the file before serving it"),
        ("fetch/api/request/destination/*", "the fetch destination, which this implementation has no model for"),
        ("fetch/api/request/multi-globals/*", "several realms with documents in them"),
        ("fetch/api/request/resources/*", "the handlers and helpers only the files above use"),
        ("fetch/api/request/WEB_FEATURES.yml", "upstream metadata, not a test"),

        // The rest of fetch/api/ used to be one sentence — "a client talking to wptserve" — over seven
        // directory globs. WptServer is that client's server now (see its class remarks), so the sentence no
        // longer covers what it did: every row below states the *engine* feature the file needs, and where a
        // row still says "server" it names the handler shape nothing here reproduces. The census behind the
        // split is in Vendor/README.md; what the server unlocked left this table for the suite arrays.
        ("fetch/api/crashtests/*", "a crashtest rather than an assertion"),

        // ---- whole directories, none of which a server would have helped
        // Every one of the 21 files in cors/ is about the CORS request mode: `mode: "cors"`, a preflight, the
        // Access-Control-* response headers, an opaque filtered response, and a second origin to be
        // cross-origin *to*. The engine of this lane enforces CORS only for a browser host and has no origin of
        // its own, and the server has one, so there is nothing for these files to assert against and a server
        // would only let them fail more slowly.
        ("fetch/api/cors/*", "the CORS request mode and a second origin, which this implementation has no model for"),

        // A cookie jar (SocketsHttpHandler's UseCookies is deliberately off — a jar shared by every engine in
        // the process would be a cross-tenant channel), HTTP authentication, and the `credentials` init member
        // above.
        ("fetch/api/credentials/*", "cookies, HTTP authentication and the credentials mode"),

        // Not one .any.js file: the directory is .html documents, their .headers sidecars and the .js they
        // load. It is Content-Security-Policy and Referrer-Policy applied to a *document*, so it is out for
        // what the rest of the corpus's .html files are out for and would be even with a server.
        ("fetch/api/policies/*", "CSP and Referrer-Policy on a document; the directory holds no .any.js at all"),

        // ---- abort/
        // The relative-url reason this directory used to give is gone with Options.WebApi.Fetch.BaseUrl, so
        // each file now says what it actually needs. All three were run to find out, and the third —
        // request.any.js — is vendored (#3619): the five rows it could not pass were #3618's defect rather
        // than anything about aborting, and it needs no exclusion now that they are fixed.
        ("fetch/api/abort/general.any.js", "/common/get-host-info.sub.js at file scope: wptserve's server-side substitution"),
        ("fetch/api/abort/cache.https.any.js", "the Cache API, which the driver's engine does not enable"),
        ("fetch/api/abort/*.html", "a document"),
        ("fetch/api/abort/*.window.js", "a browsing context"),
        ("fetch/api/abort/*.sub.any.js", "wptserve substitutes a second origin into the file before serving it"),

        // ---- basic/, file by file, now that nine of its 31 files are vendored
        // Server-shaped, but not this server: each needs a handler this one deliberately does not reproduce.
        ("fetch/api/basic/conditional-get.any.js", "an HTTP cache: ETag revalidation through cache.py"),
        ("fetch/api/basic/error-after-response.any.js", "bad-chunk-encoding.py: a deliberately malformed chunked body"),
        ("fetch/api/basic/header-value-combining.any.js", "/xhr/resources/*.asis: raw responses served byte for byte"),
        ("fetch/api/basic/header-value-null-byte.any.js", "/xhr/resources/parse-headers.py"),
        ("fetch/api/basic/request-headers-case.any.js", "/xhr/resources/echo-headers.py"),
        ("fetch/api/basic/http-response-code.any.js", "the connection-pool partition-key handler, and get-host-info substitution"),
        ("fetch/api/basic/request-upload.any.js", "echo-content.py plus a streaming upload and a second origin"),

        // Engine features rather than endpoints.
        ("fetch/api/basic/gc.any.js", "/common/gc.js and a garbageCollect() the engine does not expose"),
        ("fetch/api/basic/mode-same-origin.any.js", "the CORS request mode and a second origin"),
        ("fetch/api/basic/referrer.any.js", "get-host-info substitution at file scope, for the cross-origin half of the referrer policy table"),
        ("fetch/api/basic/request-forbidden-headers.any.js", "the forbidden-header names, which this implementation does not filter"),
        ("fetch/api/basic/request-headers.any.js", "asserts the Accept and Accept-Language a browser adds; see NeedsBrowserRequestHeaders"),

        // ---- body/
        // The other two files in the directory are vendored: they build their own Request and Response and
        // never ask for a URL, which is why the old "needs a wpt server" glob was wrong about them.
        ("fetch/api/body/textstream.any.js", "Response.prototype.textStream, a Fetch pull the standard has not merged"),

        // ---- redirect/, file by file, now that four of its 15 files are vendored
        ("fetch/api/redirect/redirect-back-to-original-origin.any.js", "the CORS request mode and a second origin"),
        ("fetch/api/redirect/redirect-mode.any.js", "a second origin, and the opaqueredirect filtered response"),
        ("fetch/api/redirect/redirect-origin.any.js", "a second origin"),
        ("fetch/api/redirect/redirect-referrer.any.js", "a Referer header, which an engine with no document never sends"),
        ("fetch/api/redirect/redirect-referrer-override.any.js", "a Referer header and a Referrer-Policy the redirect handler sets"),
        ("fetch/api/redirect/redirect-schemes.any.js", "redirects to blob: and other schemes, and get-host-info substitution"),
        ("fetch/api/redirect/redirect-to-dataurl.any.js", "/common/get-host-info.sub.js at file scope, loaded unsubstituted: every redirect URL would be unparsable, which is the TypeError all five rows expect — a pass without a request. DataUrlFetchTests pins the behaviour instead"),

        // ---- what the ".sub." and ".h2." spellings mean, wherever they appear under fetch/
        // `.sub.` is wptserve rewriting {{host}} and {{ports[…]}} into a *second* origin before serving the
        // file, and one origin is all this server has however faithfully it substitutes. `.h2.` needs an
        // HTTP/2 server, which this one is not — it speaks HTTP/1.1 on a raw socket, which is what lets it
        // trickle a body.
        ("fetch/api/basic/mode-no-cors.sub.any.js", "wptserve substitutes a second origin into the file before serving it"),
        ("fetch/api/basic/response-url.sub.any.js", "wptserve substitutes a second origin into the file before serving it"),
        ("fetch/api/basic/scheme-blob.sub.any.js", "wptserve substitutes a second origin into the file before serving it"),
        ("fetch/api/basic/scheme-others.sub.any.js", "wptserve substitutes a second origin into the file before serving it"),
        ("fetch/api/*/*.h2.any.js", "needs an HTTP/2 server"),
        ("fetch/api/*/*keepalive*", "the keepalive init member, and a window creating iframes"),

        // ---- headers/ and response/, the rows the server did not reach
        ("fetch/api/headers/headers-no-cors.any.js", "the \"no-cors\" request mode, which this implementation has no model for"),
        ("fetch/api/response/response-blob-realm.any.js", "needs a document and a second realm"),

        // The xhr corpus. Nineteen of its files are about CORS and one is about credentials across
        // origins; an engine has one origin and no CORS model, so there is nothing in them to run. The
        // other five each fail to produce a report at all rather than failing a test, which is the line
        // between this table and the exclusion table.
        ("xhr/access-control-*", "cross-origin: every one of them fetches get_host_info().HTTP_REMOTE_ORIGIN"),
        ("xhr/cors-*", "cross-origin, and preflight besides"),
        ("xhr/event-upload-progress*", "cross-origin: it uploads to a second origin to see the progress events"),
        ("xhr/xhr-authorization-redirect.any.js", "cross-origin: it follows a redirect to a second origin with an Authorization header"),
        ("xhr/idlharness.any.js", "needs idlharness.js and a WebIDL parser, which the harness shim does not have"),
        ("xhr/send-data-sharedarraybuffer.any.js", "needs WebAssembly.Memory, which Jint declines by design"),
        ("xhr/abort-after-timeout.any.js", "its one test asks for /common/blank.html?pipe=trickle(d1), a wptserve pipe directive the driver's server does not implement"),

        ("xhr/xhr-timeout-longtask.any.js", "its outcome still depends on the machine. The deadline is a task on the engine's timer queue since #3627, so it can no longer fire *during* the 200 ms busy-wait — but the file also needs the 100 ms response to have arrived before that wait ends, and a loaded runner cannot promise that: when the body lands after the loop, the deadline behind it is due and the file's assert_unreached fires. It passed on Linux and failed on macOS in the same run"),

        // ---------------------------------------------------------------- web locks
        // Two files whose whole subject is a context this engine does not have and must not pretend to.
        // `[SecureContext]` is WebIDL's gate on an origin and a transport, and an embedded engine has
        // neither — LockManagerConstructor records the decision — so the feature is present exactly when its
        // flag names it. One file would therefore assert an API that is there and the other an
        // `isSecureContext` that is not; `assert_idl_attribute` is not in the shim either.
        ("web-locks/non-secure-context.any.js", "asserts the API is absent, which is a secure-context rule this engine does not have"),
        ("web-locks/secure-context.https.any.js", "asserts self.isSecureContext, and uses assert_idl_attribute"),

        // A browsing context in every case: frames, opaque origins, clientIds across windows, query ordering
        // and workers.html. The `.html` glob reaches resources/ too, which is the iframe, window and
        // service-worker pages those documents load. `storage-buckets.tentative.https.any.js` and
        // `idlharness.https.any.js` are covered by the two globs above.
        ("web-locks/*.html", "a document, and there is no browsing context in this lane"),
        ("web-locks/windows.https.window.js", "a .window.js needs a browsing context"),
        ("web-locks/bfcache/*", "the back/forward cache; three of its five files are .tentative as well"),
        ("web-locks/crashtests/*", "a crashtest rather than an assertion"),
        ("web-locks/resources/*worker*.js", "classic worker and service-worker scripts, the workers/*.worker.js shape"),

        // ---------------------------------------------------------------- resources/ and common/
        // The two shared roots hold helpers rather than tests, and the rule for them is the rule for every
        // other directory: vendor what something references, and say why for the rest. What is vendored is
        // the harness a page loads (testharness.js, testdriver.js and its two companions), the host-info
        // helper 68 of the browser lane's files include, and three fixtures. These are the referenced files
        // that are still out.
        ("resources/idlharness.js", "the WebIDL conformance harness, out for the reason its .any.js files are"),
        ("common/*.py", "a wptserve handler — slow.py and redirect.py are Python, not files to serve"),
        ("common/reftest-wait.js", "a reftest's rendering handshake; there is nothing to render"),
        ("common/dispatcher/*", "a cross-context message bus built on a wptserve stash handler"),
        ("common/security-features/*", "the referrer-policy and mixed-content generators, and a second origin"),
    ];

    /// <summary>
    /// The lowest number of tests each file must produce. A suite whose corpus stopped being embedded, or
    /// whose registration loop threw after the first case, would otherwise be a green run of nothing. The
    /// figures are the counts observed at the pinned commit, rounded down, so a corpus bump that adds cases
    /// needs no edit and one that halves a file does.
    /// </summary>
    private static readonly Dictionary<string, int> _minimumTests = new(StringComparer.Ordinal)
    {
        ["url/historical.any.js"] = 5,
        ["url/url-constructor.any.js"] = 800,
        ["url/url-origin.any.js"] = 350,
        ["url/url-searchparams.any.js"] = 4,
        ["url/url-setters-stripping.any.js"] = 200,
        ["url/url-setters.any.js"] = 250,
        ["url/url-statics-canparse.any.js"] = 5,
        ["url/url-statics-parse.any.js"] = 5,
        ["url/url-tojson.any.js"] = 1,
        ["url/urlencoded-parser.any.js"] = 90,
        ["url/urlsearchparams-append.any.js"] = 4,
        ["url/urlsearchparams-constructor.any.js"] = 25,
        ["url/urlsearchparams-delete.any.js"] = 6,
        ["url/urlsearchparams-foreach.any.js"] = 5,
        ["url/urlsearchparams-get.any.js"] = 2,
        ["url/urlsearchparams-getall.any.js"] = 2,
        ["url/urlsearchparams-has.any.js"] = 4,
        ["url/urlsearchparams-set.any.js"] = 2,
        ["url/urlsearchparams-size.any.js"] = 3,
        ["url/urlsearchparams-sort.any.js"] = 15,
        ["url/urlsearchparams-stringifier.any.js"] = 12,

        ["encoding/api-basics.any.js"] = 6,
        ["encoding/api-invalid-label.any.js"] = 3000,
        ["encoding/api-replacement-encodings.any.js"] = 5,
        ["encoding/api-surrogates-utf8.any.js"] = 5,
        ["encoding/encodeInto.any.js"] = 100,
        ["encoding/textdecoder-arguments.any.js"] = 4,
        ["encoding/textdecoder-byte-order-marks.any.js"] = 3,
        ["encoding/textdecoder-copy.any.js"] = 2,
        ["encoding/textdecoder-eof.any.js"] = 2,
        ["encoding/textdecoder-fatal-streaming.any.js"] = 2,
        ["encoding/textdecoder-fatal.any.js"] = 30,
        ["encoding/textdecoder-ignorebom.any.js"] = 4,
        ["encoding/textdecoder-labels.any.js"] = 200,
        ["encoding/textdecoder-mistakes.any.js"] = 80,
        ["encoding/textdecoder-streaming.any.js"] = 30,
        ["encoding/textdecoder-utf16-surrogates.any.js"] = 8,
        ["encoding/textencoder-constructor-non-utf.any.js"] = 70,
        ["encoding/textencoder-utf16-surrogates.any.js"] = 6,
        ["encoding/unsupported-encodings.any.js"] = 14,

        ["WebCryptoAPI/crypto_key_cached_slots.https.any.js"] = 2,
        ["WebCryptoAPI/getRandomValues.any.js"] = 30,
        ["WebCryptoAPI/historical.any.js"] = 3,
        ["WebCryptoAPI/normalize-algorithm-name.https.any.js"] = 4,
        ["WebCryptoAPI/randomUUID.https.any.js"] = 3,

        ["WebCryptoAPI/derive_bits_keys/derive_key_and_encrypt.https.any.js"] = 5,
        ["WebCryptoAPI/derive_bits_keys/derived_bits_length.https.any.js"] = 40,
        ["WebCryptoAPI/derive_bits_keys/ecdh_bits.https.any.js"] = 35,
        ["WebCryptoAPI/derive_bits_keys/ecdh_keys.https.any.js"] = 30,
        ["WebCryptoAPI/derive_bits_keys/hkdf.https.any.js"] = 3500,
        ["WebCryptoAPI/derive_bits_keys/pbkdf2.https.any.js"] = 8500,

        ["WebCryptoAPI/digest/digest.https.any.js"] = 110,

        ["WebCryptoAPI/encrypt_decrypt/aes_cbc.https.any.js"] = 60,
        ["WebCryptoAPI/encrypt_decrypt/aes_ctr.https.any.js"] = 50,
        ["WebCryptoAPI/encrypt_decrypt/aes_gcm.https.any.js"] = 550,
        ["WebCryptoAPI/encrypt_decrypt/aes_gcm_256_iv.https.any.js"] = 550,
        ["WebCryptoAPI/encrypt_decrypt/rsa_oaep.https.any.js"] = 180,

        ["WebCryptoAPI/generateKey/failures_AES-CBC.https.any.js"] = 680,
        ["WebCryptoAPI/generateKey/failures_AES-CTR.https.any.js"] = 680,
        ["WebCryptoAPI/generateKey/failures_AES-GCM.https.any.js"] = 680,
        ["WebCryptoAPI/generateKey/failures_AES-KW.https.any.js"] = 230,
        ["WebCryptoAPI/generateKey/failures_ECDH.https.any.js"] = 170,
        ["WebCryptoAPI/generateKey/failures_ECDSA.https.any.js"] = 140,
        ["WebCryptoAPI/generateKey/failures_HMAC.https.any.js"] = 430,
        ["WebCryptoAPI/generateKey/failures_RSA-OAEP.https.any.js"] = 340,
        ["WebCryptoAPI/generateKey/failures_RSA-PSS.https.any.js"] = 110,
        ["WebCryptoAPI/generateKey/failures_RSASSA-PKCS1-v1_5.https.any.js"] = 110,
        ["WebCryptoAPI/generateKey/failures_bad_algorithm.https.any.js"] = 350,
        ["WebCryptoAPI/generateKey/successes_AES-CBC.https.any.js"] = 280,
        ["WebCryptoAPI/generateKey/successes_AES-CTR.https.any.js"] = 280,
        ["WebCryptoAPI/generateKey/successes_AES-GCM.https.any.js"] = 280,
        ["WebCryptoAPI/generateKey/successes_AES-KW.https.any.js"] = 70,
        ["WebCryptoAPI/generateKey/successes_ECDH.https.any.js"] = 100,
        ["WebCryptoAPI/generateKey/successes_ECDSA.https.any.js"] = 80,
        ["WebCryptoAPI/generateKey/successes_HMAC.https.any.js"] = 190,
        ["WebCryptoAPI/generateKey/successes_RSA-OAEP.https.any.js"] = 150,
        ["WebCryptoAPI/generateKey/successes_RSA-PSS.https.any.js"] = 36,
        ["WebCryptoAPI/generateKey/successes_RSASSA-PKCS1-v1_5.https.any.js"] = 36,

        ["WebCryptoAPI/import_export/ec_importKey.https.any.js"] = 260,
        ["WebCryptoAPI/import_export/ec_importKey_failures_ECDH.https.any.js"] = 900,
        ["WebCryptoAPI/import_export/ec_importKey_failures_ECDSA.https.any.js"] = 900,
        ["WebCryptoAPI/import_export/rsa_importKey.https.any.js"] = 1000,
        ["WebCryptoAPI/import_export/symmetric_importKey.https.any.js"] = 600,

        ["WebCryptoAPI/sign_verify/ecdsa.https.any.js"] = 320,
        ["WebCryptoAPI/sign_verify/hmac.https.any.js"] = 65,
        ["WebCryptoAPI/sign_verify/rsa_pkcs.https.any.js"] = 65,
        ["WebCryptoAPI/sign_verify/rsa_pss.https.any.js"] = 140,

        ["WebCryptoAPI/wrapKey_unwrapKey/wrapKey_unwrapKey.https.any.js"] = 230,

        ["streams/queuing-strategies.any.js"] = 18,

        ["streams/readable-streams/async-iterator.any.js"] = 36,
        ["streams/readable-streams/bad-strategies.any.js"] = 8,
        ["streams/readable-streams/bad-underlying-sources.any.js"] = 19,
        ["streams/readable-streams/cancel.any.js"] = 11,
        ["streams/readable-streams/constructor.any.js"] = 1,
        ["streams/readable-streams/count-queuing-strategy-integration.any.js"] = 4,
        ["streams/readable-streams/default-reader.any.js"] = 26,
        ["streams/readable-streams/floating-point-total-queue-size.any.js"] = 4,
        ["streams/readable-streams/from.any.js"] = 45,
        ["streams/readable-streams/garbage-collection.any.js"] = 5,
        ["streams/readable-streams/general.any.js"] = 34,
        ["streams/readable-streams/patched-global.any.js"] = 5,
        ["streams/readable-streams/reentrant-strategies.any.js"] = 10,
        ["streams/readable-streams/tee.any.js"] = 23,
        ["streams/readable-streams/templated.any.js"] = 81,

        ["streams/readable-byte-streams/bad-buffers-and-views.any.js"] = 21,
        ["streams/readable-byte-streams/construct-byob-request.any.js"] = 16,
        ["streams/readable-byte-streams/enqueue-with-detached-buffer.any.js"] = 1,
        ["streams/readable-byte-streams/general.any.js"] = 90,
        ["streams/readable-byte-streams/non-transferable-buffers.any.js"] = 4,
        ["streams/readable-byte-streams/patched-global.any.js"] = 1,
        ["streams/readable-byte-streams/read-min.any.js"] = 21,
        ["streams/readable-byte-streams/respond-after-enqueue.any.js"] = 3,
        ["streams/readable-byte-streams/tee.any.js"] = 36,
        ["streams/readable-byte-streams/templated.any.js"] = 30,

        ["streams/writable-streams/aborting.any.js"] = 58,
        ["streams/writable-streams/bad-strategies.any.js"] = 7,
        ["streams/writable-streams/bad-underlying-sinks.any.js"] = 14,
        ["streams/writable-streams/byte-length-queuing-strategy.any.js"] = 1,
        ["streams/writable-streams/close.any.js"] = 23,
        ["streams/writable-streams/constructor.any.js"] = 13,
        ["streams/writable-streams/count-queuing-strategy.any.js"] = 3,
        ["streams/writable-streams/error.any.js"] = 5,
        ["streams/writable-streams/floating-point-total-queue-size.any.js"] = 4,
        ["streams/writable-streams/garbage-collection.any.js"] = 1,
        ["streams/writable-streams/general.any.js"] = 16,
        ["streams/writable-streams/properties.any.js"] = 8,
        ["streams/writable-streams/reentrant-strategy.any.js"] = 7,
        ["streams/writable-streams/start.any.js"] = 8,
        ["streams/writable-streams/write.any.js"] = 13,

        ["streams/transform-streams/backpressure.any.js"] = 14,
        ["streams/transform-streams/cancel.any.js"] = 11,
        ["streams/transform-streams/errors.any.js"] = 18,
        ["streams/transform-streams/flush.any.js"] = 6,
        ["streams/transform-streams/general.any.js"] = 23,
        ["streams/transform-streams/lipfuzz.any.js"] = 18,
        ["streams/transform-streams/patched-global.any.js"] = 2,
        ["streams/transform-streams/properties.any.js"] = 6,
        ["streams/transform-streams/reentrant-strategies.any.js"] = 11,
        ["streams/transform-streams/strategies.any.js"] = 10,
        ["streams/transform-streams/terminate.any.js"] = 6,

        ["streams/piping/abort.any.js"] = 29,
        ["streams/piping/close-propagation-backward.any.js"] = 16,
        ["streams/piping/close-propagation-forward.any.js"] = 27,
        ["streams/piping/error-propagation-backward.any.js"] = 31,
        ["streams/piping/error-propagation-forward.any.js"] = 28,
        ["streams/piping/flow-control.any.js"] = 5,
        ["streams/piping/general-addition.any.js"] = 1,
        ["streams/piping/general.any.js"] = 14,
        ["streams/piping/multiple-propagation.any.js"] = 9,
        ["streams/piping/pipe-through.any.js"] = 38,
        ["streams/piping/then-interception.any.js"] = 2,
        ["streams/piping/throwing-options.any.js"] = 8,
        ["streams/piping/transform-streams.any.js"] = 1,

        ["streams/transferable/transform-stream-members.any.js"] = 4,

        ["compression/compression-bad-chunks.any.js"] = 28,
        ["compression/compression-constructor-error.any.js"] = 3,
        ["compression/compression-including-empty-chunk.any.js"] = 12,
        ["compression/compression-large-flush-output.any.js"] = 4,
        ["compression/compression-multiple-chunks.any.js"] = 60,
        ["compression/compression-with-detach.any.js"] = 1,
        ["compression/decompression-bad-chunks.any.js"] = 36,
        ["compression/decompression-buffersource.any.js"] = 48,
        ["compression/decompression-constructor-error.any.js"] = 3,
        ["compression/decompression-correct-input.any.js"] = 4,
        ["compression/decompression-corrupt-input.any.js"] = 29,
        ["compression/decompression-empty-input.any.js"] = 4,
        ["compression/decompression-split-chunk.any.js"] = 60,
        ["compression/decompression-uint8array-output.any.js"] = 4,
        ["compression/decompression-with-detach.any.js"] = 1,

        // 369 entries in resources/urlpatterntestdata.json plus the promise_test that loads it. Rounded
        // down, because this one really is a corpus and upstream adds rows to it.
        ["urlpattern/urlpattern.any.js"] = 350,
        ["urlpattern/urlpattern-constructor.any.js"] = 2,
        ["urlpattern/urlpattern-hasregexpgroups.any.js"] = 1,

        ["FileAPI/blob/Blob-array-buffer.any.js"] = 5,
        ["FileAPI/blob/Blob-bytes.any.js"] = 5,
        ["FileAPI/blob/Blob-constructor-detached-buffer.any.js"] = 4,
        ["FileAPI/blob/Blob-constructor-endings.any.js"] = 11,
        ["FileAPI/blob/Blob-constructor.any.js"] = 70,
        ["FileAPI/blob/Blob-newobject.any.js"] = 4,
        ["FileAPI/blob/Blob-slice-overflow.any.js"] = 4,
        ["FileAPI/blob/Blob-slice.any.js"] = 150,
        ["FileAPI/blob/Blob-stream.any.js"] = 6,
        ["FileAPI/blob/Blob-text.any.js"] = 8,
        ["FileAPI/blob/Blob-textStream.any.js"] = 8,

        ["FileAPI/file/File-constructor-endings.any.js"] = 11,
        ["FileAPI/file/File-constructor.any.js"] = 49,

        ["FileAPI/unicode.any.js"] = 4,
        ["FileAPI/fileReader.any.js"] = 4,

        ["FileAPI/reading-data-section/Determining-Encoding.any.js"] = 6,
        ["FileAPI/reading-data-section/FileReader-event-handler-attributes.any.js"] = 6,
        ["FileAPI/reading-data-section/FileReader-multiple-reads.any.js"] = 6,
        ["FileAPI/reading-data-section/filereader_abort.any.js"] = 3,
        ["FileAPI/reading-data-section/filereader_error.any.js"] = 1,
        ["FileAPI/reading-data-section/filereader_events.any.js"] = 2,
        ["FileAPI/reading-data-section/filereader_readAsArrayBuffer.any.js"] = 1,
        ["FileAPI/reading-data-section/filereader_readAsBinaryString.any.js"] = 1,
        ["FileAPI/reading-data-section/filereader_readAsDataURL.any.js"] = 4,
        ["FileAPI/reading-data-section/filereader_readAsText.any.js"] = 2,
        ["FileAPI/reading-data-section/filereader_readAsText_blob_type_charset.any.js"] = 3,
        ["FileAPI/reading-data-section/filereader_readystate.any.js"] = 1,
        ["FileAPI/reading-data-section/filereader_result.any.js"] = 12,

        ["FileAPI/url/url-format.any.js"] = 6,
        ["FileAPI/url/url-with-fetch.any.js"] = 16,
        ["FileAPI/url/url-with-xhr.any.js"] = 14,

        // Small numbers, because these files are small: the worker corpus asks one question per file about the
        // global it is running in, and the floor is what proves the file reached a worker at all rather than
        // failing to start one.
        ["workers/Worker-base64.any.js"] = 1,
        ["workers/Worker-constructor-proto.any.js"] = 1,
        ["workers/Worker-custom-event.any.js"] = 1,
        ["workers/Worker-formdata.any.js"] = 1,
        ["workers/Worker-replace-event-handler.any.js"] = 1,
        ["workers/Worker-replace-global-constructor.any.js"] = 1,
        ["workers/Worker-replace-self.any.js"] = 1,
        ["workers/WorkerNavigator-hardware-concurrency.any.js"] = 1,
        ["workers/WorkerNavigator.any.js"] = 1,
        ["workers/interfaces/WorkerGlobalScope/self.any.js"] = 4,
        ["workers/modules/dedicated-worker-import.any.js"] = 9,
        ["workers/semantics/multiple-workers/exposure.any.js"] = 2,

        ["encoding/single-byte-decoder.any.js"] = 330,
        ["encoding/textdecoder-fatal-single-byte.any.js"] = 7000,

        ["hr-time/basic.any.js"] = 5,
        ["hr-time/monotonic-clock.any.js"] = 2,

        ["user-timing/buffered-flag.any.js"] = 2,
        ["user-timing/case-sensitivity.any.js"] = 1,
        ["user-timing/clear_all_marks.any.js"] = 1,
        ["user-timing/clear_all_measures.any.js"] = 1,
        ["user-timing/clear_non_existent_mark.any.js"] = 1,
        ["user-timing/clear_non_existent_measure.any.js"] = 1,
        ["user-timing/clear_one_mark.any.js"] = 1,
        ["user-timing/clear_one_measure.any.js"] = 1,
        ["user-timing/entry_type.any.js"] = 2,
        ["user-timing/mark-entry-constructor.any.js"] = 6,
        ["user-timing/mark-errors.any.js"] = 10,
        ["user-timing/mark-l3.any.js"] = 1,
        ["user-timing/mark-measure-return-objects.any.js"] = 5,
        ["user-timing/mark.any.js"] = 22,
        ["user-timing/measure-l3.any.js"] = 3,
        ["user-timing/measure-with-dict.any.js"] = 2,
        ["user-timing/measure_syntax_err.any.js"] = 5,
        ["user-timing/structured-serialize-detail.any.js"] = 9,
        ["user-timing/supported-usertiming-types.any.js"] = 3,
        ["user-timing/user_timing_exists.any.js"] = 4,

        ["performance-timeline/buffered-flag-after-timeout.any.js"] = 1,
        ["performance-timeline/buffered-flag-observer.any.js"] = 1,
        ["performance-timeline/multiple-buffered-flag-observers.any.js"] = 1,
        ["performance-timeline/observer-buffered-false.any.js"] = 1,
        ["performance-timeline/performanceentry-tojson.any.js"] = 1,
        ["performance-timeline/po-callback-mutate.any.js"] = 1,
        ["performance-timeline/po-disconnect-removes-observed-types.any.js"] = 1,
        ["performance-timeline/po-disconnect.any.js"] = 3,
        ["performance-timeline/po-entries-sort.any.js"] = 1,
        ["performance-timeline/po-getentries.any.js"] = 1,
        ["performance-timeline/po-observe-repeated-type.any.js"] = 1,
        ["performance-timeline/po-observe-type.any.js"] = 6,
        ["performance-timeline/po-observe.any.js"] = 6,
        ["performance-timeline/po-takeRecords.any.js"] = 1,
        ["performance-timeline/supportedEntryTypes.any.js"] = 2,

        ["html/webappapis/timers/clearinterval-from-callback.any.js"] = 1,
        ["html/webappapis/timers/cleartimeout-clearinterval.any.js"] = 2,
        ["html/webappapis/timers/missing-timeout-setinterval.any.js"] = 2,
        ["html/webappapis/timers/negative-setinterval.any.js"] = 1,
        ["html/webappapis/timers/negative-settimeout.any.js"] = 1,
        ["html/webappapis/timers/setinterval-settimeout-clamping.any.js"] = 2,
        ["html/webappapis/timers/type-long-setinterval.any.js"] = 1,
        ["html/webappapis/timers/type-long-settimeout.any.js"] = 1,

        ["html/webappapis/microtask-queuing/queue-microtask-exceptions.any.js"] = 1,
        ["html/webappapis/microtask-queuing/queue-microtask.any.js"] = 5,

        ["html/webappapis/structured-clone/structured-clone.any.js"] = 130,

        ["dom/events/AddEventListenerOptions-once.any.js"] = 4,
        ["dom/events/AddEventListenerOptions-passive.any.js"] = 5,
        ["dom/events/AddEventListenerOptions-signal.any.js"] = 11,
        // Every one of its fourteen tests is registered without a name, so the driver reports them all under
        // the same one. The floor is still fourteen results: the count is per registration, not per name.
        ["dom/events/Event-constructors.any.js"] = 14,
        ["dom/events/Event-isTrusted.any.js"] = 1,
        ["dom/events/EventTarget-add-remove-listener.any.js"] = 1,
        ["dom/events/EventTarget-addEventListener.any.js"] = 1,
        ["dom/events/EventTarget-constructible.any.js"] = 3,
        ["dom/events/EventTarget-removeEventListener.any.js"] = 1,

        ["dom/abort/AbortSignal.any.js"] = 2,
        ["dom/abort/abort-signal-any.any.js"] = 14,
        ["dom/abort/event.any.js"] = 16,
        ["dom/abort/timeout.any.js"] = 3,

        ["fetch/api/abort/request.any.js"] = 18,

        ["fetch/api/basic/accept-header.any.js"] = 4,
        ["fetch/api/basic/historical.any.js"] = 3,
        ["fetch/api/basic/integrity.sub.any.js"] = 18,
        ["fetch/api/basic/request-head.any.js"] = 1,
        ["fetch/api/basic/request-headers-nonascii.any.js"] = 1,
        ["fetch/api/basic/request-referrer.any.js"] = 2,
        ["fetch/api/basic/response-null-body.any.js"] = 11,
        ["fetch/api/basic/scheme-about.any.js"] = 7,
        ["fetch/api/basic/scheme-data.any.js"] = 8,
        ["fetch/api/basic/stream-response.any.js"] = 2,
        ["fetch/api/basic/stream-safe-creation.any.js"] = 63,
        ["fetch/api/basic/text-utf8.any.js"] = 8,

        ["fetch/api/body/formdata.any.js"] = 3,
        ["fetch/api/body/mime-type.any.js"] = 12,

        ["fetch/api/redirect/redirect-count.any.js"] = 10,
        ["fetch/api/redirect/redirect-empty-location.any.js"] = 2,
        ["fetch/api/redirect/redirect-location.any.js"] = 50,
        ["fetch/api/redirect/redirect-method.any.js"] = 15,

        ["fetch/api/headers/header-setcookie.any.js"] = 24,
        ["fetch/api/headers/header-values-normalize.any.js"] = 4,
        ["fetch/api/headers/header-values.any.js"] = 8,
        ["fetch/api/headers/headers-basic.any.js"] = 23,
        ["fetch/api/headers/headers-casing.any.js"] = 4,
        ["fetch/api/headers/headers-combine.any.js"] = 6,
        ["fetch/api/headers/headers-errors.any.js"] = 18,
        ["fetch/api/headers/headers-forbidden-override.any.js"] = 90,
        ["fetch/api/headers/headers-normalize.any.js"] = 3,
        ["fetch/api/headers/headers-record.any.js"] = 13,
        ["fetch/api/headers/headers-structure.any.js"] = 8,

        ["fetch/api/response/json.any.js"] = 2,
        ["fetch/api/response/response-cancel-stream.any.js"] = 4,
        ["fetch/api/response/response-clone.any.js"] = 10,
        ["fetch/api/response/response-headers-guard.any.js"] = 1,

        ["fetch/api/request/forbidden-method.any.js"] = 6,
        ["fetch/api/request/request-bad-port.any.js"] = 83,
        ["fetch/api/request/request-clone-readable-stream-body.any.js"] = 1,
        ["fetch/api/request/request-constructor-init-body-override.any.js"] = 2,
        ["fetch/api/request/request-consume-empty.any.js"] = 14,
        ["fetch/api/request/request-consume.any.js"] = 45,
        ["fetch/api/request/request-disturbed.any.js"] = 9,
        ["fetch/api/request/request-error.any.js"] = 22,
        ["fetch/api/request/request-init-002.any.js"] = 8,
        ["fetch/api/request/request-init-contenttype.any.js"] = 18,
        ["fetch/api/request/request-init-stream.any.js"] = 23,
        ["fetch/api/request/request-structure.any.js"] = 24,
        ["fetch/api/response/response-consume-empty.any.js"] = 14,
        ["fetch/api/response/response-consume-stream.any.js"] = 15,
        ["fetch/api/response/response-error-from-stream.any.js"] = 14,
        ["fetch/api/response/response-error.any.js"] = 10,
        ["fetch/api/response/response-from-stream.any.js"] = 3,
        ["fetch/api/response/response-init-001.any.js"] = 9,
        ["fetch/api/response/response-init-002.any.js"] = 8,
        ["fetch/api/response/response-init-contenttype.any.js"] = 18,
        ["fetch/api/response/response-static-error.any.js"] = 2,
        ["fetch/api/response/response-static-json.any.js"] = 16,
        ["fetch/api/response/response-static-redirect.any.js"] = 11,
        ["fetch/api/response/response-stream-bad-chunk.any.js"] = 6,
        ["fetch/api/response/response-stream-disturbed-1.any.js"] = 12,
        ["fetch/api/response/response-stream-disturbed-2.any.js"] = 12,
        ["fetch/api/response/response-stream-disturbed-3.any.js"] = 12,
        ["fetch/api/response/response-stream-disturbed-4.any.js"] = 12,
        ["fetch/api/response/response-stream-disturbed-5.any.js"] = 12,
        ["fetch/api/response/response-stream-disturbed-6.any.js"] = 5,
        ["fetch/api/response/response-stream-disturbed-by-pipe.any.js"] = 2,
        ["fetch/api/response/response-stream-with-broken-then.any.js"] = 6,
        ["xhr/XMLHttpRequest-withCredentials.any.js"] = 5,
        ["xhr/abort-after-receive.any.js"] = 1,
        ["xhr/abort-after-send.any.js"] = 1,
        ["xhr/abort-during-open.any.js"] = 1,
        ["xhr/abort-during-readystatechange.any.js"] = 1,
        ["xhr/abort-during-unsent.any.js"] = 1,
        ["xhr/abort-during-upload.any.js"] = 1,
        ["xhr/abort-event-abort.any.js"] = 1,
        ["xhr/abort-event-listeners.any.js"] = 1,
        ["xhr/abort-event-loadend.any.js"] = 1,
        ["xhr/abort-progress-events.any.js"] = 2,
        ["xhr/abort-upload-event-abort.any.js"] = 1,
        ["xhr/abort-upload-event-loadend.any.js"] = 1,
        ["xhr/blob-range.any.js"] = 27,
        ["xhr/abort-with-error.any.js"] = 1,
        ["xhr/content-type-unmodified.any.js"] = 1,
        ["xhr/event-abort.any.js"] = 1,
        ["xhr/event-load.any.js"] = 1,
        ["xhr/event-loadend.any.js"] = 1,
        ["xhr/event-loadstart-upload.any.js"] = 1,
        ["xhr/event-loadstart.any.js"] = 1,
        ["xhr/event-progress.any.js"] = 1,
        ["xhr/event-readystate-sync-open.any.js"] = 2,
        ["xhr/event-readystatechange-loaded.any.js"] = 1,
        ["xhr/event-timeout-order.any.js"] = 1,
        ["xhr/event-timeout.any.js"] = 1,
        ["xhr/getresponseheader.any.js"] = 6,
        ["xhr/json.any.js"] = 2,
        ["xhr/over-1-meg.any.js"] = 1,
        ["xhr/overridemimetype-done-state.any.js"] = 1,
        ["xhr/overridemimetype-unsent-state-force-shiftjis.any.js"] = 1,
        ["xhr/request-content-length.any.js"] = 2,
        ["xhr/response-body-errors.any.js"] = 2,
        ["xhr/responsetype.any.js"] = 50,
        ["xhr/responseurl-after-abort.any.js"] = 5,
        ["xhr/send-data-arraybuffer.any.js"] = 1,
        ["xhr/send-data-arraybufferview.any.js"] = 1,
        ["xhr/send-data-es-object.any.js"] = 11,
        ["xhr/send-data-formdata.any.js"] = 1,
        ["xhr/send-data-string-invalid-unicode.any.js"] = 9,
        ["xhr/send-send.any.js"] = 1,
        ["xhr/send-usp.any.js"] = 135,
        ["xhr/sync-no-progress.any.js"] = 1,
        ["xhr/sync-no-timeout.any.js"] = 1,

        ["web-locks/acquire.https.any.js"] = 9,
        ["web-locks/held.https.any.js"] = 4,
        ["web-locks/ifAvailable.https.any.js"] = 10,
        ["web-locks/lock-attributes.https.any.js"] = 2,
        ["web-locks/mode-exclusive.https.any.js"] = 2,
        ["web-locks/mode-mixed.https.any.js"] = 3,
        ["web-locks/mode-shared.https.any.js"] = 2,
        ["web-locks/query-empty.https.any.js"] = 1,
        ["web-locks/query.https.any.js"] = 8,
        ["web-locks/resource-names.https.any.js"] = 8,
        ["web-locks/signal.https.any.js"] = 13,
        ["web-locks/steal.https.any.js"] = 5,

        ["console/console-is-a-namespace.any.js"] = 4,
        ["console/console-label-conversion.any.js"] = 10,
        ["console/console-log-large-array.any.js"] = 1,
        ["console/console-log-symbol.any.js"] = 1,
        ["console/console-namespace-object-class-string.any.js"] = 4,
        ["console/console-tests-historical.any.js"] = 3,

        ["webidl/ecmascript-binding/global-immutable-prototype.any.js"] = 2,
    };

    /// <summary>
    /// The tests that do not pass, each with the category it belongs to. See <see cref="WptDivergence"/> for
    /// what the categories mean and which of them are debt.
    /// </summary>
    /// <remarks>
    /// An entry must match at least one failing test and no passing one — see <see cref="RunSuiteFile"/>.
    /// That is what makes a glob safe to write: it cannot quietly widen to cover a case that works, so
    /// <c>* =&gt; windows-1252</c> below says exactly "every label of windows-1252 fails" and stops saying it
    /// the moment one of them stops.
    /// </remarks>
    /// <summary>The one platform any exclusion is scoped to today; see <c>WptExclusion.Platform</c>.</summary>
    private static readonly System.Runtime.InteropServices.OSPlatform MacOs = System.Runtime.InteropServices.OSPlatform.OSX;

    private static readonly WptExclusion[] _exclusions =
    [
        new("encoding/textdecoder-eof.any.js", "TextDecoder end-of-queue handling", WptDivergence.NeedsLegacyMultiByteEncodings),
        new("encoding/textdecoder-eof.any.js", "TextDecoder end-of-queue handling using stream: true", WptDivergence.NeedsLegacyMultiByteEncodings),
        new("encoding/textdecoder-labels.any.js", "big5 => Big5", WptDivergence.NeedsLegacyMultiByteEncodings),
        new("encoding/textdecoder-labels.any.js", "big5-hkscs => Big5", WptDivergence.NeedsLegacyMultiByteEncodings),
        new("encoding/textdecoder-labels.any.js", "chinese => GBK", WptDivergence.NeedsLegacyMultiByteEncodings),
        new("encoding/textdecoder-labels.any.js", "cn-big5 => Big5", WptDivergence.NeedsLegacyMultiByteEncodings),
        new("encoding/textdecoder-labels.any.js", "csbig5 => Big5", WptDivergence.NeedsLegacyMultiByteEncodings),
        new("encoding/textdecoder-labels.any.js", "cseuckr => EUC-KR", WptDivergence.NeedsLegacyMultiByteEncodings),
        new("encoding/textdecoder-labels.any.js", "cseucpkdfmtjapanese => EUC-JP", WptDivergence.NeedsLegacyMultiByteEncodings),
        new("encoding/textdecoder-labels.any.js", "csgb2312 => GBK", WptDivergence.NeedsLegacyMultiByteEncodings),
        new("encoding/textdecoder-labels.any.js", "csiso2022jp => ISO-2022-JP", WptDivergence.NeedsLegacyMultiByteEncodings),
        new("encoding/textdecoder-labels.any.js", "csiso58gb231280 => GBK", WptDivergence.NeedsLegacyMultiByteEncodings),
        new("encoding/textdecoder-labels.any.js", "csksc56011987 => EUC-KR", WptDivergence.NeedsLegacyMultiByteEncodings),
        new("encoding/textdecoder-labels.any.js", "csshiftjis => Shift_JIS", WptDivergence.NeedsLegacyMultiByteEncodings),
        new("encoding/textdecoder-labels.any.js", "euc-jp => EUC-JP", WptDivergence.NeedsLegacyMultiByteEncodings),
        new("encoding/textdecoder-labels.any.js", "euc-kr => EUC-KR", WptDivergence.NeedsLegacyMultiByteEncodings),
        new("encoding/textdecoder-labels.any.js", "gb18030 => gb18030", WptDivergence.NeedsLegacyMultiByteEncodings),
        new("encoding/textdecoder-labels.any.js", "gb2312 => GBK", WptDivergence.NeedsLegacyMultiByteEncodings),
        new("encoding/textdecoder-labels.any.js", "gb_2312 => GBK", WptDivergence.NeedsLegacyMultiByteEncodings),
        new("encoding/textdecoder-labels.any.js", "gb_2312-80 => GBK", WptDivergence.NeedsLegacyMultiByteEncodings),
        new("encoding/textdecoder-labels.any.js", "gbk => GBK", WptDivergence.NeedsLegacyMultiByteEncodings),
        new("encoding/textdecoder-labels.any.js", "iso-2022-jp => ISO-2022-JP", WptDivergence.NeedsLegacyMultiByteEncodings),
        new("encoding/textdecoder-labels.any.js", "iso-ir-149 => EUC-KR", WptDivergence.NeedsLegacyMultiByteEncodings),
        new("encoding/textdecoder-labels.any.js", "iso-ir-58 => GBK", WptDivergence.NeedsLegacyMultiByteEncodings),
        new("encoding/textdecoder-labels.any.js", "korean => EUC-KR", WptDivergence.NeedsLegacyMultiByteEncodings),
        new("encoding/textdecoder-labels.any.js", "ks_c_5601-1987 => EUC-KR", WptDivergence.NeedsLegacyMultiByteEncodings),
        new("encoding/textdecoder-labels.any.js", "ks_c_5601-1989 => EUC-KR", WptDivergence.NeedsLegacyMultiByteEncodings),
        new("encoding/textdecoder-labels.any.js", "ksc5601 => EUC-KR", WptDivergence.NeedsLegacyMultiByteEncodings),
        new("encoding/textdecoder-labels.any.js", "ksc_5601 => EUC-KR", WptDivergence.NeedsLegacyMultiByteEncodings),
        new("encoding/textdecoder-labels.any.js", "ms932 => Shift_JIS", WptDivergence.NeedsLegacyMultiByteEncodings),
        new("encoding/textdecoder-labels.any.js", "ms_kanji => Shift_JIS", WptDivergence.NeedsLegacyMultiByteEncodings),
        new("encoding/textdecoder-labels.any.js", "shift-jis => Shift_JIS", WptDivergence.NeedsLegacyMultiByteEncodings),
        new("encoding/textdecoder-labels.any.js", "shift_jis => Shift_JIS", WptDivergence.NeedsLegacyMultiByteEncodings),
        new("encoding/textdecoder-labels.any.js", "sjis => Shift_JIS", WptDivergence.NeedsLegacyMultiByteEncodings),
        new("encoding/textdecoder-labels.any.js", "windows-31j => Shift_JIS", WptDivergence.NeedsLegacyMultiByteEncodings),
        new("encoding/textdecoder-labels.any.js", "windows-949 => EUC-KR", WptDivergence.NeedsLegacyMultiByteEncodings),
        new("encoding/textdecoder-labels.any.js", "x-euc-jp => EUC-JP", WptDivergence.NeedsLegacyMultiByteEncodings),
        new("encoding/textdecoder-labels.any.js", "x-gbk => GBK", WptDivergence.NeedsLegacyMultiByteEncodings),
        new("encoding/textdecoder-labels.any.js", "x-sjis => Shift_JIS", WptDivergence.NeedsLegacyMultiByteEncodings),
        new("encoding/textdecoder-labels.any.js", "x-x-big5 => Big5", WptDivergence.NeedsLegacyMultiByteEncodings),
        new("encoding/textdecoder-mistakes.any.js", "Concatenating two ISO-2022-JP outputs is not always valid", WptDivergence.NeedsLegacyMultiByteEncodings),
        new("encoding/textdecoder-mistakes.any.js", "Most legacy multi-byte encodings are ASCII supersets: big5", WptDivergence.NeedsLegacyMultiByteEncodings),
        new("encoding/textdecoder-mistakes.any.js", "Most legacy multi-byte encodings are ASCII supersets: euc-jp", WptDivergence.NeedsLegacyMultiByteEncodings),
        new("encoding/textdecoder-mistakes.any.js", "Most legacy multi-byte encodings are ASCII supersets: euc-kr", WptDivergence.NeedsLegacyMultiByteEncodings),
        new("encoding/textdecoder-mistakes.any.js", "Most legacy multi-byte encodings are ASCII supersets: gb18030", WptDivergence.NeedsLegacyMultiByteEncodings),
        new("encoding/textdecoder-mistakes.any.js", "Most legacy multi-byte encodings are ASCII supersets: gbk", WptDivergence.NeedsLegacyMultiByteEncodings),
        new("encoding/textdecoder-mistakes.any.js", "Most legacy multi-byte encodings are ASCII supersets: shift_jis", WptDivergence.NeedsLegacyMultiByteEncodings),
        new("encoding/textdecoder-mistakes.any.js", "Replacement, push back ASCII characters: big5", WptDivergence.NeedsLegacyMultiByteEncodings),
        new("encoding/textdecoder-mistakes.any.js", "Replacement, push back ASCII characters: euc-jp", WptDivergence.NeedsLegacyMultiByteEncodings),
        new("encoding/textdecoder-mistakes.any.js", "Replacement, push back ASCII characters: euc-kr", WptDivergence.NeedsLegacyMultiByteEncodings),
        new("encoding/textdecoder-mistakes.any.js", "Replacement, push back ASCII characters: gb18030", WptDivergence.NeedsLegacyMultiByteEncodings),
        new("encoding/textdecoder-mistakes.any.js", "Replacement, push back ASCII characters: gbk", WptDivergence.NeedsLegacyMultiByteEncodings),
        new("encoding/textdecoder-mistakes.any.js", "Replacement, push back ASCII characters: iso-2022-jp", WptDivergence.NeedsLegacyMultiByteEncodings),
        new("encoding/textdecoder-mistakes.any.js", "Replacement, push back ASCII characters: shift_jis", WptDivergence.NeedsLegacyMultiByteEncodings),
        new("encoding/textdecoder-mistakes.any.js", "Sticky multibyte state: big5", WptDivergence.NeedsLegacyMultiByteEncodings),
        new("encoding/textdecoder-mistakes.any.js", "Sticky multibyte state: euc-jp", WptDivergence.NeedsLegacyMultiByteEncodings),
        new("encoding/textdecoder-mistakes.any.js", "Sticky multibyte state: euc-kr", WptDivergence.NeedsLegacyMultiByteEncodings),
        new("encoding/textdecoder-mistakes.any.js", "Sticky multibyte state: gb18030", WptDivergence.NeedsLegacyMultiByteEncodings),
        new("encoding/textdecoder-mistakes.any.js", "Sticky multibyte state: gbk", WptDivergence.NeedsLegacyMultiByteEncodings),
        new("encoding/textdecoder-mistakes.any.js", "Sticky multibyte state: iso-2022-jp", WptDivergence.NeedsLegacyMultiByteEncodings),
        new("encoding/textdecoder-mistakes.any.js", "Sticky multibyte state: shift_jis", WptDivergence.NeedsLegacyMultiByteEncodings),
        new("encoding/textdecoder-mistakes.any.js", "WPT mislabels: euc-jp", WptDivergence.NeedsLegacyMultiByteEncodings),
        new("encoding/textdecoder-mistakes.any.js", "WPT mislabels: iso-2022-jp", WptDivergence.NeedsLegacyMultiByteEncodings),
        new("encoding/textdecoder-mistakes.any.js", "WPT mislabels: shift_jis", WptDivergence.NeedsLegacyMultiByteEncodings),
        new("encoding/textdecoder-mistakes.any.js", "fatal stream: iso-2022-jp", WptDivergence.NeedsLegacyMultiByteEncodings),
        new("encoding/textdecoder-mistakes.any.js", "gb18030 version and ranges", WptDivergence.NeedsLegacyMultiByteEncodings),
        new("encoding/textdecoder-mistakes.any.js", "gbk decoder is gb18030 decoder", WptDivergence.NeedsLegacyMultiByteEncodings),
        new("encoding/textdecoder-mistakes.any.js", "gbk version and ranges", WptDivergence.NeedsLegacyMultiByteEncodings),
        new("encoding/textdecoder-mistakes.any.js", "specific: big5", WptDivergence.NeedsLegacyMultiByteEncodings),
        new("encoding/textdecoder-mistakes.any.js", "stream: big5", WptDivergence.NeedsLegacyMultiByteEncodings),
        new("encoding/textdecoder-mistakes.any.js", "stream: euc-jp", WptDivergence.NeedsLegacyMultiByteEncodings),
        new("encoding/textdecoder-mistakes.any.js", "stream: euc-kr", WptDivergence.NeedsLegacyMultiByteEncodings),
        new("encoding/textdecoder-mistakes.any.js", "stream: gb18030", WptDivergence.NeedsLegacyMultiByteEncodings),
        new("encoding/textdecoder-mistakes.any.js", "stream: gbk", WptDivergence.NeedsLegacyMultiByteEncodings),
        new("encoding/textdecoder-mistakes.any.js", "stream: iso-2022-jp", WptDivergence.NeedsLegacyMultiByteEncodings),
        new("encoding/textdecoder-mistakes.any.js", "stream: shift_jis", WptDivergence.NeedsLegacyMultiByteEncodings),
        new("encoding/textencoder-constructor-non-utf.any.js", "Encoding argument supported for decode: Big5", WptDivergence.NeedsLegacyMultiByteEncodings),
        new("encoding/textencoder-constructor-non-utf.any.js", "Encoding argument supported for decode: EUC-JP", WptDivergence.NeedsLegacyMultiByteEncodings),
        new("encoding/textencoder-constructor-non-utf.any.js", "Encoding argument supported for decode: EUC-KR", WptDivergence.NeedsLegacyMultiByteEncodings),
        new("encoding/textencoder-constructor-non-utf.any.js", "Encoding argument supported for decode: GBK", WptDivergence.NeedsLegacyMultiByteEncodings),
        new("encoding/textencoder-constructor-non-utf.any.js", "Encoding argument supported for decode: ISO-2022-JP", WptDivergence.NeedsLegacyMultiByteEncodings),
        new("encoding/textencoder-constructor-non-utf.any.js", "Encoding argument supported for decode: Shift_JIS", WptDivergence.NeedsLegacyMultiByteEncodings),
        new("encoding/textencoder-constructor-non-utf.any.js", "Encoding argument supported for decode: gb18030", WptDivergence.NeedsLegacyMultiByteEncodings),

        // ---------------------------------------------------------------- encoding
        // common/sab.js takes its SharedArrayBuffer constructor from WebAssembly.Memory. Note that
        // "Invalid encodeInto() destination: SharedArrayBuffer" is *not* here: it asserts a TypeError, and
        // the helper throws one, so it passes for the wrong reason — which is why these two globs are narrow
        // rather than one over the word.
        new("encoding/encodeInto.any.js", "encodeInto() into SharedArrayBuffer *", WptDivergence.NeedsWebAssembly),
        new("encoding/encodeInto.any.js", "Invalid encodeInto() destination: *, backed by: SharedArrayBuffer", WptDivergence.NeedsWebAssembly),
        new("encoding/textdecoder-copy.any.js", "Modify buffer after passing it in (SharedArrayBuffer)", WptDivergence.NeedsWebAssembly),
        new("encoding/textdecoder-streaming.any.js", "*(SharedArrayBuffer)", WptDivergence.NeedsWebAssembly),

        // Everything below is one missing feature: the Encoding Standard's legacy single-byte and multi-byte
        // decoders, which EncodingLabels documents as out of scope and issue #3106 implements. Each of these
        // fails with "the encoding label provided ('…') is invalid" and nothing else.


        // Named one at a time rather than as "stream: *": the utf-8 row of that family passes, and an
        // exclusion is not allowed to cover a test that works.

        // The encoder half of every row here passes: a TextEncoder ignores its argument and is always utf-8.
        // Only "supported for decode" is excluded, and the utf-8, utf-16le and utf-16be rows of that half
        // pass too, which is why the 36 names are spelled out rather than globbed.

        // ---------------------------------------------------------------- WebCryptoAPI
        // Jint has no scheme and therefore no secure-context bit; the file's third test passes anyway.
        new("WebCryptoAPI/historical.any.js", "Non-secure context window does not have access to crypto.subtle", WptDivergence.NeedsSecureContextModel),
        new("WebCryptoAPI/historical.any.js", "Non-secure context window does not have access to SubtleCrypto", WptDivergence.NeedsSecureContextModel),
        new("WebCryptoAPI/historical.any.js", "Non-secure context window does not have access to CryptoKey", WptDivergence.NeedsSecureContextModel),

        // The nine typed-array rows of "Large length" used to sit here: each asks for the QuotaExceededError
        // *interface* (https://webidl.spec.whatwg.org/#quotaexceedederror) and used to get the name on a plain
        // DOMException. https://github.com/sebastienros/jint/issues/3189 implemented the interface, and
        // getRandomValues throws one with `quota` and `requested` both null — which is exactly what those rows
        // assert, because the algorithm says only "throw a QuotaExceededError" and names no numbers.

        // Nothing here excludes a "… during call" row for the ordering any more. Those families — across
        // digest, aes_cbc, aes_ctr, symmetric_importKey, ecdsa, hmac, rsa_pkcs, rsa_pss, rsa_oaep and
        // aes_gcm — were one defect, the caller's bytes copied before the algorithm was normalized rather
        // than after, and https://github.com/sebastienros/jint/issues/3179 moved each copy to the numbered
        // step that performs it. The "… during call" globs that remain further down are all in the other
        // category: the *platform* refuses the operation before the ordering could decide anything, so they
        // would fail whatever order the bytes were taken in.

        // The X25519 rows of a file that is otherwise about the `length` parameter of deriveBits.
        new("WebCryptoAPI/derive_bits_keys/derived_bits_length.https.any.js", "X25519 derivation with *", WptDivergence.NeedsCurve25519),

        // Compressed EC points, which the corpus itself treats as optional: these are recorded
        // PRECONDITION_FAILED rather than FAIL. The glob is the ", compressed)" the suite writes into the
        // parameter string; the uncompressed rows of every one of these keys pass.
        new("WebCryptoAPI/import_export/ec_importKey.https.any.js", "*, compressed), *", WptDivergence.NeedsCompressedEcPointImport),

        // AES-GCM's 32- and 64-bit tags. Six globs per tag rather than one "…-bit tag*", because the
        // "decryption with transferred ciphertext during call" row of those two tags *passes*: the operation
        // was going to throw anyway, and that is what the test asks for.
        new("WebCryptoAPI/encrypt_decrypt/aes_gcm.https.any.js", "AES-GCM *, 32-bit tag, 96-bit iv", WptDivergence.NeedsPlatformCryptoParameters),
        new("WebCryptoAPI/encrypt_decrypt/aes_gcm.https.any.js", "AES-GCM *, 32-bit tag, 96-bit iv decryption", WptDivergence.NeedsPlatformCryptoParameters),
        new("WebCryptoAPI/encrypt_decrypt/aes_gcm.https.any.js", "AES-GCM *, 32-bit tag, 96-bit iv decryption with * after call", WptDivergence.NeedsPlatformCryptoParameters),
        new("WebCryptoAPI/encrypt_decrypt/aes_gcm.https.any.js", "AES-GCM *, 32-bit tag, 96-bit iv decryption with altered ciphertext during call", WptDivergence.NeedsPlatformCryptoParameters),
        new("WebCryptoAPI/encrypt_decrypt/aes_gcm.https.any.js", "AES-GCM *, 32-bit tag, 96-bit iv with * after call", WptDivergence.NeedsPlatformCryptoParameters),
        new("WebCryptoAPI/encrypt_decrypt/aes_gcm.https.any.js", "AES-GCM *, 32-bit tag, 96-bit iv with * during call", WptDivergence.NeedsPlatformCryptoParameters),
        new("WebCryptoAPI/encrypt_decrypt/aes_gcm.https.any.js", "AES-GCM *, 64-bit tag, 96-bit iv", WptDivergence.NeedsPlatformCryptoParameters),
        new("WebCryptoAPI/encrypt_decrypt/aes_gcm.https.any.js", "AES-GCM *, 64-bit tag, 96-bit iv decryption", WptDivergence.NeedsPlatformCryptoParameters),
        new("WebCryptoAPI/encrypt_decrypt/aes_gcm.https.any.js", "AES-GCM *, 64-bit tag, 96-bit iv decryption with * after call", WptDivergence.NeedsPlatformCryptoParameters),
        new("WebCryptoAPI/encrypt_decrypt/aes_gcm.https.any.js", "AES-GCM *, 64-bit tag, 96-bit iv decryption with altered ciphertext during call", WptDivergence.NeedsPlatformCryptoParameters),
        new("WebCryptoAPI/encrypt_decrypt/aes_gcm.https.any.js", "AES-GCM *, 64-bit tag, 96-bit iv with * after call", WptDivergence.NeedsPlatformCryptoParameters),
        new("WebCryptoAPI/encrypt_decrypt/aes_gcm.https.any.js", "AES-GCM *, 64-bit tag, 96-bit iv with * during call", WptDivergence.NeedsPlatformCryptoParameters),

        // The four tag lengths between 96 and 120 bits work on Windows (CNG) and Linux (OpenSSL), whose
        // AesGcm.TagByteSizes is 12 to 16 — and not on macOS, where Apple's implementation answers 16 to 16
        // and the engine's ask-the-platform gate refuses everything shorter. These rows therefore PASS on two
        // legs and FAIL on the third, which no platform-neutral entry can say; they are scoped to macOS, where
        // the staleness rule still holds them to matching real failures.
        //
        // Each tag length gets the same six globs the 32- and 64-bit block above gets, and for the same
        // reason: AesGcmAlgorithm resolves the tag length before it looks at anything else, so on macOS the
        // refusal comes first and every row that wanted a result fails, whatever the rest of the request
        // said. That includes the "… during call" rows, which is why they are *here* rather than under
        // NeedsTriage — the copy order was never what decided them on this platform, and it decides nothing
        // anywhere now that issue #3179 has moved the copy to its numbered step. One row of the family is
        // deliberately in no entry, "decryption with transferred ciphertext during call": it asserts an
        // OperationError and the tag refusal is one, so it passes here for a reason it cannot see, exactly as
        // it does for the 32- and 64-bit tags.
        new("WebCryptoAPI/encrypt_decrypt/aes_gcm.https.any.js", "AES-GCM *, 96-bit tag, 96-bit iv", WptDivergence.NeedsPlatformCryptoParameters, MacOs),
        new("WebCryptoAPI/encrypt_decrypt/aes_gcm.https.any.js", "AES-GCM *, 96-bit tag, 96-bit iv decryption", WptDivergence.NeedsPlatformCryptoParameters, MacOs),
        new("WebCryptoAPI/encrypt_decrypt/aes_gcm.https.any.js", "AES-GCM *, 96-bit tag, 96-bit iv decryption with * after call", WptDivergence.NeedsPlatformCryptoParameters, MacOs),
        new("WebCryptoAPI/encrypt_decrypt/aes_gcm.https.any.js", "AES-GCM *, 96-bit tag, 96-bit iv decryption with altered ciphertext during call", WptDivergence.NeedsPlatformCryptoParameters, MacOs),
        new("WebCryptoAPI/encrypt_decrypt/aes_gcm.https.any.js", "AES-GCM *, 96-bit tag, 96-bit iv with * after call", WptDivergence.NeedsPlatformCryptoParameters, MacOs),
        new("WebCryptoAPI/encrypt_decrypt/aes_gcm.https.any.js", "AES-GCM *, 96-bit tag, 96-bit iv with * during call", WptDivergence.NeedsPlatformCryptoParameters, MacOs),
        new("WebCryptoAPI/encrypt_decrypt/aes_gcm.https.any.js", "AES-GCM *, 104-bit tag, 96-bit iv", WptDivergence.NeedsPlatformCryptoParameters, MacOs),
        new("WebCryptoAPI/encrypt_decrypt/aes_gcm.https.any.js", "AES-GCM *, 104-bit tag, 96-bit iv decryption", WptDivergence.NeedsPlatformCryptoParameters, MacOs),
        new("WebCryptoAPI/encrypt_decrypt/aes_gcm.https.any.js", "AES-GCM *, 104-bit tag, 96-bit iv decryption with * after call", WptDivergence.NeedsPlatformCryptoParameters, MacOs),
        new("WebCryptoAPI/encrypt_decrypt/aes_gcm.https.any.js", "AES-GCM *, 104-bit tag, 96-bit iv decryption with altered ciphertext during call", WptDivergence.NeedsPlatformCryptoParameters, MacOs),
        new("WebCryptoAPI/encrypt_decrypt/aes_gcm.https.any.js", "AES-GCM *, 104-bit tag, 96-bit iv with * after call", WptDivergence.NeedsPlatformCryptoParameters, MacOs),
        new("WebCryptoAPI/encrypt_decrypt/aes_gcm.https.any.js", "AES-GCM *, 104-bit tag, 96-bit iv with * during call", WptDivergence.NeedsPlatformCryptoParameters, MacOs),
        new("WebCryptoAPI/encrypt_decrypt/aes_gcm.https.any.js", "AES-GCM *, 112-bit tag, 96-bit iv", WptDivergence.NeedsPlatformCryptoParameters, MacOs),
        new("WebCryptoAPI/encrypt_decrypt/aes_gcm.https.any.js", "AES-GCM *, 112-bit tag, 96-bit iv decryption", WptDivergence.NeedsPlatformCryptoParameters, MacOs),
        new("WebCryptoAPI/encrypt_decrypt/aes_gcm.https.any.js", "AES-GCM *, 112-bit tag, 96-bit iv decryption with * after call", WptDivergence.NeedsPlatformCryptoParameters, MacOs),
        new("WebCryptoAPI/encrypt_decrypt/aes_gcm.https.any.js", "AES-GCM *, 112-bit tag, 96-bit iv decryption with altered ciphertext during call", WptDivergence.NeedsPlatformCryptoParameters, MacOs),
        new("WebCryptoAPI/encrypt_decrypt/aes_gcm.https.any.js", "AES-GCM *, 112-bit tag, 96-bit iv with * after call", WptDivergence.NeedsPlatformCryptoParameters, MacOs),
        new("WebCryptoAPI/encrypt_decrypt/aes_gcm.https.any.js", "AES-GCM *, 112-bit tag, 96-bit iv with * during call", WptDivergence.NeedsPlatformCryptoParameters, MacOs),
        new("WebCryptoAPI/encrypt_decrypt/aes_gcm.https.any.js", "AES-GCM *, 120-bit tag, 96-bit iv", WptDivergence.NeedsPlatformCryptoParameters, MacOs),
        new("WebCryptoAPI/encrypt_decrypt/aes_gcm.https.any.js", "AES-GCM *, 120-bit tag, 96-bit iv decryption", WptDivergence.NeedsPlatformCryptoParameters, MacOs),
        new("WebCryptoAPI/encrypt_decrypt/aes_gcm.https.any.js", "AES-GCM *, 120-bit tag, 96-bit iv decryption with * after call", WptDivergence.NeedsPlatformCryptoParameters, MacOs),
        new("WebCryptoAPI/encrypt_decrypt/aes_gcm.https.any.js", "AES-GCM *, 120-bit tag, 96-bit iv decryption with altered ciphertext during call", WptDivergence.NeedsPlatformCryptoParameters, MacOs),
        new("WebCryptoAPI/encrypt_decrypt/aes_gcm.https.any.js", "AES-GCM *, 120-bit tag, 96-bit iv with * after call", WptDivergence.NeedsPlatformCryptoParameters, MacOs),
        new("WebCryptoAPI/encrypt_decrypt/aes_gcm.https.any.js", "AES-GCM *, 120-bit tag, 96-bit iv with * during call", WptDivergence.NeedsPlatformCryptoParameters, MacOs),

        // The 128-bit tag has no entry of any kind: it is the one length every platform's AES-GCM takes, so
        // its rows pass on all three legs — including the four "… during call" ones, which were the last
        // NeedsTriage entries this file carried.

        // The whole of the 256-bit-iv file bar the rows that expect a throw for another reason — the
        // usage-matrix rows, the illegal-tag-length rows, and again "decryption with transferred ciphertext
        // during call", all of which pass.
        new("WebCryptoAPI/encrypt_decrypt/aes_gcm_256_iv.https.any.js", "AES-GCM *, 256-bit iv", WptDivergence.NeedsPlatformCryptoParameters),
        new("WebCryptoAPI/encrypt_decrypt/aes_gcm_256_iv.https.any.js", "AES-GCM *, 256-bit iv decryption", WptDivergence.NeedsPlatformCryptoParameters),
        new("WebCryptoAPI/encrypt_decrypt/aes_gcm_256_iv.https.any.js", "AES-GCM *, 256-bit iv decryption with * after call", WptDivergence.NeedsPlatformCryptoParameters),
        new("WebCryptoAPI/encrypt_decrypt/aes_gcm_256_iv.https.any.js", "AES-GCM *, 256-bit iv decryption with altered ciphertext during call", WptDivergence.NeedsPlatformCryptoParameters),
        new("WebCryptoAPI/encrypt_decrypt/aes_gcm_256_iv.https.any.js", "AES-GCM *, 256-bit iv with * after call", WptDivergence.NeedsPlatformCryptoParameters),
        new("WebCryptoAPI/encrypt_decrypt/aes_gcm_256_iv.https.any.js", "AES-GCM *, 256-bit iv with * during call", WptDivergence.NeedsPlatformCryptoParameters),

        // RSA-OAEP's label, in the same six-glob shape as an unsupported AES-GCM tag length and for the same
        // reason: RsaAlgorithm refuses a present and non-empty label outright, so every "a label" row that
        // wanted a result fails whatever else the request said. The "no label" and "empty label" rows carry
        // no entry at all — they used to, for the copy order alone, and issue #3179 fixed that.
        new("WebCryptoAPI/encrypt_decrypt/rsa_oaep.https.any.js", "RSA-OAEP with SHA-* and a label", WptDivergence.NeedsPlatformCryptoParameters),
        new("WebCryptoAPI/encrypt_decrypt/rsa_oaep.https.any.js", "RSA-OAEP with SHA-* and a label decryption", WptDivergence.NeedsPlatformCryptoParameters),
        new("WebCryptoAPI/encrypt_decrypt/rsa_oaep.https.any.js", "RSA-OAEP with SHA-* and a label decryption with * after call", WptDivergence.NeedsPlatformCryptoParameters),
        new("WebCryptoAPI/encrypt_decrypt/rsa_oaep.https.any.js", "RSA-OAEP with SHA-* and a label decryption with altered ciphertext during call", WptDivergence.NeedsPlatformCryptoParameters),
        new("WebCryptoAPI/encrypt_decrypt/rsa_oaep.https.any.js", "RSA-OAEP with SHA-* and a label with * after call", WptDivergence.NeedsPlatformCryptoParameters),
        new("WebCryptoAPI/encrypt_decrypt/rsa_oaep.https.any.js", "RSA-OAEP with SHA-* and a label with * during call", WptDivergence.NeedsPlatformCryptoParameters),

        // RSA-PSS's salt length. "no salt" is saltLength 0, which .NET cannot ask for, so every one of those
        // rows fails — except SHA-256's "wrong saltLength", whose wrong length happens to be SHA-256's own
        // and is therefore the one .NET does accept. The ", salted" rows now fail only where the *wrong* salt
        // length is asked for: their copy-order family went with issue #3179.
        new("WebCryptoAPI/sign_verify/rsa_pss.https.any.js", "RSA-PSS with SHA-* and no salt round trip", WptDivergence.NeedsPlatformCryptoParameters),
        new("WebCryptoAPI/sign_verify/rsa_pss.https.any.js", "RSA-PSS with SHA-* and no salt verification", WptDivergence.NeedsPlatformCryptoParameters),
        new("WebCryptoAPI/sign_verify/rsa_pss.https.any.js", "RSA-PSS with SHA-* and no salt verification failure with altered *", WptDivergence.NeedsPlatformCryptoParameters),
        new("WebCryptoAPI/sign_verify/rsa_pss.https.any.js", "RSA-PSS with SHA-1 and no salt verification failure with wrong saltLength", WptDivergence.NeedsPlatformCryptoParameters),
        new("WebCryptoAPI/sign_verify/rsa_pss.https.any.js", "RSA-PSS with SHA-384 and no salt verification failure with wrong saltLength", WptDivergence.NeedsPlatformCryptoParameters),
        new("WebCryptoAPI/sign_verify/rsa_pss.https.any.js", "RSA-PSS with SHA-512 and no salt verification failure with wrong saltLength", WptDivergence.NeedsPlatformCryptoParameters),
        new("WebCryptoAPI/sign_verify/rsa_pss.https.any.js", "RSA-PSS with SHA-* and no salt verification with * call", WptDivergence.NeedsPlatformCryptoParameters),
        new("WebCryptoAPI/sign_verify/rsa_pss.https.any.js", "RSA-PSS with SHA-* and no salt with * call", WptDivergence.NeedsPlatformCryptoParameters),
        new("WebCryptoAPI/sign_verify/rsa_pss.https.any.js", "RSA-PSS with SHA-*, salted verification failure with wrong saltLength", WptDivergence.NeedsPlatformCryptoParameters),

        // wrapKey/unwrapKey, where the two platform limits above meet: the corpus wraps under AES-GCM with a
        // 128-bit iv and under RSA-OAEP with a label, so those two wrapping algorithms fail outright. The
        // four narrower globs are the rows that wrap an AES-GCM or RSA-OAEP *key* under something else and
        // then compare two non-extractable keys by using them, which reaches the same two limits.
        new("WebCryptoAPI/wrapKey_unwrapKey/wrapKey_unwrapKey.https.any.js", "* and AES-GCM", WptDivergence.NeedsPlatformCryptoParameters),
        new("WebCryptoAPI/wrapKey_unwrapKey/wrapKey_unwrapKey.https.any.js", "* and RSA-OAEP", WptDivergence.NeedsPlatformCryptoParameters),
        new("WebCryptoAPI/wrapKey_unwrapKey/wrapKey_unwrapKey.https.any.js", "Can wrap and unwrap AES-GCM keys as non-extractable using *", WptDivergence.NeedsPlatformCryptoParameters),
        new("WebCryptoAPI/wrapKey_unwrapKey/wrapKey_unwrapKey.https.any.js", "Can unwrap AES-GCM non-extractable keys using *", WptDivergence.NeedsPlatformCryptoParameters),
        new("WebCryptoAPI/wrapKey_unwrapKey/wrapKey_unwrapKey.https.any.js", "Can wrap and unwrap RSA-OAEP private key keys as non-extractable using *", WptDivergence.NeedsPlatformCryptoParameters),
        new("WebCryptoAPI/wrapKey_unwrapKey/wrapKey_unwrapKey.https.any.js", "Can unwrap RSA-OAEP private key non-extractable keys using *", WptDivergence.NeedsPlatformCryptoParameters),

        // The KeyUsage values ML-KEM proposes, which the enumeration does not have. One glob per file: the
        // suites build the name out of the usage list, and "apsulate" is the substring the four values share.
        new("WebCryptoAPI/generateKey/failures_AES-CBC.https.any.js", "Bad usages: *apsulate*", WptDivergence.NeedsKeyEncapsulation),
        new("WebCryptoAPI/generateKey/failures_AES-CTR.https.any.js", "Bad usages: *apsulate*", WptDivergence.NeedsKeyEncapsulation),
        new("WebCryptoAPI/generateKey/failures_AES-GCM.https.any.js", "Bad usages: *apsulate*", WptDivergence.NeedsKeyEncapsulation),
        new("WebCryptoAPI/generateKey/failures_AES-KW.https.any.js", "Bad usages: *apsulate*", WptDivergence.NeedsKeyEncapsulation),
        new("WebCryptoAPI/generateKey/failures_ECDH.https.any.js", "Bad usages: *apsulate*", WptDivergence.NeedsKeyEncapsulation),
        new("WebCryptoAPI/generateKey/failures_ECDSA.https.any.js", "Bad usages: *apsulate*", WptDivergence.NeedsKeyEncapsulation),
        new("WebCryptoAPI/generateKey/failures_HMAC.https.any.js", "Bad usages: *apsulate*", WptDivergence.NeedsKeyEncapsulation),
        new("WebCryptoAPI/generateKey/failures_RSA-OAEP.https.any.js", "Bad usages: *apsulate*", WptDivergence.NeedsKeyEncapsulation),
        new("WebCryptoAPI/generateKey/failures_RSA-PSS.https.any.js", "Bad usages: *apsulate*", WptDivergence.NeedsKeyEncapsulation),
        new("WebCryptoAPI/generateKey/failures_RSASSA-PKCS1-v1_5.https.any.js", "Bad usages: *apsulate*", WptDivergence.NeedsKeyEncapsulation),
        new("WebCryptoAPI/import_export/ec_importKey_failures_ECDH.https.any.js", "Bad usages: *apsulate*", WptDivergence.NeedsKeyEncapsulation),
        new("WebCryptoAPI/import_export/ec_importKey_failures_ECDSA.https.any.js", "Bad usages: *apsulate*", WptDivergence.NeedsKeyEncapsulation),

        // ---------------------------------------------------------------- streams
        // Nothing about interface-object exposure any more: sebastienros/jint#3195 installs all thirteen of the
        // Streams Standard's interfaces as globals, which turned default-reader.any.js's seven
        // NeedsStreamInterfaceGlobals rows green and made construct-byob-request.any.js vendorable.
        //
        // The whole file: it obtains a non-transferable ArrayBuffer from WebAssembly.Memory, which is the only
        // way to get one, so every row fails in the fixture rather than in the code under test. The engine's
        // own refusal of a detached or non-transferable buffer is covered by bad-buffers-and-views.any.js and
        // enqueue-with-detached-buffer.any.js, which both pass.
        new("streams/readable-byte-streams/non-transferable-buffers.any.js", "*", WptDivergence.NeedsWebAssembly),

        // ---------------------------------------------------------------- compression
        // The SharedArrayBuffer rows of the two bad-chunk files, which take their SAB constructor from
        // WebAssembly.Memory through their own inline helper rather than through common/sab.js. One glob per
        // chunk type covers all four formats, which it could not do while brotli's rows of the same families
        // failed for a different reason — https://github.com/sebastienros/jint/issues/3210 removed that
        // reason, so the entry can now say the one thing that is actually true of every row it names.
        new("compression/compression-bad-chunks.any.js", "chunk of type SharedArrayBuffer should error the stream for *", WptDivergence.NeedsWebAssembly),
        new("compression/compression-bad-chunks.any.js", "chunk of type shared Uint8Array should error the stream for *", WptDivergence.NeedsWebAssembly),
        new("compression/decompression-bad-chunks.any.js", "chunk of type SharedArrayBuffer should error the stream for *", WptDivergence.NeedsWebAssembly),
        new("compression/decompression-bad-chunks.any.js", "chunk of type shared Uint8Array should error the stream for *", WptDivergence.NeedsWebAssembly),

#if !NET11_0_OR_GREATER
        // The two lenient-decompression divergences on older targets, and the only six rows in
        // the whole corpus that assert them: a member that ends early and a member with something after it.
        // Globbed over the format now, because all three of the formats this file carries — deflate, gzip and
        // brotli, the fourth value deflate-raw not being one of them — diverge in exactly the same way and for
        // exactly the same reason: BrotliStream reports how many bytes it consumed no more than the deflate
        // family does, so the last byte of a brotli stream can be dropped, or a junk byte appended, and the
        // decoder still hands over the payload rather than erroring. The unchanged-input row of all three
        // passes, which is what the driver's no-passing-test rule holds these two globs to.
        new("compression/decompression-corrupt-input.any.js", "truncating the input for * should give an error", WptDivergence.NeedsIncrementalInflater),
        new("compression/decompression-corrupt-input.any.js", "trailing junk for * should give an error", WptDivergence.NeedsIncrementalInflater),
#endif

        // ---------------------------------------------------------------- FileAPI
        // Nothing: the corpus is 342-for-342. Blob.textStream() arrived with sebastienros/jint#3211, and the
        // three Blob-constructor.any.js rows that sat here under NeedsTriage were one engine defect rather
        // than three Blob ones — Array.prototype.values/keys/entries gated on ObjectInstance.IsArrayLike
        // where https://tc39.es/ecma262/#sec-array.prototype.values reads no `length` at all
        // (sebastienros/jint#3209). Vendor/README.md keeps both accounts.

        // ---------------------------------------------------------------- workers
        // Three rows of one decision family and none of them a surprise: the worker global is the global the
        // engine already builds plus the worker names, and these are the names it deliberately does not add.
        // Each is a numbered divergence in the design — see WptDivergence.NeedsDeclinedWorkerGlobals for the
        // citations. The interface objects that used to head this list are gone from it:
        // sebastienros/jint#3195 gave the worker global a real DedicatedWorkerGlobalScope.prototype chain, so
        // `self instanceof WorkerGlobalScope` passes on its own merits.
        new("workers/Worker-constructor-proto.any.js",
            "Tests that setting the proto of a built in constructor is not reset.", WptDivergence.NeedsDeclinedWorkerGlobals),
        new("workers/WorkerNavigator.any.js",
            "Testing Navigator properties on workers.", WptDivergence.NeedsDeclinedWorkerGlobals),
        new("workers/WorkerNavigator-hardware-concurrency.any.js",
            "Test worker navigator hardware concurrency.", WptDivergence.NeedsDeclinedWorkerGlobals),

        // Nesting is off by default, so `Worker` is undefined inside a worker — a grant withheld rather than a
        // name declined, which is why it is its own category. The file's other row asserts that SharedWorker is
        // absent outside a window and passes.
        new("workers/semantics/multiple-workers/exposure.any.js", "Worker exposure", WptDivergence.NeedsWorkerNesting),

        // Two of the nine module-worker cases, and the only two: one imports from a second origin through a
        // `.sub.js` fixture wptserve would have substituted a host into, the other imports through
        // `redirect.py`. Neither fixture is vendored, so the worker's module loader refuses the specifier and
        // the parent hears the startup failure as an `error` event — which is the file's own reject path, so
        // these fail as tests rather than hanging the file. The other seven — static, nested static, dynamic,
        // nested dynamic, both orders of the mixed pair, and eval(import()) — pass.
        new("workers/modules/dedicated-worker-import.any.js", "Static import (cross-origin).", WptDivergence.NeedsWptServer),
        new("workers/modules/dedicated-worker-import.any.js", "Static import (redirect).", WptDivergence.NeedsWptServer),

        // The one genuine defect this corpus found was not in the worker code — `self` was installed once for
        // every global as a writable data property, against Window's [Replaceable] definition, where
        // WorkerGlobalScope's is a plain readonly attribute — and it is fixed:
        // https://github.com/sebastienros/jint/issues/3224 gave the worker global its own definition, on that
        // global alone, because Window's is right as it is.
        //
        // These two rows stayed red across that fix, and the reason is the lane rather than the engine. Both
        // assert what a SLOPPY-MODE assignment does — self.any.js that the value did not change,
        // Worker-replace-self.any.js that nothing was thrown — and a read-only attribute refuses an assignment
        // silently only in sloppy mode. This lane's file is the body of a module, so the refusal arrives as
        // the TypeError strict mode owes: self.any.js used to fail with `expected object
        // "DedicatedWorkerGlobalScope" but got 1` and now fails with `TypeError`, and Worker-replace-self
        // reports the exception its own catch turns into an assert_unreached. Nothing short of a
        // classic-script worker moves either, which is a divergence Jint declines by design — see
        // WptDivergence.NeedsClassicWorkerScript, and WorkerMechanismTests for the engine's half pinned in
        // both modes.
        new("workers/interfaces/WorkerGlobalScope/self.any.js", "self = 1", WptDivergence.NeedsClassicWorkerScript),
        new("workers/Worker-replace-self.any.js", "Test that self is not replaceable.", WptDivergence.NeedsClassicWorkerScript),

        // ---------------------------------------------------------------- encoding, the XMLHttpRequest half
        // The file runs each single-byte decoder twice: once through TextDecoder over a locally built
        // Uint8Array, and once through XMLHttpRequest over resources/single-byte-raw.py, a wptserve handler
        // that answers with the bytes 0x00..0xFE labelled with the charset from its query string. The
        // TextDecoder half — the same 168 labels, the same expectations — passes.
        new("encoding/single-byte-decoder.any.js", "*(XMLHttpRequest)", WptDivergence.NeedsWptServer),

        // encoding/unsupported-encodings.any.js has no entry. Its four "… with BOM should decode as UTF-16LE"
        // rows sat here under NeedsTriage from the change that vendored it (#4270) until #4282 made
        // XMLHttpRequest's text response run Encoding's "decode", whose BOM sniff overrides the charset; all
        // fourteen rows pass, two of them a mark the sniff must not find (00 00 FE FF).

        // ------------------------------------------- hr-time, user-timing and the performance timeline
        // Nothing. The five NeedsPerformanceObserver rows and the one NeedsPerformanceEventTarget row that
        // stood here until PerformanceObserver landed all pass now, and so does the whole of the
        // performance-timeline corpus that arrived with it.

        // ---------------------------------------------------------------- fetch
        // The forbidden-header-name lists, which HeadersGuard documents declining. The 18 "is allowed to use"
        // rows of the same file pass, which is what keeps the glob honest.
        new("fetch/api/headers/headers-forbidden-override.any.js", "header * is forbidden to use value *", WptDivergence.NeedsForbiddenHeaderNames),
        new("fetch/api/headers/header-setcookie.any.js", "Set-Cookie is a forbidden response header", WptDivergence.NeedsForbiddenHeaderNames),

        new("fetch/api/response/response-consume-stream.any.js", "Getting a redirect Response stream", WptDivergence.NeedsApiBaseUrl),

        // The remaining members of the browser request model this engine deliberately has not — see the category.
        new("fetch/api/request/request-structure.any.js", "Check destination attribute", WptDivergence.NeedsBrowserRequestModel),
        new("fetch/api/request/request-structure.any.js", "Check isReloadNavigation attribute", WptDivergence.NeedsBrowserRequestModel),
        new("fetch/api/request/request-structure.any.js", "Check isHistoryNavigation attribute", WptDivergence.NeedsBrowserRequestModel),
        new("fetch/api/request/request-error.any.js", "RequestInit's window is not null", WptDivergence.NeedsBrowserRequestModel),
        new("fetch/api/request/request-error.any.js", "RequestInit's mode is no-cors and method is not simple", WptDivergence.NeedsBrowserRequestModel),

        // The one row of request-disturbed.any.js that no conforming implementation passes. Its two siblings
        // — "…became disturbed" and "Request construction failure should not set bodyUsed" — were the
        // corpus's NeedsTriage debt and are fixed (#3618); this one asks that `new Request(input, {body})`
        // disturb `input` as well, and https://fetch.spec.whatwg.org/#dom-request creates the proxy that
        // disturbs it only "if initBody is null and inputBody is non-null". With an init body there is no
        // proxy, nothing reads the input's body, and bodyUsed stays false — which is what undici answers too.
        // Chrome satisfies this row's bodyUsed assertion and still fails the row on the next line
        // ("body should not change"), because it replaces the input's stream where a proxy leaves it in
        // place; Firefox fails both rows outright. See WptDivergence.AssertsWhatNothingRequires.
        new("fetch/api/request/request-disturbed.any.js",
            "Input request used for creating new request became disturbed even if body is not used",
            WptDivergence.AssertsWhatNothingRequires),

        // https://fetch.spec.whatwg.org/#concept-bodyinit-extract runs the multipart/form-data encoding
        // algorithm over an empty entry list, which is the closing boundary and not nothing. The file says so
        // itself, in a comment above the row: "This test assumes that the empty string be returned but it is
        // not clear whether that is right. See https://github.com/web-platform-tests/wpt/pull/3950."
        new("fetch/api/request/request-consume-empty.any.js", "Consume empty FormData request body as text", WptDivergence.AssertsWhatNothingRequires),

        // ---- what the server lane found. WptServer (issue #3260) is what let these files make a real
        // request for the first time; WptHarness._serverBackedFiles is the list of the files it runs.
        //
        // The five defects it turned up were all filed rather than fixed there, and all five are now fixed:
        // #3281 and #3283 first, then #3279, #3280 and #3282 together, which is what emptied
        // WptDivergence.NeedsTriage again. The entries below are the lane's *decisions*, which no fix moves.

        // The other half of accept-header.any.js, and not a defect: Accept-Language is a browser reporting
        // the user's language preferences, and there is no user here. Its sibling rows — the Accept the
        // standard gives every client, whether the script named one or not — pass since #3279.
        new("fetch/api/basic/accept-header.any.js",
            "Request through fetch should have a 'accept-language' header", WptDivergence.NeedsBrowserRequestHeaders),

        // `redirect: "manual"` hands the script the redirect response rather than a browser's opaque filtered
        // one, which FetchTransport documents as Node's reading of the algorithm — see
        // WptDivergence.NeedsOpaqueRedirect. The "follow" and "error" rows of both files pass, which is what
        // keeps the glob honest.
        new("fetch/api/redirect/redirect-location.any.js", "Redirect 30* in \"manual\" mode *", WptDivergence.NeedsOpaqueRedirect),
        new("fetch/api/redirect/redirect-empty-location.any.js",
            "redirect response with empty Location, manual mode", WptDivergence.NeedsOpaqueRedirect),


        // The three rows the .NET HTTP stack does not carry rather than the engine getting wrong: a header
        // value with a byte above ASCII. WptServerTests.AHeaderValueAboveAsciiDoesNotSurviveTheHttpStack is
        // the evidence, measured with no engine in the picture. The XMLHttpRequest row is the same table run
        // a second way — the file sends every value through setRequestHeader as well as through fetch — and
        // it began to fail the moment the server lane got the shipped interface instead of the shim's
        // corpus reader, which is what retired this file's two NeedsXmlHttpRequest rows.
        new("fetch/api/headers/header-values.any.js", "fetch() with all valid values", WptDivergence.NeedsPermissiveHeaderTransport),
        new("fetch/api/headers/header-values.any.js", "XMLHttpRequest with all valid values", WptDivergence.NeedsPermissiveHeaderTransport),
        new("fetch/api/basic/request-headers-nonascii.any.js",
            "Non-ascii bytes in request headers", WptDivergence.NeedsPermissiveHeaderTransport),

        // The one server has no TLS, and the row is an https fetch that has to succeed. Its neighbour, the one that
        // expects a refusal, passes here only because that fetch is refused too: WebApiFetchIntegrityTests and
        // CorsTests.IntegrityFailsForAnOpaqueResponse are what pin the opaque case.
        new("fetch/api/basic/integrity.sub.any.js", "Empty string integrity for opaque response", WptDivergence.NeedsWptServer),

        // ---- webidl/ ----

        // Only the global of a [Global] interface has a prototype that cannot be replaced, and the global of a plain
        // engine implements none. The browser lane runs the same file over a window, where it passes.
        new("webidl/ecmascript-binding/global-immutable-prototype.any.js", "Setting to a different prototype", WptDivergence.NeedsWindowGlobal),

        // ---- xhr/ ----

        // Six rows of one file, all the same rule: `open(…, false)` then a `responseType` is an
        // InvalidAccessError only "if the current global object is a Window object", and this one is not.
        // Named one by one rather than globbed, because the seventh row of that same shape — the one that
        // assigns "nosuchtype" — passes: WebIDL discards a value the enumeration does not name before the
        // setter runs, so there is nothing left to refuse. The file's other thirty-six rows pass too.
        new("xhr/responsetype.any.js", "Set responseType to \"\" when readyState is OPENED and the sync flag is set.", WptDivergence.NeedsWindowGlobal),
        new("xhr/responsetype.any.js", "Set responseType to \"json\" when readyState is OPENED and the sync flag is set.", WptDivergence.NeedsWindowGlobal),
        new("xhr/responsetype.any.js", "Set responseType to \"document\" when readyState is OPENED and the sync flag is set.", WptDivergence.NeedsWindowGlobal),
        new("xhr/responsetype.any.js", "Set responseType to \"arraybuffer\" when readyState is OPENED and the sync flag is set.", WptDivergence.NeedsWindowGlobal),
        new("xhr/responsetype.any.js", "Set responseType to \"blob\" when readyState is OPENED and the sync flag is set.", WptDivergence.NeedsWindowGlobal),
        new("xhr/responsetype.any.js", "Set responseType to \"text\" when readyState is OPENED and the sync flag is set.", WptDivergence.NeedsWindowGlobal),

        // One row of two: it builds a Document to send, and there is no document to build one from. The
        // file's point — that send() stringifies an ordinary object — is the row that passes.
        new("xhr/send-data-es-object.any.js", "object whose toString() returns a document, expected to throw",
            WptDivergence.NeedsWindowGlobal),

        // The file's one test decodes a Shift_JIS body, which is one of the seven encodings the label
        // table names and refuses.
        new("xhr/overridemimetype-unsent-state-force-shiftjis.any.js",
            "XMLHttpRequest: overrideMimeType() in unsent state, enforcing Shift-JIS encoding",
            WptDivergence.NeedsLegacyMultiByteEncodings),

        // Ten rows of text-utf8.any.js build a Request from the empty string to get at Request.text(); the
        // ten that go through fetch and read a real response pass.

        // The one row this corpus still names, and it is not a defect: an empty FormData body is asked to
        // serialize to nothing, where HTML's encoding algorithm delegates the framing to RFC 7578 and RFC
        // 2046, whose grammar makes the close-delimiter mandatory — and where no browser passes the row
        // either. So it is the corpus's one permanent entry; see WptDivergence.AssertsWhatNothingRequires
        // for the reading, and Vendor/README.md for the grammar and the wpt.fyi measurement.
        new("fetch/api/response/response-consume-empty.any.js",
            "Consume empty FormData response body as text", WptDivergence.AssertsWhatNothingRequires),

        // ---------------------------------------------------------------- structured clone
        new("html/webappapis/structured-clone/structured-clone.any.js", "Growable SharedArrayBuffer", WptDivergence.NeedsWebAssembly),
        new("html/webappapis/structured-clone/structured-clone.any.js", "ImageBitmap", WptDivergence.NeedsOffscreenCanvas),
        new("html/webappapis/structured-clone/structured-clone.any.js", "OffscreenCanvas", WptDivergence.NeedsOffscreenCanvas),

        // ---------------------------------------------------------------- web locks
        // The only two rows of the whole corpus that do not pass, and both for the same reason: they build a
        // second context with `new Worker(...)` so that two client ids can appear on one resource. The
        // driver's engine has no Worker — WebApiFeatures.Default never includes the flag and names no
        // provider — so both throw before asserting. WebLocksTests asserts the same property with two
        // engines and one shared LockManager, which is the seam that exists for it.
        new("web-locks/query.https.any.js", "query() reports different ids for held locks from different contexts", WptDivergence.NeedsASecondClient),
        new("web-locks/query.https.any.js", "query() can observe a deadlock", WptDivergence.NeedsASecondClient),

        // The three defects this corpus filed — an Error's `cause` was not carried, Blob and File were not
        // serializable at all, and %Object.prototype% was refused — were fixed by
        // https://github.com/sebastienros/jint/issues/3212, and their thirty rows left with them. What
        // remains above is the environment: a WebAssembly-backed growable SharedArrayBuffer, and the two
        // canvas interfaces.
    ];

    public static IEnumerable<object[]> UrlSuiteFiles() => Cases("url");

    public static IEnumerable<object[]> EncodingSuiteFiles() => Cases("encoding");

    /// <summary>
    /// Every suite of the WebCryptoAPI corpus, as (suite directory) pairs. A sub-directory is a suite of its
    /// own — <see cref="WptCorpus.TestFiles"/> lists a directory's own <c>.any.js</c> files and never
    /// descends — so the root files and each of the seven operation directories get their own theory.
    /// </summary>
    private static readonly string[] _webCryptoSuites =
    [
        "WebCryptoAPI",
        "WebCryptoAPI/derive_bits_keys",
        "WebCryptoAPI/digest",
        "WebCryptoAPI/encrypt_decrypt",
        "WebCryptoAPI/generateKey",
        "WebCryptoAPI/import_export",
        "WebCryptoAPI/sign_verify",
        "WebCryptoAPI/wrapKey_unwrapKey",
    ];

    public static IEnumerable<object[]> WebCryptoSuiteFiles() => Cases("WebCryptoAPI");

    public static IEnumerable<object[]> WebCryptoDeriveSuiteFiles() => Cases("WebCryptoAPI/derive_bits_keys");

    public static IEnumerable<object[]> WebCryptoDigestSuiteFiles() => Cases("WebCryptoAPI/digest");

    public static IEnumerable<object[]> WebCryptoEncryptSuiteFiles() => Cases("WebCryptoAPI/encrypt_decrypt");

    public static IEnumerable<object[]> WebCryptoGenerateKeySuiteFiles() => Cases("WebCryptoAPI/generateKey");

    public static IEnumerable<object[]> WebCryptoImportExportSuiteFiles() => Cases("WebCryptoAPI/import_export");

    public static IEnumerable<object[]> WebCryptoSignVerifySuiteFiles() => Cases("WebCryptoAPI/sign_verify");

    public static IEnumerable<object[]> WebCryptoWrapKeySuiteFiles() => Cases("WebCryptoAPI/wrapKey_unwrapKey");

    /// <summary>
    /// The Streams Standard's corpus, split the same way the WebCryptoAPI one is: the root files are a suite
    /// and each sub-directory is another, because <see cref="WptCorpus.TestFiles"/> lists a directory's own
    /// files and never descends. <c>transferable/</c> contributes exactly one file — the rest of that
    /// directory is a browsing context, see <see cref="_notVendored"/>.
    /// </summary>
    private static readonly string[] _streamsSuites =
    [
        "streams",
        "streams/readable-streams",
        "streams/readable-byte-streams",
        "streams/writable-streams",
        "streams/transform-streams",
        "streams/piping",
        "streams/transferable",
    ];

    public static IEnumerable<object[]> StreamsSuiteFiles() => Cases("streams");

    public static IEnumerable<object[]> ReadableStreamsSuiteFiles() => Cases("streams/readable-streams");

    public static IEnumerable<object[]> ReadableByteStreamsSuiteFiles() => Cases("streams/readable-byte-streams");

    public static IEnumerable<object[]> WritableStreamsSuiteFiles() => Cases("streams/writable-streams");

    public static IEnumerable<object[]> TransformStreamsSuiteFiles() => Cases("streams/transform-streams");

    public static IEnumerable<object[]> StreamsPipingSuiteFiles() => Cases("streams/piping");

    public static IEnumerable<object[]> TransferableStreamsSuiteFiles() => Cases("streams/transferable");

    /// <summary>
    /// The Compression Standard's corpus and the URL Pattern one, a single directory each.
    /// </summary>
    public static IEnumerable<object[]> CompressionSuiteFiles() => Cases("compression");

    public static IEnumerable<object[]> UrlPatternSuiteFiles() => Cases("urlpattern");

    /// <summary>
    /// The File API's three vendored suites: its two directories, plus the one root file that is about a
    /// <c>Blob</c> rather than about a <c>FileReader</c> — see <see cref="_notVendored"/> for the one that
    /// is not.
    /// </summary>
    private static readonly string[] _fileApiSuites =
    [
        "FileAPI",
        "FileAPI/blob",
        "FileAPI/file",
        "FileAPI/reading-data-section",
        "FileAPI/url",
    ];

    public static IEnumerable<object[]> FileApiSuiteFiles() => Cases("FileAPI");

    public static IEnumerable<object[]> FileApiBlobSuiteFiles() => Cases("FileAPI/blob");

    public static IEnumerable<object[]> FileApiFileSuiteFiles() => Cases("FileAPI/file");

    public static IEnumerable<object[]> FileApiReadingDataSuiteFiles() => Cases("FileAPI/reading-data-section");

    public static IEnumerable<object[]> FileApiUrlSuiteFiles() => Cases("FileAPI/url");

    /// <summary>
    /// The three vendored <c>workers/</c> directories. Every file in them runs <b>inside a real module
    /// worker</b> — see <see cref="WptHarness.RunsInAWorker"/> for the rule and <c>Vendor/README.md</c> for the
    /// twenty upstream files that cannot be reached at all.
    /// </summary>
    /// <summary>
    /// The <c>workers/</c> files that deliberately run in the <b>top-level</b> lane, because their subject is a
    /// page creating workers rather than the worker global itself. They carry no <c>// META: global=</c> key,
    /// which is what <see cref="WptHarness.RunsInAWorker"/> reads, and they get a
    /// <see cref="WptWorkerProvider"/> in the parent engine so the workers they create are real ones running
    /// vendored corpus modules.
    /// </summary>
    private static readonly string[] _topLevelWorkersFiles =
    [
        "workers/modules/dedicated-worker-import.any.js",
    ];

    private static readonly string[] _workersSuites =
    [
        "workers",
        "workers/interfaces/WorkerGlobalScope",
        "workers/modules",
        "workers/semantics/multiple-workers",
    ];

    public static IEnumerable<object[]> WorkersSuiteFiles() => Cases("workers");

    public static IEnumerable<object[]> WorkerGlobalScopeSuiteFiles() => Cases("workers/interfaces/WorkerGlobalScope");

    public static IEnumerable<object[]> WorkerModulesSuiteFiles() => Cases("workers/modules");

    public static IEnumerable<object[]> MultipleWorkersSuiteFiles() => Cases("workers/semantics/multiple-workers");

    /// <summary>
    /// The HTML and DOM corpora, split the way the others are: one suite per directory, because
    /// <see cref="WptCorpus.TestFiles"/> lists a directory's own files and never descends.
    /// </summary>
    private static readonly string[] _htmlSuites =
    [
        "html/webappapis/timers",
        "html/webappapis/microtask-queuing",
        "html/webappapis/structured-clone",
    ];

    private static readonly string[] _domSuites =
    [
        "dom/events",
        "dom/abort",
    ];

    /// <summary>
    /// The Fetch corpus, in six directories. Two of them — <c>headers</c> and <c>response</c> — were vendored
    /// for the files that build their own <c>Headers</c> and their own body; three more arrived with
    /// <see cref="WptServer"/>, which is what a file asking for a URL now has to talk to; and
    /// <c>fetch/api/request</c> arrived with <c>Options.WebApi.Fetch.BaseUrl</c>, which is the API base URL
    /// every file in it resolves its relative url against.
    /// </summary>
    private static readonly string[] _fetchSuites =
    [
        "fetch/api/abort",
        "fetch/api/basic",
        "fetch/api/body",
        "fetch/api/headers",
        "fetch/api/redirect",
        "fetch/api/request",
        "fetch/api/response",
    ];

    public static IEnumerable<object[]> HrTimeSuiteFiles() => Cases("hr-time");

    public static IEnumerable<object[]> UserTimingSuiteFiles() => Cases("user-timing");

    public static IEnumerable<object[]> PerformanceTimelineSuiteFiles() => Cases("performance-timeline");

    public static IEnumerable<object[]> TimersSuiteFiles() => Cases("html/webappapis/timers");

    public static IEnumerable<object[]> MicrotaskQueuingSuiteFiles() => Cases("html/webappapis/microtask-queuing");

    public static IEnumerable<object[]> StructuredCloneSuiteFiles() => Cases("html/webappapis/structured-clone");

    public static IEnumerable<object[]> DomEventsSuiteFiles() => Cases("dom/events");

    public static IEnumerable<object[]> DomAbortSuiteFiles() => Cases("dom/abort");

    public static IEnumerable<object[]> FetchAbortSuiteFiles() => Cases("fetch/api/abort");

    public static IEnumerable<object[]> FetchBasicSuiteFiles() => Cases("fetch/api/basic");

    public static IEnumerable<object[]> FetchBodySuiteFiles() => Cases("fetch/api/body");

    public static IEnumerable<object[]> FetchHeadersSuiteFiles() => Cases("fetch/api/headers");

    public static IEnumerable<object[]> FetchRedirectSuiteFiles() => Cases("fetch/api/redirect");

    public static IEnumerable<object[]> FetchRequestSuiteFiles() => Cases("fetch/api/request");

    public static IEnumerable<object[]> FetchResponseSuiteFiles() => Cases("fetch/api/response");

    public static IEnumerable<object[]> XhrSuiteFiles() => Cases("xhr");

    /// <summary>
    /// The Web Locks corpus, one directory. Its helper — <c>web-locks/resources/helpers.js</c>, which eight
    /// of the files include — is vendored beside it and is not a suite: a sub-directory is only a suite when
    /// something names it as one, and <see cref="WptCorpus.TestFiles"/> never descends.
    /// </summary>
    public static IEnumerable<object[]> WebLocksSuiteFiles() => Cases("web-locks");

    public static IEnumerable<object[]> ConsoleSuiteFiles() => Cases("console");

    public static IEnumerable<object[]> WebIdlSuiteFiles() => Cases("webidl/ecmascript-binding");

    [TestCaseSource(nameof(UrlSuiteFiles))]
    public void RunsTheUrlSuite(string file) => RunSuiteFile(file);

    [TestCaseSource(nameof(EncodingSuiteFiles))]
    public void RunsTheEncodingSuite(string file) => RunSuiteFile(file);

    [TestCaseSource(nameof(WebCryptoSuiteFiles))]
    public void RunsTheWebCryptoSuite(string file) => RunSuiteFile(file);

    [TestCaseSource(nameof(WebCryptoDeriveSuiteFiles))]
    public void RunsTheWebCryptoDeriveSuite(string file) => RunSuiteFile(file);

    [TestCaseSource(nameof(WebCryptoDigestSuiteFiles))]
    public void RunsTheWebCryptoDigestSuite(string file) => RunSuiteFile(file);

    [TestCaseSource(nameof(WebCryptoEncryptSuiteFiles))]
    public void RunsTheWebCryptoEncryptDecryptSuite(string file) => RunSuiteFile(file);

    [TestCaseSource(nameof(WebCryptoGenerateKeySuiteFiles))]
    public void RunsTheWebCryptoGenerateKeySuite(string file) => RunSuiteFile(file);

    [TestCaseSource(nameof(WebCryptoImportExportSuiteFiles))]
    public void RunsTheWebCryptoImportExportSuite(string file) => RunSuiteFile(file);

    [TestCaseSource(nameof(WebCryptoSignVerifySuiteFiles))]
    public void RunsTheWebCryptoSignVerifySuite(string file) => RunSuiteFile(file);

    [TestCaseSource(nameof(WebCryptoWrapKeySuiteFiles))]
    public void RunsTheWebCryptoWrapKeySuite(string file) => RunSuiteFile(file);

    [TestCaseSource(nameof(StreamsSuiteFiles))]
    public void RunsTheStreamsSuite(string file) => RunSuiteFile(file);

    [TestCaseSource(nameof(ReadableStreamsSuiteFiles))]
    public void RunsTheReadableStreamsSuite(string file) => RunSuiteFile(file);

    [TestCaseSource(nameof(ReadableByteStreamsSuiteFiles))]
    public void RunsTheReadableByteStreamsSuite(string file) => RunSuiteFile(file);

    [TestCaseSource(nameof(WritableStreamsSuiteFiles))]
    public void RunsTheWritableStreamsSuite(string file) => RunSuiteFile(file);

    [TestCaseSource(nameof(TransformStreamsSuiteFiles))]
    public void RunsTheTransformStreamsSuite(string file) => RunSuiteFile(file);

    [TestCaseSource(nameof(StreamsPipingSuiteFiles))]
    public void RunsTheStreamsPipingSuite(string file) => RunSuiteFile(file);

    [TestCaseSource(nameof(TransferableStreamsSuiteFiles))]
    public void RunsTheTransferableStreamsSuite(string file) => RunSuiteFile(file);

    [TestCaseSource(nameof(CompressionSuiteFiles))]
    public void RunsTheCompressionSuite(string file) => RunSuiteFile(file);

    [TestCaseSource(nameof(UrlPatternSuiteFiles))]
    public void RunsTheUrlPatternSuite(string file) => RunSuiteFile(file);

    [TestCaseSource(nameof(FileApiSuiteFiles))]
    public void RunsTheFileApiSuite(string file) => RunSuiteFile(file);

    [TestCaseSource(nameof(FileApiBlobSuiteFiles))]
    public void RunsTheFileApiBlobSuite(string file) => RunSuiteFile(file);

    [TestCaseSource(nameof(FileApiFileSuiteFiles))]
    public void RunsTheFileApiFileSuite(string file) => RunSuiteFile(file);

    [TestCaseSource(nameof(FileApiReadingDataSuiteFiles))]
    public void RunsTheFileApiReadingDataSuite(string file) => RunSuiteFile(file);

    [TestCaseSource(nameof(FileApiUrlSuiteFiles))]
    public void RunsTheFileApiUrlSuite(string file) => RunSuiteFile(file);

    [TestCaseSource(nameof(WorkersSuiteFiles))]
    public void RunsTheWorkersSuite(string file) => RunSuiteFile(file);

    [TestCaseSource(nameof(WorkerGlobalScopeSuiteFiles))]
    public void RunsTheWorkerGlobalScopeSuite(string file) => RunSuiteFile(file);

    [TestCaseSource(nameof(WorkerModulesSuiteFiles))]
    public void RunsTheWorkerModulesSuite(string file) => RunSuiteFile(file);

    [TestCaseSource(nameof(MultipleWorkersSuiteFiles))]
    public void RunsTheMultipleWorkersSuite(string file) => RunSuiteFile(file);

    [TestCaseSource(nameof(HrTimeSuiteFiles))]
    public void RunsTheHrTimeSuite(string file) => RunSuiteFile(file);

    [TestCaseSource(nameof(UserTimingSuiteFiles))]
    public void RunsTheUserTimingSuite(string file) => RunSuiteFile(file);

    [TestCaseSource(nameof(PerformanceTimelineSuiteFiles))]
    public void RunsThePerformanceTimelineSuite(string file) => RunSuiteFile(file);

    [TestCaseSource(nameof(TimersSuiteFiles))]
    public void RunsTheTimersSuite(string file) => RunSuiteFile(file);

    [TestCaseSource(nameof(MicrotaskQueuingSuiteFiles))]
    public void RunsTheMicrotaskQueuingSuite(string file) => RunSuiteFile(file);

    [TestCaseSource(nameof(StructuredCloneSuiteFiles))]
    public void RunsTheStructuredCloneSuite(string file) => RunSuiteFile(file);

    [TestCaseSource(nameof(DomEventsSuiteFiles))]
    public void RunsTheDomEventsSuite(string file) => RunSuiteFile(file);

    [TestCaseSource(nameof(DomAbortSuiteFiles))]
    public void RunsTheDomAbortSuite(string file) => RunSuiteFile(file);

    [TestCaseSource(nameof(FetchAbortSuiteFiles))]
    public void RunsTheFetchAbortSuite(string file) => RunSuiteFile(file);

    [TestCaseSource(nameof(FetchBasicSuiteFiles))]
    public void RunsTheFetchBasicSuite(string file) => RunSuiteFile(file);

    [TestCaseSource(nameof(FetchBodySuiteFiles))]
    public void RunsTheFetchBodySuite(string file) => RunSuiteFile(file);

    [TestCaseSource(nameof(FetchHeadersSuiteFiles))]
    public void RunsTheFetchHeadersSuite(string file) => RunSuiteFile(file);

    [TestCaseSource(nameof(FetchRedirectSuiteFiles))]
    public void RunsTheFetchRedirectSuite(string file) => RunSuiteFile(file);

    [TestCaseSource(nameof(FetchResponseSuiteFiles))]
    public void RunsTheFetchResponseSuite(string file) => RunSuiteFile(file);

    [TestCaseSource(nameof(XhrSuiteFiles))]
    public void RunsTheXhrSuite(string file) => RunSuiteFile(file);

    [TestCaseSource(nameof(FetchRequestSuiteFiles))]
    public void RunsTheFetchRequestSuite(string file) => RunSuiteFile(file);

    [TestCaseSource(nameof(WebLocksSuiteFiles))]
    public void RunsTheWebLocksSuite(string file) => RunSuiteFile(file);

    [TestCaseSource(nameof(ConsoleSuiteFiles))]
    public void RunsTheConsoleSuite(string file) => RunSuiteFile(file);

    [TestCaseSource(nameof(WebIdlSuiteFiles))]
    public void RunsTheWebIdlSuite(string file) => RunSuiteFile(file);

    /// <summary>
    /// The inventory check: what is vendored, what is run, and what is deliberately absent must all agree.
    /// </summary>
    /// <remarks>
    /// This is what a re-vendor runs into. A suite file that arrives without a minimum-test entry would
    /// otherwise be embedded and never run — a theory case is generated per file, but the file has to be
    /// declared to be held to anything — and one that arrives against a <see cref="_notVendored"/> reason
    /// would quietly go red for a cause somebody already decided about.
    /// </remarks>
    [Test]
    public void EveryVendoredFileIsAccountedFor()
    {
        var problems = new List<string>();

        foreach (var path in WptCorpus.Paths)
        {
            // Checked over every vendored path, not only over the two suites' own directories, so that a
            // pattern naming a directory (encoding/legacy-mb-*) is checked by something.
            foreach (var (pattern, reason) in _notVendored)
            {
                if (WptExclusion.MatchesPattern(pattern, path))
                {
                    problems.Add($"{path} is vendored although \"{pattern}\" says it should not be ({reason})");
                }
            }

            if (path.EndsWith(".any.js", StringComparison.Ordinal) && !_minimumTests.ContainsKey(path))
            {
                problems.Add($"{path} is vendored but has no entry in the minimum-test table, so nothing runs it");
            }

            // resources/ is the harness itself and common/ is what every standard shares, so neither is ever
            // a suite — a .any.js under one would be the harness testing itself, and WptCorpus.TestFiles
            // refuses to be asked about them at all. Checked here rather than left to that refusal because
            // nothing asks: a corpus bump that dropped one in would simply never run it.
            if (WptCorpus.IsShared(path) && path.EndsWith(".any.js", StringComparison.Ordinal))
            {
                problems.Add($"{path} is under a shared helper root, which is never a suite — see WptCorpus.SharedDirectories");
            }

            // A document belongs to the browser lane, and this project is where that has to be said, because
            // this is the project the corpus is embedded in. Jint.Tests.Browser holds the other half — every
            // document under a suite is a case, a not-vendored row or a helper — but it cannot see a document
            // vendored somewhere no lane claims, and such a file would be embedded, byte-verified and never
            // run by anything. The two exceptions are the shared roots, whose documents are fixtures a test
            // frames or navigates to rather than tests: common/blank.html and common/dummy.xhtml today.
            if (WptCorpus.IsBrowserTestFile(path)
                && !WptCorpus.IsShared(path)
                && !WptCorpus.IsUnderABrowserSuite(path))
            {
                problems.Add($"{path} is a document under no browser-lane suite, so nothing runs it — see "
                    + $"{nameof(WptCorpus)}.{nameof(WptCorpus.BrowserSuites)} and Jint.Tests.Browser/Wpt/AGENTS.md");
            }
        }

        foreach (var declared in _minimumTests.Keys)
        {
            if (!WptCorpus.Contains(declared))
            {
                problems.Add($"{declared} has a minimum-test entry but is not vendored");
            }
        }

        foreach (var exclusion in _exclusions)
        {
            if (!WptCorpus.Contains(exclusion.File))
            {
                problems.Add($"{exclusion.File} carries an exclusion but is not vendored");
            }
        }

        // The theory cases are generated from the corpus, so an empty corpus would be an empty, green run.
        WptCorpus.TestFiles("url").Should().HaveCountGreaterThan(15);
        WptCorpus.TestFiles("encoding").Should().HaveCountGreaterThan(15);
        WptCorpus.TestFiles("compression").Should().HaveCountGreaterThan(10);
        WptCorpus.TestFiles("urlpattern").Should().HaveCountGreaterThan(2);
        WptCorpus.TestFiles("hr-time").Should().HaveCount(2);
        WptCorpus.TestFiles("user-timing").Should().HaveCountGreaterThan(15);

        // And a browser-lane suite that names a directory holding no document is a typo whose only symptom
        // would be a theory with no cases in another project.
        foreach (var suite in WptCorpus.BrowserSuites)
        {
            WptCorpus.BrowserTestFiles(suite).Should().NotBeEmpty($"{suite} is named as a browser-lane suite");
        }

        // And a sub-directory that lost its theory member would be a suite nothing runs, which the
        // minimum-test check above cannot see: it proves a file is declared, not that a theory reaches it.
        // Every declared suite must therefore produce cases, and every vendored .any.js must belong to one of
        // the declared suites.
        CheckSuiteGroup("WebCryptoAPI/", _webCryptoSuites);
        CheckSuiteGroup("streams/", _streamsSuites);
        CheckSuiteGroup("FileAPI/", _fileApiSuites);
        CheckSuiteGroup("workers/", _workersSuites);
        CheckSuiteGroup("html/", _htmlSuites);
        CheckSuiteGroup("dom/", _domSuites);
        CheckSuiteGroup("fetch/", _fetchSuites);

        string.Join(Environment.NewLine, problems).Should().BeEmpty();

        void CheckSuiteGroup(string prefix, string[] suites)
        {
            foreach (var suite in suites)
            {
                WptCorpus.TestFiles(suite).Should().NotBeEmpty($"{suite} must produce theory cases");
            }

            foreach (var path in WptCorpus.Paths)
            {
                if (!path.StartsWith(prefix, StringComparison.Ordinal)
                    || !path.EndsWith(".any.js", StringComparison.Ordinal))
                {
                    continue;
                }

                if (Array.TrueForAll(suites, suite => !WptCorpus.TestFiles(suite).Contains(path)))
                {
                    problems.Add($"{path} is vendored but belongs to no declared {prefix.TrimEnd('/')} suite, so no theory runs it");
                }
            }
        }
    }

    /// <summary>
    /// Every vendored <c>.any.js</c> is reached by exactly one test-case source, and every source reaches
    /// only vendored files.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The check above proves a file is <i>declared</i> — that it has a minimum-test entry and belongs to a
    /// suite in one of the suite arrays. It cannot prove anything <i>runs</i> it: those arrays are prose
    /// until a <c>[TestCaseSource]</c> naming a member that produces them exists, and deleting the test (or
    /// its attribute, or renaming the member it names) would leave a whole standard silently unrun with the
    /// whole inventory still green. So this walks the sources themselves and holds their union to the
    /// corpus.
    /// </para>
    /// <para>
    /// It is also what stops two sources overlapping. Suites are directories and
    /// <see cref="WptCorpus.TestFiles"/> never descends, so a file belongs to exactly one — a second source
    /// covering it would double every one of its cases and, worse, make an exclusion that is stale in one
    /// test look live because the other still matched it.
    /// </para>
    /// </remarks>
    [Test]
    public void EveryVendoredTestFileIsReachedByExactlyOneSource()
    {
        var reachedBy = new Dictionary<string, string>(StringComparer.Ordinal);
        var sources = 0;

        foreach (var method in typeof(WptTestRunner).GetMethods(BindingFlags.Public | BindingFlags.Instance))
        {
            var testCaseSources = method.GetCustomAttributes<TestCaseSourceAttribute>().ToArray();
            if (testCaseSources.Length == 0)
            {
                continue;
            }

            sources++;

            foreach (var attribute in testCaseSources)
            {
                var member = typeof(WptTestRunner).GetMethod(
                    attribute.SourceName!,
                    BindingFlags.Public | BindingFlags.Static);
                member.Should().NotBeNull($"{method.Name} names \"{attribute.SourceName}\"");

                var rows = (IEnumerable<object[]>) member!.Invoke(null, null)!;
                var any = false;
                foreach (var row in rows)
                {
                    any = true;
                    var file = (string) row[0];
                    reachedBy.TryGetValue(file, out var already).Should().BeFalse(
                        $"{file} is reached by both {already} and {method.Name}");
                    reachedBy[file] = method.Name;
                }

                any.Should().BeTrue($"{attribute.SourceName} must produce cases");
            }
        }

        // A floor rather than an equality, so adding a standard needs no edit here — but low enough to be
        // meaningless only if most of the file were deleted, which is the failure this number guards.
        sources.Should().BeGreaterThanOrEqualTo(20, "each vendored suite is one test-case source");

        var vendored = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var path in WptCorpus.Paths)
        {
            if (path.EndsWith(".any.js", StringComparison.Ordinal))
            {
                vendored.Add(path);
            }
        }

        reachedBy.Keys.Should().BeEquivalentTo(vendored,
            "every vendored .any.js must be reached by a source, and a source must reach nothing else");
    }

    /// <summary>
    /// The worker lane holds exactly the <c>workers/</c> corpus, and holds all of it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <see cref="WptHarness.RunsInAWorker"/> asks two questions, and a corpus bump can break either. A
    /// <c>workers/</c> file whose <c>// META: global=</c> line stopped naming a worker global would quietly
    /// fall back to the top-level engine, where it would assert nothing about a worker and stay green — the
    /// most expensive kind of silence a conformance driver can have. And a file vendored into
    /// <c>workers/</c> that is really about a <i>window</i> creating a worker would be run as a worker's own
    /// body, which is not what it is for.
    /// </para>
    /// <para>
    /// So both directions are pinned here rather than left to the rule. Everything outside <c>workers/</c> is
    /// covered by the same walk, which is what says the lane cannot widen: the directory clause is the reason
    /// no previously vendored suite can move, and this is the check that it stays the reason.
    /// </para>
    /// <para>
    /// <see cref="_topLevelWorkersFiles"/> is the one carve-out, and it is the second half of the rule rather
    /// than an exemption from it: a <c>workers/</c> file with no <c>// META: global=</c> key at all is a file
    /// about a <i>page</i> creating workers, which is exactly what the second problem above describes. Such a
    /// file runs in the top-level lane and creates real workers from there — <c>WptHarness.Execute</c> gives a
    /// <c>workers/</c> directory a <see cref="WptWorkerProvider"/> for it — so naming it here says which files
    /// are meant to, and a corpus bump that adds another has to say so too.
    /// </para>
    /// </remarks>
    [Test]
    public void EveryWorkerLaneFileIsAWorkersFile()
    {
        var problems = new List<string>();
        var inTheWorkerLane = 0;

        foreach (var path in WptCorpus.Paths)
        {
            if (!path.EndsWith(".any.js", StringComparison.Ordinal))
            {
                continue;
            }

            var inWorkersDirectory = path.StartsWith("workers/", StringComparison.Ordinal);
            var runsInAWorker = WptHarness.RunsInAWorker(path);

            if (runsInAWorker)
            {
                inTheWorkerLane++;
            }

            if (runsInAWorker && !inWorkersDirectory)
            {
                problems.Add($"{path} would run inside a worker, but only the workers/ corpus is meant to");
            }
            else if (inWorkersDirectory && !runsInAWorker && !Array.Exists(_topLevelWorkersFiles, f => string.Equals(f, path, StringComparison.Ordinal)))
            {
                problems.Add($"{path} is a workers/ file that would run in the top-level engine, where it "
                    + "would assert nothing about a worker");
            }
        }

        string.Join(Environment.NewLine, problems).Should().BeEmpty();

        // And the lane is not empty, which the two rules above would both be satisfied by.
        inTheWorkerLane.Should().BeGreaterThanOrEqualTo(10, "the workers/ corpus runs inside real workers");
    }

    /// <summary>
    /// The server lane holds exactly the files it says it holds, and every one of them is vendored.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <c>WptHarness._serverBackedFiles</c> is a list rather than a rule — see there for why — so it is the
    /// one place in this driver where a file's <i>environment</i> is decided by a name that nothing else
    /// checks. A typo in it would be silent in the worst way: the file would run on the ordinary engine, its
    /// <c>fetch</c> would be the shim's corpus reader, and the suite would fail for a reason that looks like
    /// an engine defect. So the names are held to the corpus.
    /// </para>
    /// <para>
    /// The other direction matters just as much, and is what the second half asserts: the lane is the only
    /// place in the driver that grants <see cref="WebApiFeatures.Fetch"/>, so it is the boundary of the
    /// promise that no suite can open a socket. A file that drifted into it — or a rule that widened to a
    /// directory — would move that boundary without anything saying so.
    /// </para>
    /// </remarks>
    [Test]
    public void TheServerLaneHoldsExactlyTheFilesItNames()
    {
        var named = WptHarness.ServerBackedFiles.ToArray();

        named.Should().NotBeEmpty("the server lane is what every fetch file that asks for a URL runs in");

        foreach (var file in named)
        {
            WptCorpus.Contains(file).Should().BeTrue($"{file} is in the server lane but is not vendored");
            WptHarness.IsServerBacked(file).Should().BeTrue($"{file} must answer for itself");
        }

        // And nothing outside the list is in it, which is the half that keeps the socket boundary where it is.
        foreach (var path in WptCorpus.Paths)
        {
            if (path.EndsWith(".any.js", StringComparison.Ordinal) && !Array.Exists(named, f => string.Equals(f, path, StringComparison.Ordinal)))
            {
                WptHarness.IsServerBacked(path).Should().BeFalse($"{path} is not one of the files the server lane names");
            }
        }

        // Every server-backed file must be one a theory reaches, which for these is the fetch group and the
        // xhr one — the second arrived whole, because every file in it opens a URL.
        foreach (var file in named)
        {
            (file.StartsWith("fetch/api/", StringComparison.Ordinal) || file.StartsWith("xhr/", StringComparison.Ordinal))
                .Should().BeTrue($"{file} is in the server lane, which exists for the fetch and xhr corpora");
        }
    }

    /// <summary>
    /// The local-scheme lane holds exactly the files it names, and no file is in two lanes at once.
    /// </summary>
    /// <remarks>
    /// <para>
    /// It is the second place in the driver that grants <see cref="WebApiFeatures.Fetch"/>, so it moves the
    /// boundary the test above guards and has to be held to the same rule. What keeps the promise here is not
    /// a port but the absence of one: a lane engine's <c>UrlFilter</c> refuses <b>every</b> URL, and the only
    /// requests these files make are of <c>blob:</c> and <c>data:</c> URLs, which scheme fetch answers from the
    /// engine's own blob URL store and from the URL itself before a filter is consulted at all. So a file that drifted into this lane would gain
    /// the interfaces and no reach whatever — but it would also gain the <i>shipped</i> <c>fetch</c> and
    /// <c>XMLHttpRequest</c> in place of the shim's corpus reader, and fail for a reason that looks like an
    /// engine defect.
    /// </para>
    /// <para>
    /// A file in both lanes would be a contradiction rather than a doubling: the server lane's filter admits
    /// its own port and this one's admits nothing, and which of the two an engine got would depend on the
    /// order of two <c>if</c> statements.
    /// </para>
    /// </remarks>
    [Test]
    public void TheLocalSchemeLaneHoldsExactlyTheFilesItNames()
    {
        var named = WptHarness.LocalSchemeBackedFiles.ToArray();

        named.Should().NotBeEmpty("the local-scheme lane is what the blob: and data: URL suites run in");

        foreach (var file in named)
        {
            WptCorpus.Contains(file).Should().BeTrue($"{file} is in the local-scheme lane but is not vendored");
            WptHarness.IsLocalSchemeBacked(file).Should().BeTrue($"{file} must answer for itself");
            WptHarness.IsServerBacked(file).Should().BeFalse($"{file} cannot be in two lanes at once");
        }

        foreach (var path in WptCorpus.Paths)
        {
            if (path.EndsWith(".any.js", StringComparison.Ordinal) && !Array.Exists(named, f => string.Equals(f, path, StringComparison.Ordinal)))
            {
                WptHarness.IsLocalSchemeBacked(path).Should().BeFalse($"{path} is not one of the files the local-scheme lane names");
            }
        }
    }

    [Test]
    public void TheHarnessShimAndItsHelpersAreEmbedded()
    {
        WptCorpus.Prelude.Should().Contain("__wpt", "the driver reads its results back through that object");

        // The two suites' `// META: script=` lines name these; a build that stopped embedding one would
        // otherwise show up as every file in a suite failing for an unrelated-looking reason.
        foreach (var helper in new[]
                 {
                     "common/subset-tests.js",
                     "common/subset-tests-by-key.js",
                     "common/sab.js",
                     "encoding/resources/encodings.js",
                     "url/resources/urltestdata.json",
                     "url/resources/urltestdata-javascript-only.json",
                     "url/resources/setters_tests.json",
                     "WebCryptoAPI/util/helpers.js",
                     "WebCryptoAPI/util/ec_key_fixtures.js",
                     "WebCryptoAPI/util/rsa_key_fixtures.js",
                     "WebCryptoAPI/util/okp_key_fixtures.js",
                     "streams/resources/recording-streams.js",
                     "streams/resources/rs-test-templates.js",
                     "streams/resources/rs-utils.js",
                     "streams/resources/test-utils.js",
                     // The two streams garbage-collection files and FileAPI/blob/Blob-stream.any.js name it
                     // as `/common/gc.js`, from the wpt root.
                     "common/gc.js",
                     "compression/resources/formats.js",
                     "compression/resources/decompress.js",
                     "compression/resources/decompression-input.js",
                     "compression/resources/concatenate-stream.js",
                     // Vendored third-party code with its own licence beside it: three compression files
                     // check their own output by inflating it with pako rather than with the engine's own
                     // DecompressionStream, which is the point — a round trip through one implementation
                     // proves nothing about the bytes.
                     "compression/third_party/pako/pako_inflate.min.js",
                     "urlpattern/resources/urlpatterntests.js",
                     "urlpattern/resources/urlpattern-hasregexpgroups-tests.js",
                     "urlpattern/resources/urlpatterntestdata.json",
                     // Named as `../support/Blob.js` from both FileAPI suites, which is the one shape of
                     // META reference that leaves a suite's own directory.
                     "FileAPI/support/Blob.js",

                     // The blob-URL lane's shared body: the same twelve tests run once through `fetch` and
                     // once through `XMLHttpRequest`, which is what the file exists to make possible.
                     "FileAPI/url/resources/fetch-tests.js",

                     "user-timing/resources/user-timing-helper.js",
                     "performance-timeline/performanceobservers.js",
                     "dom/abort/resources/abort-signal-any-tests.js",
                     "html/webappapis/structured-clone/structured-clone-battery-of-tests.js",
                     "html/webappapis/structured-clone/structured-clone-battery-of-tests-with-transferables.js",
                     "html/webappapis/structured-clone/structured-clone-battery-of-tests-harness.js",
                     "fetch/api/resources/utils.js",
                     "fetch/api/resources/data.json",
                     // The server lane's two: `/common/utils.js` is the token generator redirect-count.any.js
                     // names, and top.txt is the file half the redirect suite redirects *to* — served by
                     // WptServer out of this same corpus, which is what keeps the bytes vendored.
                     "common/utils.js",
                     "fetch/api/resources/top.txt",
                     "fetch/api/response/response-stream-disturbed-util.js",
                     "encoding/resources/single-byte-decoder.js",
                 })
        {
            WptCorpus.Contains(helper).Should().BeTrue($"{helper} must be embedded");
        }
    }

    private static IEnumerable<object[]> Cases(string suite)
    {
        foreach (var file in WptCorpus.TestFiles(suite))
        {
            yield return [file];
        }
    }

    /// <summary>
    /// Runs one file and holds it to two rules. Every failing test must be named by an exclusion, and every
    /// exclusion must match at least one failing test and no passing one.
    /// </summary>
    /// <remarks>
    /// The second rule is the whole reason a glob is safe to write here. An entry that has stopped applying
    /// — because the engine was fixed, or because a corpus bump renamed or removed the case — fails the run
    /// instead of sitting there forever, and one that would widen to cover a test that works fails for that
    /// too, so <c>*</c> can never turn an exclusion into a blanket.
    /// </remarks>
    private static void RunSuiteFile(string file)
    {
        var outcome = WptHarness.Run(file);

        outcome.HarnessError.Should().BeNull($"{file} must run to completion; {outcome.TimerClockEvidence}");

        // An entry scoped to another operating system is invisible here — it excludes nothing and the
        // staleness rules below do not ask it to match, which is what keeps the table exact per OS.
        var exclusions = Array.FindAll(_exclusions,
            e => string.Equals(e.File, file, StringComparison.Ordinal) && e.AppliesOnThisPlatform);
        var matchedFailing = new bool[exclusions.Length];
        var matchedPassing = new List<string>?[exclusions.Length];
        var failures = new List<string>();

        foreach (var result in outcome.Results)
        {
            var excluded = false;
            for (var i = 0; i < exclusions.Length; i++)
            {
                if (!exclusions[i].Matches(result.Name))
                {
                    continue;
                }

                excluded = true;
                if (result.Passed)
                {
                    (matchedPassing[i] ??= []).Add(result.Name);
                }
                else
                {
                    matchedFailing[i] = true;
                }
            }

            if (!result.Passed && !excluded)
            {
                failures.Add($"[{result.Status}] {result.Name}: {result.Message}");
            }
        }

        var stale = new List<string>();
        for (var i = 0; i < exclusions.Length; i++)
        {
            if (matchedPassing[i] is { } passing)
            {
                stale.Add($"\"{exclusions[i].TestName}\" ({exclusions[i].Divergence}) covers {passing.Count} test(s) that pass, "
                    + $"the first being \"{passing[0]}\"");
            }
            else if (!matchedFailing[i])
            {
                stale.Add($"\"{exclusions[i].TestName}\" ({exclusions[i].Divergence}) matches no test in the file");
            }
        }

        // Before the failure and staleness reports, because a file that produced nothing would otherwise be
        // reported as a wall of exclusions that match no test rather than as the empty run it is.
        outcome.Results.Count.Should().BeGreaterThanOrEqualTo(
            _minimumTests[file],
            $"{file} must actually have run its corpus");

        Report(file, failures, stale);
    }

    private static void Report(string file, List<string> failures, List<string> stale)
    {
        if (failures.Count == 0 && stale.Count == 0)
        {
            return;
        }

        var message = new StringBuilder();
        message.Append(file).AppendLine(":");

        if (stale.Count > 0)
        {
            message.Append("  ").Append(stale.Count)
                .AppendLine(" exclusion(s) that no longer apply — remove or narrow them:");
            foreach (var entry in stale)
            {
                message.Append("    ").AppendLine(entry);
            }
        }

        if (failures.Count > 0)
        {
            message.Append("  ").Append(failures.Count)
                .AppendLine(" failing test(s) — fix them, or add them to the exclusion table with a category:");
            foreach (var entry in failures)
            {
                message.Append("    ").AppendLine(entry);
            }
        }

        message.ToString().Should().BeEmpty();
    }
}
#endif
