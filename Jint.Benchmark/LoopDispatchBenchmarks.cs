using BenchmarkDotNet.Attributes;
using Jint.Native;

namespace Jint.Benchmark;

/// <summary>
/// Decomposes the per-iteration cost of a hot function-local loop with every fast path engaged
/// (fixed slots, pooled env, slot caches, unboxed counters): the empty loop isolates the
/// for-statement machinery (test, update, statement dispatch), and each body row adds exactly
/// one statement on top so the delta attributes cost to that construct. 100k iterations per op.
/// <see cref="GuardContinueLoop"/> and <see cref="GuardIfElseLoop"/> are a pair: the same work, once with a
/// guard that ends in <c>continue</c> and once with the inverted test around the rest of the body.
/// <see cref="WhileConstBody"/> and <see cref="ForOfConstBody"/> are a <c>while</c> and a <c>for-of</c> loop whose body
/// declares a <c>const</c>, so that every iteration has a scope of its own.
/// <see cref="GuardThrowLoop"/> has a guard whose <c>throw</c> never runs. In <see cref="CaughtThrowLoop"/> every tenth
/// iteration throws to a <c>catch</c> around the loop in the same function.
/// <see cref="BranchConstLoop"/> declares a <c>const</c> in the block of an <c>if</c>, which every second iteration enters.
/// <see cref="BranchVarLoop"/> is its control: the same work with a <c>var</c>, which needs no scope.
/// <see cref="CallWithLoop"/> calls a function with a loop of one iteration, 20,000 times, so what it costs to get into and
/// out of the loop counts. <see cref="CallWithoutLoop"/> is its control: the same call without the loop.
/// <see cref="NestedLoop"/> has a loop of four iterations in each of 25,000, and <see cref="NestedLoopUnrolled"/> is its
/// control: the same sum without the inner loop.
/// <see cref="WhileIncrement"/> is a <c>while</c> loop with one small statement. It is set up last: it showed that the JIT
/// can build a loop from what it saw in the loops before, which a row that runs first cannot show.
///
/// <para><b>Engine isolation.</b> Every row gets its own engine, warmed with its own script and
/// nothing else (see <see cref="IsolatedScript"/>). It used to be one engine warmed with all
/// fourteen row scripts, so each row was measured on an engine carrying the other thirteen rows'
/// globals — every one of them declares <c>function f</c>, so they collided outright, and the last
/// warm-up won — plus their handler-tree, call-site and environment-reuse state. A row's number then
/// depends on which siblings exist and on what a change did to <em>them</em>, which is exactly the
/// defect that made a call-path improvement read as a regression on
/// <see cref="MethodCallBenchmark"/>. The rows still measure warm dispatch, and engine construction
/// and warm-up stay in <c>[GlobalSetup]</c>, outside the measurement. <b>Numbers from this class are
/// not comparable to any published before the harness changed.</b></para>
/// </summary>
[MemoryDiagnoser]
[HideColumns("Error", "Gen0", "Gen1", "Gen2")]
public class LoopDispatchBenchmarks
{
    private IsolatedScript _emptyLoop;
    private IsolatedScript _variableBoundLoop;
    private IsolatedScript _counterAdd;
    private IsolatedScript _localCopy;
    private IsolatedScript _stringAppend;
    private IsolatedScript _comparisonOnly;
    private IsolatedScript _strictEqualTest;
    private IsolatedScript _looseEqualTest;
    private IsolatedScript _moduloEqualTest;
    private IsolatedScript _ifChainLoop;
    private IsolatedScript _varDeclBody;
    private IsolatedScript _xorAssignLoop;
    private IsolatedScript _arrayLengthBound;
    private IsolatedScript _stringLengthBound;
    private IsolatedScript _guardContinueLoop;
    private IsolatedScript _guardIfElseLoop;
    private IsolatedScript _whileConstBody;
    private IsolatedScript _forOfConstBody;
    private IsolatedScript _guardThrowLoop;
    private IsolatedScript _caughtThrowLoop;
    private IsolatedScript _branchConstLoop;
    private IsolatedScript _branchVarLoop;
    private IsolatedScript _callWithLoop;
    private IsolatedScript _callWithoutLoop;
    private IsolatedScript _nestedLoop;
    private IsolatedScript _nestedLoopUnrolled;
    private IsolatedScript _whileIncrement;

    /// <summary>
    /// The base64 decoder shape: a table of 128 numbers in which every fourth entry is -1 and is skipped.
    /// </summary>
    private static IsolatedScript WarmGuardLoop(string body) => IsolatedScript.Warm(Engine.PrepareScript($$"""
        function f() {
            var t = [];
            for (var k = 0; k < 128; k++) { t[k] = k % 4 === 0 ? -1 : k & 63; }
            var acc = 0;
            for (var i = 0; i < 100000; i++) { {{body}} }
            if (acc !== 2399616) { throw new Error('wrong result: ' + acc); }
            return acc;
        }
        f();
        """));

    private static IsolatedScript WarmBranchLoop(string declaration) => IsolatedScript.Warm(Engine.PrepareScript($$"""
        function f() {
            var n = 0;
            for (var i = 0; i < 100000; i++) { if (i & 1) { {{declaration}} x = i & 63; n += x; } }
            if (n !== 1599744) { throw new Error('wrong result: ' + n); }
            return n;
        }
        f();
        """));

    [GlobalSetup]
    public void Setup()
    {
        // pure loop machinery: test + update + (empty) body dispatch
        _emptyLoop = IsolatedScript.Warm(Engine.PrepareScript("""
            function f() { for (var i = 0; i < 100000; i++) { } return i; }
            f();
            """));

        // same machinery with a variable bound (i < n over two locals)
        _variableBoundLoop = IsolatedScript.Warm(Engine.PrepareScript("""
            function f() { var n = 100000; for (var i = 0; i < n; i++) { } return i; }
            f();
            """));

        // + one numeric compound assignment (unboxed discard lane)
        _counterAdd = IsolatedScript.Warm(Engine.PrepareScript("""
            function f() { var n = 0; for (var i = 0; i < 100000; i++) { n += 1; } return n; }
            f();
            """));

        // + one plain slot-to-slot assignment
        _localCopy = IsolatedScript.Warm(Engine.PrepareScript("""
            function f() { var a = 1, b = 0; for (var i = 0; i < 100000; i++) { b = a; } return b; }
            f();
            """));

        // + one string compound assignment (rope append, slot lane) — the dromaeo-core-eval body shape
        _stringAppend = IsolatedScript.Warm(Engine.PrepareScript("""
            function f() { var s = ''; for (var i = 0; i < 100000; i++) { s += 'a'; } return s.length; }
            f();
            """));

        // + one comparison whose result is discarded through an if with empty branches
        _comparisonOnly = IsolatedScript.Warm(Engine.PrepareScript("""
            function f() { var n = 0; for (var i = 0; i < 100000; i++) { if (i < 50000) { } } return n; }
            f();
            """));

        // + one strict-equality test (=== over a slot and a constant)
        _strictEqualTest = IsolatedScript.Warm(Engine.PrepareScript("""
            function f() { var n = 0; for (var i = 0; i < 100000; i++) { if (i === 50000) { } } return n; }
            f();
            """));

        // + one loose-equality test (== over a slot and a constant)
        _looseEqualTest = IsolatedScript.Warm(Engine.PrepareScript("""
            function f() { var n = 0; for (var i = 0; i < 100000; i++) { if (i == 50000) { } } return n; }
            f();
            """));

        // + the stopwatch.js if-chain shape: modulo of a slot vs a constant, loosely compared
        _moduloEqualTest = IsolatedScript.Warm(Engine.PrepareScript("""
            function f() { var n = 0; for (var i = 0; i < 100000; i++) { if (i % 2 == 0) { } } return n; }
            f();
            """));

        // the full stopwatch.js body shape: var-decl + 4-way modulo else-if chain whose branches
        // call tiny closures + two dead member-read var-decls
        _ifChainLoop = IsolatedScript.Warm(Engine.PrepareScript("""
            function f() {
                var c = { n: 0, a: function () { this.n++; }, b: function () { this.n--; } };
                for (var i = 0; i < 100000; i++) {
                    var z = i ^ 3;
                    if (z % 2 == 0) c.a();
                    else if (z % 3 == 0) c.b();
                    else if (z % 5 == 0) c.a();
                    else if (z % 7 == 0) c.b();
                    var v = c.n;
                }
                return c.n;
            }
            f();
            """));

        // + one var declaration with an initializer (the `var z = x ^ y` statement alone)
        _varDeclBody = IsolatedScript.Warm(Engine.PrepareScript("""
            function f() { var n = 0; for (var i = 0; i < 100000; i++) { var z = i ^ 3; } return n; }
            f();
            """));

        // + identifier ^ identifier over two slot numbers (the stopwatch `var z = x ^ y` shape;
        // z stays inside the small-int cache so the measurement is operand handling, not boxing)
        _xorAssignLoop = IsolatedScript.Warm(Engine.PrepareScript("""
            function f() { var m = 3; var n = 0; for (var i = 0; i < 100000; i++) { var z = i ^ m; } return n; }
            f();
            """));

        // the member-bound loop test: `i < a.length` re-reads the live length every iteration
        // (6250 × 16 = 100k inner iterations)
        _arrayLengthBound = IsolatedScript.Warm(Engine.PrepareScript("""
            function f() { var a = []; for (var k = 0; k < 16; k++) a[k] = k; var n = 0; for (var r = 0; r < 6250; r++) { for (var i = 0; i < a.length; i++) { n++; } } return n; }
            f();
            """));

        // string variant: a 20k-char string's length exceeds the small-int cache, so the boxed
        // read allocates a JsNumber per iteration without the lane (5 × 20k = 100k iterations)
        _stringLengthBound = IsolatedScript.Warm(Engine.PrepareScript("""
            function f() { var s = 'x'.repeat(20000); var n = 0; for (var r = 0; r < 5; r++) { for (var i = 0; i < s.length; i++) { n++; } } return n; }
            f();
            """));

        _guardContinueLoop = WarmGuardLoop("const c = t[i & 127]; if (c == -1) continue; acc += c;");
        _guardIfElseLoop = WarmGuardLoop("const c = t[i & 127]; if (c != -1) { acc += c; }");

        _whileConstBody = IsolatedScript.Warm(Engine.PrepareScript("""
            function f() {
                var n = 0, i = 0;
                while (i < 100000) { const x = i & 63; n += x; i++; }
                if (n !== 3149488) { throw new Error('wrong result: ' + n); }
                return n;
            }
            f();
            """));

        // 100 rounds over 1,000 elements
        _forOfConstBody = IsolatedScript.Warm(Engine.PrepareScript("""
            function f() {
                var a = []; for (var k = 0; k < 1000; k++) { a[k] = k & 63; }
                var n = 0;
                for (var r = 0; r < 100; r++) {
                    for (const v of a) { const x = v + 1; n += x; }
                }
                if (n !== 3202000) { throw new Error('wrong result: ' + n); }
                return n;
            }
            f();
            """));

        _guardThrowLoop = IsolatedScript.Warm(Engine.PrepareScript("""
            function f() {
                var n = 0;
                for (var i = 0; i < 100000; i++) { if (i < 0) throw new Error('negative'); n += i & 63; }
                if (n !== 3149488) { throw new Error('wrong result: ' + n); }
                return n;
            }
            f();
            """));

        // 10,000 rounds of ten iterations. A number is thrown, so that the row does not measure the creation of an Error
        _caughtThrowLoop = IsolatedScript.Warm(Engine.PrepareScript("""
            function f() {
                var n = 0;
                for (var r = 0; r < 10000; r++) {
                    try {
                        for (var i = 0; i < 100; i++) { if (i === 9) throw i; n++; }
                    } catch (e) { n += e; }
                }
                if (n !== 180000) { throw new Error('wrong result: ' + n); }
                return n;
            }
            f();
            """));

        _branchConstLoop = WarmBranchLoop("const");
        _branchVarLoop = WarmBranchLoop("var");

        _callWithLoop = WarmCalls("for (var i = 0; i < n; i++) { s += i; }");
        _callWithoutLoop = WarmCalls("var i = 0; s += i;");

        _nestedLoop = WarmNested("for (var i = 0; i < 4; i++) { s += i; }");
        _nestedLoopUnrolled = WarmNested("s += 0; s += 1; s += 2; s += 3;");

        _whileIncrement = IsolatedScript.Warm(Engine.PrepareScript("""
            function f() { var i = 0; while (i < 100000) { i++; } return i; }
            f();
            """));
    }

    private static IsolatedScript WarmCalls(string body) => IsolatedScript.Warm(Engine.PrepareScript($$"""
        function g(n) { var s = 1; {{body}} return s; }
        function f() {
            var s = 0;
            for (var k = 0; k < 20000; k++) { s += g(1); }
            if (s !== 20000) { throw new Error('wrong result: ' + s); }
            return s;
        }
        f();
        """));

    private static IsolatedScript WarmNested(string body) => IsolatedScript.Warm(Engine.PrepareScript($$"""
        function f() {
            var s = 0;
            for (var k = 0; k < 25000; k++) { {{body}} }
            if (s !== 150000) { throw new Error('wrong result: ' + s); }
            return s;
        }
        f();
        """));

    [Benchmark(Baseline = true)]
    public JsValue EmptyLoop() => _emptyLoop.Run();

    [Benchmark]
    public JsValue VariableBoundLoop() => _variableBoundLoop.Run();

    [Benchmark]
    public JsValue CounterAdd() => _counterAdd.Run();

    [Benchmark]
    public JsValue LocalCopy() => _localCopy.Run();

    [Benchmark]
    public JsValue StringAppend() => _stringAppend.Run();

    [Benchmark]
    public JsValue ComparisonOnly() => _comparisonOnly.Run();

    [Benchmark]
    public JsValue StrictEqualTest() => _strictEqualTest.Run();

    [Benchmark]
    public JsValue LooseEqualTest() => _looseEqualTest.Run();

    [Benchmark]
    public JsValue ModuloEqualTest() => _moduloEqualTest.Run();

    [Benchmark]
    public JsValue IfChainLoop() => _ifChainLoop.Run();

    [Benchmark]
    public JsValue VarDeclBody() => _varDeclBody.Run();

    [Benchmark]
    public JsValue XorAssignLoop() => _xorAssignLoop.Run();

    [Benchmark]
    public JsValue ArrayLengthBound() => _arrayLengthBound.Run();

    [Benchmark]
    public JsValue StringLengthBound() => _stringLengthBound.Run();

    [Benchmark]
    public JsValue GuardContinueLoop() => _guardContinueLoop.Run();

    [Benchmark]
    public JsValue GuardIfElseLoop() => _guardIfElseLoop.Run();

    [Benchmark]
    public JsValue WhileConstBody() => _whileConstBody.Run();

    [Benchmark]
    public JsValue ForOfConstBody() => _forOfConstBody.Run();

    [Benchmark]
    public JsValue GuardThrowLoop() => _guardThrowLoop.Run();

    [Benchmark]
    public JsValue CaughtThrowLoop() => _caughtThrowLoop.Run();

    [Benchmark]
    public JsValue BranchConstLoop() => _branchConstLoop.Run();

    [Benchmark]
    public JsValue BranchVarLoop() => _branchVarLoop.Run();

    [Benchmark]
    public JsValue CallWithLoop() => _callWithLoop.Run();

    [Benchmark]
    public JsValue CallWithoutLoop() => _callWithoutLoop.Run();

    [Benchmark]
    public JsValue NestedLoop() => _nestedLoop.Run();

    [Benchmark]
    public JsValue NestedLoopUnrolled() => _nestedLoopUnrolled.Run();

    [Benchmark]
    public JsValue WhileIncrement() => _whileIncrement.Run();
}
