# jint-browser

A headless browser on the command line, built on [Jint](https://github.com/sebastienros/jint). It loads a page, runs its
scripts, and prints the result as Markdown, text, HTML or an accessibility outline. It also serves the browser to
Puppeteer, Playwright and AI agents. It does not draw: there are no screenshots or PDFs, and no browser to download.

```bash
dotnet tool install -g Jint.Browser.Tool --prerelease
```

```bash
jint-browser fetch https://example.org/ --main-content
jint-browser eval https://example.org/ "document.title"
jint-browser serve --port 9222
jint-browser mcp
```

| Command | Purpose |
| --- | --- |
| `fetch` | Print a page |
| `eval` | Print the result of a JavaScript expression as JSON |
| `serve` | Let Puppeteer, Playwright or Chrome DevTools connect |
| `mcp` | Give an AI agent a browser over standard input and output |

> **`serve` has no password.** Anyone who reaches the port can run scripts, so keep the default host `127.0.0.1`.
> `fetch`, `eval` and `serve` trust a page by default: add `--untrusted` for pages that you do not know. `mcp` limits
> pages by default.

## HTTP response caching

Caching is off by default. `--http-cache memory` turns it on; see
[Cache responses](https://sebastienros.github.io/jint/packages/jint-browser-tool/requests-and-state/#cache-responses) for the options.

## Documentation

- [Installation, and downloads without .NET](https://sebastienros.github.io/jint/packages/jint-browser-tool/installation/)
- [Fetch a page](https://sebastienros.github.io/jint/packages/jint-browser-tool/fetch/) and [evaluate JavaScript](https://sebastienros.github.io/jint/packages/jint-browser-tool/evaluate/)
- [Serve CDP](https://sebastienros.github.io/jint/packages/jint-browser-tool/serve-cdp/) and [serve MCP](https://sebastienros.github.io/jint/packages/jint-browser-tool/serve-mcp/)
- [Untrusted content](https://sebastienros.github.io/jint/packages/jint-browser-tool/untrusted-content/)
- [Exit codes](https://sebastienros.github.io/jint/packages/jint-browser-tool/exit-codes/) and [limitations](https://sebastienros.github.io/jint/packages/jint-browser-tool/limitations/)

## Requirements

The .NET 10 SDK or later to install. The tool is a native executable for Linux (glibc), macOS and Windows, on x64 and
arm64, and needs no .NET runtime.

Licensed under BSD-2-Clause.
