# Jint.Browser.Mcp

Gives an AI agent a browser through the [Model Context Protocol](https://modelcontextprotocol.io/), built on
[Jint](https://github.com/sebastienros/jint). The agent opens pages, reads them as an accessibility tree, Markdown or
text, and clicks, fills and types. It runs in one .NET process, without a browser to download and without screenshots.

## Use the ready-made server

```bash
dotnet tool install -g Jint.Browser.Tool --prerelease
claude mcp add jint-browser -- jint-browser mcp
```

For another client, set the command `jint-browser` with the argument `mcp`.

## Add it to a server of your own

```bash
dotnet add package Jint.Browser.Mcp --prerelease
```

```csharp
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

var builder = Host.CreateEmptyApplicationBuilder(null);

builder.Services
    .AddMcpServer()
    .WithStdioServerTransport()
    .AddJintBrowser(browser =>
    {
        browser.Timeout = TimeSpan.FromSeconds(20);
        browser.UrlFilter = url => url.Host.EndsWith(".example.org", StringComparison.Ordinal);
    });

await builder.Build().RunAsync();
```

> **`AddJintBrowser` registers one browser session for the whole process.** That is right for stdio. Callers of a shared
> HTTP server would share cookies and pages; see
> [Sessions and transports](https://sebastienros.github.io/jint/packages/jint-browser-mcp/sessions-and-transports/).

Pages run with limits and without access to private networks by default. File uploads are off until you allow a directory.

## Documentation

- [Command line](https://sebastienros.github.io/jint/packages/jint-browser-mcp/command-line/) and [embedding](https://sebastienros.github.io/jint/packages/jint-browser-mcp/embedding/)
- [Tools and resources](https://sebastienros.github.io/jint/packages/jint-browser-mcp/tools-and-resources/)
- [Security](https://sebastienros.github.io/jint/packages/jint-browser-mcp/security/)
- [Limitations](https://sebastienros.github.io/jint/packages/jint-browser-mcp/limitations/)

## Requirements

.NET 10 or later.

Licensed under BSD-2-Clause.
