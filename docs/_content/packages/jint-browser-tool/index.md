---
title: "Jint.Browser.Tool"
description: "A headless browser on the command line: jint-browser."
---
`jint-browser` loads scripted pages, extracts text-first representations, evaluates JavaScript, or serves the browser over CDP or MCP.

```bash
dotnet tool install -g Jint.Browser.Tool
```

[View Jint.Browser.Tool on NuGet.org](https://www.nuget.org/packages/Jint.Browser.Tool)

```bash
jint-browser fetch https://example.org/ --dump markdown
jint-browser eval https://example.org/ "document.title"
jint-browser serve --port 9222
jint-browser mcp
```

The tool is a single .NET process with no browser download. It **does not render** and cannot produce screenshots, PDFs, or visual layout.

Standard output is the command's answer; page and usage diagnostics go to standard error. This makes `fetch` and `eval` safe to pipe. The `mcp` command reserves standard output for protocol messages.

- [Installation](installation.md)
- [Fetch](fetch.md)
- [Evaluate](evaluate.md)
- [Requests and state](requests-and-state.md)
- [Serve CDP](serve-cdp.md)
- [Serve MCP](serve-mcp.md)
- [Untrusted content](untrusted-content.md)
- [Exit codes](exit-codes.md)
- [Limitations](limitations.md)
