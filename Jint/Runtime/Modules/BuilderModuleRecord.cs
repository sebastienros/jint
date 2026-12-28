using Jint.Native;

namespace Jint.Runtime.Modules;

/// <summary>
/// This is a custom ModuleRecord implementation for dynamically built modules using <see cref="ModuleBuilder"/>
/// </summary>
internal sealed class BuilderModuleRecord : SourceTextModuleRecord
{
    private readonly List<KeyValuePair<string, JsValue>> _exportBuilderDeclarations = new();

    internal BuilderModuleRecord(Engine engine, Realm realm, in Prepared<Module> source, string? location, bool async)
        : base(engine, realm, in source, location, async)
    {
    }

    internal void BindExportedValue(string name, JsValue value)
    {
        if (_environment is not null)
        {
            Throw.InvalidOperationException("Cannot bind exported values after the environment has been initialized");
        }

        _exportBuilderDeclarations.Add(new KeyValuePair<string, JsValue>(name, value));
        _localExportEntries.Add(new ExportEntry(name, null, null, name));
    }

    protected override void InitializeEnvironment()
    {
        base.InitializeEnvironment();

        // Kept, because a module that starts over gets a new environment.
        for (var i = 0; i < _exportBuilderDeclarations.Count; i++)
        {
            var d = _exportBuilderDeclarations[i];
            _environment.CreateImmutableBindingAndInitialize(d.Key, true, d.Value, DisposeHint.Normal);
        }
    }
}
