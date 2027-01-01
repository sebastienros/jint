# Vendored web-platform-tests

Everything in this directory is copied verbatim from
[web-platform-tests](https://github.com/web-platform-tests/wpt), at commit

    6c7127bdd9f2cc6a3668fd9791757843e09d5a9e

`wpt-LICENSE.md` is that commit's `LICENSE.md`; the corpus is redistributed here under the 3-Clause BSD
License it carries. Paths under this directory mirror paths in the wpt tree, which is what the harness's
`// META: script=` and `fetch()` resolution rely on — see `Jint.Tests.csproj` for the `LogicalName` that
keeps them intact through embedding.

One directory carries a second licence, because upstream vendors third-party code of its own:
`compression/third_party/pako/` is [pako](https://github.com/nodeca/pako) under the MIT License, with wpt's
own copy of that licence and its `README` beside the minified inflater. Three compression files check their
output by inflating it with pako rather than with the engine's own `DecompressionStream`, which is the point
— a round trip through one implementation proves nothing about the bytes.

## What runs this

`Jint.Tests/Wpt/WptTestRunner.cs`, one test case per `.any.js` file, on a fresh engine built with
`UseWebApis(WebApiFeatures.Default)` plus the fetch object model — `Headers`, `Request` and `Response`, and,
for every file but the thirty-one the [server lane](#the-server-lane) names and the four the local-scheme lane
names, pointedly not `fetch`, so no suite gets outbound network access — and a `DiagnosticsSink`, which is what makes
an exception escaping a timer callback, an event listener or a `queueMicrotask` callback report-and-continue
rather than erupt from the pump. `WptDiagnosticsSink` says why the driver needs one and why it records the
reports instead of discarding them; the timers-and-microtask section below has the same account in prose.
`Jint.Tests/Wpt/Prelude/testharness-shim.js`
— *not* vendored — stands in for upstream's `testharness.js`; its header says what it implements and where it
deliberately differs. `WptHarness.cs` documents the three decisions a reader is most likely to want: the
engine supplies its own `setTimeout` — the shim's `step_timeout` is a forwarder onto it, so the streams
suites' 45 timer sites are decided by the shipped `TimerQueue` — `// META: variant=` sharding is ignored
because one unsharded run is the union of every variant, and why the object model is there at all
(`url/urlencoded-parser.any.js` runs each of its 35 inputs through `URLSearchParams`, `Request.formData()`
and `Response.formData()`, one algorithm reached three ways; and the `headers/` and `response/` suites are
about those three interfaces and nothing else, which is what let that half of the corpus be vendored years
before there was anything for the other half to talk to).

Eighteen standards are vendored: `url/`, `encoding/`, `compression/`, `urlpattern/`, `hr-time/`,
`user-timing/`, `performance-timeline/`, `xhr/`, `web-locks/`, `console/` and `webidl/ecmascript-binding/` as one suite each, `FileAPI/` as **five** (its
root, `blob/`, `file/`, `reading-data-section/` and `url/`), `workers/` as **four**, `html/webappapis/` as
**three** (timers, microtask-queuing, structured-clone), `dom/` as **two** (events, abort), `fetch/api/` as
**seven** (abort, basic, body, headers, redirect, request, response), `WebCryptoAPI/` as **eight** and
`streams/` as **seven** — their root files plus one suite per sub-directory, because `WptCorpus.TestFiles` lists a directory's own files and never descends. That is 405
theory cases over 41,702 assertions, of which 2,927 do not pass and every one is named in the driver's
table; the whole driver runs in about two minutes.

Those three figures are a census taken at the pin rather than a running tally, so they are restated whenever a
change moves them; the counts before the `webidl/` file arrived were 404 / 41,700 / 2,926, before the `console/`
suite arrived 398 / 41,677 / 2,926, before
[#4282](https://github.com/sebastienros/jint/issues/4282) gave
`XMLHttpRequest`'s text response its BOM sniff were 398 / 41,677 / 2,930, before the four files the `data:` arm of
scheme fetch let run ([#4270](https://github.com/sebastienros/jint/issues/4270)) were 394 / 41,651 / 2,926, before the `web-locks/` suite arrived 382 / 41,581 / 2,932, before the
three File and Performance suites
348 / 41,435 / 2,939, before the
`xhr/` corpus 305 / 41,157 / 2,966, before
[#3260](https://github.com/sebastienros/jint/issues/3260) stood a wpt server up 273 / 40,657 / 2,889,
before [#3195](https://github.com/sebastienros/jint/issues/3195)'s interface-object exposure 270 / 40,631 /
2,907, and the paragraph they replaced had been left at 269 / 40,617 / 2,980 by an earlier change.

The corpora arrived a group at a time, most of them under
[issue #3185](https://github.com/sebastienros/jint/issues/3185); this file records what each of them says
about the engine, and the [inventory](#the-whole-corpus-standard-by-standard) at the end has the figures
corpus by corpus and lists what remains deliberately unvendored.

## Two lanes: the top-level engine, and a real worker

Every suite but one runs its file in the driver's own engine. The `workers/` corpus mostly does not, and
cannot: nearly every `.any.js` file in it that is reachable at all carries `// META: global=worker` or
`global=dedicatedworker`, because the file's whole subject *is* the worker global. Run in the driver's
top-level engine, `workers/Worker-custom-event.any.js` would test that engine's own `addEventListener`, pass,
and prove nothing — the same emptiness that keeps `urlpattern.https.any.js` out of the tree.

So the driver has a second lane. `WptWorkerProvider` is a `WorkerProvider` — the shipped host extension point
— and the file becomes the body of a **real module worker**, constructed by a real `new Worker(…, { type:
'module' })` from a parent engine, with the parent and the worker pumped cooperatively on the test's own
thread. Nothing here starts a thread: `OnWorkerStarted` starts nothing and the drive loop calls
`ProcessTasks` on the parent and on each live worker in turn, so a suite's outcome cannot depend on how two
schedulers interleaved. Results are read straight off the worker engine between turns rather than posted back,
so a defect in the serializer would present as a failing assertion rather than as every worker suite reporting
nothing.

Three consequences worth knowing:

* **`WptHarness.RunsInAWorker` picks the lane from the directory *and* the `// META: global=` key**, and needs
  both. The directory alone would force the lane on a `workers/` file that is really about a window creating a
  worker — which most of upstream's `workers/` tree is. The key alone would let a corpus bump move a settled
  suite by editing one comment, and would move the wrong ones: `global=window,worker` is true of both lanes and
  says nothing about which is worth running. `EveryWorkerLaneFileIsAWorkersFile` pins both directions.
* **The file is a module, where a browser's `.any.js` for a worker is a classic script.** Jint runs module
  workers only, so there is no classic script to evaluate and no `importScripts` to pull the harness in with;
  the loader serves one module whose source is the shim, then the file's `// META: script=` helpers, then the
  file — the same three-step composition the top-level lane performs with three `Execute` calls, and sound
  because the shim assigns everything it exports onto `globalThis` explicitly. The one behavioural difference
  is that module code is strict, and **two vendored rows now depend on sloppy mode**:
  `interfaces/WorkerGlobalScope/self.any.js`'s `self = 1` and `Worker-replace-self.any.js` both assign to
  `self` and assert the assignment was refused *silently*, which is what a read-only attribute does in sloppy
  mode and not what it does here. They were writable-either-way when the lane was built, and became the lane's
  own divergence the day [#3224](https://github.com/sebastienros/jint/issues/3224) made
  `WorkerGlobalScope.self` read-only; they are `NeedsClassicWorkerScript` below.
* **The worker gets the same environment the top-level engine gets**: `WebApiFeatures.Default` minus the
  grants a worker never inherits, plus the fetch object model, plus the shim's resource reader. A file's
  outcome therefore does not depend on which lane ran it.

There is one file the rule sends the other way, and it is the rule's second half rather than an exemption
from it. `workers/modules/dedicated-worker-import.any.js` carries no `// META: global=` key at all, because
its subject is a *page* creating workers — nine of them, each running a vendored corpus module whose subject
is `import`. So it runs in the top-level lane, and `WptHarness` gives a `workers/` directory a
`WptWorkerProvider` there too: the workers it creates are real ones, and the provider's second shape serves
them modules out of this tree, resolving a specifier exactly as the shim's `fetch` does. A specifier the
corpus does not hold is a startup failure the parent hears as an `error` event rather than a harness error,
which is what lets the two cases needing a wpt server be per-test exclusions. `_topLevelWorkersFiles` names
which files are meant to take this route, so a corpus bump that adds another has to say so.

The shim changed in one place for this. It used to install `self` unconditionally; it now does so only when
the engine has not, because `WorkerGlobalScope.self` is read-only in HTML and an unconditional assignment
would both overwrite what is under test and — the day the engine makes it read-only — throw out of a
strict-mode function and take every suite with it. That day has come:
[#3224](https://github.com/sebastienros/jint/issues/3224) landed, so `global.self !== global` is false on
every worker engine and the guard is the only thing keeping the shim off a read-only attribute.

One thing deliberately did **not** change: `GLOBAL.isWorker()` still answers `false` in the worker lane. The
shim cannot tell the lanes apart and nothing in the corpus asks — `isWindow()` is the only one of the three
ever called, and `false` is the right answer for it in both lanes. A file that guards a worker-specific branch
on `isWorker()` would skip it silently, so vendoring one means giving the shim a way to know first. That is
recorded rather than fixed because an unused mechanism is one nothing proves right.

Tests that do not pass are named in the driver's exclusion table with the category they belong to. An entry
there must match at least one failing test and no passing one, so a fix, a rename or a corpus bump cannot
leave a permanent exemption behind — the run fails until the table is brought back in line.

## The server lane

A third lane, added by [#3260](https://github.com/sebastienros/jint/issues/3260). Seventy-five files —
`WptHarness._serverBackedFiles` names thirty-one and the whole of `xhr/` is the rest — run on an engine
that has the shipped `fetch` and the shipped `XMLHttpRequest`, against `WptServer`: an in-process
HTTP/1.1 origin on the loopback interface, started once per test run.

**The interface came with the corpus.** Every file in `xhr/` opens a URL, so there is nothing in that
suite a lane without a server could run at all; giving the lane the real `XMLHttpRequest` is what makes
the corpus mean anything, and it also retired the thirty-five `NeedsXmlHttpRequest` rows of
`fetch/api/headers/header-values*`, which had been the shim's corpus reader refusing a `setRequestHeader`
it could not honour. One of those rows came back as `NeedsPermissiveHeaderTransport`, which is the same
reason its `fetch` sibling was already excluded. Every engine outside this lane still gets the reader.

**Why there is one.** Thirteen rows of the not-vendored table below used to read *"needs a wpt server"*. That
was roughly a quarter of everything parked, and it understated itself twice over: a file needing a server
usually cannot produce a test report at all, so it landed here rather than in the exclusion table, and the
per-test `NeedsWptServer` category was a single row. What those files want turned out to be narrow — a static
file, a header echo, a status code, a redirect, a trickled body. Not a browser, not a DOM.

**Why it is not `wptserve`.** Deno's runner drives the real Python server against an upstream checkout. That
would put a Python dependency in a .NET test suite's CI and give up the vendored-and-byte-verified model this
file is about. `WptServer` serves the *vendored* corpus instead — `WptCorpus`, the same bytes every other
suite reads — so nothing about provenance changes.

**What is a divergence, and how it is checked.** The `.py` handlers cannot run, so six of them are
reimplemented in C# and that is the one part of the corpus that is not vendored bytes. `WptServerTests` is
what stops a reimplementation quietly answering something else: thirteen tests, each written from the
upstream handler's source at the pin and named after it, so a corpus bump that changes one has something to
fail. What is ported and what is not:

| Upstream handler | What the C# does | What it deliberately does not |
| --- | --- | --- |
| `inspect-headers.py` | echoes the named request headers back as `x-request-<name>` | the `?cors` branch — Jint has no CORS model, so every file that passes it is parked for that instead |
| `status.py` | the status code, reason phrase, content type and body all out of the query | — |
| `method.py` | echoes the method, the four content headers (or `NO`) and the body | the `?cors` branch |
| `redirect.py` | `redirect_status`, `location`, the `simple` flag, the query-preserving location rewrite with its `&count=` hop counter, and the `token`/`max_count` stash | the `Access-Control-*` headers, the `OPTIONS` preflight branch, `redirect_referrerpolicy`, `delay` (no vendored file passes one) |
| `redirect-empty-location.py` | a 302 with an empty `Location` | — |
| `clean-stash.py` | drops one token's stash entry | — |
| `trickle.py` | `count` lines of `TEST_TRICKLE`, one every `ms` ms, with the same delay before the headers | — |
| `bad-chunk-encoding.py` | `count` well-formed chunks and then the literal bytes `garbage` where a chunk header should be, with no terminating chunk | — |
| `xhr/content.py` | the request body — or the `content` parameter — plus the method, query, content length and content type as `X-Request-*` headers, each falling back to the literal `NO` | — |
| `xhr/delay.py` | sleeps `ms` ms and answers `TEST_DELAY` | the two `Access-Control-*` headers |
| `xhr/echo-content-type.py` | the request's own `Content-Type` as the body | — |
| `xhr/echo-headers.py` | the request's header lines as the body, one `Name: value` each | — |
| `xhr/form.py` | `id:<id>;value:<value>;` out of the posted form, urlencoded or multipart | the other fields of a `FormData`; no vendored file reads one |
| `xhr/status.py`, `xhr/trickle.py` | the same two handlers again — upstream keeps a copy of each in both suites | — |

Everything else is a file out of the vendored tree, served with a content type from its extension; a path the
corpus does not hold is a 404 rather than a CLR exception, because unlike the shim's resource reader this one
is answering a request the corpus itself composed.

**An `.asis` file is the whole response.** wptserve writes one to the socket as it stands, status line and
all, which is the point of the six the xhr corpus has: a 280 with a made-up reason phrase, an `HTTP/1.0`
response, a repeated `Content-Length`, header values that are empty or hold a vertical tab. So they do not
go through the response writer at all — that composes a response, and these *are* one. Two things are
normalized on the way out and nothing else is: the line terminators, because upstream stores them as LF and
`System.Net.Http` will not parse that framing, and the blank line that ends the header block, which none of
the six carries because upstream lets the connection close stand for it. `.gitattributes` marks them `-text`
so that a Windows checkout cannot rewrite the bytes underneath either of those decisions.

**Three things about the lane are load-bearing.**

* **It is a list, not a rule.** Giving the whole `fetch/api/` corpus the lane would turn thirty already-green
  rows into network-dependent ones for nothing: they build their own `Response` and never ask for a URL.
  `TheServerLaneHoldsExactlyTheFilesItNames` holds the list to the corpus in both directions, because the
  lane is the only place in the driver that grants `WebApiFeatures.Fetch` and is therefore the boundary of
  the promise that no suite can open a socket. The engine's `Options.WebApi.Fetch.UrlFilter` is
  `WptServer.Owns`, re-run on every redirect hop, so even inside the lane nothing can reach the network.
  One file differs: every URL of `fetch/api/request/request-bad-port.any.js` is on a port
  [port blocking](https://fetch.spec.whatwg.org/#port-blocking) refuses, which `Owns` would refuse too, so
  the file could not fail. Its engine admits every loopback URL and answers it in process
  (`WptHarness.RequestBadPort`), which leaves the engine's own check as the only thing that can reject.
* **The lane supplies the API base URL, and it is a setting rather than a shim.** Every file in the fetch
  corpus writes `fetch("../resources/status.py?…")` or `new Request("")`, and both are resolved "against the
  entry settings object's API base URL" — a document's URL. The driver sets
  `Options.WebApi.Fetch.BaseUrl` to the URL its own server really serves the file at, which is the harness
  playing the part of the browsing environment exactly as it does by supplying `location` and `GLOBAL` at
  all. It used to be a wrapper the shim put around `fetch`, which could not honestly reach `Request` — a file
  constructing one from a relative url is asserting about the constructor — and that is why the whole of
  `fetch/api/request/` was unvendorable until the setting existed. The lane also sets `Fetch.Referrer` and
  `Fetch.Origin` to the same origin, so `request-referrer.any.js` measures the engine's own "determine
  request's referrer", and gives each engine its own `CookieContainerCookieJar`, so a file's cookies are its
  own.
* **The drive loop had to learn to wait for something with no due time.** Every other lane treats "nothing
  queued and nothing scheduled" as proof that pumping cannot change the answer. A request in flight is
  neither — it is a completion on a thread-pool thread, and `Tasks.TimeUntilNextScheduledWork` has nothing
  to report about it, which is the case `Tasks.WaitForScheduledWork` documents as findable only by
  polling. So the server lane polls, with an idle timer reset by *progress* (a test settling) rather than by
  the wall clock, and a grace period deliberately longer than the lane's own `fetch` timeout so that a
  request the server never answers becomes a failing test rather than a stalled file.

**What it cost and what it bought.** The lane added 20 files and 326 assertions, and cost about **5 s**:
medians of five `--filter Jint.Tests.Wpt` runs each side on one Windows machine, 68 s before and 73 s after,
with the count identical on every run of both. Of those 326 assertions 233 passed the day the lane landed;
the 93 that did not were named in the exclusion table under five categories, four of which were engine defects
filed separately (see `WptDivergence.NeedsTriage`) and the fifth of which is not an engine matter at all — the
.NET HTTP stack does not carry a header value above ASCII, which
`WptServerTests.AHeaderValueAboveAsciiDoesNotSurviveTheHttpStack` measures with no engine in the picture.
**Every one of those defects is now fixed**, so 257 assertions pass and the 69 that do not are decisions and
that transport limit — see [what the fetch *network* corpus says](#what-the-fetch-network-corpus-says-about-this-engine)
below for the arithmetic.

**There is a third lane, and it has no server.** `FileAPI/url/url-with-fetch.any.js` and its `url-with-xhr`
sibling, `fetch/api/basic/scheme-data.any.js` and `encoding/unsupported-encodings.any.js` need the shipped
`fetch` and `XMLHttpRequest` and nothing to reach with them: the only URLs they open are `blob:` and `data:`
ones — the Fetch Standard's [local schemes](https://fetch.spec.whatwg.org/#local-scheme) — which scheme fetch
answers from the engine's own blob URL store and from the URL itself, without a transport. So
`WptHarness._localSchemeFiles` grants those four the same two features and then sets a `UrlFilter` that
refuses **every** URL there is — a stricter bound than the server lane's own port check, and one neither arm
ever consults. `TheLocalSchemeLaneHoldsExactlyTheFilesItNames` holds the list to the corpus in both directions
and refuses a file that is in both lanes, since the two filters contradict each other.

## Serving a file: content types, `.headers` sidecars and `.sub.` substitution

The server lane above is a set of `.py` handler ports and a static reader that knew four extensions. That is
all an `.any.js` file ever asks for, because the driver hands it to an engine directly and the server is only
there to answer its `fetch`. A **`.html`** test is different: a page is *loaded* from the server, and everything
about how wptserve turns a file on disk into a response then matters — its media type, the `.headers` sidecar
beside it, and the `{{…}}` substitution its name may ask for. This section is that half, added ahead of the
browser lane by [the headless-browser campaign](https://github.com/sebastienros/jint/issues/3575) so that the
lane can be about the lane. Nothing script-side changed with it: no vendored file was a `.sub.` file, had a
sidecar or passed a `?pipe=` before, so the corpus's own results are byte-identical either side.

`WptServerFiles` is the port, and `WptServerTests` holds it to `tools/wptserve/wptserve/` at the pin the same
way the handler tests hold the `.py` ports.

**Content types come from `constants.py`'s own table**, reproduced entire rather than trimmed to what is
vendored, because a trimmed copy would quietly stop being a copy. The fallback is
`application/octet-stream`, upstream's, where the old reader's was `text/plain`; only one vendored file
changed type as a result, `xhr/resources/well-formed.xml`, from `text/plain` to `application/xml`, and the
census is identical across that change. **wptserve adds no charset anywhere** — nothing under `tools/wptserve`
appends one to a guessed type — so the `charset=utf-8` a browser sees on `testharness.js` is not the table's
doing at all. It comes from a sidecar.

**`.headers` sidecars** are `load_headers` followed by `FileHandler.get_headers`, and four of their rules are
easy to get subtly wrong, so each has a case: the directory's `__dir__.headers` is applied *before* the file's
own; a repeated name is kept rather than overwritten and takes the position of its first appearance
(`ResponseHeaders.update` appends); a `Content-Type` in either sidecar suppresses the guess, which is
otherwise inserted *first* rather than appended; and a `.sub.headers` wins outright over a plain `.headers` of
the same base name and is substituted with escaping off. Three headers are the server's own framing and a
sidecar naming one is dropped — `Content-Length`, `Connection` and `Transfer-Encoding` — because every
response here writes its own and is delimited by its close. A file whose subject *is* a wrong framing uses
`.asis` instead, which bypasses all of this and puts the response on the wire byte for byte; that is what the
six the xhr corpus vendors are for.

**`.sub.` substitution** is `pipes.py`'s `template`, tokenizer included. Its grammar is four patterns tried in
order at each position with a *stop* — not a skip — at the first character none of them match, which is why
`{{ host }}` is a 500 upstream and is one here: a tokenizer that skipped whitespace would accept a spelling
wptserve rejects, and a corpus file written against it would then only work here. The extension picks the
escaping, exactly as `wrap_pipeline` does: `.html`, `.htm`, `.xht`, `.xhtml`, `.xml` and `.svg` get
`html.escape(…, quote=True)` — five characters and no more, which is why it is written by hand rather than
handed to `WebUtility.HtmlEncode` — and everything else, a `.sub.js` included, gets none.

**There is exactly one origin, and that is the whole of what substitution cannot reproduce.** wptserve runs on
two http ports and two https ports across several hostnames because a large part of the corpus is about what
happens *between* origins. This is one `TcpListener` on one loopback port with no TLS, so:

| Token | What it answers here |
| --- | --- |
| `{{host}}`, `{{domains[www]}}`, `{{domains[]}}`, `{{hosts[alt][www2]}}` | `127.0.0.1` — every host-shaped spelling, because there is one host |
| `{{ports[http][0]}}`, `{{ports[http][1]}}`, `{{ports[https][0]}}`, `{{ports[ws][0]}}` | the one port the listener bound, for every protocol and every index |
| `{{location[…]}}` | `server`, `scheme`, `host`, `hostname`, `port`, `path`/`pathname`, `query` — the request's own, undecoded |
| `{{GET[name]}}` | the first value for that parameter, or the empty string; the one lookup here that does not fail on a miss |
| `{{headers[name]}}` | the request header, and a 500 for a name the request did not send |
| `{{header_or_default(name, default)}}` | the header, or the default |
| `{{uuid()}}`, `{{$id:uuid()}}` … `{{$id}}` | a fresh UUID, and the variable form that lets a file use the same one twice |
| `{{url_base}}` | `/` |
| `{{file_hash(…)}}`, `{{fs_path(…)}}` | nothing: a 500 naming the variable. Both read the document root, and there is no document root — the corpus is embedded resources |

A file whose subject is a *second* origin therefore reads as same-origin here, which makes it un-runnable
rather than merely different: it belongs in the exclusion table or in the table above when a lane brings it
in, and never in a green run. Substitution is still faithful for the many files that only want *an* origin,
and `common/get-host-info.sub.js` — which 68 files of the browser lane's suites include — is the reason this
exists at all. A `.sub.any.js` file of the server lane is substituted the same way before the driver runs it.

**`?pipe=` is parsed and two pipes are implemented.** wptserve has fourteen; `sub` is needed to load an
`.html` test and `header(name,value)` by `fetch/api/basic/integrity.sub.any.js`, and an unknown one is a
**500 naming itself** rather than a file served as though the query were not there. That is the difference
between a server that says it cannot do something and a test that fails an assertion about the engine:
`xhr/abort-after-timeout.any.js` is a not-vendored row precisely because it asks for `?pipe=trickle(d1)`, and
with this it would say so on the wire.

Three smaller things the browser lane needs and the `.any.js` lane never did. The query and the fragment take
no part in finding a file — `filesystem_path` reads `url_parts.path` alone — and a percent-escape in the path
is decoded before the lookup, as `unquote` does. A `HEAD` carries the headers a `GET` would, `Content-Length`
included, and no body. And a path the corpus does not hold is a 404 with the same status line, content type
and empty body whatever its extension, so a missing `.html` fails the way a missing `.txt` always has.

## The harness itself, and the one file that is not vendored

`resources/` and `common/` are the wpt tree's two shared roots: the harness a page loads, and what every
standard's suites share. Neither is ever a **suite** — `WptCorpus.TestFiles` refuses to be asked about them
and `EveryVendoredFileIsAccountedFor` fails if either ever holds a `.any.js` — because a test case there
would be the harness testing itself. The rule for what lives in them is the rule for every other directory:
vendor what something references, and say why for the rest.

What the browser lane's five target directories (`dom/`, `html/dom/`,
`html/semantics/scripting-1/the-script-element/`, `xhr/`, `html/webappapis/`) reference, and which of it is
here:

| Vendored | Referrers at the pin | What it is |
| --- | --- | --- |
| `resources/testharness.js` (+ `.headers`) | 1764 | The real upstream harness — see the two-file note below |
| `resources/testdriver.js` (+ `.headers`) | 98 | The automation API a test drives input through |
| `resources/testdriver-vendor.js` (+ `.headers`) | 98 | Upstream's **empty** vendor hook, which `testdriver.js` expects to be replaced — the browser lane replaces it with an overlay |
| `resources/testdriver-actions.js` (+ `.headers`) | 85 | The action-sequence builder `testdriver.js` layers on top |
| `common/get-host-info.sub.js` | 68 | The origins helper, and the corpus's most-used `.sub.` file |
| `common/utils.js` | 37 | Already vendored: `token()`, the stash key generator |
| `common/blank.html` | 26 | An empty document, navigated to and framed |
| `common/subset-tests-by-key.js`, `common/subset-tests.js`, `common/gc.js`, `common/sab.js` | — | Already vendored for the `.any.js` lane |
| `common/dummy.xml`, `common/dummy.xhtml` | 6 | Two-line XML fixtures the parsing tests load |

The four `.headers` files are upstream's own, vendored beside the files they belong to, and they are what
gives the harness `Content-Type: text/javascript; charset=utf-8` — the answer to "where does wptserve add a
charset": in a sidecar, for those files, and nowhere else.

**`resources/testharness.css` is not here because it does not exist**: the pin has no such file, and
`testharness.js` loads no stylesheet. It is named in older wpt documentation and in a good deal of prose about
the harness, which is the only reason it is worth a sentence.

### Two harnesses, on purpose

There are now two implementations of `testharness.js` in this directory tree and they do not compete.

* `Prelude/testharness-shim.js` is **Jint's own**, and it stays. It implements the slice of upstream's harness
  the `.any.js` lane uses, runs in an engine with no DOM, and `WptHarnessTests` exercises every assertion in it
  from both sides. Nothing about that lane changes.
* `Vendor/resources/testharness.js` is **upstream's, verbatim**, and it is what a `.html` test loads through a
  `<script src>` when the browser lane arrives. A page has a document, a `<div id=log>` and an `onload`, so it
  can run the real thing, and running the real thing is most of what makes a browser lane's result mean
  something.

The file that bridges them is `resources/testharnessreport.js`, and it is **the one harness file deliberately
not vendored**. Upstream's is a stub whose whole purpose is to be replaced — *"intended for vendors to
implement code needed to integrate testharness.js tests with their own test systems"* — so vendoring it would
put bytes in this tree that the server never sends, which is the one thing the vendored-and-byte-verified
model is for. Jint's copy is `Prelude/testharnessreport.js`, beside the shim, and `WptServer` takes an overlay
string per instance and answers `/resources/testharnessreport.js` with it. The browser lane fills that slot
with the script that posts a page's results back to the driver, which it now does; what a page gets from any
other caller is what upstream's stub does, which in an engine with no `window.opener` is nothing at all.

## The browser lane

A fourth lane, and the first that is not in `Jint.Tests` at all. `Jint.Tests.Browser/Wpt/` loads a **document**
— a vendored `.html` served by `WptServer` at a real URL, navigated to in a real `Page`, running upstream's
real `resources/testharness.js` pulled in by a `<script src>`. It runs on **this** corpus at **this** pin,
reaching `WptCorpus`, `WptServer` and `WptExclusion` through `InternalsVisibleTo`; the dependency is one way,
and nothing in `Jint.Tests` references `Jint.Browser`. What the lane is, how the results come back and where a
divergence goes are [`Jint.Tests.Browser/Wpt/AGENTS.md`](../../../Jint.Tests.Browser/Wpt/AGENTS.md), and what
it *found* is `Jint.Tests.Browser/Wpt/README.md`. Three things about it belong here, in the file that owns the
corpus.

**What is vendored for it**, at this pin:

| Directory | Files | What they are |
| --- | --- | --- |
| `dom/events/` | 55 `.html` | The `.html` half of the DOM events suite, which used to be a single not-vendored row |
| `dom/events/resources/` | 2 `.html` | An empty document and a `beforeunload` frame, loaded by two of them |
| `html/webappapis/scripting/events/` | 12 `.html` | HTML's event-handler attributes: compilation, ordering, source text |
| `html/webappapis/scripting/processing-model-2/` | 25 `.html` | `window.onerror` and `<body onerror>` over every way a script can fail |
| `html/webappapis/scripting/processing-model-2/support/` | 2 `.js` | The two failing scripts those documents load |
| `dom/nodes/Document-createEvent.js` | 1 | The alias table `dom/events/EventTarget-dispatchEvent.html` loads by absolute path — once vendored alone, because without it that document silently reported **one** of its twenty-five tests |
| `dom/nodes/` | 165 `.html`/`.htm`, 16 `.js`, 1 `.xml` | The DOM standard's node suite, and the biggest thing this lane runs: 4,370 tests |
| `dom/collections/`, `dom/lists/` | 13 `.html` | `HTMLCollection`, `NamedNodeMap`, `DOMStringMap` and `DOMTokenList` |
| `dom/traversal/` | 13 `.html` | `NodeIterator` and `TreeWalker`; four of them are the walks that used to run forever ([#3765](https://github.com/sebastienros/jint/issues/3765)) |
| `dom/traversal/support/` | 1 `.html`, 1 `.js` | An empty document a filter's realm comes from, and the node assertions |
| `dom/ranges/` | 17 `.html` | The `Range` and `StaticRange` documents that do not load `dom/common.js`; the twenty-four that do are not-vendored rows |
| `html/browsers/browsing-the-web/history-traversal/` | 5 `.html` | `popstate` and `hashchange`, each as an interface and as what a move to a fragment fires |
| `html/browsers/browsing-the-web/history-traversal/event-order/` | 11 `.html` | The order of the two events around `pushState`, `replaceState` and a traversal, before and after `load` |
| `html/browsers/history/the-location-interface/` | 2 `.html` | `location.hash` set to the empty string, and from its own `hashchange` listener |
| `html/browsers/the-window-object/named-access-on-the-window-object/` | 16 `.html` | Named access on `Window`: which elements and frames `window.x` answers. Two of the files are what another one loads into a frame |
| `html/dom/` | 15 `.html`, 13 `.js` | ARIA reflection, `accessKeyLabel`, HTML's historical members, and **all ten** of HTML's reflection documents with the helpers they load — 56,660 assertions over every content attribute of every HTML element, which is the largest single body of conformance data this package runs |
| `html/dom/documents/dom-tree-accessors/` | 14 `.html` | The named getter of `Document`: `document.login` for a form, frame, image, embed or object of that name |
| `html/semantics/forms/the-form-element/` | 15 `.html` | The form element: `action`, `autocomplete`, `elements`, `length`, and its controls as indexed and named properties |
| `html/semantics/scripting-1/the-script-element/module/` | 1 `.js` | The module that most documents of the next row import |
| `html/semantics/scripting-1/the-script-element/module/dynamic-import/` | 4 `.html`, 6 `.js` | The base URL of an `import()`: in inline and external scripts, in an event handler attribute, and in code made from a string |
| `webidl/ecmascript-binding/` | 1 `.html`, 1 `.any.js` | The named properties object of `Window`, one internal method per test, and the prototype chain of the global, no object of which accepts another prototype |
| `webidl/ecmascript-binding/legacy-platform-object/` | 4 `.html`, 1 `.js` | Web IDL's own algorithms for an object with indexed or named properties: read, write, define and list the keys. The `.js` is the descriptor assertion two of them load |
| `dom/constants.js` | 1 | The `Node` and `NodeFilter` constant tables, shared by `dom/nodes/` and `dom/traversal/` |
| `dom/common.js` is *not* here | — | It calls `document.createCDATASection` at file scope, which the bindings do not have, so every document that loads it reports nothing at all |

**Sixteen more cases exist that are not files here.** wptserve manufactures a `<name>.any.html` document for each
`.any.js`, and `WptServerWrappers` is the port of that handler — so the nine `.any.js` files of `dom/events/`, the six
of `console/` and the one of `webidl/ecmascript-binding/` run a second time in the browser lane, in a real `Window` realm, without being vendored twice. Only the *window*
wrapper is generated: upstream's dedicated-worker one builds a classic worker whose body opens with
`importScripts`, which is the same reason `workers/*.worker.js` is a row below.

**The `.any.js` rules did not change.** A `.html`, `.htm`, `.xhtml` or `.xht` file belongs to the browser lane
and is accounted for there; `WptCorpus.BrowserSuites` is the list of directories that claim one, and
`EveryVendoredFileIsAccountedFor` fails on a document vendored under no lane at all — which would otherwise be
embedded, byte-verified and run by nothing. `common/blank.html` and `common/dummy.xhtml` are exempt for the
reason everything under the shared roots is: they are fixtures a test frames or navigates to, never tests.

## Deliberately not vendored

The driver enforces this list (`WptTestRunner._notVendored`): a re-vendor that brings one of these back
without revisiting the reason fails rather than quietly adding a red suite.

| Upstream path | Why not |
| --- | --- |
| `url/idlharness.any.js`, `encoding/idlharness.any.js` | Need `/resources/idlharness.js` and `/resources/WebIDLParser.js` — a WebIDL conformance framework an order of magnitude larger than the shim, testing a layer Jint's source-generated built-ins do not have. |
| `url/IdnaTestV2.any.js`, `url/IdnaTestV2-removed.any.js` | A 314 kB UTS-46 conformance corpus. `Jint.WebApi.Url.Parsing.Idna` builds on `IdnMapping` and documents where that diverges (VerifyDnsLength, CheckHyphens, ICU version skew); running it is an IDNA triage of its own rather than part of standing the harness up. |
| `encoding/legacy-mb-*`, `encoding/iso-2022-jp-decoder.any.js`, `encoding/replacement-encodings.any.js` | The Encoding Standard's legacy multi-byte decoders and the replacement encoding, which [issue #3106](https://github.com/sebastienros/jint/issues/3106) implements. `replacement-encodings` additionally needs `XMLHttpRequest`. The single-byte families that used to share this row are implemented, and their two files are vendored — see [Encoding, the single-byte half](#encoding-the-single-byte-half). |
| `WebCryptoAPI/*.tentative.https.any.js` (and the helpers only they use) | Upstream marks a file `.tentative` when it tests a proposal the specification has not adopted: ML-KEM, ML-DSA, KMAC, cSHAKE, SHA-3, TurboSHAKE, KangarooTwelve, AES-OCB, ChaCha20-Poly1305, Argon2, Ed448/X448, `getPublicKey`, `supports`. Jint registers what [the algorithm overview](https://w3c.github.io/webcrypto/#algorithm-overview) lists and nothing else. |
| `WebCryptoAPI/**/*_Ed25519.https.any.js`, `*_X25519.https.any.js`, `*/eddsa*`, `*/cfrg_curves*`, `*/okp_importKey*` | Curve25519. The BCL ships no X25519 or Ed25519 primitive — there is no `ECCurve` for either — so the whole family is out of scope for a crypto layer written against it. The campaign that built `crypto.subtle` excluded them for the same reason. Rows that sit *inside* a file which is otherwise about something else (the X25519 rows of `derived_bits_length`) are excluded one by one under `NeedsCurve25519` instead. |
| `WebCryptoAPI/serialization/*` | Round-trips a `CryptoKey` through `structuredClone`, which is HTML's serialization steps for a platform object rather than anything `crypto.subtle` does. |
| `WebCryptoAPI/encap_decap/*` | ML-KEM key encapsulation, a proposal. |
| `WebCryptoAPI/secure_context/*` | A `.sub.html` test for a browsing context. |
| `WebCryptoAPI/import_export/crashtests/*` | A crashtest — a regression reproduction rather than an assertion. |
| `WebCryptoAPI/tools/*` | The corpus's own Python generator. |
| `streams/transferable/*.window.js`, `streams/transferable/resources/*` | The directory itself **is** vendored now that transferring a stream works ([issue #3199](https://github.com/sebastienros/jint/issues/3199)) — but it holds exactly one `.any.js` file. The two `.window.js` tests drive an iframe and a `MessagePort` helper page, and `resources/` is the iframe, worker, shared-worker and service-worker plumbing those and the directory's `.html` files load. The blanket "`.any.js` only" rule below already excludes all of it; these rows say so by name, because a half-vendored directory should not look like an oversight. |
| `streams/readable-streams/owning-type*.tentative.any.js` | Upstream's `.tentative` marker again: owning-type readable streams are a proposal the Streams Standard has not adopted. |
| `streams/*/crashtests/*` | A crashtest — a regression reproduction rather than an assertion. |
| `compression/compression-output-length.any.js`, `compression/compression-stream.any.js` | Both fetch a binary fixture out of wpt's `/media/` directory — a 384 kB WebM, and for the second a WebVTT file as well — and read it back with `response.arrayBuffer()` / `response.bytes()`. The shim's `fetch` is a *text* reader over the vendored tree, so neither the transport nor the accessor exists here, and vendoring a third of a megabyte of video in order to compress it would be a strange thing for this corpus to carry. `compression-stream.any.js` additionally calls `fetch` at file scope, so its failure could not even be a per-test one. |
| `compression/decompression-extra-input.any.js` | Writes a member plus one trailing byte and never closes the writer. On targets before .NET 11 its second `reader.read()` stalls rather than failing a test, so this file remains outside the shared corpus. The divergence is asserted by six rows of `decompression-corrupt-input.any.js`, excluded only before .NET 11. `CompressionStreamTests.RejectsTrailingInputWithoutWaitingForTheWriterToClose` checks the non-stalling .NET 11 behavior for all four formats. |
| `urlpattern/urlpattern.https.any.js` | Byte-identical to `urlpattern.any.js` (both are two `// META:` lines). Upstream ships both so a browser runs the corpus over http and over https; Jint has no scheme to be served over, so the second copy would run the same 370 cases again and assert nothing the first did not. |
| `urlpattern/*.tentative.any.js`, `urlpattern/*.tentative.https.any.js` | Upstream's `.tentative` marker: `compare()` and `generate()` are proposals the URL Pattern Standard has not adopted. Covered by the two existing `*.tentative.*` rows. |
| `FileAPI/file/send-file-formdata*.any.js` | All four POST a `FormData` to wptserve's `/fetch/api/resources/echo-content.py` and assert on the multipart body that comes back, so they need the fetch object model, an outbound request and the server's own Python handler. Serializing a `FormData` as `multipart/form-data` is a fetch body's job and arrives with that feature, which `WebApiFeatures.Default` never includes. |
| `FileAPI/fileReader.any.js` | Jint has no `FileReader` — a `Blob` is read here through `text()`, `arrayBuffer()`, `bytes()` and `stream()` — and this file is about that reader's state machine (`readyState`, `abort()`, the progress events) rather than about a `Blob`. It is the only `.any.js` in the File API's root that is not vendored; its sibling `unicode.any.js` needs no reader and is. |
| `workers/*.worker.js` | Twenty-one files that look like the most runnable thing in the directory and are the least: **every one opens with `importScripts("/resources/testharness.js")` at file scope.** A `.worker.js` is a *classic* worker's top-level script, and Jint runs module workers only — `importScripts` is present and throws a `TypeError`, which is the module-worker step [the standard itself prescribes](https://html.spec.whatwg.org/multipage/workers.html#dom-workerglobalscope-importscripts). So the file throws before registering a test, and a harness error is for the whole file rather than anything a per-test exclusion can name. What they assert about the worker global is asserted instead by the `.any.js` files beside them and by `Jint.Tests/Runtime/WebApi/WorkerMechanismTests.cs`. |
| `workers/modules/*.sub.js`, `workers/modules/resources/*.py`, `workers/modules/resources/static-import-redirect-worker.js` | What a wpt server would have produced: a `.sub.js` worker importing from a second origin wptserve substitutes a host into, and the `redirect.py` / credentials / referrer handlers. Two of the nine cases of `dedicated-worker-import.any.js` name one of these; they are excluded per test under `NeedsWptServer` rather than being a reason not to vendor the file, because the worker's module loader refuses the specifier and the parent hears the startup failure as an `error` event — the test's own reject path. |
| `workers/modules/*.window.js`, `workers/modules/shared-worker-*` | A browsing context, and a `SharedWorker`. |
| `workers/modules/dedicated-worker-import-blob-url.any.js`, `workers/modules/dedicated-worker-import-data-url.any.js`, `workers/modules/resources/*data-url*`, `workers/modules/resources/*block-cross-origin*` | Need `URL.createObjectURL`, a `data:` module loader, and a second origin. |
| `workers/SharedWorker-*.any.js`, `workers/semantics/interface-objects/*` | `SharedWorker` and `SharedWorkerGlobalScope`, which Jint does not have — the design records it as still open, needing a cross-engine name registry of the shape `BroadcastChannelBroker` has. A `global=sharedworker` file cannot even be run in the worker lane: there is no shared worker to be the global of. |
| `workers/examples/*` | Upstream's own tutorial for writing worker tests, and it teaches wpt rather than testing an engine: `general.any.js` is two tests, the second asserting `location.pathname === "/workers/examples/general.any.worker.js"` — the path of the glue script the wpt server generates for a `.any.js` file. There is no server here to generate one. `onconnect.any.js` beside it is `global=sharedworker`. |
| `workers/Worker-location.sub.any.js`, `workers/interfaces/WorkerUtils/importScripts/*`, `workers/importscripts_mime*.any.js` | `.sub.` is wptserve's server-side substitution, which `WptServer` now performs — but over one origin, and these want a second. The `importScripts` families are classic-worker script loading on top of that, over server-chosen MIME types and cross-origin redirects. `Worker-location.sub.any.js` additionally asserts every member of a `WorkerLocation`, which is declined below. |
| `workers/interfaces/WorkerGlobalScope/location/*` | The whole assertion of `returns-same-object.any.js` is `location === location`. The harness shim installs a stub `location` of its own — `/common/subset-tests.js` reads `location.search` to pick a shard — so a vendored copy would pass **against the shim** while Jint deliberately has no `WorkerLocation` at all. A test that can only assert the harness is worse than no test, which is why this is a row here and not an exclusion. |
| `performance-timeline/droppedentriescount.any.js`, `performance-timeline/case-sensitivity.any.js` | Resource timing. The first opens by calling `setResourceTimingBufferSize(0)` so that a later `fetch` counts as a dropped entry, and all five of its tests then assert a `droppedEntriesCount` only a resource entry can produce; the second wants the resource entry for `testharness.js` itself, and reads `self.location` to name it. The observer's dropped-entry plumbing is exercised by `WebApiPerformanceObserverTests` over a mark buffer driven past its cap, and `user-timing/case-sensitivity.any.js` asserts the same case rule over marks. |
| `FileAPI/url/*.window.js`, `FileAPI/url/*.html` | Not `.any.js`: a `.window.js` needs a browsing context and the rest are documents. Between them they are the two things a blob URL has in a browser and does not have here — an origin to serialize into the URL, and a lifetime tied to a document being unloaded. |
| `FileAPI/FileReaderSync.worker.js` | `FileReaderSync`, which `FileReaderPrototype` documents declining: it is `[Exposed=(DedicatedWorker,SharedWorker)]` and exists to let a worker block its thread on I/O a window may not block on, and a `Blob` here is already in memory — so the synchronous interface would be a second spelling of `blob.text()` and `blob.arrayBuffer()` whose only distinguishing feature is being unavailable on the main thread. It is a `.worker.js` file, so the corpus would not reach it in any case. |
| `performance-timeline/webtiming-resolution.any.js` | Asserts that two consecutive readings differ by at least five microseconds — that is, that the clock is *coarse*. `PerformancePrototype` records not coarsening as a deliberate divergence: an embedded engine has no cross-origin data to protect, so the resolution is whatever the host's `TimeProvider` gives, and how far apart two readings land would depend on how long an interpreted call happened to take. |
| `html/webappapis/timers/evil-spec-example.any.js` | `setTimeout`'s string handler, which `TimerFunctions` documents declining: compiling the string is `eval` by another name and reachable even where a host disabled string compilation, so it is a `TypeError` here as it is in Node. The file's whole subject is that form, and it uses it at file scope. |
| `dom/events/*.window.js`, `dom/abort/*.html` | For a browsing context, like every non-`.any.js` file. `dom/events/*.html` used to sit in this row and no longer does: those documents are vendored for [the browser lane](#the-browser-lane), which has a browsing context — the ones it still cannot run are named there, one reason each. |
| `fetch/api/request/request-cache*` | An HTTP cache, and the `cache` init member `RequestConstructor` documents accepting and ignoring. |
| `fetch/api/request/request-headers.any.js` | The forbidden request-header names, which `HeadersGuard` documents declining to enforce — the same reason `fetch/api/basic/request-forbidden-headers.any.js` is out. |
| `fetch/api/request/request-init-priority.any.js` | The `priority` init member, accepted and ignored like `mode` and `cache`. |
| `fetch/api/request/request-keepalive*` | The `keepalive` init member, and `get-host-info` substitution at file scope. |
| `fetch/api/request/destination/*`, `multi-globals/*`, `resources/*`, `*.html`, `*.sub.html` | The fetch destination, several realms with documents in them, and the handlers only those files use. |
| `fetch/api/crashtests/*` | A crashtest — a regression reproduction rather than an assertion. |
| `fetch/api/cors/*` | All 21 files are about the CORS request mode: `mode: "cors"`, a preflight, the `Access-Control-*` response headers, an opaque filtered response, and a second origin to be cross-origin *to*. The engine of the server lane enforces CORS only for a browser host and has no origin of its own, and [the server](#the-server-lane) has one, so there is nothing for these files to assert against and a server would only let them fail more slowly. |
| `fetch/api/credentials/*` | HTTP authentication, and `credentials.py`/`cookies.py` handlers this server does not reproduce. The `credentials` init member and a cookie jar are no longer the reason: `Options.WebApi.Fetch.CookieJar` exists, the driver gives every server-lane engine its own, and `Request.credentials` is read and validated. |
| `fetch/api/policies/*` | Not one `.any.js` file: the directory is `.html` documents, their `.headers` sidecars and the `.js` they load. It is Content-Security-Policy and Referrer-Policy applied to a *document*. This row is the clearest example of how much the old "needs a wpt server" glob overstated itself — it was parking nothing runnable at all. |
| `fetch/api/abort/general.any.js` | Opens by including `/common/get-host-info.sub.js` — wptserve's server-side substitution — at file scope, so it cannot register a test here at all. |
| `fetch/api/abort/cache.https.any.js` | The Cache API, which the driver's engine does not enable. |
| `fetch/api/basic/conditional-get.any.js` | An HTTP cache: `ETag` revalidation through `cache.py`. |
| `fetch/api/basic/error-after-response.any.js` | `bad-chunk-encoding.py`: a deliberately malformed chunked body, which needs a server writing bytes no framing layer would emit. |
| `fetch/api/basic/header-value-combining.any.js`, `header-value-null-byte.any.js`, `request-headers-case.any.js` | `/xhr/resources/`: `.asis` files served byte for byte, and two `.py` handlers in a directory nothing else here reaches. |
| `fetch/api/basic/http-response-code.any.js` | The connection-pool partition-key handler, and `get-host-info` substitution. |
| `fetch/api/basic/request-upload.any.js` | `echo-content.py` plus a streaming upload and a second origin. |
| `fetch/api/basic/gc.any.js` | `/common/gc.js` and a `garbageCollect()` the engine does not expose. |
| `fetch/api/basic/mode-same-origin.any.js` | The CORS request mode and a second origin. |
| `fetch/api/basic/referrer.any.js`, `fetch/api/redirect/redirect-referrer.any.js`, `redirect-referrer-override.any.js` | `get-host-info` substitution at file scope, for the cross-origin half of the referrer-policy table. `request-referrer.any.js` is vendored: `Options.WebApi.Fetch.Referrer` and `ReferrerPolicy` are what the engine now decides a `Referer` with, and the driver hands every server-lane engine the URL its own server serves the file at. |
| `fetch/api/basic/request-forbidden-headers.any.js` | The forbidden-header names, which `HeadersGuard` documents declining — the same reason the `headers-forbidden-override` rows are excluded one by one. Here it is the whole file. |
| `fetch/api/basic/request-headers.any.js` | Asserts the `Accept` and `Accept-Language` a browser adds, over most of its table. The `Accept` half is a real defect and is filed; see `NeedsBrowserRequestHeaders` for why the other half is not. |
| `fetch/api/redirect/redirect-to-dataurl.any.js` | `/common/get-host-info.sub.js` at file scope, which the `.any.js` lane loads unsubstituted — and here that would be worse than a harness error: its literal `{{ports[http][0]}}` makes every redirect URL unparsable, which is a `TypeError`, which is exactly what all five rows expect. They would pass without a request being made. The behaviour they pin — a redirect to a `data:` URL is a network error, whatever `AllowedSchemes` holds — is asserted by `DataUrlFetchTests` instead. |
| `fetch/api/body/textstream.any.js` | `Response.prototype.textStream`, a Fetch pull the standard has not merged. The directory's other two files are vendored: they build their own `Request` and `Response` and never ask for a URL, which is what made the old glob wrong about them. |
| `fetch/api/redirect/redirect-back-to-original-origin.any.js`, `redirect-mode.any.js`, `redirect-origin.any.js` | A second origin, and for `redirect-mode` the opaque filtered response as well. |
| `fetch/api/redirect/redirect-schemes.any.js` | Redirects to `blob:` and other schemes, and `get-host-info` substitution. |
| `fetch/api/basic/mode-no-cors.sub.any.js`, `response-url.sub.any.js`, `scheme-blob.sub.any.js`, `scheme-others.sub.any.js` | `.sub.` is wptserve rewriting `{{host}}` and `{{ports[…]}}` into a **second** origin before serving the file. `WptServer` substitutes now — see [serving a file](#serving-a-file-content-types-headers-sidecars-and-sub-substitution) — but it has one origin to substitute, so every one of these would read as same-origin and assert nothing. |
| `fetch/api/*/*.h2.any.js` | Needs an HTTP/2 server. `WptServer` speaks HTTP/1.1 on a raw socket, which is what lets it trickle a body. |
| `fetch/api/*/*keepalive*` | The `keepalive` init member, and a window creating iframes. |
| `fetch/api/headers/headers-no-cors.any.js` | The `"no-cors"` request mode. The rest of that directory is vendored. |
| `fetch/api/response/response-blob-realm.any.js` | Needs a document and a second realm: it builds an `iframe` to obtain one. |
| `web-locks/non-secure-context.any.js`, `web-locks/secure-context.https.any.js` | The two files whose whole subject is the `[SecureContext]` gate on the interface. That gate is about an origin and a transport, and an embedded engine has neither — `LockManagerConstructor` records the decision: the feature is present exactly when `WebApiFeatures.WebLocks` names it, and nothing is faked either way. So one file would assert an API that is there and the other an `isSecureContext` that is not. The second also calls `assert_idl_attribute`, which the shim does not implement. |
| `web-locks/*.html`, `web-locks/resources/*.html` | Documents: `frames`, `clientids`, `opaque-origin`, `query-ordering`, `workers.html`, `non-fully-active` and the `partitioned-web-locks` tentative, plus the iframe, window and service-worker pages they load. A browsing context in every case, and for `opaque-origin` and `partitioned` a second origin as well. |
| `web-locks/windows.https.window.js` | A `.window.js` needs a browsing context, like every other one. |
| `web-locks/bfcache/*`, `web-locks/crashtests/*` | The back/forward cache — three of those five files are `.tentative` too — and crash reproductions rather than assertions, the same reason `streams/*/crashtests/*` is out. |
| `web-locks/resources/worker.js`, `parentworker.js`, `service-worker.js` | Classic worker scripts and a service worker: the `workers/*.worker.js` shape, which Jint runs no lane for. `worker.js` is what `query.https.any.js`'s two excluded rows would have loaded. |
| `web-locks/storage-buckets.tentative.https.any.js`, `web-locks/idlharness.https.any.js` | Covered by the two globs above — upstream's `.tentative` marker (Storage Buckets is a proposal the Storage Standard has not adopted) and the WebIDL conformance harness. |
| `resources/idlharness.js` | The WebIDL conformance harness, out for the reason its `.any.js` files are. Its three companions (`webidl2/`, `test-only-api.js`, `sriharness.js`) are out with it. |
| `common/slow.py`, `common/redirect.py` | wptserve handlers, which are Python and not files to serve. Port them the way the seven above were ported if a lane needs one. |
| `common/reftest-wait.js` | A reftest's rendering handshake, and there is nothing here to render. |
| `common/dispatcher/*` | A cross-context message bus built on a wptserve stash handler. |
| `common/security-features/*` | The referrer-policy and mixed-content generators, and a second origin to be insecure from. |

Every vendored file was timed at the pin; the slowest is
`derive_bits_keys/pbkdf2.https.any.js` at ~20 s for 8,632 cases (it is `// META: timeout=long` and sharded
nine ways upstream), then `generateKey/successes_RSA-OAEP.https.any.js` at ~7 s, which really does generate
156 RSA key pairs. Everything else is under 3 s. The whole streams corpus is 6.4 s for its 65 files, the
slowest being `readable-byte-streams/templated.any.js` at ~2.1 s and `readable-streams/templated.any.js` at
~1.0 s — both are `rs-test-templates.js` run over every stream shape — so nothing there is near the bar
either. `transferable/transform-stream-members.any.js`, the file the transferable-streams change added, is four
assertions and does not register.

The compression, urlpattern and File API corpora measure 2.6 s (15 files), 3.1 s (3 files) and 0.2 s
(14 files), run one after another on one thread. Two files carry almost all of that: `urlpattern.any.js`
at ~2.9 s, which is 369 patterns each compiled and then matched, and `compression/compression-large-flush-output.any.js`
at ~1.5 s, which compresses half a megabyte and inflates it again with pako. Both are `// META: timeout=long`
upstream. Everything else in the three is under 120 ms. The workers corpus added after them measures 0.46 s
for its 11 files — a whole engine is constructed, entangled and pumped per file, and that is still what it
costs.

Nothing was left out for being slow, but three of the files the timing and DOM corpora added *do* wait on a
real clock, so their figures are worth recording: `hr-time/basic.any.js` **2.4 s** (a deliberate 2,000 ms
sample, without which its `performance.now()`-against-`Date.now()` correlation would mean nothing),
`dom/abort/AbortSignal.any.js` **2.0 s** (a 2,000 ms window in which an already-aborted signal must fire no
event) and `html/webappapis/timers/clearinterval-from-callback.any.js` **1.3 s** (a 500 ms interval, then a
750 ms timer proving it was cleared). Measured file by file at the pin, the 74 files those two groups added
come to **7.6 s** of the driver's run; the two encoding files are the largest single contribution at 0.9 s for
7,504 assertions. `dom/events/Event-constructors.any.js`, added afterwards, is fourteen synchronous
constructor assertions and does not register.

Everything else upstream that is not a `.any.js` file is out of **this driver's** scope by construction:
`.window.js`, `.html`, `.worker.js` and `.xhtml` tests are for a browsing context or a worker — which is what
excludes `WebCryptoAPI/algorithm-discards-context.https.window.js`,
`FileAPI/blob/Blob-constructor-dom.window.js`, `FileAPI/blob/Blob-in-worker.worker.js` and
`FileAPI/file/Worker-read-file-constructor.worker.js`. Two of those four spellings have since found somewhere
to run and needed a row of their own rather than resting on that sentence. Jint has a worker, so `.worker.js`
is out for what it *is* — a classic-worker script — and not for want of a lane. And there is now a browsing
context: a `.html` under a directory [the browser lane](#the-browser-lane) claims is vendored and run, and one
under any other directory is still out for this reason.

## Two copies of `urltestdata.json`

`Jint.Tests/Runtime/WebApi/Resources/` holds its own copy of `urltestdata.json` and `setters_tests.json`,
pinned to an earlier commit (`67456344…`) and run row-by-row against the parser with no engine at all by
`UrlCorpusTests`. This directory's copy is at the pin above and is read by the suites through their own
`fetch()`, on a real engine, through the real `URL` bindings — so the two exercise different layers and are
deliberately not merged in this change. Unifying them onto one pin is worth doing once the harness has
settled; it is a change to `UrlCorpusTests` as well as to this directory, and it belongs in its own commit.

## What the WebCryptoAPI corpus says about this engine

2,449 of its 24,136 assertions do not pass, and every one is named in the driver's table under one of five
categories, whose own documentation in `WptExclusions.cs` carries the citation. Three are the platform:
`NeedsPlatformCryptoParameters` (AES-GCM's 96-bit-only iv and 96-to-128-bit tag, RSA-OAEP's empty-only label,
RSA-PSS's hash-length-only salt — all four are limits of the BCL primitives, documented on the classes that
hit them), `NeedsCompressedEcPointImport` and `NeedsCurve25519`. One is the corpus running ahead of the
specification: `NeedsKeyEncapsulation` (ML-KEM's `encapsulateKey`/`decapsulateKey` `KeyUsage` values, which
the current `KeyUsage` enumeration does not declare). One is the corpus meeting an environment it was not
written for: `NeedsSecureContextModel`, which is all three tests of `historical.any.js` — the file asserts what
a **non-secure** context sees, and Jint has no scheme, no origin and therefore no secure-context bit. Its
`SubtleCrypto` row used to pass for a reason that was not a merit: there was no `SubtleCrypto` interface object
at all. [#3195](https://github.com/sebastienros/jint/issues/3195) installed it, because WinterTC's Minimum
Common API §5.1 lists it, and the row joined its two siblings — the one assertion in this corpus that this
change moved.

A sixth category was `NeedsQuotaExceededErrorInterface`, the nine `Large length: *` rows of
`getRandomValues.any.js`. They pass since
[#3189](https://github.com/sebastienros/jint/issues/3189) implemented WebIDL's
[`QuotaExceededError`](https://webidl.spec.whatwg.org/#quotaexceedederror) interface, and the entry and the
category are gone with them.

That figure is Windows and Linux, whose AES-GCM takes a 96- to 128-bit tag. **macOS has 216 more**, all in
`aes_gcm.https.any.js`: Apple's implementation takes a 128-bit tag and nothing else, so the four tag lengths
between 96 and 120 bits are refused there and their rows are scoped to that platform in the table.

A seventh was `NeedsTriage`, this corpus's **debt**, and it is paid. It held two genuine defects the corpus
found, recorded rather than fixed so that the change which first ran these suites was not also the change
that moved the engine. `SubtleCrypto` copied its caller's bytes before normalizing the algorithm where the
specification copies them after, which was every "… during call" row, and
[#3179](https://github.com/sebastienros/jint/issues/3179) moved each copy to its numbered step. ECDH's two
mismatched-curve rows answered the `OperationError` of the prose where every browser answers
`InvalidAccessError`, and [#3180](https://github.com/sebastienros/jint/issues/3180) made
`EcAlgorithm.DeriveBits` run the key-agreement checks before the *maximumLength* ceiling — the divergence
from the prose documented on `DeriveBits` itself and raised upstream as
[w3c/webcrypto#560](https://github.com/w3c/webcrypto/issues/560). Both entries left the table when they
started passing, which is the driver's own rule enforcing itself, so this corpus names no debt at all now.

## What the streams corpus says about this engine

1,170 assertions across 66 files, of which **4 do not pass** — 99.7%, which is what one expects of an
implementation written operation by operation against the standard, and also why the four are worth naming
individually. (Only the URL Pattern corpus below beats it, at 100%.)

`transferable/transform-stream-members.any.js` is the newest of the 65 and all four of its assertions pass.
It is the whole `.any.js` surface of transferable streams, and it asks one thing four ways: naming a
`TransformStream` *and* one of its two sides in a single transfer list must be a `DataCloneError`, in either
order. It passes because the transform stream's own transfer steps transfer each side in turn, so by the time
the list's other entry is reached that side is both locked and `[[Detached]]` — which is what makes the
refusal fall out of the steps rather than needing a rule of its own. The file took 0.4 s at the pin,
including the runner's start-up.

All four are a decision already taken: `readable-byte-streams/non-transferable-buffers.any.js`
(`NeedsWebAssembly`), which needs a `WebAssembly.Memory` buffer because that is the only `ArrayBuffer` a
script can obtain that cannot be transferred.

**Seven more used to be a decision and are not any more.** They were the rows of
`readable-streams/default-reader.any.js` that reach for the `ReadableStreamDefaultReader` **global**, under a
category — `NeedsStreamInterfaceGlobals` — that no longer exists:
[#3195](https://github.com/sebastienros/jint/issues/3195) installs all thirteen of the Streams Standard's
interface objects, as a browser does. The same ruling made `readable-byte-streams/construct-byob-request.any.js`
vendorable, which is the 66th file and the extra 16 assertions: it reads `ReadableByteStreamController.prototype`
and calls `new ReadableStreamBYOBRequest(…)` at *file scope*, so it used to throw a `ReferenceError` before
registering a single test — a harness error for the whole file that no per-test exclusion could name. All 16
of its rows pass, which is worth stating on its own: every one of them asserts that the constructor
whatwg/streams#870 took away is still gone, and it took a widening of the exposure to be able to ask.

**Five more used to be `NeedsTriage`, and [#3195](https://github.com/sebastienros/jint/issues/3195) fixed all
three defects behind them.** They are recorded here because two of the three turned out to be something other
than the triage note predicted, and because the third changes an ordering that shipped.

1. **The async iterator's methods were not enumerable.**
   `readable-streams/async-iterator.any.js`, "Async iterator instances should have the correct list of
   properties".
   [WebIDL's asynchronous iterator prototype object](https://webidl.spec.whatwg.org/#es-asynchronous-iterator-prototype-object)
   gives `next` and `return` `{ [[Writable]]: true, [[Enumerable]]: true, [[Configurable]]: true }`, and both
   reported `enumerable: false`. The triage note called it "one attribute on two `[JsFunction]` declarations",
   but no such attribute existed: `JsFunctionAttribute` had no `Flags` property at all, so no host could
   express WebIDL's rule — while the generator's *parser* already read a `Flags` named argument, which nothing
   could supply. The fix declares the property, defaulting to exactly the value the parser already applied for
   the omitted case (`PropertyFlag.NonEnumerable`, ECMA-262's rule for a
   [built-in function property](https://tc39.es/ecma262/#sec-ecmascript-standard-built-in-objects)), so it is
   a per-declaration opt-in and not a change of default: across the 224 files the generator emits for the
   `Jint` assembly, exactly two lines move, both in
   `ReadableStreamAsyncIteratorPrototype`. The `@@toStringTag` on that object was already right — WebIDL
   §3.7.10.2 gives an asynchronous iterator prototype object the class string
   "*interface* AsyncIterator" — and so is `ReadableStream.prototype[@@asyncIterator]`, which is
   non-enumerable because [WebIDL's iterable declarations](https://webidl.spec.whatwg.org/#es-iterable) give
   that symbol `{ [[Writable]]: true, [[Enumerable]]: false, [[Configurable]]: true }`. (The wider sweep that
   gave every operation in `Jint/WebApi/` WebIDL's attributes is
   [#3239](https://github.com/sebastienros/jint/issues/3239); it moved no corpus row in either direction, and
   that symbol is one of the few members it deliberately left alone.)

2. **`readable.cancel()` on a `TransformStream` rejected where it must fulfil** — three rows, one defect seen
   from three angles: `transform-streams/errors.any.js`'s "abort should set the close reason for the writable
   when it happens before cancel during start, and cancel should reject" (through `writer.abort()`) and
   "controller.error() should close writable immediately after readable.cancel()" (through
   `controller.error()`), and `transform-streams/general.any.js`'s "terminate() should abort writable
   immediately after readable.cancel()" (through `controller.terminate()`).
   `TransformStreamOperations.SourceCancelAlgorithm` was a faithful transcription of
   [TransformStreamDefaultSourceCancelAlgorithm](https://streams.spec.whatwg.org/#transform-stream-default-source-cancel)
   and stayed one, and `StartErroring`/`FinishErroring` were faithful too. What was wrong was the phrase they
   all hang off. Every "let *p* be **a promise resolved with** *x*" in the Streams Standard links to
   [WebIDL's operation](https://webidl.spec.whatwg.org/#a-promise-resolved-with), which is
   `NewPromiseCapability(%Promise%)` followed by calling its resolve function — always a *new* promise, so a
   thenable *x* is adopted through `NewPromiseResolveThenableJob` and costs two microtasks.
   `StreamPromises.ResolvedWith` used `PromiseResolve(%Promise%, x)` instead, which hands back *x itself*
   when *x* is already an ordinary promise. The reference implementation warns about precisely this in
   `lib/helpers/webidl.js`: "Cannot use original Promise.resolve since that will return value itself
   sometimes, unlike Web IDL."
   A `TransformStream` hands both of its controllers the *same* start promise, so the short-circuit flipped
   both `[[started]]` flags two microtasks early — early enough for `WritableStreamFinishErroring` to overtake
   the reaction `TransformStreamDefaultSourceCancelAlgorithm` registers, which then read `"errored"` where the
   standard leaves the writable `"erroring"`, taking the reject branch instead of the resolve one.

3. **`pipeTo()` reached the sink's `write` synchronously with an `enqueue()` on the source.**
   `piping/general-addition.any.js`, "enqueue() must not synchronously call write algorithm".
   `ReadableStreamPipe` reads through a raw `ReadRequest`, and a `ReadRequest`'s *chunk steps* are run
   synchronously by `ReadableStreamFulfillReadRequest` — so the write was started on the `enqueue()` call's own
   stack. [ReadableStreamPipeTo](https://streams.spec.whatwg.org/#readable-stream-pipe-to) leaves the mechanism
   flexible because "the exact manner in which this happens is not observable to author code", which is exactly
   the property a synchronous re-entry into author code destroys. The fix defers the *whole* of
   `PipeReadRequest.ChunkSteps` by one microtask, the same `AddToEventLoop` shape the tee already uses. Not
   less: deferring only the write would let the next step consult the writer's `ready` promise before the chunk
   just read had been charged to the destination's queue, and backpressure is the one thing the standard says
   must throttle the reads. Not more: "reads or writes should not be delayed for reasons other than these
   backpressure signals". `_currentWrite` is therefore assigned a microtask later than the chunk arrives, which
   `waitForWritesToFinish`'s existing re-check already covers — every shutdown that reaches it is itself a
   promise reaction queued behind that microtask — and a writer the pipe has already released is guarded
   against explicitly.

`readable-streams/garbage-collection.any.js` and `writable-streams/garbage-collection.any.js` pass, and it is
worth knowing why they can. They call `garbageCollect()` from `/common/gc.js`, whose fallback — reached in any
environment without `TestUtils.gc()`, `gc()` or `GCController`, browsers included — merely allocates a lot of
garbage and warns on the console. So these files assert that a stream and its reader keep working *across* a
point where a collection may have happened, never that one did; they are vendored on the same terms a browser
runs them without `--expose-gc`.

## What the compression corpus says about this engine

297 assertions across 15 files, of which **22 do not pass on .NET 10 and 16 on .NET 11**.

**It was 84, and 68 of those were one word.** The Compression Standard's `CompressionFormat` enumeration
lists `brotli` alongside `deflate`, `deflate-raw` and `gzip`, and the corpus's `resources/formats.js` loops
over all four, so every per-format family in every file has a brotli row. Refusing the format was
*conforming* — `new CompressionStream(format)` step 1 is "if *format* is unsupported in `CompressionStream`,
then throw a `TypeError`" — but the corpus does not ask that question, it assumes support, and this was the
one exclusion category in this directory that was neither a platform limit nor a deliberate reduction: .NET
ships `BrotliStream`, on the same pull-stream shape `CompressionCodec`/`DecompressionCodec` already drove for
the other three formats. https://github.com/sebastienros/jint/issues/3210 wired it in, and **62 of the 68
rows went green with it**. The other six did not vanish, they moved: four to `NeedsWebAssembly` and two to
`NeedsIncrementalInflater`, joining their deflate and gzip siblings for reasons that have nothing to do with
brotli.

**16 are `NeedsWebAssembly`**: the `SharedArrayBuffer` and shared-`Uint8Array` rows of the two bad-chunk
files, which build their SAB through `WebAssembly.Memory` inline rather than through `common/sab.js`. All
four formats, both files, both chunk types — eight rows per file, and now one glob per chunk type rather than
one entry per format, which is a shape the table could not have while brotli's row of each pair failed for a
different reason.

**The remaining 6 on .NET 10 are the two lenient-decompression divergences.** On .NET 11 they pass with the
incremental GZip/ZLib/Deflate decoders and `BrotliDecoder`, which report both completion and consumed input.
The older `DecompressionCodec` documents both divergences on itself: the standard makes it an error for a stream
to end before its member is complete and an error for anything to follow the member, and detecting either
needs to know how many of the bytes handed over the decompressor actually *consumed* — which .NET's pull
streams do not report, `BrotliStream` no more than the deflate family.
`decompression-corrupt-input.any.js` is the only file in the corpus that asserts them, in six rows
(`truncating the input` and `trailing junk`, for each of that file's three formats — `deflate`, `gzip` and
`brotli`), and they are excluded under `NeedsIncrementalInflater` only before .NET 11. Everything else that
file checks passes: a bad CMF or gzip ID, a bad FCHECK, an FHCRC flag, a corrupted last data byte, a wrong
ADLER32, CRC32 or ISIZE, a dictionary-compressed stream, every field the formats say may hold anything, and
all three unchanged inputs. So the divergence is exactly "a corrupt member is still rejected; an *incomplete*
or *over-long* one is not", which is what the class says — and adding a fourth format did not widen it,
because a brotli stream that cannot be parsed is still an error and the two that pass through are still only
these two.

A fifth file, `decompression-extra-input.any.js`, asserts the trailing-byte half by *waiting* for the error
rather than by comparing a result, and therefore stalls instead of failing on older targets — see the
not-vendored table. The focused compression tests exercise that error without closing the writer on .NET 11,
as well as every truncated prefix, later-chunk trailing input, and concatenated gzip members.

## What the URL Pattern corpus says about this engine

**373 assertions across 3 files, all of them passing** — the first corpus vendored here with no exclusion at
all. 369 of those are `resources/urlpatterntestdata.json` driven through `runTests`, which for every entry
compiles the pattern, compares all nine component pattern strings against what the constructor should have
canonicalized them to, and then checks `test()` and the whole `exec()` result object including the group
captures. `urlpattern-hasregexpgroups.any.js` guards its body with `assert_implements`, which is the one
assertion this change added to the shim.

## What the File API corpus says about this engine

430 assertions across 31 files (11 in `blob/`, 2 in `file/`, 13 in `reading-data-section/`, 3 in `url/`,
2 in the root), **all of them passing**. Both groups that used to be red are worth an account, because between them they are
everything this corpus has caught.

`url/` arrived with `URL.createObjectURL`, and it is the one part of this corpus that reaches outside the
File API: two of its three files fetch the blob URLs they mint, once through `fetch` and once through
`XMLHttpRequest`. They run in a **third lane** — see `WptHarness._localSchemeFiles` — which grants the
shipped `fetch` and `XMLHttpRequest` and then sets a `UrlFilter` that refuses every URL there is. That is a
stricter bound than the server lane's own, and it costs these files nothing: scheme fetch answers a `blob:`
URL from the engine's own blob URL store, before a filter is consulted at all. What the suite is really about
is *when* the entry is resolved — at `new Request(url)` and at `xhr.open()`, not when the fetch runs — which
is why four of its rows revoke the URL between the two and still expect the bytes.

`reading-data-section/` and the root's `fileReader.any.js` arrived with `FileReader` itself, and what they
found is one thing the specification's text does not say. The read operation queues one task, in which it
fires `load` and then `loadend`; in a browser the JavaScript stack empties between the two, so a *microtask
checkpoint* runs there and an `await` resumed by the `load` handler gets to ask for `loadend` before it
arrives. Jint's event dispatch does not drain the job queue after a listener, so the checkpoint has to come
from the loop: `loadend` is a task of its own, and with it `filereader_events.any.js` and
`filereader_result.any.js` pass. `abort()` deliberately keeps its two events in one turn, because there a
browser has no checkpoint either — script called `abort()`, and the stack is not empty. The same rule is what
`FileReadQueue` exists for: a checkpoint implemented per read deadlocks the moment two readers are active,
since each finds the other's job pending and defers forever, so the engine has one pump for every read, as a
browser has one task queue.

The eight that used to be red were the whole of `Blob-textStream.any.js`, under a `NeedsBlobTextStream`
category, because [the File API added](https://w3c.github.io/FileAPI/#dom-blob-textstream) `textStream()`
after this `Blob` was written. They pass since
[#3211](https://github.com/sebastienros/jint/issues/3211) implemented it — the blob's stream piped through a
UTF-8 `TextDecoderStream`, which is four steps over pieces the engine already had — and the two entries and
the category are gone with them.

### The three `Blob-constructor.any.js` rows this corpus found, and the engine defect behind them

The other three sat under `NeedsTriage`, failing with `TypeError: cannot construct iterator` thrown by
`Array.prototype.values` — and the defect was not in `Blob` at all. It is fixed
([#3209](https://github.com/sebastienros/jint/issues/3209)); the account is kept because it is the
best-documented thing this corpus has caught so far, and because the deleted entries are what now enforce the
fix.

```js
[...Array.prototype.values.call({})]                    // spec: []           was: TypeError
[...Array.prototype.values.call({length: '3', 0: 'a', 1: 'b', 2: 'c'})]
                                                        // spec: [a, b, c]    was: TypeError
[...Array.prototype.values.call({length: -1})]          // spec: []           was: TypeError
[...Array.prototype.values.call({length: null})]        // spec: []           was: TypeError
[...Array.prototype.values.call({length: true, 0: 'a'})]// spec: ['a']        was: TypeError
[...{[Symbol.iterator]: Array.prototype.values}]        // spec: []           was: TypeError
Array.prototype.values.call({get length() { throw e; }})// spec: throws at the first next()
                                                        // was: threw at values()
```

[`Array.prototype.values`](https://tc39.es/ecma262/#sec-array.prototype.values) is *ToObject(this)* followed
by *CreateArrayIterator(O, value)*, and neither step reads `length`; the iterator's own closure does
*LengthOfArrayLike* — a `Get` and a `ToLength` — on each `next()`. `ArrayPrototype.Values` instead gated on
`ObjectInstance.IsArrayLike`, which demands a `length` that is *present*, already a `JsNumber`, and
non-negative, and threw when it was not. That was wrong in six ways at once: absent means 0, a string or a
boolean is coerced, a negative clamps to 0, and the read belongs to `next()` rather than to `values()`.
`keys` and `entries` had the same three-line body and the same defect. The fix drops the gate from all three —
the per-`next()` read the specification asks for was already what the array-like iterator did — and
`ArrayIteratorReceiverTests` pins every shape above plus growth and shrink between two steps.

The corpus reached it because `new Blob(x)` converts `x` to a WebIDL `sequence`, and the file deliberately
hands it plain objects whose `@@iterator` *is* `Array.prototype[Symbol.iterator]` — which is how a browser's
`Blob` sees `{length: 1, 0: 'PASS'}` as a one-element sequence. It reproduced with no web API enabled at all,
which is what made it an engine finding rather than a `Blob` one. `Blob-constructor.any.js` is 73-for-73 now.

`Blob-stream.any.js` passes, and it is worth knowing why it can: it calls `garbageCollect()` from
`/common/gc.js`, whose fallback merely allocates a lot of garbage, so it asserts that a blob's stream keeps
working *across* a point where a collection may have happened — the same terms a browser runs it on without
`--expose-gc`. `Blob-constructor-detached-buffer.any.js` passes on the strength of
`Engine.Advanced`'s message ports: it detaches its buffer with
`new MessageChannel().port1.postMessage(buffer, [buffer])`.

## What the workers corpus says about this engine

**24 assertions across 12 files, of which 16 pass and 8 do not** — and the interesting figure is not the ratio
but that **six of the eight were decided in writing before a line of this corpus was run**, in the divergence
ledger of [issue #3167](https://github.com/sebastienros/jint/issues/3167): the two names the worker global
declines (three rows, #6 and #7), the nesting grant it withholds (one row), and module-workers-only (#2 — the
two `self` rows, which joined this count when the defect under them was fixed). The other two need a wpt
server. This is the smallest corpus here and the one that most nearly assays a *design* rather than an
implementation.

What passes is the worker global doing its job. `Worker-custom-event.any.js` adds a listener for a custom
event on `self` and dispatches one, so the worker global really is an event target.
`Worker-replace-event-handler.any.js` assigns `onmessage` eight times over.
`Worker-replace-global-constructor.any.js` replaces `self.MessageEvent`. `Worker-base64.any.js` finds `atob`
and `btoa`. `Worker-formdata.any.js` is the best of them: it builds a `FormData`, appends a `Blob` to it, and
then asserts that `postMessage(formData)` is a `DataCloneError` — so the worker global's `postMessage` is the
port's, running the real serializer, refusing the right value. The second row of
`semantics/multiple-workers/exposure.any.js` asserts `SharedWorker` is absent outside a window, and three of
the four rows of `interfaces/WorkerGlobalScope/self.any.js` pass on `self === self`, `'self' in self` and
`self instanceof WorkerGlobalScope`.

**Three of the eight failures are one decision family** (`NeedsDeclinedWorkerGlobals`): the worker global is
the global the engine already builds plus the worker names, and there are two names it deliberately does not
add. `WorkerLocation` (divergence #6) — a worker's script name is its `ModuleRecord.Location`, and there is no URL
for the other eight members to be parts of. `WorkerNavigator`, and `hardwareConcurrency` in particular (#7) —
in Jint the *host* owns every thread, so an engine answering a number would be guessing at a resource it does
not allocate. **The fourth** is `exposure.any.js`'s "Worker exposure" (`NeedsWorkerNesting`): nesting is off by
default, so `Worker` is `undefined` inside a worker until a provider grants it — a grant withheld rather than
a name declined, which is why it is a category of its own.

**Divergence #5 used to head that list and is closed.**
[#3195](https://github.com/sebastienros/jint/issues/3195) gave the worker global a real prototype chain —
`DedicatedWorkerGlobalScope.prototype`, then `WorkerGlobalScope.prototype` — and installed both interface
objects on the worker's global and on no other, so `self instanceof WorkerGlobalScope` is answered by walking
the chain rather than by a brand shim, and passes. The ledger's original reasoning was not wrong about the
danger, only about the remedy: what would have lied is an interface object with *no* chain behind it. The one
link the chain still declines is `EventTarget`, for that very reason — the worker global genuinely is not one,
so `WorkerGlobalScope.prototype` inherits from `%Object.prototype%` and `self instanceof EventTarget` stays
false.

**That ruling is also what made this the corpus's most expensive divergence stop being one.**
`workers/modules/dedicated-worker-import.any.js` — nine `promise_test`s over static, nested and dynamic
`import` in a module worker, exactly the feature Jint has — could not be vendored at all, because the
canonical "am I in a dedicated worker" sniff,
`'DedicatedWorkerGlobalScope' in self && self instanceof DedicatedWorkerGlobalScope`, is how every one of its
fixtures decides where to install its `onmessage` handler. With no interface object none of them installed
one, the worker never answered, and the file *hung* rather than failing — a harness error for the whole file
that no per-test exclusion could name. It is vendored now, with twelve fixture files beside it, and **seven of
the nine cases pass**: static, nested static, dynamic, nested dynamic, both orders of the mixed pair, and
`eval(import())`. The remaining two need a wpt server — a `.sub.js` fixture importing from a second origin,
and one importing through `redirect.py` — and they fail as *tests* rather than stalling, because the worker's
module loader refuses a specifier the vendored corpus does not hold and the parent hears the startup failure
as an `error` event, which is the file's own reject path. They are `NeedsWptServer`.

**The last two were the corpus's one `NeedsTriage` defect, it is fixed, and the rows still do not pass —
which is the more interesting half.** `interfaces/WorkerGlobalScope/self.any.js`'s "self = 1" assigns to
`self` and asserts it did not change; `Worker-replace-self.any.js` does the same and then asserts
`self instanceof WorkerGlobalScope`.

`WebApiRegistration` installed `self` once, for every global, as an ordinary writable data property, and its
own comment said which definition that was written against: "HTML exposes `self` through a `[Replaceable]`
accessor pair on **Window**" — which was the only global there was at the time.
[`WorkerGlobalScope`'s](https://html.spec.whatwg.org/multipage/workers.html#dom-workerglobalscope-self) is a
plain `readonly attribute` with no `[Replaceable]`, so the worker inherited the window's semantics along with
the property. [#3224](https://github.com/sebastienros/jint/issues/3224) fixed it the way two different IDL
definitions ask to be fixed, rather than by picking one: `WorkerGlobalScope.Install` replaces that one
descriptor with a non-writable one on the worker's global and on no other, so the top-level `[Replaceable]`
shape — where assignment *shadows*, and a script may rely on it — is untouched. The replacement is
non-clobbering by descriptor identity, so a `self` the host installed is left exactly as the host left it,
unread and therefore unmaterialized.

What the two rows report now is the **lane**, not the engine. A read-only attribute refuses an assignment two
different ways — silently in sloppy mode, with a `TypeError` in strict — and the corpus was written for the
first. This lane's file is the body of a module, so before the fix both failed because the assignment
*succeeded* — `self.any.js` with `expected object "DedicatedWorkerGlobalScope" but got 1`, and
`Worker-replace-self.any.js` because `self instanceof WorkerGlobalScope` had become false — and they now fail
with the `TypeError` strict mode owes (`FAIL: unexpected exception (TypeError) received while replacing
self.`). Nothing short of a classic-script worker would move either, so they are
`NeedsClassicWorkerScript` rather than debt, and the
engine's half is pinned in both modes by `Jint.Tests/Runtime/WebApi/WorkerMechanismTests.cs` — the module body
for strict, an indirect `eval` for the sloppy code this lane cannot otherwise reach.

The sibling the triage note called "the same shape and the same question",
`DedicatedWorkerGlobalScope.name`, turned out to be neither: it is
[`[Replaceable] readonly attribute DOMString name`](https://html.spec.whatwg.org/multipage/workers.html#dom-dedicatedworkerglobalscope-name),
so the writable data property it already had is what its own IDL asks for. It has a pin of its own beside
`self`'s, because the contrast is the whole point: HTML decided the two attributes separately, and so does
this engine.

## What the hr-time, user-timing and performance-timeline corpora say about this engine

116 assertions across 37 files, and **all of them pass**.

They did not before. Until `PerformanceObserver` landed, the hr-time and user-timing corpora had six failing
rows — five `NeedsPerformanceObserver` and one `NeedsPerformanceEventTarget` — and one file that could not be
vendored at all, and both categories are gone now along with the exclusions. What the corpus had measured in
the meantime was the *cost* of the absence, and the figure is worth keeping: **only four files** of the
user-timing suite depended on an observer, and one more read it at file scope; the other fifteen read the
timeline through `getEntries()` and passed throughout.

**The performance-timeline corpus is what the observer is really held to**, and its shape is one file per
rule. `po-observe.any.js` and `po-observe-type.any.js` pin the argument grammar — `entryTypes` must be a
sequence, an unknown type is ignored rather than refused, and mixing the two shapes on one observer is an
`InvalidModificationError` rather than a `TypeError`. `po-callback-mutate.any.js` is the one that decides
whether an implementation has the buffers right: it re-`observe()`s from inside its own callback four times
and asserts each delivery, so an observer buffer emptied at the wrong moment, or a re-registration that
cleared it, fails on a named entry rather than by timing out. `po-entries-sort.any.js` holds the three getters
to one chronological order and is the reason
`PerformanceEntryFilter` is shared with `performance` rather than reimplemented. And the four
`buffered`-flag files are the only ones that read the *timeline* rather than the delivery: three observers
registered at three different moments must all see the same three marks
(`multiple-buffered-flag-observers.any.js`), and one registered after a timer must still see a mark taken
before it (`buffered-flag-after-timeout.any.js`).

Three of the directory's files are not vendored and the reasons divide cleanly. Two are resource timing —
`droppedentriescount.any.js` and `case-sensitivity.any.js` — which needs a document to have fetched something;
the dropped-entry plumbing they would have exercised is implemented and is pinned instead by a public-interface
test that drives a mark buffer past its cap. The third, `webtiming-resolution.any.js`, asserts that two
consecutive readings are at least five microseconds apart, which is an assertion that the clock is *coarse*:
`PerformancePrototype` records not coarsening as a deliberate divergence, so how far apart two readings land
here depends on how long an interpreted call took and on nothing the engine promises.

**The four that used to sit beside them were one genuine defect, and it is fixed.**
`mark-errors.any.js` runs each of its five cases twice — once through `performance.mark(name, x)` and once
through `new PerformanceMark(name, x)` — and the constructor's half of four of them failed. The reading that
`performance.mark` "refused correctly" was the trap: the file calls it **unbound**, as
`testInfo.testFunction(self.performance.mark)`, so its `TypeError` came from the brand check on a `this` of
`undefined` and not from any conversion at all. `performance.mark('m', 123)` called properly returned a mark.
Both halves share one conversion — `UserTiming.ReadMarkOptions`, reached through
`PerformanceMarkConstructor.ReadArguments`, which `performance.mark` runs as its own step 1 — and it treated
every non-object as the empty dictionary where step 1 of
[WebIDL's dictionary conversion](https://webidl.spec.whatwg.org/#es-dictionary) says "if *jsDict* is not an
Object and *jsDict* is neither undefined nor null, then throw a TypeError". Fixing the shared conversion fixed
both halves at once, and `Jint.Tests/Runtime/WebApi/PerformanceTimelineTests.cs` pins the bound call the corpus
cannot make.

## What the timers and microtask corpora say about this engine

17 assertions across ten files, and **every one of them passes** — which is the answer that matters, because
these are the files that test the `TimerQueue` from the outside: `setTimeout` and `setInterval` sharing one id
space so `clearInterval` cancels a timeout, an interval cleared from its own callback staying cleared,
`setInterval(0)` and `setTimeout(0)` firing in registration order, `setInterval(fn)` with no interval at all
behaving as `0`, a negative delay clamping to `0`, and `2**32` wrapping to `0` through WebIDL's `long`
conversion. Four of them are `setup({single_test: true})` files, which the shim did not previously implement.

`negative-setinterval.any.js` has a separate pre-completion scheduling hazard: a host that does not pump
for its one-second watchdog can report `Timer: reached unreachable code` before the twenty callbacks
complete ([#3937](https://github.com/sebastienros/jint/issues/3937)). That is distinct from the late-error
boundary described below. The harness now admits this exact file and shim by source hash to controlled
**timer** time, advancing to the real queue's next due timer only after draining queued work and
microtasks. Its reviewed path has no Date/performance reads, META dependencies, workers, Atomics deadlines
or I/O, so no independent clock is compared or asynchronous producer skipped. `performance` shares the
timer provider and must stay unused in this lane; Date and execution constraints retain separate clocks.
A source change refuses admission until reviewed. All other files retain their existing clocks. Real
execution/harness deadlines, pre-completion error reporting, the shipped TimerQueue and these vendored bytes remain unchanged; pump
counts and timer/host elapsed time accompany a controlled run's outcome. Deterministic tests model host
starvation and verify that an incorrectly delayed interval still loses to the unchanged watchdog.

**The tenth file was a defect rather than a decline, and it is fixed.**
`queue-microtask-exceptions.any.js` throws from a `queueMicrotask` callback and expects to observe it as an
`error` event at the global scope. [HTML's `queueMicrotask`](https://html.spec.whatwg.org/multipage/timers-and-user-prompts.html#dom-queuemicrotask)
says "queue a microtask to invoke *callback*, given null and **"report"**", and WebIDL's
[*report the exception*](https://webidl.spec.whatwg.org/#report-the-exception) is HTML's *report an
exception* — fire `error` at the global scope, then tell the console. Jint instead let the throw erupt from
whatever was pumping the event loop: `TimerFunctions.QueueMicrotaskCallback` enqueued a bare
`callback.Call(...)`, where `TimerEntry.Fire` and `JsEventTarget.InvokePass` both carry the
`catch (JavaScriptException) when (… is { } diagnostics)` filter that reaches
`WebApiEngineState.FireGlobalErrorEvent`. So the exception left the engine before any listener could see it,
the file was a harness error rather than a failing test, and there was no test left for an exclusion to name —
which is why it lived here rather than in the table. Item 11 of
[issue #3212](https://github.com/sebastienros/jint/issues/3212) gave the callback the third instance of that
same filter, and the file is vendored and green. Its copy is byte-identical to upstream's at the pin —
`git hash-object` gives `01f32ac9ba14962fa99d4b263a8ca0f5a0daa161`, which is the blob id GitHub reports for
that path at commit `6c7127bdd9`.

Vendoring it needed one thing of the **driver**, and it is worth stating plainly because it is a decision
about the environment rather than about the engine. Jint reports an exception escaping an engine-invoked
callback — and carries on — only where the host installed a `DiagnosticsSink`; with none, the throw erupts,
which is the documented contract an embedder who configured nothing keeps. A conformance corpus is written
against the other half of it, so the driver's engines now carry a sink, exactly as the shipped
`WorkerRequest.CreateDefaultOptions` already installs `DiagnosticsSink.Null` on every worker engine and for
the same stated reason. The sink is a **recorder** rather than `Null`, because the report must not simply
disappear: before it existed, such an exception erupted and the driver reported a harness error for the whole
file, and upstream's own `testharness.js` does the same thing through a global `onerror` unless the file
declared `setup({allow_uncaught_exception: true})`. So the shim now honours that one flag — it is the second
member of the properties bag it acts on, beside `single_test` — and `WptHarness` turns any recorded uncaught
callback error the file did not declare itself ready for into the same harness error the eruption used to be.
Nothing else in the corpus moved: the sink changed no assertion's outcome anywhere, which the exclusion table
proves for itself, since a row that stopped matching a failing test would fail its suite.

**The rule needed its other half, and that took a second change.** Upstream's global error handler does not
record everything it is told about: it opens with `if (tests.file_is_test) { var test = tests.tests[0]; if
(test.phase >= test.phases.HAS_RESULT) return; }`, so once a `setup({single_test: true})` file's one test has
a result, a callback that throws afterwards is ignored. That matters here because three of the four such
files arm a guard timer they expect never to matter — `setTimeout(assert_unreached, 10)` in
`negative-settimeout.any.js`, `100` in the two `type-long-` files, `1000` in `negative-setinterval.any.js` —
and a browser lets those fire. The driver had no such boundary and kept reaching the engine after `done()`,
because `Engine.Execute` drains the event loop on its way out and `ReadResults` used to add a whole
`engine.Evaluate` behind it. A guard timer that came due inside that window was recorded as an uncaught
callback error and became a harness error for a file that had already passed — a green test reported red, at
whatever rate the machine's scheduler happened to produce it
([#3366](https://github.com/sebastienros/jint/issues/3366)). The shim now publishes
`__wpt.fileTestComplete` when the file's one test reaches a result, `WptDiagnosticsSink` asks each engine it
watches for that flag at report time — upstream's guard, evaluated where upstream evaluates it — and
`ReadResults` reads `__wpt.results` through the object model like everything else the driver reads, which
closes the widest of the windows outright. Nothing is weakened: a callback that throws *before* the file's
test has a result is still a harness error, a file with no `single_test` declaration has no file test and is
forgiven nothing, and `WptHarnessTests` pins all three directions. Measured on a saturated 32-core box, 500
runs of each of the four files: `negative-settimeout` 498/500 before and 500/500 after, the other three
500/500 in both — and with the post-`done()` window widened deliberately past every guard margin, 0/40 before
and 40/40 after, which is what makes this latent in all four rather than specific to the one with the
thinnest margin.

## Encoding, the single-byte half

The two files that used to sit in the not-vendored table for
[issue #3106](https://github.com/sebastienros/jint/issues/3106) are vendored now that the single-byte decoders
are implemented. `textdecoder-fatal-single-byte.any.js` is 7,168 assertions and **passes entirely** — every
byte of every single-byte encoding, decoded with `fatal: true` and checked against the table.
`single-byte-decoder.any.js` is 336, and its 168 `(TextDecoder)` rows pass while its 168 `(XMLHttpRequest)`
rows are excluded under `NeedsWptServer`: that half asks `resources/single-byte-raw.py`, a wptserve handler,
to generate the bytes `0x00..0xFE` labelled with the charset from its query string.

The shim grew an `XMLHttpRequest` for it — GET only, read synchronously out of the vendored tree, `load`
dispatched on the engine's own timer — whose real job is the refusal: a request the corpus cannot serve throws
inside the test body naming what was asked for, so "there is no server here" arrives as a failing test rather
than as a missing global or a dead file. `WptHarnessTests` exercises it from both sides, against a real
vendored resource and against every shape it declines.

`unsupported-encodings.any.js` arrived with the `data:` arm of scheme fetch
([#4270](https://github.com/sebastienros/jint/issues/4270)): it decodes every input through the shipped
`XMLHttpRequest` over a `data:` URL with an overridden charset, so it runs in the
[local-scheme lane](#the-server-lane) with no server at all. **All fourteen rows pass.** Four of them — the
`…with BOM should decode as UTF-16LE` rows — were the corpus's one `NeedsTriage` entry when the file arrived:
the [text response](https://xhr.spec.whatwg.org/#text-response) ends in Encoding's *decode*, whose BOM sniff
overrides the charset, and `JsXmlHttpRequest.TextResponse` decoded with the charset alone.
[#4282](https://github.com/sebastienros/jint/issues/4282) gave it the sniff `FileReader.readAsText` already
had, and the category is empty again.

## What the DOM events and abort corpora say about this engine

76 assertions across thirteen files, and **every one of them passes**. Four of them did not, and all four
were `Event`'s legacy members: two named tests, below, and the two unnamed ones that kept
`Event-constructors.any.js` out of the corpus altogether, which is the thirteenth file and the end of this
section.

1. **`Event.isTrusted` was on the prototype, where WebIDL makes it an own property.**
   `dom/events/Event-isTrusted.any.js` takes `Object.getOwnPropertyDescriptor(new Event("x"), "isTrusted")`
   from two separate events and requires both to be an accessor and to be the *same* getter.
   [The DOM Standard](https://dom.spec.whatwg.org/#dom-event-istrusted) declares it
   `[LegacyUnforgeable]`, which [WebIDL](https://webidl.spec.whatwg.org/#LegacyUnforgeable) defines as
   "non-configurable and … exist[ing] as an own property on the object itself rather than on its prototype",
   with the attributes [§3.7.6](https://webidl.spec.whatwg.org/#es-attributes) gives it —
   `{ [[Set]]: undefined, [[Enumerable]]: true, [[Configurable]]: false }` — and which the same section
   *removes* from the interface prototype object's attribute set. `EventPrototype` declared it beside `type`
   and `bubbles` as an ordinary configurable prototype accessor.

   It is an own property of every event now, and it is **free**. `JsEvent.GetOwnProperty` answers it from the
   realm's one shared descriptor and `GetInitialOwnStringPropertyKeys` lists the name ahead of anything script
   adds — the shape `Function` uses for `length`/`name`/`prototype` and `JsError` for `message`. Measured on
   `net10.0` with `GC.GetAllocatedBytesForCurrentThread`, over 20,000 iterations, before and after the change:
   `new Event('x')` is **112 bytes** either way, and `new Event('x').isTrusted` is **112 bytes** either way.
   That is worth stating precisely because the obvious implementation is not free: giving an event one stored
   own property costs a `PropertyDictionary`, a list node and a descriptor, which the same probe measures at
   **+184 bytes**, more than doubling an event — and the engine creates one per `dispatchEvent` and more
   throughout the abort, message, worker and fetch paths. Two things did change for every event, both of them
   the point: `Object.keys(new Event('x'))` is `["isTrusted"]` and `JSON.stringify(new Event('x'))` is
   `{"isTrusted":false}`, which is what a browser answers.
2. **`Event` had no `srcElement` and no `returnValue`.** Both are in the DOM Standard's own interface —
   [`srcElement`](https://dom.spec.whatwg.org/#dom-event-srcelement), a plain `readonly attribute` whose
   "getter steps are to return this's target", and
   [`returnValue`](https://dom.spec.whatwg.org/#dom-event-returnvalue), whose getter is "false if this's
   canceled flag is set; otherwise true" and whose setter runs *set the canceled flag* — so they were missing
   members rather than a legacy extension nobody requires. `returnValue` in particular is not a property over
   a field: its setter is `preventDefault()` under another name, so a non-cancelable event and a passive
   listener both ignore it and assigning `true` can never clear a flag already set. The test that finds it is
   `AddEventListenerOptions-passive.any.js`'s "returnValue should be ignored if-and-only-if the passive option
   is true", which was the only one of that file's five rows to fail.

**`dom/events/Event-constructors.any.js` is vendored now, and getting it there needed a third member.** The
file used to sit in the not-vendored table because all fourteen of its tests are registered **without a
name**, so the driver reports every one of them under the same one and no per-test exclusion can single out
the two that fail. The reason recorded for those two was `srcElement` and `returnValue` — and that reading was
incomplete. Each of them asserts the whole initial state of a new event, `assert_true("initEvent" in ev)`
included, so implementing the two members above left the file exactly as red as it was, failing one assertion
later. [`initEvent()`](https://dom.spec.whatwg.org/#dom-event-initevent) is the third legacy member of the
same interface, and `initCustomEvent()` its `CustomEvent` counterpart; both are implemented, both are
*initialize an event* ([step by step](https://dom.spec.whatwg.org/#concept-event-initialize)) behind a
dispatch-flag guard, and the file now runs with all fourteen of its tests passing. Its copy is byte-identical
to upstream's at the pin — `git hash-object` gives `faa623ea92991b72742477a18471449f5382f1a8`, which is the
blob id GitHub reports for that path at commit `6c7127bdd9`.

One step of *initialize an event* has nothing to do here. "Set event's initialized flag" is read by exactly
one algorithm in the standard — `dispatchEvent`'s `InvalidStateError` guard — and unset by exactly one,
`document.createEvent()`. There is no `document` here, so every event Jint can build has the flag set from
birth and no observation can tell a stored flag from an assumed one.

Everything else passes, including all sixteen rows of `dom/abort/event.any.js`, all fourteen of
`AbortSignal.any()`'s composition and ordering rules, and `AbortSignal.timeout()` firing in registration order
— the last of which is a `TimerQueue` result as much as an abort one.

## What the structured-clone battery says about this engine

137 assertions, of which **3 do not pass**, and all three are the environment: a `WebAssembly.Memory`-backed
growable `SharedArrayBuffer`, an `ImageBitmap` and an `OffscreenCanvas`. Two rows that this corpus arrived
excluding are green on the branch it landed on, which is worth recording because it is the table working as
designed — "a non-serializable platform object fails" needed a `Response` to be non-serializable *with*, and
every engine the driver builds now carries the object model; and "a subclass instance will be received as its
closest transferable superclass" needed `ReadableStream` transfer, which
[issue #3199](https://github.com/sebastienros/jint/issues/3199) implemented.

**The other 30 were three defects**, filed as `NeedsTriage` when the corpus landed and fixed by
[issue #3212](https://github.com/sebastienros/jint/issues/3212). All three are kept written down here rather
than deleted with their rows, because in the first two the fix deliberately follows web-platform-tests past
what the prose of the owning standard currently says — a decision, not an oversight, and one the next person
to read those steps should not have to rediscover.

1. **An `Error`'s `cause` was not carried.** Seven rows, one per error type: `compare_Error` asserts
   `assert_equals(actual.cause, input.cause)` and Jint answered `undefined`. **The HTML Standard as published
   does not require this.**
   [Step 17 of StructuredSerializeInternal](https://html.spec.whatwg.org/multipage/structured-data.html#structuredserializeinternal)
   records the name, the message and the stack; the word *cause* does not appear in the section at all, and
   step 17.6's licence to attach "any interesting accompanying data" is explicitly scoped to data *"which are
   not yet specified"* — which the editor reads as excluding `cause`, since ECMA-262 specifies it
   ([whatwg/html#11321](https://github.com/whatwg/html/issues/11321): "Chromium and Firefox are actually not
   conformant to the current spec, which does not allow copying `cause`"). The change that would specify it,
   [whatwg/html#5749](https://github.com/whatwg/html/pull/5749), has been open since 2020 and is stalled on
   the larger plan to move structured cloning into ECMA-262. Two of the three engines carry `cause` today and
   the corpus asserts it, so Jint carries it: `SerializedError` gained `HasCause`/`Cause`, the error arm
   became the one deep arm that is not a container (registered in the memory map first, so an error that is
   its own cause terminates), and the clone gets it back through
   [CreateNonEnumerableDataPropertyOrThrow](https://tc39.es/ecma262/#sec-installerrorcause), the same
   writable/non-enumerable/configurable shape the language gives it.
   What was deliberately **not** taken from that pull request is its rewrite of `message`, which would `Get`
   the property rather than read an own data descriptor and install the result unconditionally: the same
   battery asserts the published semantics with
   `assert_equals(actual.hasOwnProperty("message"), input.hasOwnProperty("message"))`, so half-adopting the
   proposal would have turned a passing row red. `cause` is therefore read exactly as `message` is — an own
   *data* property, absent when the source has none.
2. **`Blob` and `File` were not serializable at all** — 22 rows, every one a `DataCloneError`. (The issue
   said 23; enumerating what the three globs and three named rows actually cover gives 6 + 7 + 6 + 1 + 1 + 1.)
   Both are `[Serializable]` in [the File API](https://w3c.github.io/FileAPI/#dfn-Blob), and Jint has both
   interfaces, so what was missing was only their serialization steps. Four things about the fix are worth
   knowing.
   The File API's `Blob` steps carry `[[SnapshotState]]` and `[[ByteSequence]]` and **nothing else** — `type`
   is not in them, which would make `structuredClone(new Blob(['x'], { type: 'text/plain' })).type` the empty
   string. `compare_Blob` asserts `assert_equals(actual.type, input.type)` and every engine carries it, so the
   media type is carried here too; that is a gap in the prose rather than a decision anyone made.
   `[[SnapshotState]]` has no representation, and that is not an omission: snapshot state is the state of the
   *underlying storage*, and a `JsBlob` is always built from bytes already in memory.
   The byte sequence is **shared with the clone, not copied**: a `Blob` is immutable by specification and
   `JsBlob` never hands its array out, so the source, the record and every clone can hold one array with
   nothing able to observe it — which is the opposite of an `ArrayBuffer`, whose storage script can write to
   and which therefore copies. It is also why a `Blob` record is exempt from the copy a `sharedRecord`
   deserialization otherwise makes.
   `SerializedFile` derives from `SerializedBlob` and is matched first in both switches, for the reason
   `SerializedQuotaExceededError` derives from `SerializedDomException`: it makes "and also the Blob fields"
   literal and keeps a `File` from flattening into a `Blob`. Because the deserializer builds a fresh instance
   from the realm's intrinsic, the two rows that look at the problem from a different angle fall out for free
   — a `Blob` whose interface object was deleted from the global still deserializes (the intrinsic is not the
   global property), and a `File` subclass comes back as a plain `File` (only the primary interface takes
   part). The deserializer also implements the step those two rows sit next to: *"if the interface identified
   by interfaceName is not exposed in targetRealm, throw a `DataCloneError`"*, which is reachable in Jint
   because a `MessagePort`, a `BroadcastChannel` or a `Worker` can carry a blob to an engine that never
   enabled `WebApiFeatures.Files`.
3. **`%Object.prototype%` was refused**, and the cause was not a check aimed at platform objects catching
   something by accident: the ordinary-object arm was a **type test on Jint's ordinary-object storage class**,
   `case JsObject`, where the specification's test is about internal slots and exoticness. `Object.prototype`
   is an `ObjectPrototype`, built by the source generator in builtin-shape mode, so it never matched and fell
   through to the blanket refusal. HTML's
   [step 23](https://html.spec.whatwg.org/multipage/structured-data.html#structuredserializeinternal) refuses
   "an exotic object [that] is not the `%Object.prototype%` intrinsic object associated with **any** realm" —
   `%Object.prototype%` *is* exotic (immutable prototype) and is carved out by name — and step 24's own note
   says the result "will be an empty object (not an immutable prototype exotic object)", which is exactly what
   the test checks by calling `Object.setPrototypeOf` on the clone. The arm is now
   `case JsObject or ObjectPrototype`, and matching the type is that predicate rather than an identity check
   standing in for it: `ObjectPrototype` is sealed and `Intrinsics` builds exactly one per realm, so
   `is ObjectPrototype` is true of every realm's `%Object.prototype%` and of nothing else.
   The refusal stays conservative in the direction it was designed to be — everything the recognized steps
   name is serialized and anything else is refused, which is what keeps a host's own `ObjectInstance`
   subclass, and every platform object Jint has not declared `[Serializable]`, refused rather than silently
   flattened into a plain object that has lost its state. Two shapes are still stricter than a browser for
   that reason and are recorded on `ThrowUncloneable`: a namespace object (`Math`, `JSON`, `console`) and an
   unmapped `arguments` object, both of which a browser clones as `{}`.

## What the fetch object model says about this engine

The figures below are the corpus as it stood before there was a server — 29 files, all of them about
`Headers`, `Request` and `Response` as objects. What the twenty files behind
[the server lane](#the-server-lane) added is the section after it.

388 assertions across 29 files, of which **75 do not pass** — and every one of those is a decision rather
than a defect. 73 are one documented decline: `HeadersGuard` refuses to enforce the *forbidden header name*
and *forbidden response header name* lists, because they are a browser's protection of headers the user agent
alone controls and Jint runs server-side, where those headers are exactly what a script legitimately needs to
set — the same choice Node and Deno make. That is the whole of `headers-forbidden-override.any.js`'s 72
forbidden rows (its 18 "is allowed to use" rows pass) and one row of `header-setcookie.any.js`. One more row
is `NeedsApiBaseUrl`: `Response.redirect("/")` with no document to resolve against.

**The seventy-fifth is a row no implementation passes**, and the three genuine defects that used to sit
beside it are fixed under [#3212](https://github.com/sebastienros/jint/issues/3212).

### The one row that is not debt

**An empty `FormData` body does not serialize to an empty body** — one row of `response-consume-empty.any.js`,
which asks that `await new Response(new FormData()).text()` have length 0 and gets the 50-byte closing
boundary `MultipartFormData` writes.

The triage note said to read
[the multipart/form-data encoding algorithm](https://html.spec.whatwg.org/multipage/form-control-infrastructure.html#multipart/form-data-encoding-algorithm)
before changing anything. Reading it settles the question the other way. HTML's algorithm normalizes the
newlines in each entry's name and value and then says to "return the byte sequence resulting from encoding
the entry list using the rules described by RFC 7578" — it defines the *escaping* and delegates the *framing*
entirely. RFC 7578 defers in turn to RFC 2046, whose section 5.1.1 grammar is

```
multipart-body := [preamble CRLF]
                  dash-boundary transport-padding CRLF
                  body-part *encapsulation
                  close-delimiter transport-padding
                  [CRLF epilogue]
```

The `close-delimiter` is not optional there, so an empty entry list has no shorter conforming encoding than
the one Jint writes. Nothing in either document licenses the empty body the row asks for.

The empirical half agrees, decisively. Measured on wpt.fyi against the four aligned stable runs at the time
of writing (chrome 152, edge 151, firefox 154, safari 26.6), that row is **0/1 in all four**, while the
file's thirteen other rows are 1/1 in all four. No browser produces an empty body for an empty `FormData`
either, which is what one would expect of a serializer that writes its close delimiter after the loop.

So this row is not debt. It keeps its exclusion, but `NeedsTriage` — "a bug or a specification detail to
chase" — was the wrong category for it, and it no longer carries it.
[#3261](https://github.com/sebastienros/jint/issues/3261) gave it one of its own,
`AssertsWhatNothingRequires`: the corpus's analogue of test262's `=== PERMANENT EXCLUSIONS ===` banner, for a
test that asserts what nothing requires of anybody. It is the only entry there, and moving it left
`NeedsTriage` **empty**, which is the state that makes a future non-zero count in it mean something. The
category's own documentation in `WptExclusions.cs` carries the rule for what may join it — a normative
citation and an argued decision, never a to-do — and the rule that age alone never promotes an entry into it.

### The three that are fixed

1. **The `Headers` iterator prototype's `next` was not enumerable** — three rows of `headers-basic.any.js`
   (`keys`, `values`, `entries`), each through the file's own `checkIteratorProperties`, which reads the
   descriptor and asserts all three attributes.
   [WebIDL's iterator prototype object](https://webidl.spec.whatwg.org/#es-iterator-prototype-object) gives
   `next` `{ [[Writable]]: true, [[Enumerable]]: true, [[Configurable]]: true }`; writable and configurable
   were already right and enumerable was the whole of it, because a built-in function property is
   non-enumerable everywhere in ECMA-262
   ([standard built-in objects](https://tc39.es/ecma262/#sec-ecmascript-standard-built-in-objects)) and that
   is what `[JsFunction]` defaults to. The fix is the `Flags` the streams corpus's async-iterator defect
   introduced, spelled on three declarations rather than one: **no vendored row reaches
   `FormDataIteratorPrototype` or `UrlSearchParamsIteratorPrototype`**, and both carried exactly the same
   defect with nothing to find it. The `@@toStringTag` on all three was already right — WebIDL gives a class
   string `{ [[Writable]]: false, [[Enumerable]]: false, [[Configurable]]: true }`.

2. **A consumed byte-source body handed back a stream that was not locked** — eight of the twelve rows of
   `response-stream-disturbed-5.any.js`. After `response.blob()` (or `text`/`json`/`arrayBuffer`) has been
   called, `response.body.getReader()` must throw a `TypeError`; here it succeeded.
   The triage note put this down to the stream `.body` exposes being "not the one the consume path locked",
   and the wrong half of that is the instructive one: the consume path locked nothing, and *disturbed* is not
   what `getReader()` refuses. It refuses a **locked** stream and only a locked one —
   [SetUpReadableStreamDefaultReader](https://streams.spec.whatwg.org/#set-up-readable-stream-default-reader)
   step 1 — so the disturbed-but-unlocked stream Jint handed back was given a reader quite correctly.
   What makes a browser refuse it is that consuming a body runs
   [fully read](https://fetch.spec.whatwg.org/#concept-body-fully-read), whose step 3 is "let reader be the
   result of [getting a reader](https://streams.spec.whatwg.org/#readablestream-get-a-reader) for body's
   stream" — which locks it — and whose read-all-bytes step never releases that reader. The stream a consumed
   body exposes is therefore disturbed, closed *and locked for good*. That is also exactly why the four rows
   whose body source is a `ReadableStream` **passed**: those go through `FetchBody.FullyRead`, which acquires
   the reader and holds it. `GetOrCreateStream` defers building the stream for a bytes-source body, so what
   it has to reproduce on first ask is the state fully read would have left — and it was reproducing only the
   `disturbed` half.

3. **A `record<ByteString, ByteString>` conversion performed one operation too many** — two rows of
   `headers-record.any.js`, "Correct operation ordering with two properties one of which has an invalid name"
   (6 where 5 are allowed) and "Basic operation with Symbol keys" (8 where 7 are). Both count the operations a
   proxy records while [WebIDL's record conversion](https://webidl.spec.whatwg.org/#es-record) walks the
   object, so what they pin is the order of `[[OwnPropertyKeys]]`, `[[GetOwnProperty]]` and `Get` rather than
   the header list behind it — and measured through the file's own logging proxy, the extra operation was the
   same one on both rows: a `[[Get]]` of the very key that ends the conversion. Step 4.2 is 4.2.1 "let
   *typedKey* be *key* converted to an IDL value of type *K*" and *then* 4.2.2 "let *value* be
   `? Get(O, key)`"; `FillFromRecord` did the `Get` first and converted the key inside `append`.
   Writing step 3 as the unfiltered `? O.[[OwnPropertyKeys]]()` the specification asks for also removed an
   inconsistency that predated the rows: `JsProxy.GetOwnPropertyKeys` honours Jint's `types` filter only when
   there is no `ownKeys` trap — correctly, since the spec's internal method has no filter — so a Symbol key
   already reached the walk through a proxy while `new Headers({ [Symbol.toStringTag]: 'x' })` on a plain
   object was silently accepted where a browser throws.

## What `fetch/api/request/` says about this engine

`request/` was vendored last, once `Options.WebApi.Fetch.BaseUrl` gave `new Request('')` a base to resolve
against, and it found one defect: **`new Request(anotherRequest)` left the input undisturbed**. Three rows of
`request-disturbed.any.js` named it, they were the corpus's `NeedsTriage` debt, and
[#3618](https://github.com/sebastienros/jint/issues/3618) is the change that paid it.

[The `Request` constructor](https://fetch.spec.whatwg.org/#dom-request) step 42 is "set *finalBody* to the
result of [creating a proxy](https://streams.spec.whatwg.org/#readablestream-create-a-proxy) for
*inputBody*", and the Streams Standard states that operation's observable consequence in its own prose: the
result "pulls its data from *stream*, while *stream* itself becomes immediately **locked and disturbed**".
Both halves were missing, for two different reasons. A body that had materialized a stream was **teed** — so
the input's `body` was replaced by a branch, changing an object identity a script already held, and a tee
disturbs nothing until something reads it. A body that had not — `new Request(url, { method: 'POST', body:
'hi' })`, which keeps its bytes and builds no stream — simply **shared its source**, which is right for
`clone()` and wrong here, because it too disturbs nothing.

The fix is the algorithm as written for the stream arm — pipe through an identity `TransformStream`, which
locks and disturbs by construction because [piping](https://streams.spec.whatwg.org/#readable-stream-pipe-to)
acquires a reader and sets `disturbed` before it has read anything — and, for the buffered arm, the source
shared as before plus the disturbance marked on it. That second half is what keeps the common
`new Request(other)` free of a stream, a controller and a pipe: `GetOrCreateStream` already answers a
disturbed source with the cancelled, locked stream a consumed body has, so the two halves agree without one
being built.

### The one row of it that is not debt

The third row, *"Input request used for creating new request became disturbed even if body is not used"*,
asks that `new Request(input, { body })` disturb `input` as well. The constructor does not: step 42 creates
the proxy **"if *initBody* is null and *inputBody* is non-null"**, so an init body means nothing ever reads
the input, and `bodyUsed` stays false. undici answers the same way, following the same step.

Nor does any browser pass the row, which is the empirical half. Chromium's own baseline for this file
(`request-disturbed.any-expected.txt`) records two rows failing, this one and its sibling, and it fails them
on the *next* assertion — `assert_equals: body should not change expected object "[object ReadableStream]"
but got object "[object ReadableStream]"` — because Chrome replaces the input's stream where a proxy leaves
it in place. Firefox's expectation metadata marks four rows of the file `FAIL`, including both. So the row is
`AssertsWhatNothingRequires` rather than debt: no change to this engine that keeps step 42's condition would
move it, and abandoning the condition would mean disturbing a body the constructor never reads.

### The same defect again, in `abort/`

`fetch/api/abort/request.any.js` was in the not-vendored table above with a reason of its own — *"consuming
the body of a request whose signal is already aborted must reject with the abort reason; this engine resolves
instead. Five of its rows say so"* — filed as
[#3619](https://github.com/sebastienros/jint/issues/3619). The reason was wrong twice over, and the file is
vendored now with **no exclusion at all**.

Wrong about the standard first. There is no step anywhere in
[the `Request` constructor](https://fetch.spec.whatwg.org/#dom-request) that errors a body stream with a
signal's abort reason; the only algorithm that touches a body because of an abort is
[the `fetch()` method](https://fetch.spec.whatwg.org/#dom-global-fetch)'s *abort the `fetch()` call*, which
cancels the body of the request **`fetch` itself built**. The file says as much: ten of its eighteen rows
assert that consuming an aborted request's body **resolves**, so an engine that had implemented the reason as
written would have turned five red rows into ten.

Wrong about the defect second. The five rows that really did fail are the *"Calling …() on an aborted consumed
nonempty request"* group, and what each of them does is `fetch(request)` — with the comment *"consuming
happens synchronously, so don't wait"* — and then require `request.text()` to reject. That is
[#3618](https://github.com/sebastienros/jint/issues/3618), the very defect the `request/` corpus found:
`fetch(request)` runs the `Request` constructor, and the constructor was not disturbing its input. Measured
both ways on the same tree — with the proxy fix reverted the same five rows fail with *"Should have rejected"*
and nothing else does; with it in place the file passes whole. The abort in those rows is not what makes the
body unusable; being consumed is.

## What the fetch *network* corpus says about this engine

326 assertions across the twenty files [the server lane](#the-server-lane) added, of which **69 do not pass**,
and every one of those 69 is a decision or the environment rather than a defect. It did not start that way.
Unlike the object-model half above, most of what the lane first found were not decisions — the corpus was
making a real request for the first time, and five things it asserts turned out not to hold. Each was filed as
its own issue and deliberately **not** fixed by the change that first ran the suite: the change that first runs
a suite must not also be the change that moves the engine, or nobody can tell which of the two a number came
from. All five are fixed, and `WptDivergence.NeedsTriage` was empty again — which is the state that makes a
future non-zero count in it mean something.

1. **No `Accept: */*` was appended** ([#3279](https://github.com/sebastienros/jint/issues/3279)). Step 12 of
   [fetch](https://fetch.spec.whatwg.org/#concept-fetch) says to append it when the header list has no
   `Accept`, and nothing did. One row of `basic/accept-header.any.js`; the row that sets `Accept` explicitly
   always passed, which is what said the header list itself was fine. `FetchTransport` appends it to the
   transport's own copy of the list, so the header goes out and the `Request` the script holds still answers
   null for it, exactly as in a browser. The `Accept-Language` step beside it stays unimplemented on purpose:
   it applies only "if request's client is non-null" and reports a user's preferences, and there is no user
   here — the two steps sitting in one algorithm is what makes that line a decision rather than an oversight.
2. **A `HEAD` response carried a body stream** ([#3280](https://github.com/sebastienros/jint/issues/3280)).
   Step 22 of [main fetch](https://fetch.spec.whatwg.org/#concept-main-fetch) sets the body to null for a
   `HEAD` or `CONNECT` request as well as for a null body status — "this standardizes the error handling for
   servers that violate HTTP" — and only the status half was consulted. One row of
   `basic/response-null-body.any.js`; the nine null-body-status rows (204, 205, 304) always passed, so it was
   the method half alone. The response's own headers are untouched by it: a `HEAD` still answers the
   `Content-Length` of the representation it describes, and that length no longer counts against
   `MaxResponseBytes`, since nothing is going to be transferred.
3. **`Content-Encoding`, `Content-Language` and `Content-Location` never left a bodiless request**
   ([#3282](https://github.com/sebastienros/jint/issues/3282)). The BCL
   files those three as *content* headers, so a GET or HEAD — which had no `HttpContent` to hang them on —
   dropped them silently, where Fetch has no such category and they are ordinary request headers. Eight rows of
   `redirect/redirect-method.any.js`; its POST rows always passed, which is what localised it. Such a request
   is now given an empty `HttpContent` to carry them, and the framing that costs is the interesting half: the
   BCL frames any message that has content, so `FetchTransport.CreateHeaderCarrier` keeps the length for a
   `POST` or `PUT` — where step 8 of
   [HTTP-network-or-cache fetch](https://fetch.spec.whatwg.org/#concept-http-network-or-cache-fetch) appends
   `Content-Length: 0` itself — and suppresses it for every other method, where the standard appends nothing
   and the same file asserts its absence. What the BCL writes instead there is `Transfer-Encoding: chunked`,
   an HTTP/1.1 transfer artefact that is in no header list and does not exist in HTTP/2, which is the cheaper
   of the two divergences the stack leaves available.
4. **`clone()` handed both bodies the same buffer** ([#3283](https://github.com/sebastienros/jint/issues/3283)).
   [Body clone](https://fetch.spec.whatwg.org/#concept-body-clone) tees the stream, and the chunks the two
   branches deliver must be structured clones of one another rather than the same object. Fourteen rows of
   `response/response-clone.any.js`, one per typed-array kind.
5. **A fetched response's `Headers` were mutable** ([#3281](https://github.com/sebastienros/jint/issues/3281)),
   where [the fetch method](https://fetch.spec.whatwg.org/#dom-global-fetch) creates the `Response` object with
   the *immutable* guard. `response/response-headers-guard.any.js` passes whole.

The 35 that remain are decisions or environment, in four groups that add up exactly: 21 + 10 + 3 + 1.

It was 69 in five groups until the server lane got the shipped `XMLHttpRequest`. Thirty-five of those were
one category — both `header-values*` files run their whole table twice, once through
`XMLHttpRequest.setRequestHeader` and once through `fetch`, and the half that went through the corpus
reader could only fail. Thirty-four now pass; the thirty-fifth joined the `NeedsPermissiveHeaderTransport`
group below, which is the reason its `fetch` sibling was already there.
* **21 `NeedsOpaqueRedirect`.** `redirect: "manual"` hands the script the redirect response rather than a
  browser's opaque filtered one, which `FetchTransport` documents as Node's reading of
  [HTTP fetch](https://fetch.spec.whatwg.org/#concept-http-fetch) step 6 — the filtered response exists to
  hide a cross-origin redirect from a *page*, which an engine with no origin does not have. The `follow` and
  `error` rows of both redirect files pass.
* **10 `NeedsApiBaseUrl`.** `text-utf8.any.js` builds a `Request` from the empty string to get at
  `Request.text()`; its other ten rows go through `fetch`, read a real response, and pass.
* **3 `NeedsPermissiveHeaderTransport`.** A header value carrying a byte above ASCII does not survive the
  .NET HTTP stack, in either direction —
  `WptServerTests.AHeaderValueAboveAsciiDoesNotSurviveTheHttpStack` measures exactly where the line falls,
  with no engine in the picture, which is what puts these rows here rather than in `NeedsTriage`. Two of
  the three are `header-values.any.js` asserting the same table twice, once through `fetch` and once
  through `XMLHttpRequest`.
* **1 `NeedsBrowserRequestHeaders`.** `Accept-Language` is a browser reporting a user's language preferences,
  and there is no user here to have any.

`basic/integrity.sub.any.js` came later, with `integrity`, and is not in the arithmetic above. Of its 18 rows one
does not pass, a `NeedsWptServer` one: it fetches over `https`. Four assert less here than upstream, because
there is one origin: the three CORS rows are same-origin requests, and the row that expects an opaque response to
be refused is refused by the `UrlFilter` for its `https` URL.

## What the XMLHttpRequest corpus says about this engine

Forty-four files, 289 assertions, eight of which do not pass — and the eight are decisions rather than
defects. The corpus arrived with the interface, so unlike the fetch one it found no bugs to file: what
it found while the implementation was being written it found *before* the code was committed, and three of
those are worth recording because they are the kind of thing prose alone would not have caught.

1. **A response small enough to arrive in one read never entered `LOADING`.**
   [Handle response body](https://xhr.spec.whatwg.org/#handle-response-body) skips its report when 50 ms
   have not passed "since the last invocation of this step" — and on the *first* chunk there has been no
   last invocation. Reading the rule as a plain elapsed-time check took every short response from
   `HEADERS_RECEIVED` straight to `DONE`. Half of `responsetype.any.js` and one row of
   `responseurl-after-abort.any.js` are what said so.
2. **`responseType = "nosuchtype"` threw where it should have been ignored.** WebIDL converts an
   enumeration *before* the setter runs ([enumeration types](https://webidl.spec.whatwg.org/#es-enumeration)),
   so a value the enumeration does not name never reaches the state check that would refuse it. Three rows
   of `responsetype.any.js`, all of them asking for that name in `LOADING` or `DONE`.
3. **The upload reported progress a browser does not.** The implementation wrapped the request body in an
   `HttpContent` that announced each 16 KiB it wrote, which is *processRequestBodyChunkLength* read
   literally; a browser sending a twelve-byte body writes it once and reports only the `progress` that
   [processRequestEndOfBody](https://xhr.spec.whatwg.org/#dom-xmlhttprequest-send) fires. The extra event
   showed up in the middle of `event-timeout-order.any.js`, which asserts the whole sequence by name.

The eight that remain are decisions or environment, in three groups that add up exactly: 6 + 1 + 1.

* **6 `NeedsWindowGlobal`.** `open(…, false)` followed by a `responseType` is an `InvalidAccessError` only
  "if the current global object is a `Window` object", and this one is not: the engine is in the position a
  worker is in, where the same standard allows it. The rows are named one by one rather than globbed,
  because the seventh of that shape — the one assigning `"nosuchtype"` — passes for the reason above.
* **1 `NeedsWindowGlobal`.** One row of `send-data-es-object.any.js` builds a `Document` to send. The
  file's point, that `send()` stringifies an ordinary object, is the row that passes.
* **1 `NeedsLegacyMultiByteEncodings`.** `overridemimetype-unsent-state-force-shiftjis.any.js` decodes a
  Shift_JIS body, one of the seven encodings the label table names and refuses.

`blob-range.any.js` joined the corpus with `URL.createObjectURL`, and it is the one file here that opens no
socket at all: its twenty-seven rows are the Fetch standard's `parse a single range header value` read over a
blob the script itself created — ten whitespace and boundary cases that must answer 206 with a
`Content-Range`, and seventeen refusals that must be a network error rather than a whole-blob response. The
row of `request-content-length.any.js` that used to sit in the table beside it passes for the same reason.

`json.any.js` joined it with the `data:` arm of scheme fetch
([#4270](https://github.com/sebastienros/jint/issues/4270)), and both of its rows pass: a `data:` URL with a
byte order mark in front of JSON whose duplicate key only the right parser resolves, and
`resources/utf16-bom.json`, which must come back `null` because JSON is decoded as UTF-8. That second row is
also why `WptServer` serves a fixture that is not UTF-8 as its own bytes — read as text, the UTF-16 file
arrived transcoded and parsed.

Twenty-three files are not vendored, and twenty of those are one reason: the `xhr/` corpus is largely a CORS
corpus, and every one of those files fetches `get_host_info().HTTP_REMOTE_ORIGIN`. An engine has one origin
and no CORS model, so there is nothing in them to run. The [not-vendored table](#deliberately-not-vendored)
has the rest.

## What the Web Locks corpus says about this engine

Twelve files, 70 assertions, **68 passing and two excluded** — and the two are not about the engine at all.
This is the corpus that arrived with the API rather than after it, which is why there is no list of defects
here: the implementation was written against these files, and the interesting thing the corpus records is what
a one-engine lane can and cannot ask.

The two excluded rows are both in `query.https.any.js` and both do the same thing: `new Worker('resources/
worker.js')`, so that two client ids appear on one resource and a snapshot can be read as a deadlock. The
driver's engine is built with `WebApiFeatures.Default`, which never includes `WebApiFeatures.Workers` and names
no `WorkerProvider`, so `Worker` is `undefined` and both rows throw a `ReferenceError` before asserting
anything. They are `NeedsASecondClient`. Giving the lane a provider would not rescue them either: the worker
they want is `resources/worker.js`, a *classic* worker script built on `importScripts`, which is the shape the
`workers/*.worker.js` row above is about.

What they assert is nevertheless asserted, in `Jint.Tests/Runtime/WebApi/WebLocksTests.cs`, with two engines
given one `Jint.WebApi.LockManager` — which is the seam that exists for exactly this, and the thing a lane of
one engine per file cannot reach. That file also pins the two other properties the corpus is silent about: that
a worker built from `WorkerRequest.CreateDefaultOptions()` inherits the *flag* and never the *manager*, so it
starts in an agent cluster of its own; and that a grant is an event-loop **task**, so the microtask checkpoint
an event listener returns to runs the reaction the listener queued and stops at the grant behind it.

Three things about the vendored files are worth knowing before touching them.

**`resources/helpers.js` is vendored and the rest of `resources/` is not.** Eight of the twelve files include
it for `uniqueName`, `requestLockAndHold` and `makePromiseAndResolveFunc`, none of which need a document; its
`iframe`, `postToFrameAndWait` and `postToWorkerAndWait` helpers do, and are simply never called from the files
that run here. It reads `self.location.pathname`, which the shim's stub `location` does not have, so a resource
name comes out as `undefined-<prefix>-<test>-<n>` — still unique per test, which is the only property
`uniqueName` promises.

**`resource-names.https.any.js` is the file that decides `DOMString` versus `USVString`.** It requests locks
named with an unpaired surrogate and with `�`, and asserts that the two do not collide and that
`lock.name` comes back exactly as it went in. A `USVString` conversion would map the first to the second and
the file would time out holding one lock while waiting for it. The same file requires the **empty string** to
be a perfectly good resource name: the only name the specification reserves is one starting with `-`.

**`held.https.any.js` declares `setup({allow_uncaught_exception: true})`, and means it.** One of its tests
rejects the promise a callback returned and never handles the `request()` promise that adopts it, which is a
genuine unhandled rejection — the driver's `DiagnosticsSink` records it and the harness would otherwise turn it
into a harness error for the whole file.

## The whole corpus, standard by standard

**This table is generated, not maintained.** `Jint.Tests/Wpt/WptCensusTests.cs` derives every figure in it
from the corpus and fails when the README disagrees — see [Taking the census](#taking-the-census) below for
the two halves of that check, the command that rewrites the table, and why
[four of the five columns are equalities and the fifth is a ceiling](#four-equalities-and-a-ceiling).

The first table is the .NET 10 inventory; the .NET 11 inventory below has its own generated table and the same
checks and no-increases rule. Their only expected difference is the six strict-decompression assertions.
Run the census for the framework whose table needs updating.

Measured at this pin, on Windows, with the driver's exclusion table in force. "Not passing" is every result
the shim did not record `PASS`, which is exactly the set the table names. The last change to move a row is the
one that fixed the server lane's three remaining defects at once —
[#3279](https://github.com/sebastienros/jint/issues/3279),
[#3280](https://github.com/sebastienros/jint/issues/3280) and
[#3282](https://github.com/sebastienros/jint/issues/3282) — and moved Fetch's not-passing count alone, 154 to
144: one `Accept` row, one `HEAD` row and the eight GET and HEAD rows of `redirect-method.any.js`. Before it
[#3283](https://github.com/sebastienros/jint/issues/3283) took the same row 168 to 154 by structured-cloning
the chunks `clone()` tees, and [#3281](https://github.com/sebastienros/jint/issues/3281) took it 169 to 168 by
giving a fetched response's `Headers` the *immutable* guard. Before all three,
[#3260](https://github.com/sebastienros/jint/issues/3260) moved exactly one row: Fetch, from 29 files /
388 assertions / 75 not passing to 49 / 714 / 169 — [the server lane](#the-server-lane)'s twenty files, 326
assertions, 232 of them passing at the time. Every other row was re-derived in the same run and had not moved. The census
before that was taken by hand for [#3212](https://github.com/sebastienros/jint/issues/3212), which moved five
rows at once because Streams, Compression, User Timing and DOM had each gone stale against a fix that removed
their exclusions without revisiting this table.

| Standard | Suites | Files | Assertions | Not passing |
| --- | --- | --- | --- | --- |
| URL | `url/` | 21 | 2,068 | 0 |
| URL Pattern | `urlpattern/` | 3 | 373 | 0 |
| Encoding | `encoding/` | 21 | 11,558 | 322 |
| Web Cryptography | `WebCryptoAPI/` ×8 | 48 | 24,136 | 2,449 |
| Streams | `streams/` ×7 | 66 | 1,170 | 4 |
| Compression | `compression/` | 15 | 297 | 22 |
| File API | `FileAPI/` ×5 | 31 | 430 | 0 |
| High Resolution Time | `hr-time/` | 2 | 7 | 0 |
| User Timing | `user-timing/` | 20 | 81 | 0 |
| Performance Timeline | `performance-timeline/` | 15 | 28 | 0 |
| HTML — workers | `workers/` ×4 | 12 | 24 | 8 |
| HTML — timers, microtasks, structured clone | `html/webappapis/` ×3 | 11 | 154 | 3 |
| DOM | `dom/` ×2 | 13 | 76 | 0 |
| Fetch | `fetch/api/` ×7 | 66 | 1,017 | 108 |
| XMLHttpRequest | `xhr/` | 44 | 289 | 8 |
| Web Locks | `web-locks/` | 12 | 70 | 2 |
| Console | `console/` | 6 | 23 | 0 |
| Web IDL | `webidl/` | 1 | 2 | 1 |
| **total** | **47** | **407** | **41,803** | **2,927** |

### .NET 11 inventory

This starts from the Windows .NET 10 inventory with the six now-passing compression rows removed. The Windows
census verifies it independently on .NET 11; the local compression run also checks that no passing row remains
excluded.

| Standard | Suites | Files | Assertions | Not passing |
| --- | --- | --- | --- | --- |
| URL | `url/` | 21 | 2,068 | 0 |
| URL Pattern | `urlpattern/` | 3 | 373 | 0 |
| Encoding | `encoding/` | 21 | 11,558 | 322 |
| Web Cryptography | `WebCryptoAPI/` ×8 | 48 | 24,136 | 2,449 |
| Streams | `streams/` ×7 | 66 | 1,170 | 4 |
| Compression | `compression/` | 15 | 297 | 16 |
| File API | `FileAPI/` ×5 | 31 | 430 | 0 |
| High Resolution Time | `hr-time/` | 2 | 7 | 0 |
| User Timing | `user-timing/` | 20 | 81 | 0 |
| Performance Timeline | `performance-timeline/` | 15 | 28 | 0 |
| HTML — workers | `workers/` ×4 | 12 | 24 | 8 |
| HTML — timers, microtasks, structured clone | `html/webappapis/` ×3 | 11 | 154 | 3 |
| DOM | `dom/` ×2 | 13 | 76 | 0 |
| Fetch | `fetch/api/` ×7 | 66 | 1,017 | 108 |
| XMLHttpRequest | `xhr/` | 44 | 289 | 8 |
| Web Locks | `web-locks/` | 12 | 70 | 2 |
| Console | `console/` | 6 | 23 | 0 |
| Web IDL | `webidl/` | 1 | 2 | 1 |
| **total** | **47** | **407** | **41,803** | **2,921** |

### Inventory history and platform differences

Re-censused whole rather than adjusted row by row, because several rows had gone stale between the changes
that moved them: before [#3195](https://github.com/sebastienros/jint/issues/3195) the true figures were
270 files / 40,631 assertions / 2,907 not passing, where this table read 269 / 40,617 / 2,980 — and Streams
(16 against a real 11), Compression (84 against 22), User Timing (9 against 5) and DOM (2 against 0) were each
carrying a number a later fix had already improved. That class of drift is what the census closes: those four
rows were arithmetic the driver already did, and nothing checked the prose against it.

Three of those rows are worth a caveat. The Fetch row is the only one whose files reach a socket at all — the
thirty-one [server-lane](#the-server-lane) files, over the loopback interface to a server in this same
process — so it is the only row whose figures could in principle depend on the machine. They do not: the
suite was run five times over and reported the same 458 cases every time, and the driver's own idle rule
is reset by a test settling rather than by a wall clock. The Encoding figure is dominated by
`textdecoder-fatal-single-byte.any.js`, 7,168 assertions of it and every one passing; of the 322 that do not,
168 are the `XMLHttpRequest` half of `single-byte-decoder.any.js` and the rest are the legacy multi-byte
labels. And the Web Cryptography figure is the one that moves per platform — macOS has 216 more, for the
reason the WebCryptoAPI section states — which is what the per-OS exclusion scoping exists for: the driver
holds every entry to matching a real failure on the leg it is running on, so no figure here decides which
rows are excluded.

The corpora arrived a group at a time. `url/` and `encoding/` came with the harness itself
([#3104](https://github.com/sebastienros/jint/issues/3104)) and `WebCryptoAPI/` shortly after; the four groups
of [#3185](https://github.com/sebastienros/jint/issues/3185) added `streams/`, then
`compression/` + `urlpattern/` + `FileAPI/`, then the timing and DOM half, and last the network-free half of
`fetch/api/` together with the two single-byte encoding files that had been parked for the decoders;
`workers/` came with the worker feature ([#3167](https://github.com/sebastienros/jint/issues/3167)) and is
the one corpus that mostly does not run in the driver's own engine —
`workers/modules/dedicated-worker-import.any.js`, which arrived with
[#3195](https://github.com/sebastienros/jint/issues/3195), is the exception, because its subject is a page
creating workers rather than the worker global itself. The rest of `fetch/api/` — `basic/`, `body/` and
`redirect/` — came next, with [the server](#the-server-lane)
([#3260](https://github.com/sebastienros/jint/issues/3260)), then `request/`, once
`Options.WebApi.Fetch.BaseUrl` gave a relative url something to resolve against, and last the one file of
`abort/` that neither wptserve substitution nor the Cache API keeps out
([#3619](https://github.com/sebastienros/jint/issues/3619)). `web-locks/` is the odd one out and the only one
so far: it arrived **with** the feature rather than after it, because the API it covers had no implementation
to be run against until that change. This file records what each of them says about the engine.

What remains deliberately unvendored, in one place: everything in the "Deliberately not vendored" table
above, plus every upstream file that is not a `.any.js` — `.window.js`, `.html`, `.xhtml`, `.worker.js` and
`.sub.html` are all for a browsing context or a classic worker. Of the WHATWG standards Jint implements, the
directories with no vendored file at all are `fetch/api/cors/`, `credentials/` and `policies/`
(each for the reason its row gives, and none of them for want of a server), the parts of the `workers/` tree
listed above, the `WebCryptoAPI` directories listed above, and
`xhr/` (there is no `XMLHttpRequest` in the engine — the shim's is a vendored-corpus reader for the suites
that need one, never an implementation).

## Taking the census

The table above is derived from the corpus by `Jint.Tests/Wpt/WptCensusTests.cs`, in two halves split by what
each column costs to know.

`TheInventoryTableNamesEveryStandardAndCountsItsFilesAndSuites` holds the **Standard**, **Suites** and
**Files** columns. Those are read off the embedded corpus — a row's files are its directory's `.any.js` files,
and its suites are the directories they sit in — so it needs no execution, runs on every platform and in every
filtered run, and costs a few milliseconds. It is also what catches a corpus arriving with no row of its own:
the census prefixes have to partition every vendored `.any.js`, so vendoring a new standard fails this test
until the standard is named.

`TheInventoryTableMatchesWhatTheCorpusMeasures` holds all five columns, which means running the suites. It is
**opt-in**, because it is the only part that costs anything: it reuses every outcome the driver already
produced — `WptHarness.Run` hands each file's results to `WptCensus` on the way back out — but a full
`Jint.Tests` pass still measured 65 s → 85 s with it always on. The PR workflow's Windows leg sets the
variable, so that is where the table is enforced; an ordinary run pays nothing. Windows only, in both modes,
because assertion counts move per operating system — the Web Cryptography row most of all — and this table is
measured on Windows.

```bash
# check the table (about a minute; it censuses the whole corpus)
JINT_WPT_CENSUS=1 dotnet test -c Release --project Jint.Tests/Jint.Tests.csproj -f net10.0 \
  --filter "FullyQualifiedName~Jint.Tests.Wpt.WptCensusTests"

# rewrite the table from what the corpus measures, then commit the diff
JINT_WPT_CENSUS=update dotnet test -c Release --project Jint.Tests/Jint.Tests.csproj -f net10.0 \
  --filter "FullyQualifiedName~Jint.Tests.Wpt.WptCensusTests"
```

### Four equalities and a ceiling

**Standard**, **Suites**, **Files** and **Assertions** are equalities in both directions. The first three are
read off the corpus, and **Assertions** counts *registrations* rather than outcomes: a suite registers its
cases at file scope, so a file that reports at all reports every one of them, and a file that cannot report at
all is a harness error its own suite already fails on.

**Not passing** is the only column that counts an *outcome*, and it is therefore the only one a loaded machine
has ever moved. [#3339](https://github.com/sebastienros/jint/issues/3339) is the record of what that cost: a
timing-sensitive fetch entry made the column disagree by fourteen on three unrelated pull requests in one
afternoon — one of them changed nothing but three markdown headings — and every one of them presented as *"the
inventory table is out of date"*, which reads as the author having forgotten to re-census and invites exactly
the wrong repair. So that column is a **ceiling**:

* A **rise** fails as a regression. The census cannot tell a flake from a real defect and must not try, so it
  still goes red — but it names the suite, the direction and the size (`Fetch: not passing 154 -> 168 (+14)`),
  and it says that re-censusing is not the way out.
* A **fall** fails as staleness. This is the case *"out of date"* actually fits: a fix removed an exclusion and
  nobody re-censused, which is the drift the census was built to close.

**And the rewrite will not raise the ceiling.** `JINT_WPT_CENSUS=update` lowers a not-passing figure and never
raises one, because a check that a bad run can answer by re-baselining is not a ceiling. A rise that is
genuinely intended — a corpus bump arriving with new failures, each of them named in the exclusion table — is
spelled `JINT_WPT_CENSUS=update-raising-the-ceiling`, one deliberate spelling that cannot be typed by accident and
that leaves the raised figures visible in the diff.

## Updating the pin

Resolve `master` to a concrete commit, re-fetch every file in this directory at that commit, update the SHA
above, and run the suites. Expect the exclusion table to need work in the same change: the driver fails on an
entry that no longer applies, which is the point. Re-run the census afterwards — a bump moves nearly every row
of the table above.

### Verifying that nothing has drifted

Vendored files are copied verbatim, and the failure mode is silent: a file that has quietly diverged from the
pin still runs, still passes, and stops testing what upstream asserts. Checking is mechanical, and needs no
downloads — a GitHub blob id *is* `git hash-object` of the content, and `.gitattributes` pins this whole
directory to `text eol=lf` precisely so a Windows checkout cannot make the two disagree.

<!-- generated by WptCensus.RenderDrift: the drift recipe, and the corpus it walks -->

The recipe below is generated from the corpus: the extensions it names, the number of calls it makes and
the size of the tree it walks are read off what is vendored rather than typed, so it can never come to
cover less than the corpus holds. `JINT_WPT_CENSUS=update` rewrites it, and `WptCensusTests` fails
while it is stale.

```bash
cd Jint.Tests/Wpt/Vendor
SHA=$(grep -oE '\b[0-9a-f]{40}\b' README.md | head -1)

# every extension the corpus vendors, so a bump that brings a new one in is walked rather than skipped
TYPES='-name *.asis -o -name *.headers -o -name *.htm -o -name *.html -o -name *.js -o -name *.json -o -name *.txt -o -name *.xhtml -o -name *.xml'

# one call per directory that holds a vendored file (105 at this pin)
for d in $(find . -type f \( $TYPES \) -printf '%h\n' | sort -u | sed 's|^\./||'); do
  gh api "repos/web-platform-tests/wpt/contents/$d?ref=$SHA" \
     --jq '.[] | select(.type=="file") | "\(.sha) \(.path)"'
done > /tmp/upstream.txt

find . -type f \( $TYPES \) | sort | while read -r f; do
  rel="${f#./}"
  up=$(grep -m1 " ${rel}$" /tmp/upstream.txt | cut -d' ' -f1)
  [ -z "$up" ] && { echo "NOT-IN-UPSTREAM: $rel"; continue; }
  [ "$(git hash-object "$f")" = "$up" ] || echo "DRIFT: $rel"
done
```

Silence is a clean corpus, and at this pin there are 1,139 files in 105 directories to be silent
about — 561 of them the documents the browser lane navigates to, the rest the scripts, payloads and
sidecars every lane reads.

<!-- end generated -->

Run over every one of them at this pin: **no drift, and no file absent upstream**. Four files sit outside that
walk and were checked by name in the same run — `compression/third_party/pako/`'s `LICENSE` and `README` carry
no extension, `wpt-LICENSE.md` is upstream's own `LICENSE.md` under a name that says what it is (blob
`39c46d03ac2988226f949ee7ab3c7347d5481bd8`, which is what upstream has at that commit), and this README is
Jint's own — 863 files compared against upstream, and 863 agreeing.

The six DOM suites the browser lane added were verified a second way, which is worth writing down because
it needs no token and no network. A blob id is `git hash-object` of the content whoever computes it, so a
**local clone at the pin** answers the same question the `gh api` walk does: `git -C <wpt> rev-parse
HEAD:<path>` against `git hash-object <path>` here, over every vendored file. That is how those 222 files
were copied in the first place — `git show HEAD:<path>` out of such a clone — and running the comparison
over the whole tree afterwards is the check, not the copy: 862 files, no drift, nothing absent upstream
(the 863rd is `wpt-LICENSE.md`, whose blob id the paragraph above states).
Use it when a clone is to hand and the recipe above when one is not; they compare the same bytes.

**`html/semantics/selectors/pseudo-classes/` was compared the first way as it was vendored.** Its 29 files
were read out of `repos/web-platform-tests/wpt/contents/html/semantics/selectors/pseudo-classes?ref=<pin>`
and every blob id upstream reports matches `git hash-object` of what is here, which is the same comparison
the loop above makes for one directory. The two generated figures moved with them, so by this file's own
rule the whole-tree runs the two paragraphs above describe are runs of a smaller corpus — 937 files in 83
directories is what a re-run would now have to be silent about.

**`web-locks/` was compared the same way as it was vendored**, and moves those figures once more. Its
thirteen files — twelve `.any.js` and `resources/helpers.js` — were read out of
`repos/web-platform-tests/wpt/contents/web-locks?ref=<pin>` and `…/web-locks/resources?ref=<pin>`, and every
blob id upstream reports matches `git hash-object` of what is here. So 950 files in 85 directories is what a
re-run of the whole-tree comparison would have to be silent about.

**`html/semantics/forms/the-form-element/` and `webidl/ecmascript-binding/legacy-platform-object/` were compared
the same way as they were vendored**: 20 files, and every blob id upstream reports at the pin matches
`git hash-object` of what is here. So do those of the 14 files of `html/dom/documents/dom-tree-accessors/`, of the two
files directly in `webidl/ecmascript-binding/`, of the 16 files of
`html/browsers/the-window-object/named-access-on-the-window-object/`, and of the 29 files under
`html/browsers/browsing-the-web/`, `html/browsers/history/` and `html/semantics/scripting-1/`.

The figures above are what say which corpus that run was a run *of*: they were four vendored suites out of
date when [#3647](https://github.com/sebastienros/jint/issues/3647) was filed, and the recipe was walking five
file extensions where the corpus vendors eight, so the `.asis` responses and the `.headers` sidecars had never
been compared with upstream at all. Both are read off the corpus now, which means a bump moves them — and the
sentence you are reading is then about a smaller tree and has to be earned again.
