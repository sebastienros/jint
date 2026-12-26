---
title: "Package matrix"
description: "Which package runs on which .NET version, and what it depends on."
---
| Package | Frameworks | Depends on |
| --- | --- | --- |
| [`Jint`](https://www.nuget.org/packages/Jint) | net472, netstandard2.0, netstandard2.1, net10.0, net11.0 | Acornima |
| [`Jint.Localization`](../packages/jint-localization/index.md) | netstandard2.0, so every one of Jint | Jint (the same version), NodaTime |
| [`Jint.HtmlParser`](../packages/jint-htmlparser/index.md) | net10.0, net11.0 | System.IO.Hashing |
| [`Jint.DevTools`](../packages/jint-devtools/index.md) | net10.0, net11.0 | Jint |
| [`Jint.Browser`](../packages/jint-browser/index.md) | net10.0, net11.0 | Jint, Jint.DevTools, Jint.HtmlParser, Jint.Localization |
| [`Jint.Browser.Tool`](../packages/jint-browser-tool/index.md) | Native AOT; .NET 10 SDK for installation | Jint.Browser, Jint.DevTools, Jint.Browser.Mcp (compiled into the executable) |
| [`Jint.Browser.Mcp`](../packages/jint-browser-mcp/index.md) | net10.0, net11.0 | Jint.Browser, Model Context Protocol SDK |

`Jint.Browser.Tool` is installed as a .NET tool. The others are libraries consumed by an application.

Only `Jint` is on NuGet.org today. The others follow with the release of Jint 5. Until then, install their
[preview packages](../guide/preview-packages.md).

`Jint.HtmlParser` remains experimental and prerelease even for a Jint GA release. Its public API acceptance
is tracked separately; see the [parser package guide](../packages/jint-htmlparser/index.md).
