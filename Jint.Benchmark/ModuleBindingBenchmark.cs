using BenchmarkDotNet.Attributes;
using Jint.Native;

namespace Jint.Benchmark;

/// <summary>
/// Isolates access to the top-level <c>let</c> and <c>const</c> of a module, from the module's own top level
/// and from an exported function that the host calls: 50,000 iterations each, with one write and two reads of
/// a <c>let</c> and two reads of a <c>const</c> per iteration.
/// <see cref="ModuleLocalLoop"/> is the control row: the same loop over the locals of a function.
///
/// <para><see cref="ImportedBindingLoop"/> reads from the other side: an importer reads a <c>const</c> and calls a
/// function of a module that declares 40 names, 50,000 times. Both are among the last names of that module, so a
/// lookup that walks its names shows here. <see cref="NamespaceReadLoop"/> reads the last two of 60 exports through
/// the namespace object, at a place that a lookup reaches last.</para>
///
/// <para>A module evaluates once per engine, so every operation builds its own engine around a module that was
/// prepared once. The loops are long enough that this is a small part of the operation. The class is separate
/// from <see cref="ModuleGraphEmbeddingBenchmark"/>, whose set-up proves and warms a graph of ten modules that
/// these rows do not use.</para>
/// </summary>
[MemoryDiagnoser]
[HideColumns("Error", "Gen0", "Gen1", "Gen2")]
public class ModuleBindingBenchmark
{
    private const string Specifier = "bindings";
    private const string LibrarySpecifier = "library";

    private Prepared<Module> _moduleTopLevelLoop;
    private Prepared<Module> _moduleLocalLoop;
    private Prepared<Module> _library;
    private Prepared<Module> _importedBindingLoop;
    private Prepared<Module> _exports;
    private Prepared<Module> _namespaceReadLoop;

    [GlobalSetup]
    public void Setup()
    {
        _moduleTopLevelLoop = Engine.PrepareModule("""
            const step = 7;
            const mask = 1023;
            let total = 0;
            let last = 0;

            for (let i = 0; i < 50000; i++) {
                last = total;
                total = (total + step) & mask;
            }
            if (total !== 816 || last !== 809) { throw new Error('wrong result: ' + total + ', ' + last); }

            export function run() {
                for (let i = 0; i < 50000; i++) {
                    last = total;
                    total = (total + step) & mask;
                }
                if (total !== 608 || last !== 601) { throw new Error('wrong result: ' + total + ', ' + last); }
                return total;
            }
            """, Specifier);

        _moduleLocalLoop = Engine.PrepareModule("""
            function loop() {
                const step = 7;
                const mask = 1023;
                let total = 0;
                let last = 0;

                for (let i = 0; i < 50000; i++) {
                    last = total;
                    total = (total + step) & mask;
                }
                if (total !== 816 || last !== 809) { throw new Error('wrong result: ' + total + ', ' + last); }
                return total;
            }

            loop();

            export function run() { return loop(); }
            """, Specifier);

        var others = string.Join(", ", Enumerable.Range(0, 38).Select(static i => $"other{i} = {i}"));
        _library = Engine.PrepareModule($$"""
            const {{others}};
            export const step = 7;
            export function add(a, b) { return a + b; }
            """, LibrarySpecifier);

        _importedBindingLoop = Engine.PrepareModule($$"""
            import { step, add } from '{{LibrarySpecifier}}';

            export function run() {
                let total = 0;
                for (let i = 0; i < 50000; i++) {
                    total = add(total, step);
                }
                if (total !== 350000) { throw new Error('wrong result: ' + total); }
                return total;
            }
            """, Specifier);

        var exports = string.Join(", ", Enumerable.Range(0, 60).Select(static i => $"value{i} = {i}"));
        _exports = Engine.PrepareModule($"export const {exports};", LibrarySpecifier);

        _namespaceReadLoop = Engine.PrepareModule($$"""
            import * as ns from '{{LibrarySpecifier}}';

            export function run() {
                let total = 0;
                for (let i = 0; i < 50000; i++) {
                    total += ns.value58 + ns.value59;
                }
                if (total !== 5850000) { throw new Error('wrong result: ' + total); }
                return total;
            }
            """, Specifier);
    }

    private static JsValue ImportAndRun(Prepared<Module> module, Prepared<Module>? library = null)
    {
        var engine = new Engine();
        if (library is { } imported)
        {
            engine.Modules.Add(LibrarySpecifier, builder => builder.AddModule(imported));
        }

        engine.Modules.Add(Specifier, builder => builder.AddModule(module));
        return engine.Invoke(engine.Modules.Import(Specifier).Get("run"));
    }

    [Benchmark]
    public JsValue ModuleTopLevelLoop() => ImportAndRun(_moduleTopLevelLoop);

    [Benchmark]
    public JsValue ModuleLocalLoop() => ImportAndRun(_moduleLocalLoop);

    [Benchmark]
    public JsValue ImportedBindingLoop() => ImportAndRun(_importedBindingLoop, _library);

    [Benchmark]
    public JsValue NamespaceReadLoop() => ImportAndRun(_namespaceReadLoop, _exports);
}
