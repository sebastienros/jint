namespace Jint.Runtime.Modules;

/// <summary>
/// Base template for module loaders.
/// </summary>
public abstract class ModuleLoader : IModuleLoader
{
    public abstract ResolvedSpecifier Resolve(string? referencingModuleLocation, ModuleRequest moduleRequest);

    public ModuleRecord LoadModule(Engine engine, ResolvedSpecifier resolved)
    {
        // A NotSupportedException is API-misuse guidance, not a failed load: AsyncModuleLoader's synchronous
        // entry throws one saying how to reach the loader correctly, and reducing it to the generic message
        // below made it read as a missing file. It propagates as itself.
        ModuleRecord moduleRecord;
        Exception? failure = null;
        if (resolved.ModuleRequest.IsBytesModule())
        {
            byte[] bytes;
            try
            {
                bytes = LoadModuleContentsAsBytes(engine, resolved);
            }
            catch (Exception ex) when (ex is not NotSupportedException
                                       && !ModuleLoadCompletion.MustPropagateLoaderException(engine, ex)
                                       && ExceptionFilter.Keep(ex, ref failure))
            {
                ThrowLoadError(engine, resolved, failure);
                return default!;
            }

            engine.Modules.EnsureModuleRegistrationAllowed(
                engine.Modules.CacheKey(resolved),
                bytes.Length);
            moduleRecord = ModuleFactory.BuildBytesModule(engine, resolved, bytes);
        }
        else
        {
            string code;
            try
            {
                code = LoadModuleContents(engine, resolved);
            }
            catch (Exception ex) when (ex is not NotSupportedException
                                       && !ModuleLoadCompletion.MustPropagateLoaderException(engine, ex)
                                       && ExceptionFilter.Keep(ex, ref failure))
            {
                ThrowLoadError(engine, resolved, failure);
                return default!;
            }

            engine.Modules.EnsureModuleRegistrationAllowed(
                engine.Modules.CacheKey(resolved),
                System.Text.Encoding.UTF8.GetByteCount(code));
            if (resolved.ModuleRequest.IsTextModule())
            {
                moduleRecord = ModuleFactory.BuildTextModule(engine, resolved, code);
            }
            else if (resolved.ModuleRequest.IsJsonModule())
            {
                moduleRecord = ModuleFactory.BuildJsonModule(engine, resolved, code);
            }
            else
            {
                moduleRecord = ModuleFactory.BuildSourceTextModule(engine, resolved, code);
            }
        }

        // Attach the host-defined [[ModuleSource]] (used by source-phase imports). Returns null for
        // ordinary modules, leaving behaviour unchanged.
        moduleRecord.ModuleSource = GetModuleSourceOrThrow(engine, resolved);

        return moduleRecord;
    }

    private static void ThrowLoadError(Engine engine, ResolvedSpecifier resolved, Exception exception)
    {
        var message = engine.Options.Modules.ExposeDetailedLoadErrors
            ? $"Could not load module {resolved.ModuleRequest.Specifier}: {exception.Message}"
            : "Could not load module.";
        var error = Throw.CreateClrError(engine, exception, message, moduleErrorPolicyApplied: true);
        Throw.JavaScriptException(engine, error, in AstExtensions.DefaultLocation);
    }

    /// <summary>
    /// Calls <see cref="GetModuleSource"/> and reports what it throws as a failed load. The asynchronous load path uses it
    /// too: it builds the module record outside this class and must still attach the same host-defined
    /// <c>[[ModuleSource]]</c>.
    /// </summary>
    internal Jint.Native.Object.ObjectInstance? GetModuleSourceOrThrow(Engine engine, ResolvedSpecifier resolved)
    {
        Exception? failure = null;
        try
        {
            return GetModuleSource(engine, resolved);
        }
        catch (Exception ex) when (!ModuleLoadCompletion.MustPropagate(ex) && ExceptionFilter.Keep(ex, ref failure))
        {
            ThrowLoadError(engine, resolved, failure);
            return null;
        }
    }

    /// <summary>
    /// Loads the module's source text. Anything this throws is a failed load, reported to script with a generic
    /// message unless <see cref="Options.ModuleOptions.ExposeDetailedLoadErrors"/> is enabled. Engine constraint
    /// failures and host-requested cancellation propagate instead, because reducing either to a catchable import
    /// rejection would defeat the bound. One further exception:
    /// <see cref="NotSupportedException"/> propagates as itself, reserved for telling a host that it reached
    /// this loader the wrong way rather than that a module is missing.
    /// <see cref="AsyncModuleLoader.LoadModuleContents"/> is the in-box use of it.
    /// </summary>
    protected abstract string LoadModuleContents(Engine engine, ResolvedSpecifier resolved);

    /// <summary>
    /// Returns the host-defined <c>[[ModuleSource]]</c> object (an %AbstractModuleSource% instance) for the
    /// resolved module, or <see langword="null"/> when the module has no source representation. The default
    /// returns <see langword="null"/>, so a source-phase import (<c>import source x from "..."</c>) of an
    /// ordinary JavaScript module is rejected. Hosts that integrate module sources (e.g. WebAssembly)
    /// override this.
    /// </summary>
    protected virtual Jint.Native.Object.ObjectInstance? GetModuleSource(Engine engine, ResolvedSpecifier resolved) => null;

    /// <summary>
    /// Loads module contents as raw bytes. Override in derived classes for efficient binary loading. Failure is
    /// reported exactly as for <see cref="LoadModuleContents"/>, including its constraint/cancellation and
    /// <see cref="NotSupportedException"/> exceptions.
    /// </summary>
    protected virtual byte[] LoadModuleContentsAsBytes(Engine engine, ResolvedSpecifier resolved)
    {
        var text = LoadModuleContents(engine, resolved);
        return System.Text.Encoding.UTF8.GetBytes(text);
    }
}
