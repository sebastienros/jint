using Jint.Native;
using Jint.Native.Object;
using Jint.Runtime;
using Jint.Runtime.Interop;
using Jint.Runtime.Modules;

namespace Jint.Browser.Runtime.Parsing;

/// <summary>
/// The <c>import.meta</c> of a module of a page or a worker:
/// https://html.spec.whatwg.org/multipage/webappapis.html#hostgetimportmetaproperties. A host factory that
/// <c>ConfigureEngine</c> sets takes its place.
/// </summary>
internal sealed class ImportMetaHost : Host
{
    /// <inheritdoc />
    public override void FinalizeImportMeta(ObjectInstance importMeta, ModuleRecord moduleRecord)
    {
        // The module runs, so the current realm is its own, and with it the loader of its document.
        var engine = importMeta.Engine;
        var loader = engine.Modules.ModuleLoader;
        var realm = engine.Realm;
        var url = (loader as IModuleReferrerSource)?.ReferrerOf(moduleRecord.Location) ?? moduleRecord.Location;

        importMeta.CreateDataPropertyOrThrow("url", url);
        importMeta.CreateDataPropertyOrThrow("resolve", ClrFunction.CreateBuiltIn(engine, realm, "resolve", (_, arguments) =>
        {
            var specifier = TypeConverter.ToString(arguments.At(0));
            try
            {
                return loader.Resolve(moduleRecord.Location, new ModuleRequest(specifier, [])).Key;
            }
            catch (ModuleResolutionException exception)
            {
                Throw.TypeError(realm, exception.Message);
                return JsValue.Undefined;
            }
        }, 1));
    }
}
