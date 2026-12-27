using BenchmarkDotNet.Attributes;
using Jint.Native;

namespace Jint.Benchmark;

/// <summary>
/// Reads of a <c>Storage</c> object (https://html.spec.whatwg.org/multipage/webstorage.html#the-storage-interface) over
/// the in-memory store of the engine: <c>localStorage.getItem('token')</c> and <c>localStorage.token</c>.
///
/// <para>The stored keys are own properties that the engine does not store, so each read asks the object for the name
/// before it answers from a prototype (sebastienros/jint#5166). <see cref="GetItem"/> asks for the name of the method, which
/// no store has to be read for, and then calls it. <see cref="NamedProperty"/> asks for a stored key.
/// <see cref="MapGet"/> is the control: the same loop over a <c>Map</c>, which this code cannot reach.</para>
///
/// <para><b>Engine isolation.</b> One engine per row, carrying <see cref="WebApiFeatures.Storage"/> alone and warmed with
/// that row's own script: see <see cref="WebApiBenchmarkSupport"/>.</para>
/// </summary>
[MemoryDiagnoser]
[HideColumns("Error", "Gen0", "Gen1", "Gen2")]
[BenchmarkCategory(WebApiBenchmarkSupport.Category)]
public class WebApiStorageBenchmark
{
    private IsolatedScript _getItem;
    private IsolatedScript _namedProperty;
    private IsolatedScript _mapGet;

    [GlobalSetup]
    public void Setup()
    {
        _getItem = Row("localStorage.setItem('token', 'abc');", "localStorage.getItem('token')");
        _namedProperty = Row("localStorage.setItem('token', 'abc');", "localStorage.token");
        _mapGet = Row("var map = new Map([['token', 'abc']]);", "map.get('token')");
    }

    private static IsolatedScript Row(string store, string read) => WebApiBenchmarkSupport.DeterministicRow(
        WebApiFeatures.Storage,
        $$"""
        {{store}}
        function readAll() {
            var n = 0;
            for (var i = 0; i < 10000; i++) { n += {{read}}.length; }
            return n;
        }
        """,
        "readAll()");

    [Benchmark]
    public JsValue GetItem() => _getItem.Run();

    [Benchmark]
    public JsValue NamedProperty() => _namedProperty.Run();

    [Benchmark(Baseline = true)]
    public JsValue MapGet() => _mapGet.Run();
}
