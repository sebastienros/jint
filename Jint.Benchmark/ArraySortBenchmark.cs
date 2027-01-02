using BenchmarkDotNet.Attributes;

namespace Jint.Benchmark;

[MemoryDiagnoser]
public class ArraySortBenchmark
{
    private const string SetupScript = @"
function makeRandom(n) {
    var a = new Array(n);
    var seed = 0xCAFEBABE;
    for (var i = 0; i < n; i++) {
        seed = (seed * 1664525 + 1013904223) | 0;
        a[i] = (seed >>> 0) % 1000000;
    }
    return a;
}
function makeSorted(n) {
    var a = new Array(n);
    for (var i = 0; i < n; i++) a[i] = i;
    return a;
}
function makeReverse(n) {
    var a = new Array(n);
    for (var i = 0; i < n; i++) a[i] = n - i;
    return a;
}
var random100 = makeRandom(100);
var random1k = makeRandom(1000);
var random10k = makeRandom(10000);
var sorted1k = makeSorted(1000);
var reverse1k = makeReverse(1000);
var products1k = random1k.map(price => ({ price }));
var randomAndInherited1k = products1k.concat(Object.create({ price: 7 }));
var random1kAndString = random1k.concat('7');
";

    private Engine _engine = null!;
    private Prepared<Script> _sortRandom100;
    private Prepared<Script> _sortRandom1k;
    private Prepared<Script> _sortRandom10k;
    private Prepared<Script> _sortAlreadySorted1k;
    private Prepared<Script> _sortReverseSorted1k;
    private Prepared<Script> _sortWithComparer1k;
    private Prepared<Script> _sortWithComparerDescending1k;
    private Prepared<Script> _sortWithComparerAlreadySorted1k;
    private Prepared<Script> _sortWithOtherComparer1k;
    private Prepared<Script> _sortWithComparerAndString1k;
    private Prepared<Script> _sortByProperty1k;
    private Prepared<Script> _sortByOtherProperty1k;
    private Prepared<Script> _sortByPropertyAndInherited1k;

    [GlobalSetup]
    public void Setup()
    {
        _engine = new Engine();
        _engine.Execute(SetupScript);

        // each [Benchmark] performs a fresh copy then sorts it; copy cost is constant across runs
        _sortRandom100 = Engine.PrepareScript("for (var n = 0; n < 200; n++) { random100.slice().sort(); }");
        _sortRandom1k = Engine.PrepareScript("for (var n = 0; n < 50; n++) { random1k.slice().sort(); }");
        _sortRandom10k = Engine.PrepareScript("for (var n = 0; n < 5; n++) { random10k.slice().sort(); }");
        _sortAlreadySorted1k = Engine.PrepareScript("for (var n = 0; n < 50; n++) { sorted1k.slice().sort(); }");
        _sortReverseSorted1k = Engine.PrepareScript("for (var n = 0; n < 50; n++) { reverse1k.slice().sort(); }");
        _sortWithComparer1k = Engine.PrepareScript("for (var n = 0; n < 50; n++) { random1k.slice().sort(function(a,b){return a-b;}); }");
        _sortWithComparerDescending1k = Engine.PrepareScript("for (var n = 0; n < 50; n++) { random1k.slice().sort((a, b) => b - a); }");
        _sortWithComparerAlreadySorted1k = Engine.PrepareScript("for (var n = 0; n < 50; n++) { sorted1k.slice().sort((a, b) => a - b); }");
        _sortWithOtherComparer1k = Engine.PrepareScript("for (var n = 0; n < 50; n++) { random1k.slice().sort((a, b) => a < b ? -1 : 1); }");
        _sortWithComparerAndString1k = Engine.PrepareScript("for (var n = 0; n < 50; n++) { random1kAndString.slice().sort((a, b) => a - b); }");
        _sortByProperty1k = Engine.PrepareScript("for (var n = 0; n < 50; n++) { products1k.slice().sort((a, b) => a.price - b.price); }");
        _sortByOtherProperty1k = Engine.PrepareScript("for (var n = 0; n < 50; n++) { products1k.slice().sort((a, b) => a.price < b.price ? -1 : 1); }");
        _sortByPropertyAndInherited1k = Engine.PrepareScript("for (var n = 0; n < 50; n++) { randomAndInherited1k.slice().sort((a, b) => a.price - b.price); }");
    }

    [Benchmark]
    public void SortRandom_100() => _engine.Execute(_sortRandom100);

    [Benchmark]
    public void SortRandom_1K() => _engine.Execute(_sortRandom1k);

    [Benchmark]
    public void SortRandom_10K() => _engine.Execute(_sortRandom10k);

    [Benchmark]
    public void SortAlreadySorted_1K() => _engine.Execute(_sortAlreadySorted1k);

    [Benchmark]
    public void SortReverseSorted_1K() => _engine.Execute(_sortReverseSorted1k);

    [Benchmark]
    public void SortWithComparer_1K() => _engine.Execute(_sortWithComparer1k);

    [Benchmark]
    public void SortWithComparerDescending_1K() => _engine.Execute(_sortWithComparerDescending1k);

    [Benchmark]
    public void SortWithComparerAlreadySorted_1K() => _engine.Execute(_sortWithComparerAlreadySorted1k);

    /// <summary>A control: this function is called for every comparison.</summary>
    [Benchmark]
    public void SortWithOtherComparer_1K() => _engine.Execute(_sortWithOtherComparer1k);

    /// <summary>A control: one string at the end, so the function is called after all.</summary>
    [Benchmark]
    public void SortWithComparerAndString_1K() => _engine.Execute(_sortWithComparerAndString1k);

    [Benchmark]
    public void SortByProperty_1K() => _engine.Execute(_sortByProperty1k);

    /// <summary>A control: this function is called for every comparison.</summary>
    [Benchmark]
    public void SortByPropertyWithOtherComparer_1K() => _engine.Execute(_sortByOtherProperty1k);

    /// <summary>A control: one object inherits the property, so the function is called after all.</summary>
    [Benchmark]
    public void SortByPropertyAndInherited_1K() => _engine.Execute(_sortByPropertyAndInherited1k);
}
