using BenchmarkDotNet.Attributes;
using Jint.Native;

namespace Jint.Benchmark;

/// <summary>
/// Reads of the <c>arguments</c> object that do not hand it on, in the form older transpilers emit for a rest
/// parameter. Each row has its own warmed engine (<see cref="IsolatedScript"/>) and makes 10,000 calls with three
/// arguments, so that the calls outweigh the entry into the engine.
///
/// <para><see cref="Control"/> is the same loop over a named array: it has no <c>arguments</c> object, so a change to
/// how that object is read or pooled cannot move it.</para>
/// </summary>
[MemoryDiagnoser]
public class ArgumentsObjectBenchmark
{
    private IsolatedScript _copyLoop;
    private IsolatedScript _control;

    [GlobalSetup(Target = nameof(CopyLoop))]
    public void SetupCopyLoop() => _copyLoop = IsolatedScript.Warm("""
        (function () {
            function copy() {
                var n = arguments.length, a = new Array(n);
                for (var i = 0; i < n; i++) a[i] = arguments[i];
                return a;
            }
            var total = 0;
            for (var k = 0; k < 10000; k++) total += copy(k, 1, 2).length;
            return total;
        })()
        """);

    [GlobalSetup(Target = nameof(Control))]
    public void SetupControl() => _control = IsolatedScript.Warm("""
        (function () {
            function copy(source) {
                var n = source.length, a = new Array(n);
                for (var i = 0; i < n; i++) a[i] = source[i];
                return a;
            }
            var total = 0, source = [0, 1, 2];
            for (var k = 0; k < 10000; k++) total += copy(source).length;
            return total;
        })()
        """);

    [Benchmark]
    public JsValue CopyLoop() => _copyLoop.Run();

    [Benchmark(Baseline = true)]
    public JsValue Control() => _control.Run();
}
