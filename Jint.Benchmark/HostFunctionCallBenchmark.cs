using BenchmarkDotNet.Attributes;
using Jint.Native;

namespace Jint.Benchmark;

/// <summary>
/// Reuses one warmed engine and a resolved function per row; construction and parsing are excluded.
/// <see cref="EmptyCall"/> enters through <c>Engine.Call</c> and <see cref="EmptyInvoke"/> through <c>Engine.Invoke</c>,
/// both with the same empty function and no arguments.
/// The control returns the same undefined value without entering the engine.
/// </summary>
[MemoryDiagnoser]
public class HostFunctionCallBenchmark
{
    private Engine _engine = null!;
    private JsValue _callable = null!;
    private readonly JsValue[] _arguments = System.Array.Empty<JsValue>();

    [GlobalSetup(Target = nameof(EmptyCall))]
    public void Setup()
    {
        CreateEngine();
        for (var i = 0; i < 1000; i++)
        {
            _engine.Call(_callable, JsValue.Undefined, _arguments);
        }
    }

    [GlobalSetup(Target = nameof(EmptyInvoke))]
    public void SetupInvoke()
    {
        CreateEngine();
        for (var i = 0; i < 1000; i++)
        {
            _engine.Invoke(_callable);
        }
    }

    private void CreateEngine()
    {
        _engine = new Engine();
        _callable = _engine.Evaluate("(function () {})");
    }

    [Benchmark]
    public JsValue EmptyCall() => _engine.Call(_callable, JsValue.Undefined, _arguments);

    [Benchmark]
    public JsValue EmptyInvoke() => _engine.Invoke(_callable);

    [Benchmark]
    public JsValue Control() => JsValue.Undefined;

    [GlobalCleanup(Targets = new[] { nameof(EmptyCall), nameof(EmptyInvoke) })]
    public void Cleanup() => _engine.Dispose();
}
