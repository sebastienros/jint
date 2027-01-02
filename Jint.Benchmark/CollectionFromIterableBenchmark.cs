using BenchmarkDotNet.Attributes;
using Jint.Native;

namespace Jint.Benchmark;

/// <summary>
/// A collection made from an iterable. <see cref="MapSubclass"/> overrides <c>set</c>, so that each entry is a call of
/// script, and <see cref="WeakMap"/> spends its time in the weak table: both are controls.
/// </summary>
[MemoryDiagnoser]
public class CollectionFromIterableBenchmark
{
    private const int OperationsPerInvoke = 1000;

    private const string SetupScript = """
        var entries = [], weakEntries = [], numbers = [];
        for (var i = 0; i < 10; i++) { entries.push(['k' + i, i]); weakEntries.push([{}, i]); }
        for (var i = 0; i < 100; i++) { numbers.push(i); }
        var map = new Map(entries);
        class Sub extends Map { set(k, v) { return super.set(k, v); } }
        """;

    private IsolatedScript _map;
    private IsolatedScript _mapOfMap;
    private IsolatedScript _set;
    private IsolatedScript _object;
    private IsolatedScript _mapSubclass;
    private IsolatedScript _weakMap;

    [GlobalSetup(Target = nameof(Map))]
    public void SetupMap() => _map = Loop("new Map(entries)");

    [GlobalSetup(Target = nameof(MapOfMap))]
    public void SetupMapOfMap() => _mapOfMap = Loop("new Map(map)");

    [GlobalSetup(Target = nameof(Set))]
    public void SetupSet() => _set = Loop("new Set(numbers)");

    [GlobalSetup(Target = nameof(ObjectFromEntries))]
    public void SetupObject() => _object = Loop("Object.fromEntries(entries)");

    [GlobalSetup(Target = nameof(MapSubclass))]
    public void SetupMapSubclass() => _mapSubclass = Loop("new Sub(entries)");

    [GlobalSetup(Target = nameof(WeakMap))]
    public void SetupWeakMap() => _weakMap = Loop("new WeakMap(weakEntries)");

    [Benchmark(OperationsPerInvoke = OperationsPerInvoke)]
    public JsValue Map() => _map.Run();

    [Benchmark(OperationsPerInvoke = OperationsPerInvoke)]
    public JsValue MapOfMap() => _mapOfMap.Run();

    [Benchmark(OperationsPerInvoke = OperationsPerInvoke)]
    public JsValue Set() => _set.Run();

    [Benchmark(OperationsPerInvoke = OperationsPerInvoke)]
    public JsValue ObjectFromEntries() => _object.Run();

    [Benchmark(OperationsPerInvoke = OperationsPerInvoke)]
    public JsValue MapSubclass() => _mapSubclass.Run();

    [Benchmark(OperationsPerInvoke = OperationsPerInvoke)]
    public JsValue WeakMap() => _weakMap.Run();

    private static IsolatedScript Loop(string expression)
        => IsolatedScript.Warm(
            Engine.PrepareScript($"for (var n = 0; n < {OperationsPerInvoke}; n++) {{ {expression}; }}"),
            static () =>
            {
                var engine = new Engine();
                engine.Execute(SetupScript);
                return engine;
            });
}
