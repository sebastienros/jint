using BenchmarkDotNet.Attributes;
using Jint.Native;

namespace Jint.Benchmark;

/// <summary>
/// Resolved-promise await chains and microtask-heavy shapes — the dominant real-world async
/// pattern. Top-level script evaluation drains the event loop until the continuation queue is
/// empty (including continuations enqueued by continuations), so every row completes fully within
/// one Evaluate; <see cref="AsyncFunctionExitBenchmark"/> keeps owning bare exit cost.
/// <see cref="SyncCallLoop"/> is the baseline: the same call count without suspension, so
/// per-await overhead = (AwaitResolvedLoop − SyncCallLoop) / 1000.
///
/// <para><see cref="PlainCpuLoop"/> and <see cref="AsyncCpuLoop"/> are a pair of their own: the same numeric
/// loop in a plain function and in an async function that awaits once before it, so the gap is what the loop
/// pays for running in a function that can suspend. <see cref="GeneratorBenchmark.GeneratorCpuLoop"/> runs the
/// same loop body in a generator.</para>
///
/// <para><b>Engine isolation.</b> Every row gets its own default engine, warmed with its own script and
/// nothing else (see <see cref="IsolatedScript"/>). It used to be one engine warmed with all six row
/// scripts, which is worse here than almost anywhere else: the rows share global names (<c>f</c>, <c>i</c>,
/// <c>last</c>, <c>p</c>) and each one additionally leaves promise, microtask and event-loop state behind
/// for the next, on top of the usual handler-tree and call-site caches — so the baseline <em>and</em> the
/// row measured against it both depended on which siblings existed. The rows still measure warm async
/// dispatch, and engine construction and warm-up stay in <c>[GlobalSetup]</c>, outside the measurement.
/// <b>Numbers from this class are not comparable to any published before the harness changed.</b></para>
/// </summary>
[MemoryDiagnoser]
[HideColumns("Error", "Gen0", "Gen1", "Gen2")]
public class AsyncAwaitBenchmark
{
    private IsolatedScript _syncCallLoop;
    private IsolatedScript _awaitResolvedLoop;
    private IsolatedScript _awaitChainDepth50;
    private IsolatedScript _promiseAll100;
    private IsolatedScript _thenChain1000;
    private IsolatedScript _microtaskFanout;
    private IsolatedScript _twoReactionsPerPromise;
    private IsolatedScript _plainCpuLoop;
    private IsolatedScript _asyncCpuLoop;
    private IsolatedScript _returnPromiseFromAsync;
    private IsolatedScript _awaitInTry;
    private IsolatedScript _awaitInBlock;

    /// <summary>The locals of the numeric loop. The loop runs <c>i</c> from 0 to 20,000.</summary>
    internal const string CpuLoopLocals = """
        var a = [];
        for (var k = 0; k < 64; k++) { a[k] = k; }
        var x = 1, s = 0, i = 0;
        """;

    /// <summary>One iteration of the numeric loop: arithmetic on locals, an array read and a modulo test.</summary>
    internal const string CpuLoopBody = """
        x = (x * 31 + i) & 1023;
        s = (s + a[x & 63]) & 0xffff;
        if (i % 3 === 0) { s = s ^ x; }
        """;

    /// <summary>Throws unless <c>s</c> holds the result of all 20,000 iterations.</summary>
    internal const string CpuLoopCheck = "if (s !== 10616) { throw new Error('wrong result: ' + s); }";

    internal const string AwaitResolvedLoopSource = """
        async function f() {
            var s = 0;
            for (var i = 0; i < 1000; i++) { s += await Promise.resolve(1); }
            return s;
        }
        f();
        """;

    internal const string ThenChain1000Source = """
        (function () {
            var p = Promise.resolve(0);
            for (var i = 0; i < 1000; i++) { p = p.then(function (x) { return x + 1; }); }
            return p;
        })();
        """;

    internal const string PromiseAll100Source = """
        (function () {
            function run() {
                var arr = [];
                for (var i = 0; i < 100; i++) { arr.push(Promise.resolve(i)); }
                return Promise.all(arr).then(function (r) { return r.length; });
            }
            var last;
            for (var j = 0; j < 10; j++) { last = run(); }
            return last;
        })();
        """;

    /// <summary>
    /// Warms a row whose script returns a promise, and throws when that promise is rejected: the evaluation
    /// itself does not report an error that the script throws inside an async function.
    /// </summary>
    private static IsolatedScript WarmAsync(string source)
    {
        var row = IsolatedScript.Warm(source);
        row.Run().UnwrapIfPromise();
        return row;
    }

    [GlobalSetup]
    public void Setup()
    {
        // the sync floor for the same call count
        _syncCallLoop = IsolatedScript.Warm(Engine.PrepareScript("""
            function g(i) { return i + 1; }
            function f() {
                var s = 0;
                for (var i = 0; i < 1000; i++) { s = g(s); }
                return s;
            }
            f();
            """));

        _awaitResolvedLoop = IsolatedScript.Warm(Engine.PrepareScript(AwaitResolvedLoopSource));

        // 20 × a 50-deep await-recursion chain
        _awaitChainDepth50 = IsolatedScript.Warm(Engine.PrepareScript("""
            async function step(n) {
                if (n === 0) { return 0; }
                return (await step(n - 1)) + 1;
            }
            (function () {
                var last;
                for (var i = 0; i < 20; i++) { last = step(50); }
                return last;
            })();
            """));

        _promiseAll100 = IsolatedScript.Warm(Engine.PrepareScript(PromiseAll100Source));
        _thenChain1000 = IsolatedScript.Warm(Engine.PrepareScript(ThenChain1000Source));

        // 1,000 independent resolved promises, one .then each
        _microtaskFanout = IsolatedScript.Warm(Engine.PrepareScript("""
            (function () {
                var last;
                for (var i = 0; i < 1000; i++) { last = Promise.resolve(i).then(function (x) { return x + 1; }); }
                return last;
            })();
            """));

        // 1,000 pending promises with two .then each: the second registration is the one that needs a list
        _twoReactionsPerPromise = IsolatedScript.Warm(Engine.PrepareScript("""
            (function () {
                function add(x) { return x + 1; }
                var last;
                for (var i = 0; i < 1000; i++) {
                    var settle;
                    var p = new Promise(function (resolve) { settle = resolve; });
                    p.then(add);
                    last = p.then(add);
                    settle(i);
                }
                return last;
            })();
            """));

        _plainCpuLoop = IsolatedScript.Warm($$"""
            function f() {
                {{CpuLoopLocals}}
                for (; i < 20000; i++) { {{CpuLoopBody}} }
                {{CpuLoopCheck}}
                return s;
            }
            f();
            """);

        _asyncCpuLoop = WarmAsync($$"""
            async function f() {
                {{CpuLoopLocals}}
                await null;
                for (; i < 20000; i++) { {{CpuLoopBody}} }
                {{CpuLoopCheck}}
                return s;
            }
            f();
            """);

        // the promise an async function returns is itself resolved with a promise, 1,000 times
        _returnPromiseFromAsync = WarmAsync("""
            async function g() { return 1; }
            async function f() { return g(); }
            async function run() {
                var s = 0;
                for (var i = 0; i < 1000; i++) { s += await f(); }
                if (s !== 1000) { throw new Error('wrong result: ' + s); }
                return s;
            }
            run();
            """);

        // 1,000 calls that each suspend once inside a nested statement list, so the call keeps two positions
        _awaitInTry = WarmAsync("""
            (function () {
                async function f(n) {
                    const q = 1;
                    try {
                        const x = await n;
                        return x + q;
                    } catch (e) {
                        return 0;
                    }
                }
                var last;
                for (var i = 0; i < 1000; i++) { last = f(i); }
                return last.then(function (r) { if (r !== 1000) { throw new Error('wrong result: ' + r); } return r; });
            })();
            """);

        _awaitInBlock = WarmAsync("""
            (function () {
                async function f(n) {
                    let s = 1;
                    if (n >= 0) {
                        const x = await n;
                        s += x;
                    }
                    return s;
                }
                var last;
                for (var i = 0; i < 1000; i++) { last = f(i); }
                return last.then(function (r) { if (r !== 1000) { throw new Error('wrong result: ' + r); } return r; });
            })();
            """);
    }

    [Benchmark(Baseline = true)]
    public JsValue SyncCallLoop() => _syncCallLoop.Run();

    [Benchmark]
    public JsValue AwaitResolvedLoop() => _awaitResolvedLoop.Run();

    [Benchmark]
    public JsValue AwaitChainDepth50() => _awaitChainDepth50.Run();

    [Benchmark]
    public JsValue PromiseAll100() => _promiseAll100.Run();

    [Benchmark]
    public JsValue ThenChain1000() => _thenChain1000.Run();

    [Benchmark]
    public JsValue MicrotaskFanout() => _microtaskFanout.Run();

    [Benchmark]
    public JsValue TwoReactionsPerPromise() => _twoReactionsPerPromise.Run();

    [Benchmark]
    public JsValue PlainCpuLoop() => _plainCpuLoop.Run();

    [Benchmark]
    public JsValue AsyncCpuLoop() => _asyncCpuLoop.Run();

    [Benchmark]
    public JsValue ReturnPromiseFromAsync() => _returnPromiseFromAsync.Run();

    [Benchmark]
    public JsValue AwaitInTry() => _awaitInTry.Run();

    [Benchmark]
    public JsValue AwaitInBlock() => _awaitInBlock.Run();
}
