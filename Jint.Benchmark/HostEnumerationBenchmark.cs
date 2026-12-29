using BenchmarkDotNet.Attributes;
using Jint.Native;

namespace Jint.Benchmark;

/// <summary>
/// Script that iterates a collection of the host: each step calls <c>MoveNext</c> and <c>Current</c> of the host's
/// enumerator, and the end of the loop calls <c>Dispose</c>. <see cref="ForOfListWithExceptionHandler"/> takes the lane of a
/// host that has set <see cref="Options.InteropOptions.ExceptionHandler"/>. <see cref="LeaveListEarly"/> has a loop for each
/// element, so it measures the start and the close. <see cref="ForOfArray"/> is the control: no enumerator of the host.
/// </summary>
[MemoryDiagnoser]
public class HostEnumerationBenchmark
{
    private const int Size = 1_000;
    private const int Repeat = 100;

    private IsolatedScript _forOfList;
    private IsolatedScript _forOfListWithExceptionHandler;
    private IsolatedScript _spreadList;
    private IsolatedScript _leaveListEarly;
    private IsolatedScript _forOfDictionary;
    private IsolatedScript _forOfArray;

    private static Engine CreateEngine(Action<Options> configure)
    {
        var engine = new Engine(configure);
        engine.SetValue("list", Enumerable.Range(0, Size).ToList());
        engine.SetValue("dictionary", Enumerable.Range(0, Size).ToDictionary(static i => "k" + i.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        engine.Execute("var array = [...list];");
        return engine;
    }

    private static IsolatedScript Loop(string body, Action<Options> configure = null)
        => IsolatedScript.Warm(
            $"(function () {{ var s = 0; for (var k = 0; k < {Repeat}; k++) {{ {body} }} return s; }})();",
            () => CreateEngine(configure ?? (static _ => { })));

    [GlobalSetup]
    public void Setup()
    {
        _forOfList = Loop("for (const x of list) { s += x; }");
        _forOfListWithExceptionHandler = Loop("for (const x of list) { s += x; }", static options => options.CatchClrExceptions());
        _spreadList = Loop("s += [...list].length;");
        _leaveListEarly = Loop($"for (var i = 0; i < {Size}; i++) {{ for (const x of list) {{ s += x; break; }} }}");
        _forOfDictionary = Loop("for (const [key, value] of dictionary) { s += value; }");
        _forOfArray = Loop("for (const x of array) { s += x; }");
    }

    [Benchmark]
    public JsValue ForOfList() => _forOfList.Run();

    [Benchmark]
    public JsValue ForOfListWithExceptionHandler() => _forOfListWithExceptionHandler.Run();

    [Benchmark]
    public JsValue SpreadList() => _spreadList.Run();

    [Benchmark]
    public JsValue LeaveListEarly() => _leaveListEarly.Run();

    [Benchmark]
    public JsValue ForOfDictionary() => _forOfDictionary.Run();

    [Benchmark]
    public JsValue ForOfArray() => _forOfArray.Run();
}
