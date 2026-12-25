---
title: "Additional Packages"
description: "Jint alone runs JavaScript. Add a package for HTML, debugging, a browser or AI agents."
---
The `Jint` package is the core runtime used throughout this documentation. Add
one of these packages when an application needs an optional markup, debugging, browser,
automation, command-line, or agent surface.

| Package | Use it when you need |
| --- | --- |
| [`Jint.HtmlParser`](../packages/jint-htmlparser/index.md) | Inert HTML/XML/SVG parsing, a native tree, CSS syntax, XPath and serialization without JavaScript |
| [`Jint.DevTools`](../packages/jint-devtools/index.md) | Chrome DevTools Protocol for an engine hosted by your application |
| [`Jint.Browser`](../packages/jint-browser/index.md) | HTML, DOM, navigation, extraction, or browser-style automation without rendering |
| [`Jint.Browser.Tool`](../packages/jint-browser-tool/index.md) | A command-line browser, CDP endpoint, or ready-made MCP process |
| [`Jint.Browser.Mcp`](../packages/jint-browser-mcp/index.md) | Browser tools embedded in your own Model Context Protocol server |

```mermaid title="What each package brings with it"
flowchart TD
  accDescr: Jint.Browser.Tool uses Jint.Browser.Mcp, which uses Jint.Browser. Jint.Browser uses Jint.HtmlParser, Jint.DevTools and Jint. Jint.DevTools uses Jint. Jint.HtmlParser uses no other package.
  T[Jint.Browser.Tool] --> M[Jint.Browser.Mcp] --> B[Jint.Browser]
  B --> H[Jint.HtmlParser]
  B --> D[Jint.DevTools] --> J[Jint]
```

The browser packages do not render pixels. Use a native browser when you need layout, screenshots, PDF,
media, WebGL, or extensions.
