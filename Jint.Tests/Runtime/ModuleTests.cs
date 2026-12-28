using Jint.Native;
using Jint.Runtime;
using Jint.Runtime.Modules;


namespace Jint.Tests.Runtime;

public class ModuleTests
{
    private readonly Engine _engine;

    public ModuleTests()
    {
        _engine = new Engine();
    }

    [Test]
    public void ShouldExportNamed()
    {
        _engine.Modules.Add("my-module", "export const value = 'exported value';");
        var ns = _engine.Modules.Import("my-module");

        ns.Get("value").AsString().Should().Be("exported value");
    }

    [Test]
    public void ShouldExportNamedListRenamed()
    {
        _engine.Modules.Add("my-module", "const value1 = 1; const value2 = 2; export { value1 as renamed1, value2 as renamed2 }");
        var ns =  _engine.Modules.Import("my-module");

        ns.Get("renamed1").AsInteger().Should().Be(1);
        ns.Get("renamed2").AsInteger().Should().Be(2);
    }

    [Test]
    public void ShouldExportDefault()
    {
        _engine.Modules.Add("my-module", "export default 'exported value';");
        var ns =  _engine.Modules.Import("my-module");

        ns.Get("default").AsString().Should().Be("exported value");
    }

    [Test]
    public void ShouldExportDefaultFunctionWithoutName()
    {
        _engine.Modules.Add("module1", "export default function main() { return 1; }");
        _engine.Modules.Add("module2", "export default function () { return 1; }");
        var ns = _engine.Modules.Import("module1");

        var func = ns.Get("default");
        func.Call().Should().Be(1);

        ns = _engine.Modules.Import("module2");

        func = ns.Get("default");
        func.Call().Should().Be(1);
    }

    [Test]
    public void ShouldExportAll()
    {
        _engine.Modules.Add("module1", "export const value = 'exported value';");
        _engine.Modules.Add("module2", "export * from 'module1';");
        var ns =  _engine.Modules.Import("module2");

        ns.Get("value").AsString().Should().Be("exported value");
    }

    [Test]
    public void ShouldImportNamed()
    {
        _engine.Modules.Add("imported-module", "export const value = 'exported value';");
        _engine.Modules.Add("my-module", "import { value } from 'imported-module'; export const exported = value;");
        var ns =  _engine.Modules.Import("my-module");

        ns.Get("exported").AsString().Should().Be("exported value");
    }

    [Test]
    public void ShouldImportRenamed()
    {
        _engine.Modules.Add("imported-module", "export const value = 'exported value';");
        _engine.Modules.Add("my-module", "import { value as renamed } from 'imported-module'; export const exported = renamed;");
        var ns =  _engine.Modules.Import("my-module");

        ns.Get("exported").AsString().Should().Be("exported value");
    }

    [Test]
    public void ShouldImportDefault()
    {
        _engine.Modules.Add("imported-module", "export default 'exported value';");
        _engine.Modules.Add("my-module", "import imported from 'imported-module'; export const exported = imported;");
        var ns =  _engine.Modules.Import("my-module");

        ns.Get("exported").AsString().Should().Be("exported value");
    }

    [Test]
    public void ShouldImportAll()
    {
        _engine.Modules.Add("imported-module", "export const value = 'exported value';");
        _engine.Modules.Add("my-module", "import * as imported from 'imported-module'; export const exported = imported.value;");
        var ns =  _engine.Modules.Import("my-module");

        ns.Get("exported").AsString().Should().Be("exported value");
    }

    [Test]
    public void ShouldImportDynamically()
    {
        var received = false;
        _engine.Modules.Add("imported-module", builder => builder.ExportFunction("signal", () => received = true));
        _engine.Modules.Add("my-module", "import('imported-module').then(ns => { ns.signal(); });");

         _engine.Modules.Import("my-module");

        received.Should().BeTrue();
    }

    [Test]
    public void CanDynamicallyImportFromScriptCode()
    {
        // https://github.com/sebastienros/jint/discussions/1472
        // Static import/export declarations only exist in modules, but the dynamic import()
        // expression is valid inside classic scripts run via Evaluate/Execute. It should
        // resolve modules registered via Modules.Add without requiring UseModules or
        // a source location for the script.
        _engine.Modules.Add("imported-module", "export function add(a, b) { return a + b; }");

        _engine.Evaluate("import('imported-module').then(ns => { globalThis.result = ns.add(1, 2); });");

        _engine.Evaluate("globalThis.result").AsInteger().Should().Be(3);
    }

    [Test]
    public void CanAwaitDynamicImportFromScriptCode()
    {
        _engine.Modules.Add("imported-module", "export const value = 'exported value';");

        _engine.Evaluate(@"
            (async () => {
                const ns = await import('imported-module');
                globalThis.result = ns.value;
            })();
        ");
        _engine.Tasks.ProcessTasks();

        _engine.Evaluate("globalThis.result").AsString().Should().Be("exported value");
    }

    [Test]
    public void CanExposeModuleNamespaceToScriptCode()
    {
        // Importing from .NET and exposing the namespace object as a global lets
        // script code run via Evaluate use module exports without being a module.
        _engine.Modules.Add("imported-module", "export function add(a, b) { return a + b; }");

        var ns = _engine.Modules.Import("imported-module");
        _engine.SetValue("lib", ns);

        _engine.Evaluate("lib.add(1, 2)").AsInteger().Should().Be(3);
    }

    [Test]
    public void NestedEvaluateFromModuleExecutionDoesNotClobberCompletionValue()
    {
        // Regression test for https://github.com/sebastienros/jint/issues/2492
        // A CLR function (importLibrary) calls back into engine.Evaluate(). While that nested
        // Evaluate() drains the event loop, an awaited dynamic import runs module-two, which also
        // calls importLibrary() -> a deeper Evaluate(). Pre-fix, the deeper completion value
        // leaked into the field the first importLibrary('library-one') call read back, so it
        // returned library-two's object and "firstLibrary.TextFunctions" was undefined.
        var engine = new Engine();

        const string libraryOne = @"(function () {
            var $export = {};
            $export.TextFunctions = { generateRandomText: function (length) { return ''; } };
            return $export;
        })();";

        const string libraryTwo = @"(function () {
            var $export = {};
            $export.DateFunctions = { getCurrentDate: function () { return new Date(); } };
            return $export;
        })();";

        engine.SetValue("importLibrary", new Func<string, JsValue>(name => name switch
        {
            "library-one" => engine.Evaluate(libraryOne),
            "library-two" => engine.Evaluate(libraryTwo),
            _ => JsValue.Undefined
        }));

        engine.Modules.Add("module-one", "export async function fetchSamplePost() { return new Promise((resolve) => { }); }");
        engine.Modules.Add("module-two", @"
            import * as bl from 'module-one';
            export async function sample() {
                const lib2 = importLibrary('library-two');
                globalThis.currentDateFromLib2 = lib2.DateFunctions.getCurrentDate();
                return await bl.fetchSamplePost();
            }");

        var result = engine.Evaluate(@"
            var result = {};
            (async () => {
                const m2 = await import('module-two');
                const obj = await m2.sample();
                result.obj = obj;
            })();
            const firstLibrary = importLibrary('library-one');
            result.someText = firstLibrary.TextFunctions.generateRandomText(10);
            result;
        ").AsObject();

        result.Get("someText").AsString().Should().Be("");
    }

    [Test]
    public void ShouldPropagateParseError()
    {
        // Its own engine: Options are read-only once an engine has been built from them, and the shared
        // default this class's _engine uses would have carried the exposure into every other test besides.
        var engine = new Engine(options => options.Modules.ExposeDetailedLoadErrors = true);
        engine.Modules.Add("imported", "export const invalid;");
        engine.Modules.Add("my-module", "import { invalid } from 'imported';");

        var exc = Invoking(() =>  engine.Modules.Import("my-module")).Should().ThrowExactly<JavaScriptException>().Which;
        exc.Message.Should().Be("Error while loading module: error in module 'imported': Missing initializer in const declaration (imported:1:21)");
        exc.Location.SourceFile.Should().Be("imported");
    }

    [Test]
    public void ShouldPropagateLinkError()
    {
        var engine = new Engine(options => options.Modules.ExposeDetailedLoadErrors = true);
        engine.Modules.Add("imported", "export invalid;");
        engine.Modules.Add("my-module", "import { value } from 'imported';");

        var exc = Invoking(() =>  engine.Modules.Import("my-module")).Should().ThrowExactly<JavaScriptException>().Which;
        exc.Message.Should().Be("Error while loading module: error in module 'imported': Unexpected identifier 'invalid' (imported:1:8)");
        exc.Location.SourceFile.Should().Be("imported");
    }

    [Test]
    public void ShouldPropagateExecuteError()
    {
        _engine.Modules.Add("my-module", "throw new Error('imported successfully');");

        var exc = Invoking(() =>  _engine.Modules.Import("my-module")).Should().ThrowExactly<JavaScriptException>().Which;
        exc.Message.Should().Be("imported successfully");
        exc.Location.SourceFile.Should().Be("my-module");
    }

    [Test]
    public void ShouldPropagateThrowStatementThroughJavaScriptImport()
    {
        _engine.Modules.Add("imported-module", "throw new Error('imported successfully');");
        _engine.Modules.Add("my-module", "import 'imported-module';");

        var exc = Invoking(() =>  _engine.Modules.Import("my-module")).Should().ThrowExactly<JavaScriptException>().Which;
        exc.Message.Should().Be("imported successfully");
    }

    [Test]
    public void ShouldAddModuleFromJsValue()
    {
        _engine.Modules.Add("my-module", builder => builder.ExportValue("value", JsString.Create("hello world")));
        var ns =  _engine.Modules.Import("my-module");

        ns.Get("value").AsString().Should().Be("hello world");
    }

    [Test]
    public void ShouldAddModuleFromClrInstance()
    {
        _engine.Modules.Add("imported-module", builder => builder.ExportObject("value", new ImportedClass
        {
            Value = "instance value"
        }));
        _engine.Modules.Add("my-module", "import { value } from 'imported-module'; export const exported = value.value;");
        var ns =  _engine.Modules.Import("my-module");

        ns.Get("exported").AsString().Should().Be("instance value");
    }

    [Test]
    public void ShouldAllowInvokeUserDefinedClass()
    {
        _engine.Modules.Add("user", "export class UserDefined { constructor(v) { this._v = v; } hello(c) { return `hello ${this._v}${c}`; } }");
        var ctor =  _engine.Modules.Import("user").Get("UserDefined");
        var instance = _engine.Construct(ctor, JsString.Create("world"));
        var result = instance.GetMethod("hello").Call(instance, JsString.Create("!"));

        result.Should().Be("hello world!");
    }

    [Test]
    public void ShouldAddModuleFromClrType()
    {
        _engine.Modules.Add("imported-module", builder => builder.ExportType<ImportedClass>());
        _engine.Modules.Add("my-module", "import { ImportedClass } from 'imported-module'; export const exported = new ImportedClass().value;");
        var ns =  _engine.Modules.Import("my-module");

        ns.Get("exported").AsString().Should().Be("hello world");
    }

    [Test]
    public void ShouldAddModuleFromClrFunction()
    {
        var received = new List<string>();
        _engine.Modules.Add("imported-module", builder => builder
            .ExportFunction("act_noargs", () => received.Add("act_noargs"))
            .ExportFunction("act_args", args => received.Add($"act_args:{args[0].AsString()}"))
            .ExportFunction("fn_noargs", () =>
            {
                received.Add("fn_noargs");
                return "ret";
            })
            .ExportFunction("fn_args", args =>
            {
                received.Add($"fn_args:{args[0].AsString()}");
                return "ret";
            })
        );
        _engine.Modules.Add("my-module", @"
import * as fns from 'imported-module';
export const result = [fns.act_noargs(), fns.act_args('ok'), fns.fn_noargs(), fns.fn_args('ok')];");
        var ns =  _engine.Modules.Import("my-module");

        received.ToArray().Should().Equal([
            "act_noargs",
            "act_args:ok",
            "fn_noargs",
            "fn_args:ok"
        ]);
        ns.Get("result").AsArray().Select(x => x.ToString()).ToArray().Should().Equal([
            "undefined",
            "undefined",
            "ret",
            "ret"
        ]);
    }

    private class ImportedClass
    {
        public string Value { get; set; } = "hello world";
    }

    [Test]
    public void ShouldAllowExportMultipleImports()
    {
        _engine.Modules.Add("@mine/import1", builder => builder.ExportValue("value1", JsNumber.Create(1)));
        _engine.Modules.Add("@mine/import2", builder => builder.ExportValue("value2", JsNumber.Create(2)));
        _engine.Modules.Add("@mine", "export * from '@mine/import1'; export * from '@mine/import2'");
        _engine.Modules.Add("app", "import { value1, value2 } from '@mine'; export const result = `${value1} ${value2}`");
        var ns =  _engine.Modules.Import("app");

        ns.Get("result").AsString().Should().Be("1 2");
    }

    [Test]
    public void ShouldAllowNamedStarExport()
    {
        _engine.Modules.Add("imported-module", builder => builder.ExportValue("value1", 5));
        _engine.Modules.Add("my-module", "export * as ns from 'imported-module';");
        var ns =  _engine.Modules.Import("my-module");

        ns.Get("ns").Get("value1").AsNumber().Should().Be(5);
    }

    [Test]
    public void ShouldAllowChaining()
    {
        _engine.Modules.Add("dependent-module", "export const dependency = 1;");
        _engine.Modules.Add("my-module", builder => builder
            .AddSource("import { dependency } from 'dependent-module';")
            .AddSource("export const output = dependency + 1;")
            .ExportValue("num", JsNumber.Create(-1))
        );
        var ns =  _engine.Modules.Import("my-module");

        ns.Get("output").AsInteger().Should().Be(2);
        ns.Get("num").AsInteger().Should().Be(-1);
    }

    [Test]
    public void ShouldImportOnlyOnce()
    {
        var called = 0;
        _engine.Modules.Add("imported-module", builder => builder.ExportFunction("count", args => called++));
        _engine.Modules.Add("my-module", "import { count } from 'imported-module'; count();");
         _engine.Modules.Import("my-module");
         _engine.Modules.Import("my-module");

        called.Should().Be(1);
    }

    [Test]
    public void ShouldAllowSelfImport()
    {
        _engine.Modules.Add("my-globals", "export const globals = { counter: 0 };");
        _engine.Modules.Add("my-module", @"
import { globals } from 'my-globals';
import {} from 'my-module';
globals.counter++;
export const count = globals.counter;
");
        var ns =  _engine.Modules.Import("my-module");

        ns.Get("count").AsInteger().Should().Be(1);
    }

    [Test]
    public void ShouldAllowCyclicImport()
    {
        // https://tc39.es/ecma262/#sec-example-cyclic-module-record-graphs

        _engine.Modules.Add("B", "import { a } from 'A'; export const b = 'b';");
        _engine.Modules.Add("A", "import { b } from 'B'; export const a = 'a';");

        var nsA =  _engine.Modules.Import("A");
        var nsB =  _engine.Modules.Import("B");

        nsA.Get("a").AsString().Should().Be("a");
        nsB.Get("b").AsString().Should().Be("b");
    }

    [Test]
    public void ShouldSupportConstraints()
    {
        var engine = new Engine(opts => opts.LimitExecutionTime(TimeSpan.FromTicks(1)));

        engine.Modules.Add("sleep", builder => builder.ExportFunction("sleep", () => Thread.Sleep(100)));
        engine.Modules.Add("my-module", "import { sleep } from 'sleep'; for(var i = 0; i < 100; i++) { sleep(); } export const result = 'ok';");
        Invoking(() => engine.Modules.Import("my-module")).Should().ThrowExactly<TimeoutException>();
    }

    [Test]
    public void CanLoadModuleImportsFromFiles()
    {
        var engine = new Engine(options => options.UseModules(GetBasePath()));
        engine.Modules.Add("my-module", "import { User } from './modules/user.js'; export const user = new User('John', 'Doe');");
        var ns = engine.Modules.Import("my-module");

        ns["user"].Get("name").AsString().Should().Be("John Doe");
    }

    [Test]
    public void CanImportFromFile()
    {
        var engine = new Engine(options => options.UseModules(GetBasePath()));
        var ns = engine.Modules.Import("./modules/format-name.js");
        var result = engine.Invoke(ns.Get("formatName"), "John", "Doe").AsString();

        result.Should().Be("John Doe");
    }

    [Test]
    public void CanImportFromFileWithSpacesInPath()
    {
        var engine = new Engine(options => options.UseModules(GetBasePath()));
        var ns = engine.Modules.Import("./dir with spaces/format name.js");
        var result = engine.Invoke(ns.Get("formatName"), "John", "Doe").AsString();

        result.Should().Be("John Doe");
    }

    [Test]
    public void CanReuseModule()
    {
        const string Code = "export function formatName(firstName, lastName) {\r\n    return `${firstName} ${lastName}`;\r\n}";
        var module = Engine.PrepareModule(Code);
        for (var i = 0; i < 5; i++)
        {
            var engine = new Engine();
            engine.Modules.Add("__main__", x => x.AddModule(module));
            var ns = engine.Modules.Import("__main__");
            var result = engine.Invoke(ns.Get("formatName"), "John" + i, "Doe").AsString();
            result.Should().Be($"John{i} Doe");
        }
    }

    [Test]
    public void EngineExecutePassesSourceForModuleResolving()
    {
        var moduleLoader = new EnforceRelativeModuleLoader(new Dictionary<string, string>()
        {
            ["file:///folder/my-module.js"] = "export const value = 'myModuleConst'"
        });
        var engine = new Engine(options => options.UseModules(moduleLoader));
        var code = @"
(async () => {
    const { value } = await import('./my-module.js');
    log(value);
})();
";
        List<string> logStatements = [];
        engine.SetValue("log", logStatements.Add);

        engine.Execute(code, source: "file:///folder/main.js");
        engine.Tasks.ProcessTasks();

        logStatements.Should().SatisfyRespectively(
            s => s.Should().Be("myModuleConst"));
    }

    [TestCase("eval(source)")]
    [TestCase("(0, eval)(source)")]
    [TestCase("new Function('return ' + source)()")]
    public void AnImportInACachedSourceResolvesAgainstTheScriptThatEvaluatesIt(string evaluation)
    {
        var moduleLoader = new EnforceRelativeModuleLoader(new Dictionary<string, string>()
        {
            ["file:///a/my-module.js"] = "export const value = 'a'",
            ["file:///b/my-module.js"] = "export const value = 'b'"
        });
        var engine = new Engine(options => options.UseModules(moduleLoader));
        List<string> values = [];
        engine.SetValue("log", values.Add);
        engine.SetValue("source", "import('./my-module.js').then(m => log(m.value))");

        // eval and new Function parse their source once per call, and may serve the parse from a cache.
        for (var i = 0; i < 4; i++)
        {
            engine.Execute(evaluation, source: "file:///a/main.js");
            engine.Tasks.ProcessTasks();
            engine.Execute(evaluation, source: "file:///b/main.js");
            engine.Tasks.ProcessTasks();
        }

        values.Should().Equal("a", "b", "a", "b", "a", "b", "a", "b");
    }

    [Test]
    public void EngineExecuteUsesScriptSourceForSource()
    {
        var moduleLoader = new EnforceRelativeModuleLoader(new Dictionary<string, string>()
        {
            ["file:///folder/my-module.js"] = "export const value = 'myModuleConst'"
        });
        var engine = new Engine(options => options.UseModules(moduleLoader));
        var code = @"
(async () => {
    const { value } = await import('./my-module.js');
    log(value);
})();
";
        List<string> logStatements = [];
        engine.SetValue("log", logStatements.Add);

        var script = Engine.PrepareScript(code, source: "file:///folder/main.js");
        engine.Execute(script);
        engine.Tasks.ProcessTasks();

        logStatements.Should().SatisfyRespectively(
            s => s.Should().Be("myModuleConst"));
    }

    [Test]
    public void EngineEvaluatePassesSourceForModuleResolving()
    {
        var moduleLoader = new EnforceRelativeModuleLoader(new Dictionary<string, string>()
        {
            ["file:///folder/my-module.js"] = "export const value = 'myModuleConst'"
        });
        var engine = new Engine(options => options.UseModules(moduleLoader));
        var code = @"
(async () => {
    const { value } = await import('./my-module.js');
    log(value);
})();
";
        List<string> logStatements = [];
        engine.SetValue("log", logStatements.Add);

        engine.Evaluate(code, source: "file:///folder/main.js");
        engine.Tasks.ProcessTasks();

        logStatements.Should().SatisfyRespectively(
            s => s.Should().Be("myModuleConst"));
    }

    [Test]
    public void EngineEvaluateUsesScriptSourceForSource()
    {
        var moduleLoader = new EnforceRelativeModuleLoader(new Dictionary<string, string>()
        {
            ["file:///folder/my-module.js"] = "export const value = 'myModuleConst'"
        });
        var engine = new Engine(options => options.UseModules(moduleLoader));
        var code = @"
(async () => {
    const { value } = await import('./my-module.js');
    log(value);
})();
";
        List<string> logStatements = [];
        engine.SetValue("log", logStatements.Add);

        var script = Engine.PrepareScript(code, source: "file:///folder/main.js");
        engine.Evaluate(script);
        engine.Tasks.ProcessTasks();

        logStatements.Should().SatisfyRespectively(
            s => s.Should().Be("myModuleConst"));
    }

    private sealed class EnforceRelativeModuleLoader : IModuleLoader
    {
        private readonly IReadOnlyDictionary<string, string> _modules;

        public EnforceRelativeModuleLoader(IReadOnlyDictionary<string, string> modules)
        {
            _modules = modules;
        }

        public ResolvedSpecifier Resolve(string referencingModuleLocation, ModuleRequest moduleRequest)
        {
            string.IsNullOrEmpty(referencingModuleLocation).Should().BeFalse("Referencing module location is null or empty");
            var target = new Uri(new Uri(referencingModuleLocation, UriKind.Absolute), moduleRequest.Specifier);
            _modules.ContainsKey(target.ToString()).Should().BeTrue($"Resolve was called with unexpected module request, {moduleRequest.Specifier} relative to {referencingModuleLocation}");
            return new ResolvedSpecifier(moduleRequest, target.ToString(), target, SpecifierType.Bare);
        }

        public ModuleRecord LoadModule(Engine engine, ResolvedSpecifier resolved)
        {
            resolved.Uri.Should().NotBeNull();
            var source = resolved.Uri.ToString();
            _modules.TryGetValue(source, out var script).Should().BeTrue($"Resolved module does not exist: {source}");
            return ModuleFactory.BuildSourceTextModule(engine, Engine.PrepareModule(script, source));
        }
    }

    private static string GetBasePath()
    {
        var assemblyDirectory = new DirectoryInfo(AppDomain.CurrentDomain.RelativeSearchPath ?? AppDomain.CurrentDomain.BaseDirectory);

        var current = assemblyDirectory;
        var binDirectory = $"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}";
        while (current is not null)
        {
            if (current.FullName.Contains(binDirectory) || current.Name == "bin")
            {
                current = current.Parent;
                continue;
            }

            var testDirectory = current.GetDirectories("Jint.Tests").FirstOrDefault();
            if (testDirectory == null)
            {
                current = current.Parent;
                continue;
            }

            // found it
            current = testDirectory;
            break;
        }

        if (current is null)
        {
            throw new NullReferenceException($"Could not find tests base path, assemblyPath: {assemblyDirectory}");
        }

        return Path.Combine(current.FullName, "Runtime", "Scripts");
    }

    [Test]
    public void ModuleBuilderWithCustomModuleLoaderLoadsModulesProperly()
    {
        var engine = new Engine(o => o.UseModules(new LocationResolveOnlyModuleLoader((_, moduleRequest) =>
        {
            var result = moduleRequest.Specifier;
            if (moduleRequest.Specifier == "../library1/builder_module.js")
            {
                result = "library1/builder_module.js";
            }
            return result;
        })));

        var logStatements = new List<string>();
        engine.SetValue("log", logStatements.Add);
        engine.Modules.Add("library1/builder_module.js",
            builder => builder.AddSource("export const value = 'builder_module_const'; log('builder_module')"));
        engine.Modules.Add("library2/entry_point_module.js",
            builder => builder.AddSource("import * as m from '../library1/builder_module.js'; log('entry_point_module')"));

        engine.Modules.Import("library2/entry_point_module.js");

        logStatements.Should().SatisfyRespectively(
            s => s.Should().Be("builder_module"),
            s => s.Should().Be("entry_point_module"));
    }

    [Test]
    public void ModuleBuilderPassesReferencingModuleLocationToModuleLoader()
    {
        var engine = new Engine(o => o.UseModules(new LocationResolveOnlyModuleLoader((referencingModuleLocation, moduleRequest) =>
        {
            var result = moduleRequest.Specifier;
            if (moduleRequest.Specifier == "../library1/builder_module.js")
            {
                referencingModuleLocation.Should().Be("library2/entry_point_module.js");
                result = "library1/builder_module.js";
            }
            return result;
        })));

        var logStatements = new List<string>();
        engine.SetValue("log", logStatements.Add);
        engine.Modules.Add("library1/builder_module.js",
            builder => builder.AddSource("export const value = 'builder_module_const'; log('builder_module')"));
        engine.Modules.Add("library2/entry_point_module.js",
            builder => builder.AddSource("import * as m from '../library1/builder_module.js'; log('entry_point_module')"));

        engine.Modules.Import("library2/entry_point_module.js");

        logStatements.Should().SatisfyRespectively(
            s => s.Should().Be("builder_module"),
            s => s.Should().Be("entry_point_module"));
    }

    /// <summary>
    /// Custom <see cref="ModuleLoader"/> implementation which is only responsible to
    /// resolve the correct module location (see <see cref="Resolve"/>). Modules
    /// must be registered using <see cref="Jint.Engine.ModuleOperations"/> (e.g.
    /// by using <see cref="Engine.ModuleOperations.Add(string,string)"/>)
    /// </summary>
    private sealed class LocationResolveOnlyModuleLoader : ModuleLoader
    {
        public delegate string ResolveHandler(string referencingModuleLocation, ModuleRequest moduleRequest);

        private readonly ResolveHandler _resolveHandler;

        public LocationResolveOnlyModuleLoader(ResolveHandler resolveHandler)
        {
            _resolveHandler = resolveHandler ?? throw new ArgumentNullException(nameof(resolveHandler));
        }

        public override ResolvedSpecifier Resolve(string referencingModuleLocation, ModuleRequest moduleRequest)
        {
            return new ResolvedSpecifier(
                moduleRequest,
                Key: _resolveHandler(referencingModuleLocation, moduleRequest),
                Uri: null,
                SpecifierType.RelativeOrAbsolute
            );
        }
        protected override string LoadModuleContents(Engine engine, ResolvedSpecifier resolved)
            => throw new InvalidOperationException();
    }

    [Test]
    public void EngineShouldTransmitSourceModuleForModuleLoader()
    {
        var engine = new Engine(o => o.UseModules(new ModuleLoaderForEngineShouldTransmitSourceModuleForModuleLoaderTest()));

        var logs = new List<string>();
        engine.SetValue("log", logs.Add);

        engine.Modules.Import($"code/lib/module.js");

        logs.Should().SatisfyRespectively(
            s => s.Should().Be("code/execute.js"),
            s => s.Should().Be("code/lib/module.js"));
    }
    public class ModuleLoaderForEngineShouldTransmitSourceModuleForModuleLoaderTest : ModuleLoader
    {
        public override ResolvedSpecifier Resolve(string referencingModuleLocation, ModuleRequest moduleRequest)
        {
            var moduleSpec = moduleRequest.Specifier;

            // to resolve this statement requires information about source module
            if (moduleSpec == "../execute.js")
            {
                (!string.IsNullOrEmpty(referencingModuleLocation)).Should().BeTrue("module loader cannot resolve referensing module - has no referencing module location");
                moduleSpec = $"code/execute.js";
            }

            return new ResolvedSpecifier(
                moduleRequest,
                moduleSpec,
                Uri: null,
                SpecifierType.RelativeOrAbsolute
            );
        }
        protected override string LoadModuleContents(Engine engine, ResolvedSpecifier resolved)
        {
            if (resolved.Key == $"code/lib/module.js")
                return $"import * as m from '../execute.js'; log('code/lib/module.js')";
            if (resolved.Key == $"code/execute.js")
            {
                return $"log('code/execute.js')";
            }

            throw new NotImplementedException(); // no need in this test
        }
    }

    [TestCase(false)]
    [TestCase(true)]
    public void CanStaticallyImportJsonModule(bool importViaLoader)
    {
        const string JsonModuleSpecifier = "./test.json";
        const string JsonModuleContent =
            """
            { "message": "hello" }
            """;

        const string MainModuleSpecifier = "./main.js";
        const string MainModuleCode =
            $$"""
            import json from "{{JsonModuleSpecifier}}" with { type: "json" };
            export const msg = json.message;
            """;

        var loaderModules = new Dictionary<string, Func<Engine, ResolvedSpecifier, ModuleRecord>>();
        var engine = new Engine(o => o.UseModules(new TestModuleLoader(loaderModules)));

        loaderModules.Add(JsonModuleSpecifier, (engine, resolved) => ModuleFactory.BuildJsonModule(engine, resolved, JsonModuleContent));
        if (importViaLoader)
        {
            loaderModules.Add(MainModuleSpecifier, (engine, resolved) => ModuleFactory.BuildSourceTextModule(engine, resolved, MainModuleCode));
        }
        else
        {
            engine.Modules.Add(MainModuleSpecifier, MainModuleCode);
        }

        var mainModule = engine.Modules.Import(MainModuleSpecifier);

        mainModule.Get("msg").AsString().Should().Be("hello");
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task CanDynamicallyImportJsonModule(bool importViaLoader)
    {
        const string JsonModuleSpecifier = "./test.json";
        const string JsonModuleContent =
            """
            { "message": "hello" }
            """;

        const string MainModuleSpecifier = "./main.js";
        const string MainModuleCode =
            $$"""
            const json = await import("{{JsonModuleSpecifier}}", { with: { type: "json" } });
            callback(json.default.message);
            """;

        var completionTcs = new TaskCompletionSource<JsValue>(TaskCreationOptions.RunContinuationsAsynchronously);

        var loaderModules = new Dictionary<string, Func<Engine, ResolvedSpecifier, ModuleRecord>>();
        var engine = new Engine(o => o.UseModules(new TestModuleLoader(loaderModules)))
            .SetValue("callback", new Action<JsValue>(value => completionTcs.SetResult(value)));

        loaderModules.Add(JsonModuleSpecifier, (engine, resolved) => ModuleFactory.BuildJsonModule(engine, resolved, JsonModuleContent));
        if (importViaLoader)
        {
            loaderModules.Add(MainModuleSpecifier, (engine, resolved) => ModuleFactory.BuildSourceTextModule(engine, resolved, MainModuleCode));
        }
        else
        {
            engine.Modules.Add(MainModuleSpecifier, MainModuleCode);
        }

        var mainModule = engine.Modules.Import(MainModuleSpecifier);

        (await completionTcs.Task).AsString().Should().Be("hello");
    }

    [TestCase(false)]
    [TestCase(true)]
    public void CanStaticallyImportTextModule(bool importViaLoader)
    {
        const string TextModuleSpecifier = "./hello.txt";
        const string TextModuleContent = "hello world";

        const string MainModuleSpecifier = "./main.js";
        const string MainModuleCode =
            $$"""
            import txt from "{{TextModuleSpecifier}}" with { type: "text" };
            export const msg = txt;
            """;

        var loaderModules = new Dictionary<string, Func<Engine, ResolvedSpecifier, ModuleRecord>>();
        var engine = new Engine(o => o.UseModules(new TestModuleLoader(loaderModules)));

        loaderModules.Add(TextModuleSpecifier, (engine, resolved) => ModuleFactory.BuildTextModule(engine, resolved, TextModuleContent));
        if (importViaLoader)
        {
            loaderModules.Add(MainModuleSpecifier, (engine, resolved) => ModuleFactory.BuildSourceTextModule(engine, resolved, MainModuleCode));
        }
        else
        {
            engine.Modules.Add(MainModuleSpecifier, MainModuleCode);
        }

        var mainModule = engine.Modules.Import(MainModuleSpecifier);

        mainModule.Get("msg").AsString().Should().Be(TextModuleContent);
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task CanDynamicallyImportTextModule(bool importViaLoader)
    {
        const string TextModuleSpecifier = "./hello.txt";
        const string TextModuleContent = "hello world";

        const string MainModuleSpecifier = "./main.js";
        const string MainModuleCode =
            $$"""
            const txt = await import("{{TextModuleSpecifier}}", { with: { type: "text" } });
            callback(txt.default);
            """;

        var completionTcs = new TaskCompletionSource<JsValue>(TaskCreationOptions.RunContinuationsAsynchronously);

        var loaderModules = new Dictionary<string, Func<Engine, ResolvedSpecifier, ModuleRecord>>();
        var engine = new Engine(o => o.UseModules(new TestModuleLoader(loaderModules)))
            .SetValue("callback", new Action<JsValue>(value => completionTcs.SetResult(value)));

        loaderModules.Add(TextModuleSpecifier, (engine, resolved) => ModuleFactory.BuildTextModule(engine, resolved, TextModuleContent));
        if (importViaLoader)
        {
            loaderModules.Add(MainModuleSpecifier, (engine, resolved) => ModuleFactory.BuildSourceTextModule(engine, resolved, MainModuleCode));
        }
        else
        {
            engine.Modules.Add(MainModuleSpecifier, MainModuleCode);
        }

        var mainModule = engine.Modules.Import(MainModuleSpecifier);

        (await completionTcs.Task).AsString().Should().Be(TextModuleContent);
    }

    private sealed class TestModuleLoader : IModuleLoader
    {
        private readonly Dictionary<string, Func<Engine, ResolvedSpecifier, ModuleRecord>> _moduleFactories;

        public TestModuleLoader(Dictionary<string, Func<Engine, ResolvedSpecifier, ModuleRecord>> moduleFactories)
        {
            _moduleFactories = moduleFactories;
        }

        ResolvedSpecifier IModuleLoader.Resolve(string referencingModuleLocation, ModuleRequest moduleRequest)
        {
            return new ResolvedSpecifier(moduleRequest, moduleRequest.Specifier, Uri: null, SpecifierType.RelativeOrAbsolute);
        }

        ModuleRecord IModuleLoader.LoadModule(Engine engine, ResolvedSpecifier resolved)
        {
            if (_moduleFactories.TryGetValue(resolved.ModuleRequest.Specifier, out var moduleFactory))
            {
                return moduleFactory(engine, resolved);
            }

            throw new ArgumentException(null, nameof(resolved));
        }
    }

    [Test]
    public void ModuleLoadingErrorsShouldBeReportedBeforeLinkingErrors()
    {
        // Module that imports a valid module (which has a linking error) and an unresolvable module.
        // The unresolvable module loading error should be reported before the linking error.
        var loaderModules = new Dictionary<string, Func<Engine, ResolvedSpecifier, ModuleRecord>>
        {
            ["main"] = (e, r) => ModuleFactory.BuildSourceTextModule(e, r, "import './has-linking-error'; import './does-not-exist';"),
            ["./has-linking-error"] = (e, r) => ModuleFactory.BuildSourceTextModule(e, r, "import { nonExistent } from './has-linking-error';"),
            // './does-not-exist' is NOT in the loader → will throw during loading
        };
        var engine = new Engine(o => o.UseModules(new TestModuleLoader(loaderModules)));

        var ex = Invoking(() => engine.Modules.Import("main")).Should().Throw<Exception>().Which;
        // Should fail with a module loading error for './does-not-exist',
        // not with a SyntaxError/linking error from 'has-linking-error'
        ex.Message.Should().NotContain("Ambiguous");
    }

    [Test]
    public void ModuleNamespaceToStringShouldNotTriggerSideEffects()
    {
        // Accessing ToString() on a module namespace in C# error messages should not
        // trigger JavaScript type conversion which calls Get("toString") on the namespace.
        _engine.Modules.Add("counter", @"
            globalThis.toStringCalls = (globalThis.toStringCalls || 0) + 1;
            export const value = 42;
        ");

        var ns = _engine.Modules.Import("counter");
        var initialCalls = _engine.Evaluate("globalThis.toStringCalls").AsInteger();

        // C# ToString() should not trigger JS evaluation side effects
        var str = ns.ToString();
        str.Should().Be("[object Module]");

        var callsAfter = _engine.Evaluate("globalThis.toStringCalls").AsInteger();
        callsAfter.Should().Be(initialCalls);
    }

    [Test]
    public void ImportDeferShouldNotEvaluateModuleUntilPropertyAccessed()
    {
        _engine.Modules.Add("setup", "globalThis.log = [];");
        _engine.Modules.Add("dep", "globalThis.log.push('dep'); export const value = 42;");
        _engine.Modules.Add("main", @"
            import 'setup';
            import defer * as ns from 'dep';
            globalThis.phase1 = globalThis.log.length;
            globalThis.accessed = ns.value;
            globalThis.phase2 = globalThis.log.length;
        ");

        _engine.Modules.Import("main");

        _engine.Evaluate("globalThis.phase1").AsInteger().Should().Be(0);
        _engine.Evaluate("globalThis.accessed").AsInteger().Should().Be(42);
        _engine.Evaluate("globalThis.phase2").AsInteger().Should().Be(1);
        _engine.Evaluate("globalThis.log.length").AsInteger().Should().Be(1);
        _engine.Evaluate("globalThis.log[0]").AsString().Should().Be("dep");
    }

    [Test]
    public void ImportDeferNamespaceHasDeferredModuleToStringTag()
    {
        _engine.Modules.Add("dep", "export const x = 1;");
        _engine.Modules.Add("main", @"
            import defer * as ns from 'dep';
            globalThis.tag = ns[Symbol.toStringTag];
        ");

        _engine.Modules.Import("main");

        _engine.Evaluate("globalThis.tag").AsString().Should().Be("Deferred Module");
    }

    [Test]
    public void ImportDeferNamespaceThenAccessDoesNotTriggerEvaluation()
    {
        // Per spec, "then" on a deferred namespace is treated as a symbol-like key
        // to prevent the namespace from being detected as a thenable.
        _engine.Modules.Add("setup", "globalThis.evaluated = false;");
        _engine.Modules.Add("dep", "globalThis.evaluated = true; export const then = 'not-a-function';");
        _engine.Modules.Add("main", @"
            import 'setup';
            import defer * as ns from 'dep';
            globalThis.afterDefer = globalThis.evaluated;
            globalThis.thenValue = ns.then;
            globalThis.afterThenAccess = globalThis.evaluated;
        ");

        _engine.Modules.Import("main");

        _engine.Evaluate("globalThis.afterDefer").AsBoolean().Should().BeFalse();
        _engine.Evaluate("globalThis.thenValue").IsUndefined().Should().BeTrue();
        _engine.Evaluate("globalThis.afterThenAccess").AsBoolean().Should().BeFalse();
    }

    [Test]
    public void ImportDeferReExportedNamespaceKeepsDeferredIdentity()
    {
        // A deferred namespace re-exported via `export { ns }` should keep its deferred-ness,
        // not be resolved through the indirect-namespace (`*namespace*`) path which would
        // produce a fresh non-deferred namespace.
        _engine.Modules.Add("setup", "globalThis.leafEvaluated = false;");
        _engine.Modules.Add("leaf", "globalThis.leafEvaluated = true; export const x = 'leaf';");
        _engine.Modules.Add("middle", @"
            import defer * as leafNs from 'leaf';
            export { leafNs };
        ");
        _engine.Modules.Add("main", @"
            import 'setup';
            import * as m from 'middle';
            globalThis.tag = m.leafNs[Symbol.toStringTag];
            globalThis.beforeAccess = globalThis.leafEvaluated;
            globalThis.x = m.leafNs.x;
            globalThis.afterAccess = globalThis.leafEvaluated;
        ");

        _engine.Modules.Import("main");

        _engine.Evaluate("globalThis.tag").AsString().Should().Be("Deferred Module");
        _engine.Evaluate("globalThis.beforeAccess").AsBoolean().Should().BeFalse();
        _engine.Evaluate("globalThis.x").AsString().Should().Be("leaf");
        _engine.Evaluate("globalThis.afterAccess").AsBoolean().Should().BeTrue();
    }

    [Test]
    public void ImportSourceDynamicShouldRejectPromise()
    {
        _engine.Modules.Add("dep", "export const x = 1;");
        _engine.Modules.Add("main", @"
            globalThis.rejected = false;
            globalThis.errorName = null;
            import.source('dep').then(
                () => { globalThis.resolved = true; },
                (e) => { globalThis.rejected = true; globalThis.errorName = e.constructor.name; }
            );
        ");

        _engine.Modules.Import("main");

        _engine.Evaluate("globalThis.rejected").AsBoolean().Should().BeTrue();
        // A SourceTextModuleRecord's [[ModuleSource]] is empty, and step 3.b of
        // https://tc39.es/proposal-source-phase-imports/#sec-ContinueDynamicImport rejects with
        // "a newly created SyntaxError object" for exactly that case.
        _engine.Evaluate("globalThis.errorName").AsString().Should().Be("SyntaxError");
    }

    [Test]
    public void ImportSourceStaticShouldCauseLinkingError()
    {
        _engine.Modules.Add("dep", "export const x = 1;");
        _engine.Modules.Add("main", "import source x from 'dep';");

        var ex = Invoking(() => _engine.Modules.Import("main")).Should().ThrowExactly<JavaScriptException>().Which;
        // Step 7.c.ii of
        // https://tc39.es/proposal-source-phase-imports/#sec-source-text-module-record-initialize-environment:
        // "If moduleSourceObject is empty, throw a SyntaxError exception."
        ex.Error.Get("name").AsString().Should().Be("SyntaxError");
    }

    [Test]
    public void ShouldRethrowWhenImportingAModuleThatAlreadyFailed()
    {
        // https://tc39.es/ecma262/#sec-moduleevaluation - a module whose evaluation threw stays
        // EVALUATED with a recorded [[EvaluationError]], and Evaluate() replays it forever after.
        // The host-facing Import must not hand back a namespace whose bindings were never
        // initialized. Mirrors test262 language/expressions/dynamic-import/import-errored-module.js.
        _engine.Modules.Add("my-module", "throw new Error('boom');");

        Invoking(() => _engine.Modules.Import("my-module")).Should().ThrowExactly<JavaScriptException>()
            .Which.Message.Should().Be("boom");

        Invoking(() => _engine.Modules.Import("my-module")).Should().ThrowExactly<JavaScriptException>()
            .Which.Message.Should().Be("boom");
    }

    [Test]
    public void ShouldRethrowWhenAnotherEntryPointImportsAModuleThatAlreadyThrew()
    {
        // https://tc39.es/ecma262/#sec-innermoduleevaluation step 13.a is `Perform ?
        // module.ExecuteModule()`: an abrupt execution returns at once, so the throwing module
        // stays on the stack and Evaluate() step 9.a.iii records the error on it. If it were
        // popped and marked EVALUATED with an empty [[EvaluationError]] instead, a second entry
        // point importing it would evaluate happily against uninitialized bindings.
        _engine.Modules.Add("throws", "export const value = 1; throw new Error('boom');");
        _engine.Modules.Add("first", "import 'throws';");
        _engine.Modules.Add("second", "import { value } from 'throws'; globalThis.seen = value;");

        Invoking(() => _engine.Modules.Import("first")).Should().ThrowExactly<JavaScriptException>()
            .Which.Message.Should().Be("boom");

        Invoking(() => _engine.Modules.Import("second")).Should().ThrowExactly<JavaScriptException>()
            .Which.Message.Should().Be("boom");
    }

    [Test]
    public void ShouldReplayTheEvaluationErrorWhenReevaluatingAModuleWithoutACycleRoot()
    {
        // https://tc39.es/ecma262/#sec-moduleevaluation step 3: the redirect to [[CycleRoot]] is
        // guarded by "If module.[[CycleRoot]] is not empty". A module marked EVALUATED by step
        // 9.a - because a dependency threw - never reached the InnerModuleEvaluation pop loop that
        // assigns [[CycleRoot]], so it keeps an empty one and stays the subject of the evaluation.
        _engine.Modules.Add("throws", "throw new Error('boom');");
        _engine.Modules.Add("main", "import 'throws';");

        Invoking(() => _engine.Modules.Import("main")).Should().ThrowExactly<JavaScriptException>()
            .Which.Message.Should().Be("boom");

        _engine.Evaluate("globalThis.outcome = null; import('main').then(() => { globalThis.outcome = 'resolved'; }, e => { globalThis.outcome = e.message; });");
        _engine.Tasks.ProcessTasks();

        _engine.Evaluate("globalThis.outcome").AsString().Should().Be("boom");
    }

    [Test]
    public void ShouldRecordTheEvaluationErrorOnEveryMemberOfAFailedCycle()
    {
        // https://tc39.es/ecma262/#sec-innermoduleevaluation ends with "Return index"; Jint used to
        // return the execution completion instead, so the DFS counter collapsed to 0 (ToInt32 of
        // undefined) after the first synchronous dependency. Every later sibling then saw
        // moduleIndex == [[DFSAncestorIndex]] and popped itself out of the strongly connected
        // component, becoming its own [[CycleRoot]] and going EVALUATED before the real root ran.
        // 'member' is genuinely part of the cycle {root, member} and must therefore be marked
        // EVALUATED *with* root's [[EvaluationError]] by Evaluate() step 9.a.
        _engine.Modules.Add("leaf", "export const v = 1;");
        _engine.Modules.Add("member", "import 'root'; export const w = 2;");
        _engine.Modules.Add("root", "import 'leaf'; import 'member'; throw new Error('root-boom');");
        _engine.Modules.Add("other", "import { w } from 'member'; globalThis.seen = w;");

        Invoking(() => _engine.Modules.Import("root")).Should().ThrowExactly<JavaScriptException>()
            .Which.Message.Should().Be("root-boom");

        Invoking(() => _engine.Modules.Import("other")).Should().ThrowExactly<JavaScriptException>()
            .Which.Message.Should().Be("root-boom");
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-moduleevaluation, step 3: the promise of a member of a cycle is the one of its
    /// [[CycleRoot]], and https://tc39.es/ecma262/#sec-ContinueDynamicImport rejects with the reason of that promise. The
    /// root fails with its other dependency here, before the member fails with an error of its own.
    /// </summary>
    [TestCase("import('member')")]
    [TestCase("import.defer('member')")]
    public void AnImportOfACycleMemberFailsWithTheErrorOfTheCycleRoot(string import)
    {
        _engine.Modules.Add("dependency", "await 0; throw new Error('of dependency');");
        _engine.Modules.Add("root", "import 'dependency'; import 'member';");
        _engine.Modules.Add("member", "import 'root'; await 0; throw new Error('of member');");
        _engine.Execute($$"""
            var log = [];
            var note = name => e => { log.push(`${name}: ${e.message}`); };
            import('root').catch(note('root'));
            {{import}}.catch(note('member'));
            """);

        _engine.Execute("import('member').catch(note('member later'));");

        _engine.Evaluate("log.join()").AsString().Should().Be("root: of dependency,member: of dependency,member later: of dependency");
    }

    [Test]
    public void ShouldNotExecuteAnAsyncParentThatAlreadyFailed()
    {
        // https://tc39.es/ecma262/#sec-async-module-execution-fulfilled step 12.a: a module of
        // sortedExecList whose [[Status]] is already EVALUATED must be skipped (its
        // [[EvaluationError]] is not empty). Here 'mid' throws when the exec list is drained, and
        // AsyncModuleExecutionRejected propagates that to its async parent 'top' - which appears
        // later in the very same list. Executing 'top' anyway would run a module body the spec
        // never runs.
        var log = new List<string>();
        _engine.SetValue("log", log.Add);
        _engine.Modules.Add("async-dep", "await 0; export const x = 1;");
        _engine.Modules.Add("mid", "import 'async-dep'; log('mid'); throw new Error('mid-boom');");
        _engine.Modules.Add("top", "import 'mid'; log('top');");

        Invoking(() => _engine.Modules.Import("top")).Should().ThrowExactly<JavaScriptException>()
            .Which.Message.Should().Be("mid-boom");

        log.Should().Equal("mid");
    }

    [Test]
    public void ShouldNotBindALexicalDeclarationFromANestedBlockAtModuleLevel()
    {
        // A block's `let` is not a module item, so binding it at module level would leave the `var` of the same name uninitialized.
        // The value is read from inside the block as well, because the post-block value alone cannot tell the fixed behaviour
        // apart from the equally wrong one where the block's initializer lands on the module-level `var`.
        _engine.Modules.Add("my-module", "let inner; { let a = 1; inner = a; } var a = 2; export const value = a; export { inner };");
        var ns = _engine.Modules.Import("my-module");

        ns.Get("inner").AsInteger().Should().Be(1);
        ns.Get("value").AsInteger().Should().Be(2);
    }

    [Test]
    public void ShouldGiveANestedBlockItsOwnBindingAtModuleLevel()
    {
        // The sibling test above pins that a module-level `var` is not left in the temporal dead zone, but neither of
        // its observations separates the fix from the equally wrong outcome where the block's `let a = 1` initializes
        // the module-level binding: `inner` reads 1 and the later `var a = 2` leaves 2 behind under both. Ordering the
        // `var` first is what separates them, because the outer binding then already holds a different value while the
        // block runs - 2 when the block has a binding of its own, 1 when it does not.
        _engine.Modules.Add("my-module", "var a = 2; { let a = 1; } export const value = a;");
        var ns = _engine.Modules.Import("my-module");

        ns.Get("value").AsInteger().Should().Be(2);
    }

    [Test]
    public void ShouldNotBindAForHeadDeclarationAtModuleLevel()
    {
        // The `let` of a for head is scoped to the loop, so nothing it binds reaches module scope, and a module-level
        // `var` of the same name stays writable. Each head shape is a separate branch of the walk, and the two a
        // bundler actually emits are `for` and `for-of`.
        _engine.Modules.Add("for-in", "for (let key in { x: 1 }) {} export const value = typeof key;");
        _engine.Modules.Add("for", "for (let i = 0; i < 1; i++) {} var i = 5; export const value = i;");
        _engine.Modules.Add("for-of", "for (const o of [1]) {} var o = 6; export const value = o;");

        _engine.Modules.Import("for-in").Get("value").AsString().Should().Be("undefined");
        _engine.Modules.Import("for").Get("value").AsInteger().Should().Be(5);
        _engine.Modules.Import("for-of").Get("value").AsInteger().Should().Be(6);
    }

    [Test]
    public void ShouldNotBindAClassDeclaredInABlockAtModuleLevel()
    {
        // A class declaration is a separate branch of the walk from a variable declaration, so it needs both facts: the
        // name is invisible outside its block, and it does not leave a module-level `var` of the same name uninitialized.
        _engine.Modules.Add("invisible", "{ class C {} } export const value = typeof C;");
        _engine.Modules.Add("clobbered", "{ class C {} } var C = 1; export const value = C;");

        _engine.Modules.Import("invisible").Get("value").AsString().Should().Be("undefined");
        _engine.Modules.Import("clobbered").Get("value").AsInteger().Should().Be(1);
    }

    [Test]
    public void ShouldBindExportedLexicalDeclarationsAtModuleLevel()
    {
        // The counterpart: an exported declaration sits inside the export declaration and is a module item.
        _engine.Modules.Add("my-module", "export const c = 1; export let l = 2; export class K {} export default class D {}");
        var ns = _engine.Modules.Import("my-module");

        ns.Get("c").AsInteger().Should().Be(1);
        ns.Get("l").AsInteger().Should().Be(2);
        ns.Get("K").IsCallable().Should().BeTrue();
        ns.Get("default").IsCallable().Should().BeTrue();
    }

    [Test]
    public void ShouldBindADefaultExportedClassAtModuleLevel()
    {
        // `export default class D {}` binds `D` at module level like any other module item, so `D` is in scope - and in
        // its temporal dead zone - for the module items above it. The namespace's `default` is supplied by the export
        // machinery either way, so only an early read of the name itself pins this arm of the whitelist.
        _engine.Modules.Add("my-module", "export const value = typeof D; export default class D {}");

        Invoking(() => _engine.Modules.Import("my-module")).Should().ThrowExactly<JavaScriptException>()
            .Which.Message.Should().Be("Cannot access 'D' before initialization");
    }

    [Test]
    public void ShouldStillApplyTheTemporalDeadZoneToModuleLevelDeclarations()
    {
        // A module-level `const` is bound uninitialized until its declaration runs, so reading it early throws even through typeof.
        _engine.Modules.Add("my-module", "typeof x; const x = 1;");

        Invoking(() => _engine.Modules.Import("my-module")).Should().ThrowExactly<JavaScriptException>()
            .Which.Message.Should().Be("Cannot access 'x' before initialization");
    }

    /// <summary>
    /// A ModuleExportName has been an arbitrary StringLiteral since ES2022
    /// (https://tc39.es/ecma262/#prod-ModuleExportName), so "*" is an ordinary export name and must
    /// not be confused with the namespace-object marker of `import * as ns`.
    /// </summary>
    [Test]
    public void ShouldImportAndExportArbitraryStringNames()
    {
        _engine.Modules.Add("provider", """
            const x = 'ok';
            const y = 'dashed';
            export { x as "*", y as "a-b c" };
            """);
        _engine.Modules.Add("consumer", """
            import { "*" as star, "a-b c" as dashed } from 'provider';
            export const result = star + '|' + dashed;
            """);

        var ns = _engine.Modules.Import("consumer");

        ns.Get("result").AsString().Should().Be("ok|dashed");
    }

    [Test]
    public void ShouldExposeAStringExportNameOnTheNamespaceObject()
    {
        _engine.Modules.Add("provider", "const x = 'ok'; export { x as \"*\" };");

        var ns = _engine.Modules.Import("provider");

        ns.Get("*").AsString().Should().Be("ok");
    }

    [Test]
    public void ShouldReExportAStringNamedBindingByName()
    {
        _engine.Modules.Add("provider", "const x = 'ok'; export { x as \"*\" };");
        _engine.Modules.Add("middle", "export { \"*\" as star } from 'provider';");
        _engine.Modules.Add("consumer", "import { star } from 'middle'; export const result = star;");

        var ns = _engine.Modules.Import("consumer");

        ns.Get("result").AsString().Should().Be("ok");
    }

    [Test]
    public void ShouldReExportAnImportedStringNamedBinding()
    {
        _engine.Modules.Add("provider", "const x = 'ok'; export { x as \"*\" };");
        _engine.Modules.Add("middle", "import { \"*\" as star } from 'provider'; export { star };");
        _engine.Modules.Add("consumer", "import { star } from 'middle'; export const result = star;");

        var ns = _engine.Modules.Import("consumer");

        ns.Get("result").AsString().Should().Be("ok");
    }

    [Test]
    public void ShouldStillTreatStarSyntaxAsTheNamespaceObject()
    {
        // The negative control for the three above: the marker cases must keep resolving to a namespace.
        _engine.Modules.Add("provider", "export const value = 'ok';");
        _engine.Modules.Add("consumer", """
            import * as direct from 'provider';
            import { value } from 'provider';
            export { direct };
            export const reexported = value;
            """);
        _engine.Modules.Add("starred", "export * as ns from 'provider';");
        _engine.Modules.Add("all", "export * from 'provider';");

        var ns = _engine.Modules.Import("consumer");
        ns.Get("direct").Get("value").AsString().Should().Be("ok");
        ns.Get("reexported").AsString().Should().Be("ok");

        _engine.Modules.Import("starred").Get("ns").Get("value").AsString().Should().Be("ok");
        _engine.Modules.Import("all").Get("value").AsString().Should().Be("ok");
    }
}
