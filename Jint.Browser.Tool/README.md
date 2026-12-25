# jint-browser

A headless browser on the command line, from [Jint](https://github.com/sebastienros/jint) and
[Jint.HtmlParser](../Jint.HtmlParser/README.md). It parses HTML, runs a page's scripts against a real DOM,
follows its network, and answers what the page turned out to be — as markdown, as text, as its accessibility
tree, or over the Chrome DevTools Protocol so that Puppeteer and Playwright can drive it.

**It renders nothing.** Geometry comes from a synthetic flat box model; there are no painted pixels,
screenshots or PDFs, and there is no browser to download: it runs in one process. What it costs is a
fraction of Chromium's memory and CPU per page; what it costs you back is wall-clock time, because the
JavaScript is interpreted.

```bash
dotnet tool install -g Jint.Browser.Tool
```

## Installation and standalone downloads

Starting with 5.0, installation requires the **.NET 10 SDK or later**. The SDK selects a self-contained
Native AOT package for the current platform; running it does not require a .NET runtime.

The [GitHub Releases page](https://github.com/sebastienros/jint/releases) also carries the same executable
as a single-file download, with no SDK or runtime installation required:

| Platform | x64 | arm64 |
| --- | --- | --- |
| Linux (glibc) | `jint-browser-linux-x64` | `jint-browser-linux-arm64` |
| macOS | `jint-browser-osx-x64` | `jint-browser-osx-arm64` |
| Windows | `jint-browser-win-x64.exe` | `jint-browser-win-arm64.exe` |

Download the file for your OS and architecture and compare its SHA-256 hash with the release's
`SHA256SUMS`. On Linux/macOS, run `chmod +x` on the downloaded file, then rename it to `jint-browser`
and place it on your `PATH`. On Windows, rename it to `jint-browser.exe` and place it on your `PATH`.
No Apple notarization or Windows Authenticode signature is provided.

Linux builds use Ubuntu 22.04 (x64) and Ubuntu 24.04 (arm64), so they require at least those versions'
glibc and the usual .NET native dependencies, including ICU, OpenSSL and zlib. Alpine/musl is not included.
No invariant-globalization mode is used: JavaScript `Intl` remains available.

Native publishing is scoped to this tool, not a general trimming guarantee for browser library consumers.
To build it from source, use the .NET 10 SDK and the target OS's
[Native AOT prerequisites](https://learn.microsoft.com/dotnet/core/deploying/native-aot/):

```bash
dotnet publish Jint.Browser.Tool/Jint.Browser.Tool.csproj -c Release -f net10.0 \
  -r linux-x64 -p:BrowserToolNative=true
```

Use `dotnet pack -p:BrowserToolNative=true` on that project without a RID for the NuGet selection manifest,
and once per RID with `-r` for each implementation package. All seven packages must have the same version;
publish the six implementations before the manifest. The release workflow does this automatically.

## Reading a page

```bash
# The page as CommonMark, narrowed to its main content and capped
jint-browser fetch https://example.org/article --main-content --max-length 4000

# The accessibility tree: roles, names and states, one line per node
jint-browser fetch https://example.org/ --dump ax

# The document after its scripts have run
jint-browser fetch https://example.org/ --dump html

# A local file, with its own file: URL as the base
jint-browser fetch ./page.html --dump text
```

`--dump` is `markdown` (the default), `text`, `html` or `ax`. `--main-content` narrows the answer to the
first `<main>`, `[role=main]` or `<article>` the document has, and `--max-length` caps it at a word boundary
with a `[truncated]` marker so a short page and a cut one are told apart; both are refused with `--dump html`,
because a narrowed or truncated document is not a document. The answer goes to standard output as UTF-8 with
no byte order mark; everything the page's scripts got wrong goes to standard error.

## Waiting, headers and cookies

```bash
jint-browser fetch https://example.org/app \
  --wait-until networkidle \
  --timeout 60s \
  --header 'Authorization: Bearer …' \
  --cookie session=abc
```

`--wait-until` is `commit`, `domcontentloaded`, `load` (the default) or `networkidle` — the last being
`load` plus half a second in which the page made no request, which is what a single-page application needs
before it has anything to read. `--header` and `--cookie` may each be given more than once.

## Asking a question instead of reading the page

```bash
jint-browser eval https://example.org/ "document.querySelectorAll('article').length"
jint-browser eval https://example.org/ "[...document.links].map(a => a.href)"
```

The expression is evaluated in the loaded page and its result is serialized by `JSON.stringify` **in the
page**, so what comes out is what a script in that document would have got.

## Serving the protocol

```bash
jint-browser serve --port 9222
```

That is a browser on `http://127.0.0.1:9222` that Puppeteer, PuppeteerSharp, Playwright, Playwright for .NET,
chrome-remote-interface and the Chrome DevTools front end all connect to over CDP — `connect`, not `launch`:

```js
const browser = await puppeteer.connect({ browserURL: 'http://127.0.0.1:9222' });
const page = await browser.newPage();
await page.goto('https://example.org/');
console.log(await page.title());
```

`--port 0` asks the operating system for a port and the banner says which. **The endpoint is
unauthenticated**, exactly as it is in Chrome: anything that can reach it can run script in this process, so
`--host` defaults to `127.0.0.1` and should stay there.

A web page open in your own browser cannot open a socket to it or read its documents: as Chrome does,
`serve` answers `403` to a request whose `Host` header is not an IP address or `localhost`, which is what
defeats DNS rebinding, and to one carrying an `Origin` header, which is what every page's WebSocket carries.
Protocol clients send no
`Origin` and need nothing. `--allow-origin <origin>` (repeatable, `*` for any) admits a client that runs in a
page, such as a DevTools front end served from a web origin (Chrome's bundled `devtools://` front end needs
no entry); `--allow-host <name>` (repeatable)
admits a name clients reach the server by, such as a container's service name.

`--animation-frame-interval` is how long after `requestAnimationFrame` a frame runs. Nothing is painted, so
a frame is only a scheduling point, and automation waits for them: Playwright's actionability check waits for
two animation frames before every click. `serve` therefore defaults to `1ms`, against `16ms` for `fetch` and
`eval`; a page that animates continuously runs its frames that much more often, and `--animation-frame-interval 16ms`
restores the 60 Hz cadence.

`--no-images` fetches no image at all, which is what a crawler that only reads the DOM wants: each `<img>`
is still listed among the page's requests with the reason it was not fetched, but no socket is opened and
the element fires neither `load` nor `error`, so `img.complete` stays `false`. `fetch` and `eval` take it too.

## Serving a browser to an agent

```bash
jint-browser mcp
```

That is a [Model Context Protocol](https://modelcontextprotocol.io/) server on standard input and output,
over one browsing session: an agent navigates, reads the page as its accessibility tree or as markdown, and
clicks, fills and types its way through it. In Claude Desktop's `claude_desktop_config.json`, VS Code's
`mcp.json`, or any client that starts a server as a child process:

```json
{
  "mcpServers": {
    "jint-browser": {
      "command": "jint-browser",
      "args": ["mcp"]
    }
  }
}
```

or, in Claude Code:

```bash
claude mcp add jint-browser -- jint-browser mcp
```

**`mcp` hardens the pages by default** — the opposite of the other commands, because a client is by
definition pointing this at content nobody vouched for. `--trusted` turns the profile off and
`--allow-private-network` lets an agent reach your own machine. The tools, the `ref=` handles that make a
snapshot actionable, and why stdio is the only transport are in
[`Jint.Browser.Mcp`'s README](https://github.com/sebastienros/jint/blob/main/Jint.Browser.Mcp/README.md).

## Loading content nobody vouches for

```bash
jint-browser fetch https://somewhere-unknown.example/ --untrusted --max-task-duration 2s --memory-limit 256mb
```

`--untrusted` hardens every page: no `eval`, no `new Function`, no CLR interop, no module loader, and bounds
on statements, wall-clock time, allocation, recursion and regular expressions — plus `--block-private-network`
on by default, so a page cannot reach `localhost`, a private address or a cloud metadata endpoint. Pass
`--allow-private-network` to load a page on your own machine under it anyway.

`--max-task-duration` and `--memory-limit` bound **one turn** of a page — one call the tool makes, one drain
of the event loop, one inline `<script>` — rather than the run as a whole, which is what a pumped event loop
allows anyone to bound.

The ceiling is five seconds for `fetch` and `eval`, and the hardened profile's own under `--untrusted` (and for
`mcp`, which hardens by default). **`serve` gives trusted pages two minutes**, past any protocol client's
own bound (Playwright gives a whole test 30 seconds), because Chromium has no per-task ceiling and a slow task
such as one `axe.run` over a large page should meet the client's timeout first; it is still finite so that a
runaway script a killed client left behind cannot hold a core for ever. A task stopped by the ceiling is
reported to the client as an error naming it — `Task exceeded MaxTaskDuration (2m)` — and the page stays
usable.

## HTTP response caching

Caching is disabled by default. `serve`, `fetch`, `eval` and `mcp` accept the same cache switches:

```bash
jint-browser fetch https://example.com --http-cache memory
jint-browser serve --http-cache-dir ~/.cache/jint --http-cache-partition visitor-42
jint-browser mcp --http-cache-temporary --http-cache-max-bytes 32mb
```

`--http-cache disabled|memory|disk` selects storage. `--http-cache-dir <path>` implies disk mode when no
mode is supplied. Persistent disk storage requires both that directory and an explicit
`--http-cache-partition <id>` identifying the same visitor across runs. Different visitors must use
separate identities. `--http-cache-temporary` instead creates a unique disposable directory under the
supplied directory, or the system temporary directory, and removes it on context close. It cannot be
combined with a persistent identity.

The finite limits are `--http-cache-max-bytes <size>` (64mb), `--http-cache-max-entries <n>` (1024), and
`--http-cache-max-entry-bytes <size>` (4mb). Byte units are binary. Invalid combinations and cache limits
supplied with caching disabled are usage errors. An inaccessible cache directory also returns exit code 1.

For `serve`, the persistent identity belongs to the default browser context. Additional CDP contexts have
independent memory caches or unique temporary disk partitions; they never reuse that persistent visitor's
entries. MCP applies the configuration to its session context, including after `close` and reopening.
Memory caching lasts for one context; disk persistence can reuse responses across separate tool invocations.

For `fetch` and `eval`, `--header 'Cache-Control: no-cache'` requests validation and `no-store` bypasses
cache reads and writes. CDP clients can use `Network.setCacheDisabled` and `Network.clearBrowserCache`.
See [HTTP cache policy and lifecycle](../docs/_content/guide/browser-http-cache.md) for freshness, credentials,
size limits and disk failure behavior. Cache hits still incur consumer body copies.

## Exit codes

| Code | Meaning |
| --- | --- |
| `0` | the page loaded and the command answered |
| `1` | the command line was wrong, or named a file or scheme that does not work |
| `2` | there was no document to show: a refused URL, a transport failure, or a timeout |
| `3` | the page loaded and something it ran exceeded its time or allocation budget |
| `4` | the expression `eval` was given threw |

A `404` or a `500` is exit code `0`: the error page is a document, and it is usually the one a caller
scraping it wants.

## What it cannot do

No rendering, so no screenshots, no PDFs, no `canvas` and nothing that depends on where a box really is. No
iframe scripting, no `WebAssembly`, no IndexedDB, no media. Images are never fetched; the reference is
recorded in the request log with the reason instead.

Full documentation of the package under it — what a page can and cannot do, and how much of it the
web-platform-tests measure rather than claim — is in
[Jint's README](https://github.com/sebastienros/jint#headless-browser-opt-in-package).

Licensed under BSD-2-Clause, like the rest of Jint.
