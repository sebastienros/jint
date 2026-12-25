using System.Collections.Concurrent;
using Jint;
using Jint.Native.Object;
using Jint.Runtime.Modules;
using AstModule = Acornima.Ast.Module;
using Module = Jint.Runtime.Modules.Module;

namespace Documentation.Samples.V4;

public static class ModuleSamples
{
    public static double Files(string scriptsFolder)
    {
        #region docs:v4-modules-files

        // The folder must be an absolute path.
        var engine = new Engine(options => options.EnableModules(scriptsFolder));

        ObjectInstance module = engine.Modules.Import("./main.js");
        double version = module.Get("version").AsNumber();

        #endregion

        return version;
    }

    public static double Memory()
    {
        #region docs:v4-modules-memory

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

        #endregion

        return gross;
    }

    public static async Task<ObjectInstance> Async(HttpClient client)
    {
        #region docs:v4-async-loader-usage

        var engine = new Engine(options => options.EnableModules(new HttpModuleLoader(client)));

        ObjectInstance module = await engine.Modules.ImportAsync("./main.js");

        #endregion

        return module;
    }

    public static void Pump(Engine engine)
    {
        #region docs:v4-start-import

        // Once
        ModuleImportOperation import = engine.Modules.StartImport("./main.js");

        // In every turn of your loop
        engine.Advanced.ProcessTasks();
        if (import.IsCompleted)
        {
            // Throws PromiseRejectedException if the import failed.
            ObjectInstance module = import.GetResult();
        }

        #endregion
    }
}

#region docs:v4-async-loader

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

#endregion

#region docs:v4-shared-modules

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

#endregion
