using BenchmarkDotNet.Attributes;
using Jint.Native;

namespace Jint.Benchmark;

/// <summary>
/// Isolates access to the top-level <c>let</c> and <c>const</c> of a module, from the module's own top level
/// and from an exported function that the host calls: 50,000 iterations each, with one write and two reads of
/// a <c>let</c> and two reads of a <c>const</c> per iteration.
/// <see cref="ModuleLocalLoop"/> is the control row: the same loop over the locals of a function.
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

    private Prepared<Module> _moduleTopLevelLoop;
    private Prepared<Module> _moduleLocalLoop;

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
    }

    private static JsValue ImportAndRun(Prepared<Module> module)
    {
        var engine = new Engine();
        engine.Modules.Add(Specifier, builder => builder.AddModule(module));
        return engine.Invoke(engine.Modules.Import(Specifier).Get("run"));
    }

    [Benchmark]
    public JsValue ModuleTopLevelLoop() => ImportAndRun(_moduleTopLevelLoop);

    [Benchmark]
    public JsValue ModuleLocalLoop() => ImportAndRun(_moduleLocalLoop);
}
