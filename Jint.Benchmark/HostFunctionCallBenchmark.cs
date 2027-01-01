using BenchmarkDotNet.Attributes;
using Jint.Native;

namespace Jint.Benchmark;

/// <summary>
/// Reuses one warmed engine and a resolved function per row; construction and parsing are excluded.
/// <see cref="EmptyCall"/> enters through <c>Engine.Call</c> and <see cref="EmptyInvoke"/> through <c>Engine.Invoke</c>,
/// both with the same empty function and no arguments.
/// <see cref="EmptyInvokeWithArguments"/> gives <c>Engine.Invoke</c> two CLR values to convert, in an array that the host
/// builds once.
/// The control returns the same undefined value without entering the engine.
/// </summary>
[MemoryDiagnoser]
public class HostFunctionCallBenchmark
{
    private Engine _engine = null!;
    private JsValue _callable = null!;
    private readonly JsValue[] _arguments = System.Array.Empty<JsValue>();
    private readonly object[] _clrArguments = [1, "two"];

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

    [GlobalSetup(Target = nameof(EmptyInvokeWithArguments))]
    public void SetupInvokeWithArguments()
    {
        CreateEngine();
        for (var i = 0; i < 1000; i++)
        {
            _engine.Invoke(_callable, _clrArguments);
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
    public JsValue EmptyInvokeWithArguments() => _engine.Invoke(_callable, _clrArguments);

    [Benchmark]
    public JsValue Control() => JsValue.Undefined;

    [GlobalCleanup(Targets = new[] { nameof(EmptyCall), nameof(EmptyInvoke), nameof(EmptyInvokeWithArguments) })]
    public void Cleanup() => _engine.Dispose();
}
