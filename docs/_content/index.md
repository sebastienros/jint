---
title: Jint
description: A JavaScript interpreter for .NET. Run scripts inside your application, share .NET objects with them, and limit what they can do.
layout: theme/home.html
hero:
  eyebrow: Open source · no native code
  title: JavaScript inside your .NET app.
  title_accent: On your terms.
  text: "Jint runs modern JavaScript in your process. Give scripts your .NET objects and functions, call theirs, and set limits on time, memory and statements for the ones you don't trust."
  actions:
    - { label: Get started, link: /guide/getting-started/ }
    - { label: Try it in the browser, link: /playground/ }
  runtimes:
    - { version: "4.x", link: /4.x/, text: "Stable. .NET Framework 4.6.2 and later, .NET Standard 2.0, .NET 8 and later" }
    - { version: "5 preview", link: /guide/, text: "In development. .NET Framework 4.7.2 and later, .NET Standard 2.0, .NET 10 and later" }
  works_with: [RavenDB, KurrentDB, Orchard Core, Elsa Workflows, Docfx]
features_title: What you get
features:
  - { icon: "M8 9l-4 3 4 3M16 9l4 3-4 3M14 5l-4 14", title: Modern JavaScript, link: /reference/ecmascript/, text: "Modules, async functions, generators, classes, Intl and Temporal. Tested against test262, the official conformance suite." }
  - { icon: "M8 7h12M8 7l3-3M8 7l3 3M16 17H4M16 17l-3-3M16 17l-3 3", title: .NET and JavaScript together, link: /guide/clr-interop/, text: "Pass objects, delegates, collections and types into a script. Call its functions and read its results as .NET values." }
  - { icon: "M12 3l8 3v6c0 5-3.5 8-8 9-4.5-1-8-4-8-9V6zM9 12l2 2 4-4", title: Limits for untrusted code, link: /guide/untrusted-code/, text: "Bound time, memory, statements, recursion and regular expressions. Scripts see nothing of .NET until you allow it." }
  - { icon: "M13 2L4 14h7l-1 8 9-12h-7z", title: Starts in microseconds, link: /guide/engine-comparison/, text: "Parse a script once and run it on many engines. No compilation step, which suits rules, templates and short scripts." }
  - { icon: "M5 5h14v14H5zM9 1v4M15 1v4M9 19v4M15 19v4M1 9h4M1 15h4M19 9h4M19 15h4", title: Runs where .NET runs, link: /guide/supported-platforms/, text: "Fully managed: Windows, Linux, macOS, containers, WebAssembly and native AOT. Nothing to install beside your app." }
  - { icon: "M12 3a9 9 0 1 0 0 18 9 9 0 0 0 0-18zM3 12h18M12 3c3 3 3 15 0 18M12 3c-3 3-3 15 0 18", title: Web APIs when you want them, link: /guide/web-apis/, text: "Add console, timers, fetch, streams, crypto, storage or workers one by one. None is on by default." }
  - { icon: "M8 6h8v4a4 4 0 0 1-8 0zM12 14v7M4 8l4 2M20 8l-4 2M4 20l4-4M20 20l-4-4", title: Debug and profile, link: /packages/jint-devtools/, text: "Connect Chrome DevTools to a running engine: breakpoints, console, CPU profiles and code coverage." }
  - { icon: "M4 5h16a1 1 0 0 1 1 1v12a1 1 0 0 1-1 1H4a1 1 0 0 1-1-1V6a1 1 0 0 1 1-1zM3 9h18M6 7h.01M9 7h.01", title: A browser without Chromium, link: /packages/jint-browser/, text: "Load pages, run their scripts and read the result in-process. With a command line tool and an MCP server for AI agents." }
---

::::tabs[What it looks like]

:::tab[Share]

<!-- snippet: home-share -->
```csharp title="Program.cs"
var engine = new Engine()
    .SetValue("log", new Action<string>(Console.WriteLine))
    .SetValue("order", new Order { Total = 120 });

engine.Execute("""
    const discount = order.Total > 100 ? 0.1 : 0;
    log(`You save ${order.Total * discount} euros`);
    """);
```
<!-- endSnippet -->

:::

:::tab[Call]

<!-- snippet: home-call -->
```csharp title="Program.cs"
var engine = new Engine()
    .Execute("function price(net, vat) { return net * (1 + vat); }");

double gross = engine.Invoke("price", 80, 0.25).AsNumber();
```
<!-- endSnippet -->

:::

:::tab[Limit]

<!-- snippet: home-limit -->
```csharp title="Program.cs"
var engine = new Engine(options =>
{
    options.LimitExecutionTime(TimeSpan.FromSeconds(2));
    options.LimitMemory(16_000_000);
    options.LimitStatements(100_000);
});

engine.Execute(untrustedScript);
```
<!-- endSnippet -->

:::

:::tab[Reuse]

<!-- snippet: home-reuse -->
```csharp title="Program.cs"
// Parse once, keep it, run it on any engine and any thread.
var rule = Engine.PrepareScript("order.Total > 100 && order.Country === 'FI'");

bool match = new Engine()
    .SetValue("order", order)
    .Evaluate(rule)
    .AsBoolean();
```
<!-- endSnippet -->

:::

::::

<!-- hero -->

## Packages

<div class="package-grid">
<a href="/guide/"><strong>Jint</strong><span>Run JavaScript in your application.</span><small>4.x and 5 preview</small></a>
<a href="/packages/jint-localization/"><strong>Jint.Localization</strong><span>Write every language, not only English.</span><small>From 4.20 and 5 preview</small></a>
<a href="/packages/jint-devtools/"><strong>Jint.DevTools</strong><span>Debug and profile an engine with Chrome DevTools.</span><small>5 preview</small></a>
<a href="/packages/jint-htmlparser/"><strong>Jint.HtmlParser</strong><span>Parse HTML, XML and CSS without running scripts.</span><small>5 preview</small></a>
<a href="/packages/jint-browser/"><strong>Jint.Browser</strong><span>Load and automate web pages without rendering them.</span><small>5 preview</small></a>
<a href="/packages/jint-browser-tool/"><strong>Jint.Browser.Tool</strong><span>The same from the command line.</span><small>5 preview</small></a>
<a href="/packages/jint-browser-mcp/"><strong>Jint.Browser.Mcp</strong><span>Give an AI agent a browser.</span><small>5 preview</small></a>
</div>

Coming from 4.x? Follow the [upgrade guide](/upgrade/).
