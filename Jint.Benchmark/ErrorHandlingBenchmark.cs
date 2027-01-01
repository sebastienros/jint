using BenchmarkDotNet.Attributes;
using Jint.Native;

namespace Jint.Benchmark;

/// <summary>
/// Exception-path costs that validation/parse-style code pays constantly: try scaffolding without
/// a throw (read against the LoopDispatch CounterAdd floor), throw+catch round-trips, Error
/// construction with and without touching <c>.stack</c>, and unwinding through a deep call chain.
///
/// <para><see cref="DeepStackThrowPrimitive"/> is <see cref="DeepStackThrow"/> with a string thrown instead of an
/// <c>Error</c>. A primitive has nowhere to carry its stack trace, and it used to be built again at every function
/// body the throw left, which made d frames cost O(d^2) (issue #4461); an <c>Error</c> carries its own, so
/// <see cref="DeepStackThrow"/> is the pairing, and <see cref="TryNoThrow"/>, which never throws, the control.</para>
///
/// <para><see cref="DeepStackThrowArguments"/> is <see cref="DeepStackThrow"/> through functions that read
/// <c>arguments</c>, so that every frame the throw passes has an arguments object.</para>
///
/// <para><see cref="ThrowCatchInGenerator"/> is <see cref="ThrowCatchLoop"/> in the body of a generator that has been
/// resumed: its stack trace has a frame that no call on the stack stands for.</para>
///
/// <para><b>Engine isolation.</b> Every row gets its own engine, warmed with its own script and nothing
/// else (see <see cref="IsolatedScript"/>). It used to be one engine warmed with all six scripts, so a row
/// was measured on an engine carrying the other five rows' globals (every script declares
/// <c>function f</c>, so they overwrite one another outright) and their handler-tree, call-site and
/// Error-intrinsic state — which makes a row's number depend on what a change did to its siblings. The
/// <c>reusedError</c> fixture is still shared, but now by being re-created per engine rather than by the
/// engine being re-used. The rows still measure warm exception handling, and engine construction and
/// warm-up stay in <c>[GlobalSetup]</c>, outside the measurement. <b>Numbers from this class are not
/// comparable to any published before the harness changed.</b></para>
/// </summary>
[MemoryDiagnoser]
[HideColumns("Error", "Gen0", "Gen1", "Gen2")]
public class ErrorHandlingBenchmark
{
    private IsolatedScript _tryNoThrow;
    private IsolatedScript _throwCatchLoop;
    private IsolatedScript _throwCatchInGenerator;
    private IsolatedScript _throwCatchReuseError;
    private IsolatedScript _errorConstructOnly;
    private IsolatedScript _errorStackAccess;
    private IsolatedScript _deepStackThrow;
    private IsolatedScript _deepStackThrowPrimitive;
    private IsolatedScript _deepStackThrowArguments;

    internal const string TryNoThrowSource = """
        function f() {
            var s = 0;
            for (var i = 0; i < 100000; i++) {
                try { s += 1; } catch (e) { }
            }
            return s;
        }
        f();
        """;

    internal const string ThrowCatchLoopSource = """
        function f() {
            var s = 0;
            for (var i = 0; i < 10000; i++) {
                try { throw new Error('x'); } catch (e) { s++; }
            }
            return s;
        }
        f();
        """;

    internal const string ErrorStackAccessSource = """
        function f() {
            var s = 0;
            for (var i = 0; i < 10000; i++) {
                var e = new Error('m');
                s += e.stack.length;
            }
            return s;
        }
        f();
        """;

    /// <summary>Builds a fresh engine carrying the <c>reusedError</c> fixture the unwind-only row throws.</summary>
    private static Engine CreateEngine()
    {
        var engine = new Engine();
        engine.Execute("var reusedError = new Error('r');");
        return engine;
    }

    [GlobalSetup]
    public void Setup()
    {
        _tryNoThrow = IsolatedScript.Warm(Engine.PrepareScript(TryNoThrowSource), CreateEngine);
        _throwCatchLoop = IsolatedScript.Warm(Engine.PrepareScript(ThrowCatchLoopSource), CreateEngine);

        // one resume for all iterations, so that the row is about the errors
        _throwCatchInGenerator = IsolatedScript.Warm(Engine.PrepareScript("""
            function* g() {
                var s = 0;
                yield s;
                for (var i = 0; i < 10000; i++) {
                    try { throw new Error('x'); } catch (e) { s++; }
                }
                yield s;
            }
            function f() {
                var it = g();
                it.next();
                return it.next().value;
            }
            f();
            """), CreateEngine);

        // unwind cost isolated from Error construction
        _throwCatchReuseError = IsolatedScript.Warm(Engine.PrepareScript("""
            function f() {
                var s = 0;
                for (var i = 0; i < 10000; i++) {
                    try { throw reusedError; } catch (e) { s++; }
                }
                return s;
            }
            f();
            """), CreateEngine);

        // construction only: no throw, no stack read
        _errorConstructOnly = IsolatedScript.Warm(Engine.PrepareScript("""
            function f() {
                var s = 0;
                for (var i = 0; i < 10000; i++) {
                    var e = new Error('m' + (i & 15));
                    if (e) { s++; }
                }
                return s;
            }
            f();
            """), CreateEngine);

        _errorStackAccess = IsolatedScript.Warm(Engine.PrepareScript(ErrorStackAccessSource), CreateEngine);

        // throw from 50 frames down, catch at the top
        _deepStackThrow = IsolatedScript.Warm(Engine.PrepareScript("""
            function d(n) {
                if (n === 0) { throw new Error('deep'); }
                return d(n - 1);
            }
            function f() {
                var s = 0;
                for (var i = 0; i < 2000; i++) {
                    try { d(50); } catch (e) { s++; }
                }
                return s;
            }
            f();
            """), CreateEngine);

        // the same through functions that use their arguments object
        _deepStackThrowArguments = IsolatedScript.Warm(Engine.PrepareScript("""
            function d(n) {
                if (arguments[0] === 0) { throw new Error('deep'); }
                return d(arguments[0] - 1);
            }
            function f() {
                var s = 0;
                for (var i = 0; i < 2000; i++) {
                    try { d(50); } catch (e) { s++; }
                }
                return s;
            }
            f();
            """), CreateEngine);

        // the same, throwing a primitive
        _deepStackThrowPrimitive = IsolatedScript.Warm(Engine.PrepareScript("""
            function d(n) {
                if (n === 0) { throw 'deep'; }
                return d(n - 1);
            }
            function f() {
                var s = 0;
                for (var i = 0; i < 2000; i++) {
                    try { d(50); } catch (e) { s++; }
                }
                return s;
            }
            f();
            """), CreateEngine);
    }

    [Benchmark]
    public JsValue TryNoThrow() => _tryNoThrow.Run();

    [Benchmark]
    public JsValue ThrowCatchLoop() => _throwCatchLoop.Run();

    [Benchmark]
    public JsValue ThrowCatchInGenerator() => _throwCatchInGenerator.Run();

    [Benchmark]
    public JsValue ThrowCatchReuseError() => _throwCatchReuseError.Run();

    [Benchmark]
    public JsValue ErrorConstructOnly() => _errorConstructOnly.Run();

    [Benchmark]
    public JsValue ErrorStackAccess() => _errorStackAccess.Run();

    [Benchmark]
    public JsValue DeepStackThrow() => _deepStackThrow.Run();

    [Benchmark]
    public JsValue DeepStackThrowPrimitive() => _deepStackThrowPrimitive.Run();

    [Benchmark]
    public JsValue DeepStackThrowArguments() => _deepStackThrowArguments.Run();
}
