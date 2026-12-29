#nullable enable

using Jint.Runtime.Modules;

namespace Jint.Tests.Runtime.Modules;

/// <summary>
/// What a module loader of the host is told about who asks. A script is known by the source name it was executed with, and that
/// name is the referrer of its <c>import()</c>, however the import is reached. Only a browser gives a script another base URL.
/// </summary>
public class ImportReferrerTests
{
    private sealed class RecordingLoader : IModuleLoader
    {
        internal List<string?> Referrers { get; } = [];

        public ResolvedSpecifier Resolve(string? referencingModuleLocation, ModuleRequest moduleRequest)
        {
            Referrers.Add(referencingModuleLocation);
            return new ResolvedSpecifier(moduleRequest, moduleRequest.Specifier, Uri: null, SpecifierType.RelativeOrAbsolute);
        }

        public ModuleRecord LoadModule(Engine engine, ResolvedSpecifier resolved)
            => ModuleFactory.BuildSourceTextModule(engine, resolved, resolved.Key == "outer.js" ? "import './inner.js';" : "export default 1;");
    }

    [TestCase("import('./dep.js');")]
    [TestCase("eval(\"import('./dep.js')\");")]
    [TestCase("(0, eval)(\"import('./dep.js')\");")]
    [TestCase("new Function(\"import('./dep.js')\")();")]
    [TestCase("Promise.resolve().then(() => import('./dep.js'));")]
    [TestCase("(async () => { await null; await import('./dep.js'); })();")]
    public void AnImportOfAScriptIsReferredByItsSourceName(string code)
    {
        foreach (var source in new[] { "scripts/main.js", "https://example.com/app/main.js", "about:srcdoc", null })
        {
            var loader = new RecordingLoader();
            var engine = new Engine(options => options.UseModules(loader));

            engine.Execute(code, source);
            engine.Execute(Engine.PrepareScript(code, source));

            loader.Referrers.Should().NotBeEmpty();
            loader.Referrers.Should().OnlyContain(referrer => referrer == (source ?? "<anonymous>"));
        }
    }

    [Test]
    public void AFunctionKeepsTheSourceNameOfItsScript()
    {
        var loader = new RecordingLoader();
        var engine = new Engine(options => options.UseModules(loader));

        engine.Execute("function load() { return import('./dep.js'); }", "scripts/library.js");
        engine.Execute("load();", "scripts/main.js");
        engine.Invoke("load");

        loader.Referrers.Should().NotBeEmpty();
        loader.Referrers.Should().OnlyContain(referrer => referrer == "scripts/library.js");
    }

    [Test]
    public void AModuleIsReferredByItsLocationAndTheHostByNothing()
    {
        var loader = new RecordingLoader();
        var engine = new Engine(options => options.UseModules(loader));

        engine.Modules.Import("outer.js");

        loader.Referrers.Should().StartWith((string?) null);
        loader.Referrers.Skip(1).Should().NotBeEmpty();
        loader.Referrers.Skip(1).Should().OnlyContain(referrer => referrer == "outer.js");
    }
}
