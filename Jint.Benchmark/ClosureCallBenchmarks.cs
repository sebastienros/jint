using BenchmarkDotNet.Attributes;
using Jint.Native;

namespace Jint.Benchmark;

/// <summary>
/// Isolates the per-call cost of closure-style methods (the stopwatch.js shape):
/// EmptyClosureCall = 0-param/0-var closures where FunctionDeclarationInstantiation should be a no-op;
/// CapturedVarReadWrite = closures reading/writing captured variables (environment-chain resolution);
/// ParamLocalCall = guard for the existing fixed-slot fast-FDI path;
/// DefaultParameterUsed, DefaultParameterNotUsed and RestParameter = a function like that of ParamLocalCall, with the sum
/// kept small, whose parameter list is not simple: a default that the call leaves to the function, a default that the call
/// does not need, and a rest parameter;
/// LoopVariableClosures = a closure that every round of a <c>for (let ...)</c> loop creates over its loop variable, so that
/// every round needs a scope of its own;
/// ForOfVariableClosures and ForInVariableClosures = the same over the <c>const</c> of a <c>for-of</c> and of a
/// <c>for-in</c> loop;
/// ManyLocalCall = a function with many locals (2 params + 18 vars = 20 bindings, the DrawLine shape from
/// 3d-cube) that stresses per-call environment setup — exercises whichever FunctionDeclarationInstantiation
/// path the fixed-slot cap routes that binding count to.
/// NestedDeclCall = a short function that declares one inner function, so per-call set-up is most of its cost;
/// LargeNestingCall = NestedDeclCall with 40 bindings, so it shows what each binding adds to the set-up of a call;
/// ManyBindingsOuter = a function with 30 bindings that runs a numeric loop;
/// OuterWithClass = a function that declares a class and runs a numeric loop over its other locals.
/// BlockConstCall = a function like that of ParamLocalCall whose sum is a <c>const</c> of a block in its body, so that every
/// call enters a scope of its own and leaves it.
/// RecreatedClosureCalls and RecreatedCallbackMap = the allocation guard for whatever a function keeps from one call
/// to the next: a closure that is created again and again and called a few times each time, by a call expression and by
/// Array.prototype.map. What such a closure sets up for itself is paid once per closure and never earned back.
/// EmptyClosureCall has no bindings to set up, so it is their control.
/// The Sloppy rows run the method-call shapes non-strict, where OrdinaryCallBindThis additionally
/// pays TypeConverter.ToObject on the receiver every call — a cost the strict rows never see.
///
/// <para><b>Engine isolation.</b> Every row gets its own engine, warmed with its own script and nothing
/// else (see <see cref="IsolatedScript"/>). It used to be two shared engines — one strict, one sloppy —
/// each warmed with every one of its rows' scripts, so a row was measured on an engine carrying its
/// siblings' globals (all six scripts declare <c>i</c>, four declare <c>b</c>) and their handler-tree,
/// call-site and environment-reuse state; a change affecting one row could then move another. The
/// strict/sloppy split is preserved per row, the rows still measure warm dispatch, and engine
/// construction and warm-up stay in <c>[GlobalSetup]</c>, outside the measurement. <b>Numbers from this
/// class are not comparable to any published before the harness changed.</b></para>
/// </summary>
[MemoryDiagnoser]
[HideColumns("Error", "Gen0", "Gen1", "Gen2")]
public class ClosureCallBenchmarks
{
    private IsolatedScript _emptyClosureCall;
    private IsolatedScript _capturedVarReadWrite;
    private IsolatedScript _paramLocalCall;
    private IsolatedScript _blockConstCall;
    private IsolatedScript _manyLocalCall;
    private IsolatedScript _sloppyEmptyClosureCall;
    private IsolatedScript _sloppyCapturedVarReadWrite;
    private IsolatedScript _nestedDeclCall;
    private IsolatedScript _largeNestingCall;
    private IsolatedScript _manyBindingsOuter;
    private IsolatedScript _outerWithClass;
    private IsolatedScript _recreatedClosureCalls;
    private IsolatedScript _recreatedCallbackMap;
    private IsolatedScript _defaultParameterUsed;
    private IsolatedScript _defaultParameterNotUsed;
    private IsolatedScript _restParameter;
    private IsolatedScript _loopVariableClosures;
    private IsolatedScript _forOfVariableClosures;
    private IsolatedScript _forInVariableClosures;

    private static Engine CreateStrictEngine() => new(static options => options.Strict = true);

    private static Engine CreateSloppyEngine() => new();

    [GlobalSetup]
    public void Setup()
    {
        _emptyClosureCall = IsolatedScript.Warm(Engine.PrepareScript("""
            (function() {
                function Box() {
                    this.nop = function () { };
                }
                var b = new Box();
                for (var i = 0; i < 100000; i++) {
                    b.nop();
                    b.nop();
                    b.nop();
                }
                return b;
            })();
            """, strict: true), CreateStrictEngine);

        _capturedVarReadWrite = IsolatedScript.Warm(Engine.PrepareScript("""
            (function() {
                function Box() {
                    var on = false;
                    var count = 0;
                    this.enable = function () { on = true; };
                    this.toggle = function () { on = !on; };
                    this.bump = function () { count = count + 1; return on; };
                }
                var b = new Box();
                for (var i = 0; i < 100000; i++) {
                    b.enable();
                    b.toggle();
                    b.bump();
                }
                return b;
            })();
            """, strict: true), CreateStrictEngine);

        _paramLocalCall = IsolatedScript.Warm(Engine.PrepareScript("""
            (function() {
                function add(a, b) {
                    var sum = a + b;
                    return sum;
                }
                var acc = 0;
                for (var i = 0; i < 100000; i++) {
                    acc = add(acc, 1);
                    acc = add(acc, 2);
                    acc = add(acc, 3);
                }
                return acc;
            })();
            """, strict: true), CreateStrictEngine);

        // 300,000 calls, as ParamLocalCall makes. The sum stays in the small-integer cache.
        _blockConstCall = IsolatedScript.Warm(Engine.PrepareScript("""
            (function() {
                function add(a, b) {
                    if (b > 0) {
                        const sum = (a + b) & 1023;
                        a = sum;
                    }
                    return a;
                }
                var acc = 0;
                for (var i = 0; i < 100000; i++) {
                    acc = add(acc, 1);
                    acc = add(acc, 2);
                    acc = add(acc, 3);
                }
                if (acc !== 960) { throw new Error('wrong result: ' + acc); }
                return acc;
            })();
            """, strict: true), CreateStrictEngine);

        // 2 params + 18 var locals = 20 bindings. The body has no inner closures, so the environment is
        // pooled and reused across calls (mirrors 3d-cube's DrawLine). Whether per-call setup uses the
        // array-backed fixed-slot path or the dictionary path depends on the fixed-slot cap.
        _manyLocalCall = IsolatedScript.Warm(Engine.PrepareScript("""
            (function() {
                function compute(a, b) {
                    var v0 = a + b;
                    var v1 = v0 + 1;
                    var v2 = v1 + v0;
                    var v3 = v2 - 1;
                    var v4 = v3 + v1;
                    var v5 = v4 + 2;
                    var v6 = v5 + v2;
                    var v7 = v6 - 3;
                    var v8 = v7 + v3;
                    var v9 = v8 + 4;
                    var v10 = v9 + v4;
                    var v11 = v10 - 5;
                    var v12 = v11 + v5;
                    var v13 = v12 + 6;
                    var v14 = v13 + v6;
                    var v15 = v14 - 7;
                    var v16 = v15 + v7;
                    var v17 = v16 + b;
                    return v0 + v8 + v17;
                }
                var acc = 0;
                for (var i = 0; i < 100000; i++) {
                    acc = compute(acc, i) - acc;
                }
                return acc;
            })();
            """, strict: true), CreateStrictEngine);

        _sloppyEmptyClosureCall = IsolatedScript.Warm(Engine.PrepareScript("""
            (function() {
                function Box() {
                    this.nop = function () { };
                }
                var b = new Box();
                for (var i = 0; i < 100000; i++) {
                    b.nop();
                    b.nop();
                    b.nop();
                }
                return b;
            })();
            """), CreateSloppyEngine);

        _sloppyCapturedVarReadWrite = IsolatedScript.Warm(Engine.PrepareScript("""
            (function() {
                function Box() {
                    var on = false;
                    var count = 0;
                    this.enable = function () { on = true; };
                    this.toggle = function () { on = !on; };
                    this.bump = function () { count = count + 1; return on; };
                }
                var b = new Box();
                for (var i = 0; i < 100000; i++) {
                    b.enable();
                    b.toggle();
                    b.bump();
                }
                return b;
            })();
            """), CreateSloppyEngine);

        // The inner function reads a local of the outer one, which is why code nests functions. The outer
        // environment therefore escapes, and is not reused between calls.
        _nestedDeclCall = IsolatedScript.Warm(Engine.PrepareScript("""
            (function() {
                function outer(n) {
                    function inner(x) { return x + step; }
                    var step = n & 7;
                    var start = step * 2;
                    return inner(start);
                }
                var acc = 0;
                for (var i = 0; i < 100000; i++) {
                    acc = (acc + outer(i)) & 1023;
                }
                if (acc !== 400) { throw new Error('wrong result: ' + acc); }
                return acc;
            })();
            """, strict: true), CreateStrictEngine);

        // The function of the row above with 36 more locals, which nothing touches: 40 bindings. 20,000 calls.
        var otherLocals = string.Join(", ", Enumerable.Range(0, 36).Select(static i => "v" + i));
        _largeNestingCall = IsolatedScript.Warm(Engine.PrepareScript($$"""
            (function() {
                function outer(n) {
                    function inner(x) { return x + step; }
                    var {{otherLocals}};
                    var step = n & 7;
                    var start = step * 2;
                    return inner(start);
                }
                var acc = 0;
                for (var i = 0; i < 20000; i++) {
                    acc = (acc + outer(i)) & 1023;
                }
                if (acc !== 80) { throw new Error('wrong result: ' + acc); }
                return acc;
            })();
            """, strict: true), CreateStrictEngine);

        // 4 params + 26 var locals = 30 bindings, and no inner function. 500 calls of 200 iterations, so the loop outweighs the set-up of a call.
        _manyBindingsOuter = IsolatedScript.Warm(Engine.PrepareScript("""
            (function() {
                function compute(a, b, c, d) {
                    var v0 = a + 1, v1 = b + 2, v2 = c + 3, v3 = d + 4;
                    var v4 = v0 + 1, v5 = v1 + 1, v6 = v2 + 1, v7 = v3 + 1;
                    var v8 = v4 + 1, v9 = v5 + 1, v10 = v6 + 1, v11 = v7 + 1;
                    var v12 = v8 + 1, v13 = v9 + 1, v14 = v10 + 1, v15 = v11 + 1;
                    var v16 = v12 + 1, v17 = v13 + 1, v18 = v14 + 1, v19 = v15 + 1;
                    var v20 = v16 + 1, v21 = v17 + 1, v22 = v18 + 1, v23 = v19 + 1;
                    var sum = 0;
                    for (var i = 0; i < 200; i++) {
                        v0 = (v0 + v13) & 1023;
                        sum = (sum + v0 + (i ^ v23)) & 1023;
                    }
                    return (sum + v20 + v21 + v22) & 1023;
                }
                var acc = 0;
                for (var j = 0; j < 500; j++) {
                    acc = (acc + compute(j & 7, 1, 2, 3)) & 1023;
                }
                if (acc !== 78) { throw new Error('wrong result: ' + acc); }
                return acc;
            })();
            """, strict: true), CreateStrictEngine);

        // The loop does not touch the class, so the row shows what the declaration does to the other locals.
        _outerWithClass = IsolatedScript.Warm(Engine.PrepareScript("""
            (function() {
                function outer(n) {
                    class Step {
                        constructor(by) { this.by = by; }
                        next(x) { return (x + this.by) & 1023; }
                    }
                    const step = new Step(n & 7);
                    let x = 0;
                    let sum = 0;
                    for (let i = 0; i < 200; i++) {
                        x = (x + i) & 1023;
                        sum = (sum + x) & 1023;
                    }
                    return step.next(sum);
                }
                var acc = 0;
                for (var j = 0; j < 500; j++) {
                    acc = (acc + outer(j)) & 1023;
                }
                if (acc !== 94) { throw new Error('wrong result: ' + acc); }
                return acc;
            })();
            """, strict: true), CreateStrictEngine);

        // 10,000 closures with two bindings, three calls each. The values stay in the small-integer cache.
        _recreatedClosureCalls = IsolatedScript.Warm(Engine.PrepareScript("""
            (function() {
                function advance(n) {
                    var step = function (a, b) { return (a + b) & 1023; };
                    n = step(n, 1);
                    n = step(n, 2);
                    return step(n, 3);
                }
                var acc = 0;
                for (var i = 0; i < 10000; i++) {
                    acc = advance(acc);
                }
                return acc;
            })();
            """, strict: true), CreateStrictEngine);

        // 10,000 callbacks with one binding, four calls each.
        _recreatedCallbackMap = IsolatedScript.Warm(Engine.PrepareScript("""
            (function() {
                var items = [1, 2, 3, 4];
                function twice() {
                    return items.map(x => x * 2);
                }
                var last;
                for (var i = 0; i < 10000; i++) {
                    last = twice();
                }
                return last;
            })();
            """, strict: true), CreateStrictEngine);

        // The three parameter rows make 300,000 calls, as ParamLocalCall does. The sum stays in the small-integer cache.
        _defaultParameterUsed = IsolatedScript.Warm(Engine.PrepareScript("""
            (function() {
                function add(a, b = 2) {
                    var sum = (a + b) & 1023;
                    return sum;
                }
                var acc = 0;
                for (var i = 0; i < 100000; i++) {
                    acc = add(acc);
                    acc = add(acc);
                    acc = add(acc);
                }
                if (acc !== 960) { throw new Error('wrong result: ' + acc); }
                return acc;
            })();
            """, strict: true), CreateStrictEngine);

        _defaultParameterNotUsed = IsolatedScript.Warm(Engine.PrepareScript("""
            (function() {
                function add(a, b = 2) {
                    var sum = (a + b) & 1023;
                    return sum;
                }
                var acc = 0;
                for (var i = 0; i < 100000; i++) {
                    acc = add(acc, 1);
                    acc = add(acc, 2);
                    acc = add(acc, 3);
                }
                if (acc !== 960) { throw new Error('wrong result: ' + acc); }
                return acc;
            })();
            """, strict: true), CreateStrictEngine);

        _restParameter = IsolatedScript.Warm(Engine.PrepareScript("""
            (function() {
                function add(a, ...rest) {
                    var sum = (a + rest[0] + rest.length) & 1023;
                    return sum;
                }
                var acc = 0;
                for (var i = 0; i < 100000; i++) {
                    acc = add(acc, 1, 2);
                    acc = add(acc, 2, 3);
                    acc = add(acc, 3, 4);
                }
                if (acc !== 896) { throw new Error('wrong result: ' + acc); }
                return acc;
            })();
            """, strict: true), CreateStrictEngine);

        // 10,000 rounds, one closure each. The assignment gives the closure its name, and the values of the loop
        // variable stay in the small-integer cache.
        _loopVariableClosures = IsolatedScript.Warm(Engine.PrepareScript("""
            (function() {
                var last;
                for (let i = 0; i < 10000; i++) {
                    last = () => i;
                }
                if (last() !== 9999) { throw new Error('wrong result: ' + last()); }
                return last;
            })();
            """, strict: true), CreateStrictEngine);

        // The two rows below make 10,000 closures as well: 100 passes over 100 values, which the script puts together
        // once.
        _forOfVariableClosures = IsolatedScript.Warm(Engine.PrepareScript("""
            (function() {
                var values = [];
                for (var n = 0; n < 100; n++) { values.push(n); }
                var last;
                for (var pass = 0; pass < 100; pass++) {
                    for (const value of values) {
                        last = () => value;
                    }
                }
                if (last() !== 99) { throw new Error('wrong result: ' + last()); }
                return last;
            })();
            """, strict: true), CreateStrictEngine);

        _forInVariableClosures = IsolatedScript.Warm(Engine.PrepareScript("""
            (function() {
                var table = {};
                for (var n = 0; n < 100; n++) { table['k' + n] = n; }
                var last;
                for (var pass = 0; pass < 100; pass++) {
                    for (const key in table) {
                        last = () => key;
                    }
                }
                if (last() !== 'k99') { throw new Error('wrong result: ' + last()); }
                return last;
            })();
            """, strict: true), CreateStrictEngine);
    }

    [Benchmark]
    public JsValue EmptyClosureCall() => _emptyClosureCall.Run();

    [Benchmark]
    public JsValue CapturedVarReadWrite() => _capturedVarReadWrite.Run();

    [Benchmark]
    public JsValue ParamLocalCall() => _paramLocalCall.Run();

    [Benchmark]
    public JsValue BlockConstCall() => _blockConstCall.Run();

    [Benchmark]
    public JsValue ManyLocalCall() => _manyLocalCall.Run();

    [Benchmark]
    public JsValue SloppyEmptyClosureCall() => _sloppyEmptyClosureCall.Run();

    [Benchmark]
    public JsValue SloppyCapturedVarReadWrite() => _sloppyCapturedVarReadWrite.Run();

    [Benchmark]
    public JsValue NestedDeclCall() => _nestedDeclCall.Run();

    [Benchmark]
    public JsValue LargeNestingCall() => _largeNestingCall.Run();

    [Benchmark]
    public JsValue ManyBindingsOuter() => _manyBindingsOuter.Run();

    [Benchmark]
    public JsValue OuterWithClass() => _outerWithClass.Run();

    [Benchmark]
    public JsValue RecreatedClosureCalls() => _recreatedClosureCalls.Run();

    [Benchmark]
    public JsValue RecreatedCallbackMap() => _recreatedCallbackMap.Run();

    [Benchmark]
    public JsValue DefaultParameterUsed() => _defaultParameterUsed.Run();

    [Benchmark]
    public JsValue DefaultParameterNotUsed() => _defaultParameterNotUsed.Run();

    [Benchmark]
    public JsValue RestParameter() => _restParameter.Run();

    [Benchmark]
    public JsValue LoopVariableClosures() => _loopVariableClosures.Run();

    [Benchmark]
    public JsValue ForOfVariableClosures() => _forOfVariableClosures.Run();

    [Benchmark]
    public JsValue ForInVariableClosures() => _forInVariableClosures.Run();
}
