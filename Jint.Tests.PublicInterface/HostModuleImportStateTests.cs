#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jint.Native;
using Jint.Native.Object;
using Jint.Runtime;
using Jint.Runtime.Modules;

namespace Jint.Tests.PublicInterface;

/// <summary>
/// <c>Engine.Modules.Import</c> is the host's spelling of a dynamic <c>import()</c>, and the spec's
/// <see href="https://tc39.es/ecma262/#sec-ContinueDynamicImport">ContinueDynamicImport</see> hands the
/// module record to <c>Evaluate()</c> unconditionally. So every state <c>Evaluate()</c> accepts —
/// <see href="https://tc39.es/ecma262/#sec-moduleevaluation">its step 2</see> lists linked, evaluating-async
/// and evaluated — has to reach it, not just the two an entry-point import happens to produce.
///
/// <para>
/// The two states a host runs into are the ones some <em>other</em> operation left the module in: a
/// <c>import defer</c> elsewhere in the graph leaves it linked-but-unevaluated, and an import still
/// suspended on a top-level <c>await</c> leaves it evaluating-async. Handing back a namespace over either
/// gives the host uninitialised bindings.
/// </para>
/// </summary>
public class HostModuleImportStateTests
{
    private sealed class DictionaryModuleLoader : ModuleLoader
    {
        private readonly Dictionary<string, string> _sources;

        public DictionaryModuleLoader(Dictionary<string, string> sources) => _sources = sources;

        public override ResolvedSpecifier Resolve(string? referencingModuleLocation, ModuleRequest moduleRequest)
            => new(moduleRequest, moduleRequest.Specifier, Uri: null, SpecifierType.Bare);

        protected override string LoadModuleContents(Engine engine, ResolvedSpecifier resolved) => _sources[resolved.Key];
    }

    [Test]
    public void ImportingAModuleADeferredImportLeftLinkedEvaluatesIt()
    {
        var engine = new Engine(options => options.UseModules(new DictionaryModuleLoader(new Dictionary<string, string>
        {
            ["main"] = "import defer * as d from 'dep'; export const touch = () => d.v;",
            ["dep"] = "globalThis.depEvaluations = (globalThis.depEvaluations ?? 0) + 1; export const v = 5;",
        })));

        engine.Modules.Import("main");
        engine.Evaluate("globalThis.depEvaluations ?? 0").AsNumber().Should().Be(0, "a deferred import must not evaluate its target");

        var dep = engine.Modules.Import("dep");

        dep.Get("v").AsNumber().Should().Be(5);
        engine.Evaluate("globalThis.depEvaluations").AsNumber().Should().Be(1, "the import that needs the value is what evaluates it");
    }

    [Test]
    public Task ImportingAModuleStillSuspendedOnTopLevelAwaitWaitsForIt() => DedicatedThread.RunAsync(() =>
    {
        var gate = new TaskCompletionSource<int>();

        var engine = new Engine(options =>
        {
            options.ExperimentalFeatures = ExperimentalFeature.TaskInterop;
            // A wedge ceiling: an import that does not wait fails at once, so no budget can hide that. Thirty seconds
            // was reached by a Windows net472 leg whose thread pool had no worker left to settle the gate.
            options.Constraints.PromiseTimeout = TestBudgets.WedgeCeiling;
            options.UseModules(new DictionaryModuleLoader(new Dictionary<string, string>
            {
                ["m"] = "const x = await gate(); export const v = x;",
            }));
        });
        engine.SetValue("gate", new Func<Task<int>>(() => gate.Task));

        // The host loop StartImport documents: start, then give the engine turns. One turn takes the module
        // through link and into its body, where it suspends on the top-level await.
        var operation = engine.Modules.StartImport("m");
        engine.Tasks.ProcessTasks();
        operation.IsCompleted.Should().BeFalse();

        // Settled a good while later, so that nothing is queued when the blocking import starts and the
        // continuations it runs on the way out cannot finish the module for it. Waiting the top-level await
        // out has to be the import's own doing.
        var release = DedicatedThread.RunAsync(() =>
        {
            Thread.Sleep(300);
            gate.SetResult(7);
        });

        var ns = engine.Modules.Import("m");

        ns.Get("v").AsNumber().Should().Be(7);
        operation.IsCompleted.Should().BeTrue();
        release.GetAwaiter().GetResult();
    });

    /// <summary>
    /// A pooled engine whose modules wait for a promise that outlives a restore. A restore keeps the module registry, and
    /// it ends the evaluation of every module that is suspended then: the reactions that would resume them are gone.
    /// <c>kept.runs</c> records each start of a body.
    /// </summary>
    private static (Engine Engine, GlobalSnapshot Snapshot) ArrangeSuspendableModules(Action<Options>? configure = null)
    {
        var engine = new Engine(options =>
        {
            options.UseModules(new DictionaryModuleLoader(new Dictionary<string, string>
            {
                ["m"] = "kept.runs.push('m'); let half = 1; export const v = await kept.promise + half;",
                ["main"] = "import { v } from 'm'; kept.runs.push('main'); export const w = v + 1;",
                ["cycleA"] = "import { b } from 'cycleB'; kept.runs.push('a'); export const a = await kept.promise; export const sum = () => a + b;",
                ["cycleB"] = "import { a } from 'cycleA'; kept.runs.push('b'); export const b = 10; export const read = () => a;",
                ["defers"] = "import defer * as d from 'main'; kept.runs.push('defers'); export const read = () => d.w;",
            }));
            configure?.Invoke(options);
        });
        engine.Execute("var kept = { runs: [] }; kept.promise = new Promise((resolve, reject) => { kept.settle = resolve; kept.reject = reject; });");
        return (engine, engine.Advanced.CaptureGlobalSnapshot());
    }

    private static string KeptRuns(Engine engine) => engine.Evaluate("kept.runs.join()").AsString();

    private static Task<ObjectInstance> ImportThrough(string entry, Engine engine, string specifier)
    {
        switch (entry)
        {
            case "Import":
                return Task.FromResult(engine.Modules.Import(specifier));
            case "ImportAsync":
                return engine.Modules.ImportAsync(specifier);
            case "StartImport":
                var operation = engine.Modules.StartImport(specifier);
                engine.Tasks.ProcessTasks();
                return Task.FromResult(operation.GetResult());
            default:
                engine.Execute($"import('{specifier}').then(ns => {{ kept.ns = ns; }}, e => {{ kept.ns = e; }})");
                return Task.FromResult((ObjectInstance) engine.Evaluate("kept.ns"));
        }
    }

    [Test]
    public async Task ImportingAModuleARestoreLeftSuspendedRunsItAgain(
        [Values("Import", "ImportAsync", "StartImport", "import()")] string entry,
        [Values("m", "main")] string suspended,
        [Values("m", "main")] string imported)
    {
        var (engine, snapshot) = ArrangeSuspendableModules();
        var abandoned = engine.Modules.StartImport(suspended);
        engine.Tasks.ProcessTasks();
        KeptRuns(engine).Should().Be("m");

        engine.Advanced.RestoreGlobalSnapshot(snapshot);
        engine.Execute("kept.settle(1)");
        KeptRuns(engine).Should().Be("m", "the restore ended the evaluation, so settling what it waited for resumes nothing");

        var ns = await ImportThrough(entry, engine, imported);

        (imported == "m" ? ns.Get("v") : ns.Get("w")).AsNumber().Should().Be(imported == "m" ? 2 : 3);
        KeptRuns(engine).Should().Be(imported == "m" ? "m,m" : "m,m,main", "nothing but the new import runs a module body");
        abandoned.IsFaulted.Should().BeTrue();

        // Finished now, so another cycle finds the modules as any other evaluated ones.
        var runs = KeptRuns(engine);
        engine.Advanced.RestoreGlobalSnapshot(snapshot);
        (await ImportThrough(entry, engine, imported)).Should().BeSameAs(ns);
        KeptRuns(engine).Should().Be(runs);
    }

    /// <summary>
    /// The members of a cycle finish together. One whose own body had run is as unfinished as the root that was
    /// suspended, whichever of the two the next import names.
    /// </summary>
    [Test]
    public void ImportingAMemberOfACycleARestoreLeftSuspendedRunsTheWholeCycleAgain(
        [Values("cycleA", "cycleB")] string suspended,
        [Values("cycleA", "cycleB")] string imported)
    {
        var (engine, snapshot) = ArrangeSuspendableModules();
        engine.Modules.StartImport(suspended);
        engine.Tasks.ProcessTasks();
        KeptRuns(engine).Should().Be(suspended == "cycleA" ? "b,a" : "a");

        engine.Advanced.RestoreGlobalSnapshot(snapshot);
        engine.Execute("kept.settle(1); kept.runs.length = 0;");

        engine.Modules.Import(imported);
        KeptRuns(engine).Should().Be(imported == "cycleA" ? "b,a" : "a,b");

        engine.Modules.Import("cycleA").Get("sum").Call().AsNumber().Should().Be(11);
        engine.Modules.Import("cycleB").Get("read").Call().AsNumber().Should().Be(1);
        KeptRuns(engine).Should().Be(imported == "cycleA" ? "b,a" : "a,b");
    }

    [Test]
    public void ADeferredImportOfAModuleARestoreLeftSuspendedRunsItAgain([Values("m", "defers")] string suspended)
    {
        var (engine, snapshot) = ArrangeSuspendableModules();
        engine.Modules.StartImport(suspended);
        engine.Tasks.ProcessTasks();
        KeptRuns(engine).Should().Be("m");

        engine.Advanced.RestoreGlobalSnapshot(snapshot);
        engine.Execute("kept.settle(1)");

        var ns = engine.Modules.Import("defers");
        KeptRuns(engine).Should().Be("m,m,defers");
        ns.Get("read").Call().AsNumber().Should().Be(3);
        KeptRuns(engine).Should().Be("m,m,defers,main");
    }

    [Test]
    public void AModuleRunAgainKeepsTheValuesTheHostExported()
    {
        var (engine, snapshot) = ArrangeSuspendableModules();
        engine.Modules.Add("built", builder => builder
            .ExportValue("host", 5)
            .AddSource("export const v = await kept.promise;"));
        engine.Modules.StartImport("built");
        engine.Tasks.ProcessTasks();
        engine.Advanced.RestoreGlobalSnapshot(snapshot);
        engine.Execute("kept.settle(1)");

        var ns = engine.Modules.Import("built");

        ns.Get("v").AsNumber().Should().Be(1);
        ns.Get("host").AsNumber().Should().Be(5);
        ns.GetOwnPropertyKeys().Where(static key => key.IsString()).Select(static key => key.AsString()).Should().Equal("host", "v");
    }

    /// <summary>
    /// A limit that stops a body leaves the module in the middle of its evaluation, and an import used to hand back the
    /// namespace as it stood then.
    /// </summary>
    [Test]
    public void ImportingAModuleWhoseBodyALimitStoppedRunsItAgainAfterARestore()
    {
        var (engine, snapshot) = ArrangeSuspendableModules(options => options.LimitStatements(200));
        engine.Modules.Add("stopped", "kept.runs.push('stopped'); while (!kept.done) { } export const v = 1;");
        Invoking(() => engine.Modules.Import("stopped")).Should().Throw<StatementsCountOverflowException>();

        engine.Advanced.RestoreGlobalSnapshot(snapshot);
        engine.Execute("kept.done = true");

        engine.Modules.Import("stopped").Get("v").AsNumber().Should().Be(1);
        KeptRuns(engine).Should().Be("stopped,stopped");
    }

    /// <summary>A memory limit ends the evaluation cycle too, without a restore.</summary>
    [Test]
    public void ImportingAModuleAMemoryLimitLeftSuspendedRunsItAgain()
    {
        var (engine, _) = ArrangeSuspendableModules(options => options.LimitMemory(20_000_000));
        engine.Modules.StartImport("main");
        engine.Tasks.ProcessTasks();

        Invoking(() => engine.Execute("var big = []; for (;;) { big.push(new Array(4096).fill(1)); }")).Should().Throw<MemoryLimitExceededException>();
        engine.Execute("big = null; kept.settle(1)");

        engine.Modules.Import("main").Get("w").AsNumber().Should().Be(3);
        KeptRuns(engine).Should().Be("m,m,main");
    }

    /// <summary>An evaluation that ended by itself is not run again, whether it succeeded or failed.</summary>
    [Test]
    public void AModuleThatFailedBeforeARestoreFailsTheSameWayAfterwards()
    {
        var (engine, snapshot) = ArrangeSuspendableModules();
        engine.Execute("kept.reject('refused')");
        Invoking(() => engine.Modules.Import("main")).Should().Throw<JavaScriptException>();

        engine.Advanced.RestoreGlobalSnapshot(snapshot);

        Invoking(() => engine.Modules.Import("main")).Should().Throw<JavaScriptException>().Which.Error.AsString().Should().Be("refused");
        KeptRuns(engine).Should().Be("m");
    }
}
