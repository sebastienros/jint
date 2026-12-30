using BenchmarkDotNet.Attributes;
using Jint.Native;

namespace Jint.Benchmark;

/// <summary>
/// Isolates top-level (global binding) variable access — the stopwatch.js shape where loop
/// counters and state live as global-object properties and every read/write pays a property
/// dictionary lookup. LocalVarLoop is the fixed-slot ceiling/guard for the same operations.
///
/// <para><b>Engine isolation.</b> Every row gets its own engine — built by <c>CreateEngine</c>, which
/// re-runs the global-declaration fixture so each engine owns its own <c>gx</c>/<c>gy</c>/… — and warmed
/// with its own script and nothing else (see <see cref="IsolatedScript"/>). It used to be one engine
/// warmed with all five scripts, which is the worst possible arrangement for a class about global
/// bindings: every row wrote the other rows' globals on the one global object they all shared, and each
/// row was additionally measured on the others' handler-tree, call-site and identifier-cache state. The
/// rows still measure warm access, and engine construction and warm-up stay in <c>[GlobalSetup]</c>,
/// outside the measurement. <b>Numbers from this class are not comparable to any published before the
/// harness changed.</b></para>
///
/// <para><b>The rows for script-level <c>let</c> and <c>const</c> build their engine inside the operation.</b>
/// A script that declares a top-level <c>let</c> cannot run twice in one engine, so
/// <see cref="GlobalLetLoop"/>, <see cref="GlobalLetWriteLoop"/>, <see cref="GlobalConstReadInFunction"/> and
/// <see cref="TopLevelConstArrowCall"/> each evaluate a script that was prepared once on a new engine, as
/// <see cref="DromaeoBenchmark"/> does. <see cref="GlobalVarLoopFreshEngine"/> is <see cref="GlobalLetLoop"/>
/// with <c>var</c> for <c>let</c> and the same set-up: compare those two with each other, not with
/// <see cref="GlobalVarLoop"/>. It is also the control row for a change to lexical bindings.</para>
///
/// <para><b><see cref="ManySmallLexicalScripts"/> is the price of declaring.</b> The rows above declare once and
/// then read and write many times, so they cannot see what a declaration costs. This one runs
/// <see cref="SmallScripts"/> prepared scripts on one engine, each of which declares three names of its own and
/// uses them once or twice, as a REPL, a notebook or a page with many inline scripts does. There are that many,
/// so that building the engine is a small part of the operation. <see cref="ManySmallVarScripts"/> is the same
/// with <c>var</c>, and the control.</para>
///
/// <para><b>The rows that start with Deep read a binding from more than four scopes away</b>, because five functions
/// lie between the loop and the binding, as bundled code nests them. All run the same functions and the same loop,
/// and differ in where <c>step</c> and <c>mask</c> are declared: <see cref="DeepGlobalConstRead"/> has them as
/// <c>const</c> of the script, <see cref="DeepGlobalVarRead"/> as properties of the global object, where built-ins
/// such as <c>Math</c> are too, and <see cref="DeepLocalRead"/> as locals of a function around the five.
/// <see cref="DeepOwnLocalRead"/> has them in the function with the loop and is the control: nothing lies between.</para>
///
/// <para><b><see cref="BlockWithFunctionRead"/> enters a new block scope in each iteration</b>, which declares a
/// function, and reads two top-level <c>const</c> once from inside it: the environment between the reader and the
/// script is another one each time. <see cref="BlockWithLocalsRead"/> is the control, with a local in place of the
/// function.</para>
/// </summary>
[MemoryDiagnoser]
[HideColumns("Error", "Gen0", "Gen1", "Gen2")]
public class GlobalAccessBenchmarks
{
    private IsolatedScript _globalVarLoop;
    private IsolatedScript _localVarLoop;
    private IsolatedScript _globalUpdateLoop;
    private IsolatedScript _nestedGlobalReadLoop;
    private IsolatedScript _nestedGlobalWriteLoop;
    private IsolatedScript _inheritedGlobalReadLoop;
    private IsolatedScript _inheritedGlobalDestructureLoop;

    private Prepared<Script> _globalVarLoopFreshEngine;
    private Prepared<Script> _globalLetLoop;
    private Prepared<Script> _globalLetWriteLoop;
    private Prepared<Script> _globalConstReadInFunction;
    private Prepared<Script> _topLevelConstArrowCall;
    private Prepared<Script> _deepGlobalConstRead;
    private Prepared<Script> _deepGlobalVarRead;
    private Prepared<Script> _deepLocalRead;
    private Prepared<Script> _deepOwnLocalRead;
    private Prepared<Script> _blockWithFunctionRead;
    private Prepared<Script> _blockWithLocalsRead;

    private const int SmallScripts = 500;

    private Prepared<Script>[] _manySmallLexicalScripts;
    private Prepared<Script>[] _manySmallVarScripts;

    /// <summary>Builds a fresh engine carrying the fixture every row needs, and nothing else.</summary>
    private static Engine CreateEngine()
    {
        var engine = new Engine(static options => options.Strict = true);
        engine.Execute("var gx = 0; var gy = 0; var gz = 0; var gobj = null; var gsum = 0; var gval = 0;");
        return engine;
    }

    /// <summary>
    /// The fixture for the two inherited-name rows, and for them alone: a prototype on the global object
    /// carrying names that resolve as bare identifiers without being own properties of the global — the
    /// shape a host gets from projecting an object as the global's [[Prototype]]. Installing it in
    /// <see cref="CreateEngine"/> instead would change what every other row measures, since their own
    /// identifier misses would start walking a prototype chain.
    /// </summary>
    private static Engine CreateEngineWithGlobalPrototype()
    {
        var engine = CreateEngine();
        engine.Execute("Object.setPrototypeOf(globalThis, { ipg: 1, set ist(v) { }, get ist() { return 1; } });");
        return engine;
    }

    /// <summary>
    /// The engine of one operation of a fresh-engine row. It has no fixture: the <c>var gx</c> of
    /// <see cref="CreateEngine"/> would make a script that declares <c>let gx</c> a SyntaxError.
    /// </summary>
    private static Engine CreateFreshEngine() => new(static options => options.Strict = true);

    /// <summary>
    /// The loop of <see cref="GlobalVarLoop"/>, with its variables declared by the script itself. The counter
    /// is declared with the others, so that no loop scope comes between the loop and the bindings.
    /// </summary>
    private static Prepared<Script> PrepareDeclaredGlobalLoop(string declarationKeyword) => Engine.PrepareScript($$"""
        {{declarationKeyword}} gx = 0, gy = 0, gz = 0, gi = 0;
        for (gi = 0; gi < 200000; gi++) {
            gz = gx ^ gy;
            gx = (gx + 1) & 1023;
            gy = (gy + (gz & 3)) & 2047;
        }
        if (gz !== 1671) { throw new Error('wrong result: ' + gz); }
        gz;
        """, strict: true);

    /// <summary>
    /// Every function has a local that the next one reads, so that none of the five scopes is empty: a walk skips those.
    /// The loop has no scope of its own.
    /// </summary>
    private static string DeepReadLoop(string innermostDeclaration = "") => $$"""
        (function () {
            const a = 1;
            return (function () {
                const b = a + 1;
                return (function () {
                    const c = b + 1;
                    return (function () {
                        const d = c + 1;
                        return (function () {
                            {{innermostDeclaration}}
                            var sum = d - 4;
                            for (var i = 0; i < 100000; i++) { sum = (sum + step) & mask; }
                            if (sum !== 608) { throw new Error('wrong result: ' + sum); }
                            return sum;
                        })();
                    })();
                })();
            })();
        })();
        """;

    /// <summary>
    /// The block's own declaration is not used, so that the two rows differ in the scope alone.
    /// </summary>
    private static Prepared<Script> PrepareBlockRead(string declaration) => Engine.PrepareScript($$"""
        const step = 7, mask = 1023;
        (function () {
            var sum = 0;
            for (var i = 0; i < 100000; i++) {
                {{declaration}}
                sum = (sum + step) & mask;
            }
            if (sum !== 608) { throw new Error('wrong result: ' + sum); }
            return sum;
        })();
        """, strict: true);

    /// <summary>
    /// Scripts that differ only in the number at the end of their names, because a name can be declared once per engine.
    /// </summary>
    private static Prepared<Script>[] PrepareSmallScripts(string variableKeyword, string constantKeyword)
    {
        var scripts = new Prepared<Script>[SmallScripts];
        for (var i = 0; i < scripts.Length; i++)
        {
            scripts[i] = Engine.PrepareScript($$"""
                {{variableKeyword}} a{{i}} = {{i}}, b{{i}} = a{{i}} + 1;
                {{constantKeyword}} c{{i}} = a{{i}} + b{{i}};
                c{{i}};
                """, strict: true);
        }

        return scripts;
    }

    private static JsValue RunAll(Prepared<Script>[] scripts)
    {
        var engine = CreateFreshEngine();
        JsValue result = JsValue.Undefined;
        foreach (var script in scripts)
        {
            result = engine.Evaluate(script);
        }

        return result;
    }

    [GlobalSetup]
    public void Setup()
    {
        _globalVarLoop = IsolatedScript.Warm(Engine.PrepareScript("""
            gx = 0; gy = 0; gz = 0;
            for (var gi = 0; gi < 200000; gi++) {
                gz = gx ^ gy;
                gx = (gx + 1) & 1023;
                gy = (gy + (gz & 3)) & 2047;
            }
            gz;
            """, strict: true), CreateEngine);

        _localVarLoop = IsolatedScript.Warm(Engine.PrepareScript("""
            (function() {
                var x = 0, y = 0, z = 0;
                for (var i = 0; i < 200000; i++) {
                    z = x ^ y;
                    x = (x + 1) & 1023;
                    y = (y + (z & 3)) & 2047;
                }
                return z;
            })();
            """, strict: true), CreateEngine);

        // Update-expression heavy: gx++, gy++, and the gi++/go++ loop counters are all global
        // UpdateExpressions, which #2507 did not cache (it cached reads and simple assignments). The
        // counters stay in the small-integer cache (reset each outer iteration) so the measurement is
        // the binding-resolution cost, not JsNumber boxing — the stopwatch.js shape (x<1021, y<383).
        _globalUpdateLoop = IsolatedScript.Warm(Engine.PrepareScript("""
            gx = 0; gy = 0;
            for (var go = 0; go < 1000; go++) {
                for (var gi = 0; gi < 1000; gi++) { gx++; gy++; }
                gx = 0; gy = 0;
            }
            gx + gy;
            """, strict: true), CreateEngine);

        // Global reads from a NESTED lexical scope (let-header loop + const body): the validator
        // cannot take the hop-0 identity arm and re-walks the chain with shadow probes per read —
        // the stopwatch-modern shape where the most-referenced binding (`sw`) is a global reached
        // from two levels of loop scope.
        _nestedGlobalReadLoop = IsolatedScript.Warm(Engine.PrepareScript("""
            gobj = { n: 0 };
            gsum = 0;
            (function () {
                var t = 0;
                for (let r = 0; r < 20; r++) {
                    for (let i = 0; i < 10000; i++) {
                        const a = gobj;
                        const b = gobj;
                        t = (t + (a === b ? 1 : 0)) & 1023;
                    }
                }
                return t;
            })();
            """, strict: true), CreateEngine);

        _nestedGlobalWriteLoop = IsolatedScript.Warm(Engine.PrepareScript("""
            gval = 0;
            (function () {
                for (let r = 0; r < 20; r++) {
                    for (let i = 0; i < 10000; i++) {
                        gval = i & 1023;
                    }
                }
                return gval;
            })();
            """, strict: true), CreateEngine);

        // The two rows below are the only ones that leave the global object's own properties. Every
        // other row in this class resolves to a name the global owns, so none of them ever reaches the
        // prototype-chain lane the global environment record is spec'd around — a gap worth closing,
        // because that lane is what a host projecting an object as the global's [[Prototype]] runs on.

        // Reads that go out through a Reference — typeof and a call are the two shapes — enter
        // GetBindingValue with a Key. The name is never shadowed, so the miss repeats on every read.
        _inheritedGlobalReadLoop = IsolatedScript.Warm(Engine.PrepareScript("""
            (function () {
                var t;
                for (var i = 0; i < 200000; i++) { t = typeof ipg; }
                return t;
            })();
            """, strict: true), CreateEngineWithGlobalPrototype);

        // A destructuring assignment target resolves through ResolveBinding, the other Key-only entry
        // point into the record. The target is an inherited accessor, so the assignment runs the setter
        // rather than shadowing the name, and the own-property miss repeats too.
        _inheritedGlobalDestructureLoop = IsolatedScript.Warm(Engine.PrepareScript("""
            var isrc = [7];
            (function () {
                for (var i = 0; i < 50000; i++) { [ist] = isrc; }
            })();
            """, strict: true), CreateEngineWithGlobalPrototype);

        _globalVarLoopFreshEngine = PrepareDeclaredGlobalLoop("var");
        _globalLetLoop = PrepareDeclaredGlobalLoop("let");

        // One write of a top-level let and two reads of top-level const per iteration, from inside the
        // scope of the loop's own let: the bindings are one hop away, where GlobalLetLoop has them at none.
        _globalLetWriteLoop = Engine.PrepareScript("""
            const step = 7;
            const mask = 1023;
            let acc = 0;
            for (let i = 0; i < 200000; i++) {
                acc = (acc + step) & mask;
            }
            if (acc !== 192) { throw new Error('wrong result: ' + acc); }
            acc;
            """, strict: true);

        // The toBase64Table[...] shape of dromaeo-string-base64-modern: a function that indexes a top-level
        // const string. The loop runs in a function with a local counter, so that the bindings under test
        // are read and written by encode alone.
        _globalConstReadInFunction = Engine.PrepareScript("""
            const table = 'ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/';
            const mask = 63;
            let last = '';
            function encode(n) { last = table[n & mask]; }
            (function () {
                for (var i = 0; i < 100000; i++) { encode(i); }
            })();
            if (last !== 'f') { throw new Error('wrong result: ' + last); }
            last;
            """, strict: true);

        // The callee is a top-level const: 50,000 calls from top level, then 50,000 from inside a function.
        _topLevelConstArrowCall = Engine.PrepareScript("""
            const f = (a, b) => a + b;
            let total = 0;
            for (let i = 0; i < 50000; i++) { total = f(total, 1) & 1023; }
            function run() {
                let sum = 0;
                for (let i = 0; i < 50000; i++) { sum = f(sum, 1) & 1023; }
                return sum;
            }
            const inner = run();
            if (total !== 848 || inner !== 848) { throw new Error('wrong result: ' + total + ', ' + inner); }
            total;
            """, strict: true);

        const string Declaration = "const step = 7, mask = 1023;";
        _deepGlobalConstRead = Engine.PrepareScript(Declaration + DeepReadLoop(), strict: true);
        _deepGlobalVarRead = Engine.PrepareScript("var step = 7, mask = 1023;" + DeepReadLoop(), strict: true);
        _deepLocalRead = Engine.PrepareScript("(function () { " + Declaration + " return " + DeepReadLoop() + " })();", strict: true);
        _deepOwnLocalRead = Engine.PrepareScript(DeepReadLoop(Declaration), strict: true);

        _blockWithFunctionRead = PrepareBlockRead("function local() { }");
        _blockWithLocalsRead = PrepareBlockRead("const local = null;");

        _manySmallLexicalScripts = PrepareSmallScripts("let", "const");
        _manySmallVarScripts = PrepareSmallScripts("var", "var");
    }

    [Benchmark]
    public JsValue GlobalVarLoop() => _globalVarLoop.Run();

    [Benchmark]
    public JsValue LocalVarLoop() => _localVarLoop.Run();

    [Benchmark]
    public JsValue GlobalUpdateLoop() => _globalUpdateLoop.Run();

    [Benchmark]
    public JsValue NestedGlobalReadLoop() => _nestedGlobalReadLoop.Run();

    [Benchmark]
    public JsValue NestedGlobalWriteLoop() => _nestedGlobalWriteLoop.Run();

    [Benchmark]
    public JsValue InheritedGlobalReadLoop() => _inheritedGlobalReadLoop.Run();

    [Benchmark]
    public JsValue InheritedGlobalDestructureLoop() => _inheritedGlobalDestructureLoop.Run();

    [Benchmark]
    public JsValue GlobalVarLoopFreshEngine() => CreateFreshEngine().Evaluate(_globalVarLoopFreshEngine);

    [Benchmark]
    public JsValue GlobalLetLoop() => CreateFreshEngine().Evaluate(_globalLetLoop);

    [Benchmark]
    public JsValue GlobalLetWriteLoop() => CreateFreshEngine().Evaluate(_globalLetWriteLoop);

    [Benchmark]
    public JsValue GlobalConstReadInFunction() => CreateFreshEngine().Evaluate(_globalConstReadInFunction);

    [Benchmark]
    public JsValue TopLevelConstArrowCall() => CreateFreshEngine().Evaluate(_topLevelConstArrowCall);

    [Benchmark]
    public JsValue DeepGlobalConstRead() => CreateFreshEngine().Evaluate(_deepGlobalConstRead);

    [Benchmark]
    public JsValue DeepGlobalVarRead() => CreateFreshEngine().Evaluate(_deepGlobalVarRead);

    [Benchmark]
    public JsValue DeepLocalRead() => CreateFreshEngine().Evaluate(_deepLocalRead);

    [Benchmark]
    public JsValue DeepOwnLocalRead() => CreateFreshEngine().Evaluate(_deepOwnLocalRead);

    [Benchmark]
    public JsValue BlockWithFunctionRead() => CreateFreshEngine().Evaluate(_blockWithFunctionRead);

    [Benchmark]
    public JsValue BlockWithLocalsRead() => CreateFreshEngine().Evaluate(_blockWithLocalsRead);

    [Benchmark]
    public JsValue ManySmallLexicalScripts() => RunAll(_manySmallLexicalScripts);

    [Benchmark]
    public JsValue ManySmallVarScripts() => RunAll(_manySmallVarScripts);
}
