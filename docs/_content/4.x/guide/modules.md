---
title: Modules
description: Import JavaScript modules from files, from memory or from your own loader.
---
<!-- snippet: v4-modules-files -->
```csharp
// The folder must be an absolute path.
var engine = new Engine(options => options.EnableModules(scriptsFolder));

ObjectInstance module = engine.Modules.Import("./main.js");
double version = module.Get("version").AsNumber();
```
<!-- endSnippet -->

`EnableModules` lets scripts import files from this folder and below. Without it, only modules that you add in memory work.

| Import | Result |
|---|---|
| `'./lib/a.js'` | The file, relative to the module that imports it. The extension is required |
| `'../secret.js'` outside the folder | `ModuleResolutionException`: `Unauthorized Module Path` |
| `'lodash'` | `NotSupportedException`. There are no npm packages |
| `'./data.json' with { type: 'json' }` | The parsed JSON as default export. `text` and `bytes` work too |

`EnableModules(folder, restrictToBasePath: false)` turns the check of the folder off. The check compares paths only: a symbolic link inside the folder can lead out of it.

## Add modules from memory

<!-- snippet: v4-modules-memory -->
```csharp
var engine = new Engine();

engine.Modules.Add("shop", builder => builder
    .ExportType<Order>()
    .ExportValue("vat", 0.25));

engine.Modules.Add("main", """
    import { Order, vat } from 'shop';

    const order = new Order();
    order.Total = 80;
    export const gross = order.Total * (1 + vat);
    """);

double gross = engine.Modules.Import("main").Get("gross").AsNumber(); // 100
```
<!-- endSnippet -->

This works without `EnableModules`. The builder also has `ExportObject`, `ExportFunction` and `AddSource`.

## Load modules over the network

Derive from `AsyncModuleLoader` (since 4.16). No thread waits while the source is loaded.

<!-- snippet: v4-async-loader -->
```csharp
public sealed class HttpModuleLoader(HttpClient client) : AsyncModuleLoader
{
    private static readonly Uri Root = new("https://scripts.example/");

    public override ResolvedSpecifier Resolve(string? referencingModuleLocation, ModuleRequest moduleRequest)
    {
        var parent = referencingModuleLocation is null ? Root : new Uri(referencingModuleLocation);
        var uri = new Uri(parent, moduleRequest.Specifier);

        // The script chooses the specifier. Accept only your own server.
        if (!Root.IsBaseOf(uri))
        {
            throw new ModuleResolutionException(
                "Module is not allowed", moduleRequest.Specifier, referencingModuleLocation, filePath: null);
        }

        return new ResolvedSpecifier(moduleRequest, uri.AbsoluteUri, uri, SpecifierType.RelativeOrAbsolute);
    }

    protected override Task<string> LoadModuleContentsAsync(
        Engine engine, ResolvedSpecifier resolved, CancellationToken cancellationToken)
        => client.GetStringAsync(resolved.Uri, cancellationToken);
}
```
<!-- endSnippet -->

<!-- snippet: v4-async-loader-usage -->
```csharp
var engine = new Engine(options => options.EnableModules(new HttpModuleLoader(client)));

ObjectInstance module = await engine.Modules.ImportAsync("./main.js");
```
<!-- endSnippet -->

Imports inside the module are loaded in the same way. A module that several others import is loaded once.

`Import`, without `Async`, also works with this loader, but it blocks the thread. It deadlocks if the loader needs that same thread to finish.

:::caution[The script chooses the address]
Check the scheme, the host and the redirects, and limit the size and the number of modules. Jint does none of this for your loader.
:::

If the source does not come from a `Task`, implement `IAsyncModuleLoader`. Call `SetSource` or `SetError` of the `ModuleLoadCompletion` when you have the result, from any thread.

## Import from a game loop or a UI thread

`StartImport` (since 4.16) returns at once. The engine continues the import only when you call `ProcessTasks`.

<!-- snippet: v4-start-import -->
```csharp
// Once
ModuleImportOperation import = engine.Modules.StartImport("./main.js");

// In every turn of your loop
engine.Advanced.ProcessTasks();
if (import.IsCompleted)
{
    // Throws PromiseRejectedException if the import failed.
    ObjectInstance module = import.GetResult();
}
```
<!-- endSnippet -->

## When an import fails

| Failure | `Import` | `ImportAsync` |
|---|---|---|
| The module throws an error | `JavaScriptException` | `PromiseRejectedException` |
| Syntax error | `JavaScriptException` with the location of the file | `PromiseRejectedException` |
| The file does not exist | `JavaScriptException`: `Could not load module …` | `PromiseRejectedException` |
| A top-level `await` does not end within `PromiseTimeout` | `InvalidOperationException` | `PromiseRejectedException` |
| Modules are not enabled | `InvalidOperationException` | `PromiseRejectedException` |

## Name modules without secrets

Each module has a location: the path of its file, or the `Key` that your loader returned. Scripts can read it in `error.stack`. Relative imports, error positions and breakpoints use it too.

- Use the complete URL as the key when you load over the network. Relative imports then work as in a browser.
- Never put a password or an API key into this URL.
- `import.meta.url` is `undefined`. Override `Host.GetImportMetaProperties` to set it, and pass your host to `options.UseHostFactory`.

## Share modules between engines

Each engine loads its modules again. A loader that keeps the prepared code parses each file once:

<!-- snippet: v4-shared-modules -->
```csharp
// using AstModule = Acornima.Ast.Module;
// using Module = Jint.Runtime.Modules.Module;
public sealed class CachingModuleLoader(IModuleLoader inner, Func<string, string> readSource) : IModuleLoader
{
    private readonly ConcurrentDictionary<string, Lazy<Prepared<AstModule>>> _prepared = new();

    public ResolvedSpecifier Resolve(string? referencingModuleLocation, ModuleRequest moduleRequest)
        => inner.Resolve(referencingModuleLocation, moduleRequest);

    public Module LoadModule(Engine engine, ResolvedSpecifier resolved)
    {
        var location = ModuleFactory.LocationOf(resolved);
        var prepared = _prepared.GetOrAdd(location,
            key => new Lazy<Prepared<AstModule>>(() => Engine.PrepareModule(readSource(key), key))).Value;

        return ModuleFactory.BuildSourceTextModule(engine, in prepared);
    }
}
```
<!-- endSnippet -->

`ModuleFactory.LocationOf` (since 4.16) gives the name that relative imports need. Do not build this name yourself. The cache never sees a changed file, so create a new loader after a change.

## Use require

`options.Modules.RegisterRequire = true` adds a `require` function. It imports an ES module and returns its exports. CommonJS modules with `module.exports` do not work.
