using BenchmarkDotNet.Attributes;

namespace Jint.Benchmark;

/// <summary>
/// Class construction and member access on a six-deep inheritance chain, and on two small classes without
/// inheritance.
///
/// <para>Each row gets its own engine, built in <c>[GlobalSetup]</c> and warmed with that row's own
/// script and nothing else (<see cref="IsolatedScript"/>). The class declarations are a fixture every
/// row needs, so they are evaluated on each row's engine — a shared fixture is fine, a shared
/// <em>engine</em> is not.</para>
///
/// <para>This class previously used <c>[IterationSetup]</c> to rebuild the engine, which is the one
/// thing the benchmarking rules here forbid: it forces <c>InvocationCount=1</c> and <c>UnrollFactor=1</c>,
/// which leaks tiered-JIT warm-up into the measured iterations and made identical code report 2.489 ms
/// and 9.811 ms in different runs. Nothing needed it — every row's script is idempotent with respect to
/// engine state (the constructions allocate garbage, <c>GetSet</c> rewrites the same property, and the
/// class-declaration row runs inside an IIFE), so one engine per row serves all iterations. Engine
/// construction and warm-up stay out of the measurement as a result.</para>
///
/// <para>The rows on <c>Point</c> and <c>Counter</c> loop inside the script, so the member access or the
/// construction is most of what they measure, and check their result. <see cref="PublicFieldRead"/> is the
/// control of the private-member rows: the loop of <see cref="PrivateFieldRead"/> on a public field of the same
/// object.</para>
/// </summary>
[MemoryDiagnoser]
public class ClassBenchmark
{
    private const string ClassFixture = """
                                        class A { x = 1; };
                                        class B extends A { y = 2; };
                                        class C extends B { z = 3; };
                                        class D extends C { x2 = 1; };
                                        class E extends D { x3 = 1; };
                                        class F extends E { x4 = 1; }
                                        """;

    /// <summary>
    /// The instances built first are thrown away: a constructor gives its first few objects a property
    /// dictionary, and an object of a class that a program uses a lot has a shared layout.
    /// </summary>
    private const string SmallClassFixture = """
                                             class Point {
                                                 constructor(x, y) { this.x = x; this.y = y; }
                                                 getX() { return this.x; }
                                                 get x2() { return this.x; }
                                             }
                                             class Counter {
                                                 #x = 1;
                                                 x = 1;
                                                 #m() { return 1; }
                                                 readPrivate(n) { var t = 0; for (var i = 0; i < n; i++) t += this.#x; return t; }
                                                 readPublic(n) { var t = 0; for (var i = 0; i < n; i++) t += this.x; return t; }
                                                 writePrivate(n, v) { this.#x = 0; for (var i = 0; i < n; i++) this.#x = v; return this.#x; }
                                                 callPrivate(n) { var t = 0; for (var i = 0; i < n; i++) t += this.#m(); return t; }
                                             }
                                             for (var w = 0; w < 32; w++) { new Point(1, 2); new Counter(); }
                                             var point = new Point(1, 2);
                                             var counter = new Counter();
                                             """;

    private const int LoopIterations = 20_000;

    private IsolatedScript _constructSimple;
    private IsolatedScript _constructDeepInheritance;
    private IsolatedScript _getSet;
    private IsolatedScript _reEvaluateClassDeclarations;
    private IsolatedScript _constructWithParams;
    private IsolatedScript _privateFieldRead;
    private IsolatedScript _privateFieldWrite;
    private IsolatedScript _privateMethodCall;
    private IsolatedScript _publicFieldRead;
    private IsolatedScript _trivialGetterCall;
    private IsolatedScript _trivialAccessorRead;

    private static Engine CreateEngine()
    {
        var engine = new Engine();
        engine.Execute(ClassFixture);
        engine.Execute("const target = new F();");
        return engine;
    }

    private static Engine CreateSmallClassEngine()
    {
        var engine = new Engine();
        engine.Execute(SmallClassFixture);
        return engine;
    }

    /// <summary>A row that compares the value of <paramref name="expression"/> with the one it must have.</summary>
    private static IsolatedScript Checked(string expression, int expected) => IsolatedScript.Warm(
        $$"""
        (function () {
            var result = {{expression}};
            if (result !== {{expected}}) throw new Error('unexpected result ' + result);
            return result;
        })();
        """,
        CreateSmallClassEngine);

    /// <summary>A <see cref="Checked"/> row that adds up <paramref name="read"/>, a member of <c>p</c>.</summary>
    private static IsolatedScript SumOverPoint(string read) => Checked(
        $$"""
        (function (p) {
                var t = 0;
                for (var i = 0; i < {{LoopIterations}}; i++) t += {{read}};
                return t;
            })(point)
        """,
        LoopIterations);

    [GlobalSetup]
    public void Setup()
    {
        _constructSimple = IsolatedScript.Warm("new A();", CreateEngine);
        _constructDeepInheritance = IsolatedScript.Warm("new F();", CreateEngine);
        _getSet = IsolatedScript.Warm("target.x4 = 42; target.x4;", CreateEngine);

        // the dom.js / class-factory shape: one engine re-evaluates the same prepared script that
        // declares classes; member definitions come from the per-engine cache while class
        // identities, prototypes, private state and static-block effects stay per-evaluation
        _reEvaluateClassDeclarations = IsolatedScript.Warm(
            """
            (function () {
                class Node {
                    #tag = 'node';
                    static VERSION = 1;
                    static { this.registry = []; }
                    constructor(name) { this.name = name; this.children = []; }
                    appendChild(child) { this.children.push(child); return child; }
                    get childCount() { return this.children.length; }
                    set alias(value) { this.name = value; }
                    describe() { return this.#tag + ':' + this.name; }
                    static create(name) { return new Node(name); }
                }
                class Element extends Node {
                    describe() { return 'element:' + super.describe(); }
                }
                const e = new Element('div');
                e.appendChild(Node.create('span'));
                e.alias = 'main';
                return e.describe() + '/' + e.childCount + '/' + Element.VERSION;
            })();
            """,
            CreateEngine);

        _constructWithParams = Checked(
            $$"""
            (function (x, y) {
                    var p;
                    for (var i = 0; i < {{LoopIterations / 2}}; i++) p = new Point(x, y);
                    return p.x * 10 + p.y;
                })(3, 4)
            """,
            34);

        _privateFieldRead = Checked($"counter.readPrivate({LoopIterations})", LoopIterations);
        _privateFieldWrite = Checked($"counter.writePrivate({LoopIterations}, 7)", 7);
        _privateMethodCall = Checked($"counter.callPrivate({LoopIterations})", LoopIterations);
        _publicFieldRead = Checked($"counter.readPublic({LoopIterations})", LoopIterations);
        _trivialGetterCall = SumOverPoint("p.getX()");
        _trivialAccessorRead = SumOverPoint("p.x2");
    }

    [Benchmark]
    public void ConstructSimple()
    {
        for (var i = 0; i < 400_000; ++i)
        {
            _constructSimple.Run();
        }
    }

    [Benchmark]
    public void ConstructDeepInheritance()
    {
        for (var i = 0; i < 80_000; ++i)
        {
            _constructDeepInheritance.Run();
        }
    }

    [Benchmark]
    public void GetSet()
    {
        for (var i = 0; i < 500_000; ++i)
        {
            _getSet.Run();
        }
    }

    [Benchmark]
    public void ReEvaluateClassDeclarations()
    {
        for (var i = 0; i < 40_000; ++i)
        {
            _reEvaluateClassDeclarations.Run();
        }
    }

    /// <summary><c>new Point(x, y)</c>, whose constructor stores two fields.</summary>
    [Benchmark]
    public void ConstructWithParams() => _constructWithParams.Run();

    /// <summary>A method that reads <c>this.#x</c> in a loop.</summary>
    [Benchmark]
    public void PrivateFieldRead() => _privateFieldRead.Run();

    /// <summary>A method that writes <c>this.#x</c> in a loop.</summary>
    [Benchmark]
    public void PrivateFieldWrite() => _privateFieldWrite.Run();

    /// <summary>A method that calls <c>this.#m()</c> in a loop.</summary>
    [Benchmark]
    public void PrivateMethodCall() => _privateMethodCall.Run();

    /// <summary>The control of the private rows: the same loop, reading <c>this.x</c>.</summary>
    [Benchmark]
    public void PublicFieldRead() => _publicFieldRead.Run();

    /// <summary>A method that only returns a field, <c>getX() { return this.x; }</c>.</summary>
    [Benchmark]
    public void TrivialGetterCall() => _trivialGetterCall.Run();

    /// <summary>The same as an accessor, <c>get x2() { return this.x; }</c>.</summary>
    [Benchmark]
    public void TrivialAccessorRead() => _trivialAccessorRead.Run();
}
