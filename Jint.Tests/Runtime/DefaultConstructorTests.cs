#nullable enable

using Jint.Native;
using Jint.Native.Function;
using Jint.Native.Object;
using Jint.Runtime;
using Jint.Runtime.Interop;

namespace Jint.Tests.Runtime;

/// <summary>
/// A class that declares no constructor is constructed without running the body Jint synthesizes for it, and a
/// literal field initializer is stored without a call. Coverage does both the long way, so an engine that collects it
/// answers here what the short way must not change.
/// </summary>
public class DefaultConstructorTests
{
    private const string SixLevels = """
        class A { x = 1; } class B extends A { y = 2; } class C extends B { z = 3; }
        class D extends C { x2 = 1; } class E extends D { x3 = 1; } class F extends E { x4 = 1; }
        """;

    private const string SixLevelsWithoutFields = """
        class A { } class B extends A { } class C extends B { } class D extends C { } class E extends D { } class F extends E { }
        """;

    private const string SixLevelsWithConstructors = """
        class A { constructor() { this.x = 1; } }
        class B extends A { constructor() { super(); this.y = 2; } }
        class C extends B { constructor() { super(); this.z = 3; } }
        class D extends C { constructor() { super(); this.x2 = 1; } }
        class E extends D { constructor() { super(); this.x3 = 1; } }
        class F extends E { constructor() { super(); this.x4 = 1; } }
        """;

    /// <summary>The parent's object is a proxy, so each field a derived class defines leaves a trace.</summary>
    private const string TracedLevels = """
        class P {
            constructor() {
                log.push('P');
                return new Proxy({}, { defineProperty(t, k, d) { log.push(k); return Reflect.defineProperty(t, k, d); } });
            }
        }
        class Q extends P { a = 1; b = 'two'; }
        class R extends Q { c = null; d; e = -1; }
        """;

    private static Engine CreateEngine(bool longWay, Action<Options>? configure = null) => new(options =>
    {
        options.Coverage.Enabled = longWay;
        configure?.Invoke(options);
    });

    private static void ShouldBeTheSameBothWays(string setup, string script, string expected, Action<Engine>? prepare = null)
    {
        foreach (var longWay in new[] { true, false })
        {
            var engine = CreateEngine(longWay);
            prepare?.Invoke(engine);
            engine.Execute(setup);
            engine.Evaluate(script).ToString().Should().Be(expected, longWay ? "the synthesized body says so" : "it is what the synthesized body gives");
        }
    }

    [Test]
    public void ADefaultConstructorTakesNoEnvironment([Values] bool longWay)
    {
        var engine = CreateEngine(longWay);
        engine.Execute(SixLevels);
        engine.Execute("new F();");

        foreach (var name in new[] { "A", "B", "F" })
        {
            var parked = ((ScriptFunction) engine.Evaluate(name))._envReuse;
            (parked is not null).Should().Be(longWay);
        }
    }

    /// <summary>
    /// For each budget of statements, how far the construction came: an entry names the first budget that reaches a
    /// new state of the log, and the last one the budget that is enough.
    /// </summary>
    /// <remarks>Coverage charges a literal initializer differently, so these are fixed numbers.</remarks>
    [TestCase("class A { } class B extends A { }", "new A()", "2")]
    [TestCase("class A { } class B extends A { }", "new B()", "4")]
    [TestCase(SixLevels, "new A()", "3")]
    [TestCase(SixLevels, "new F()", "18")]
    [TestCase(SixLevelsWithoutFields, "new F()", "12")]
    [TestCase(SixLevelsWithConstructors, "new F()", "18")]
    [TestCase(TracedLevels, "new R()", "7:P 11:Pa 15:Pab 19:Pabc 22:Pabcd 27:Pabcde 28")]
    public void AConstructionStopsAtTheSameStatement(string setup, string script, string expected)
    {
        var steps = new List<string>();
        var before = "";
        var stopped = true;
        for (var limit = 1; stopped; limit++)
        {
            var budget = new StatementBudget();
            var engine = new Engine(options => options.AddConstraint(budget));
            engine.Execute("var log = [];" + setup);
            budget.Remaining = limit;
            stopped = Caught.Exception(() => engine.Evaluate(script)) is not null;
            budget.Remaining = int.MaxValue;

            var log = engine.Evaluate("log.join('')").AsString();
            if (log != before)
            {
                steps.Add($"{limit}:{log}");
                before = log;
            }

            if (!stopped)
            {
                steps.Add(limit.ToString(System.Globalization.CultureInfo.InvariantCulture));
            }
        }

        string.Join(" ", steps).Should().Be(expected);
    }

    [TestCase("new A()", 3)]
    [TestCase("new F()", 18)]
    public void TheStatementLimitCountsTheSame(string script, int statements)
    {
        for (var limit = statements - 1; limit <= statements; limit++)
        {
            var engine = new Engine(options => options.LimitStatements(limit));
            foreach (var declaration in SixLevels.Split('}'))
            {
                if (declaration.Trim().Length > 0)
                {
                    engine.Execute(declaration + "}");
                }
            }

            var exception = Caught.Exception(() => engine.Evaluate(script));
            (exception is StatementsCountOverflowException).Should().Be(limit < statements);
        }
    }

    private sealed class StatementBudget : Constraint
    {
        public int Remaining { get; set; } = int.MaxValue;

        public override void Reset()
        {
        }

        public override void Check()
        {
            if (Remaining-- <= 0)
            {
                throw new InvalidOperationException("budget");
            }
        }
    }

    /// <summary>
    /// The synthesized constructor is nowhere in the script, so its frame shows the class.
    /// </summary>
    [TestCase("class B extends null {}", "new B(1)", "TypeError|Not a constructor|    at B (<anonymous>:1:1)\n    at <anonymous>:2:11")]
    [TestCase("class A {} class B extends A {} Object.setPrototypeOf(B, {});", "new B(1)", "TypeError|Not a constructor|    at B (<anonymous>:1:12)\n    at <anonymous>:2:11")]
    [TestCase("class A {} class B extends A {} Object.setPrototypeOf(B, null);", "new B(1)", "TypeError|Not a constructor|    at B (<anonymous>:1:12)\n    at <anonymous>:2:11")]
    [TestCase("class E extends Error {} class B extends E {}", "throw new B('m')", "Error|m|    at B (<anonymous>:1:1)\n    at <anonymous>:2:17")]
    // A known gap: nothing keeps where super() is, so B is shown at 1:22, which is the constructor of A.
    [TestCase("class A { constructor() { throw new Error('m'); } } class B extends A {}", "new B(1)", "Error|m|    at A (<anonymous>:1:33)\n    at B (<anonymous>:1:22)\n    at <anonymous>:2:11")]
    [TestCase("class A { constructor() { return Object.freeze({}); } } class B extends A { y = 1; }", "new B()", "TypeError|Cannot define property y, object is not extensible|    at B (<anonymous>:1:81)\n    at <anonymous>:2:11")]
    [TestCase("class A { constructor() { return Object.freeze({}); } } class B extends A { y; }", "new B()", "TypeError|Cannot define property y, object is not extensible|    at B (<anonymous>:1:77)\n    at <anonymous>:2:11")]
    [TestCase("class A { constructor(o) { return o; } } class B extends A { #p = 1; } var o = new B({});", "new B(o)", "TypeError|Already present|    at B (<anonymous>:1:67)\n    at <anonymous>:2:11")]
    [TestCase("class A { constructor() { return 1; } } class B extends A {}", "String(new B() instanceof B)", "true")]
    public void AnErrorKeepsItsTextAndItsStack(string setup, string script, string expected)
    {
        var results = new List<string>();
        foreach (var longWay in new[] { true, false })
        {
            var engine = CreateEngine(longWay);
            results.Add(engine.Evaluate($"{setup}\ntry {{ {script} }} catch (e) {{ e.name + '|' + e.message + '|' + e.stack }}").ToString().Replace("\r\n", "\n"));
        }

        results.Should().Equal(expected, expected);
    }

    /// <summary>
    /// The built-in raises these where it has no engine at hand, and a host that catches <see cref="JavaScriptException"/>
    /// must not see the internal exception.
    /// </summary>
    [TestCase("class B extends Number {} B", "Symbol()")]
    [TestCase("class B extends Number { constructor(a) { super(a); } } B", "Symbol()")]
    [TestCase("class A extends String {} class B extends A {} B", "Symbol()")]
    [TestCase("class B extends Date {} B", "Symbol()")]
    [TestCase("class B extends Uint8Array { 0 = 10n } B", "2")]
    [TestCase("class B extends BigInt64Array { 0 = 1 } B", "2")]
    [TestCase("class B extends Map {} B", "1")]
    [TestCase("class B extends null {} B", "1")]
    public void AHostThatConstructsGetsAJavaScriptException(string definition, string argument)
    {
        var results = new List<string>();
        foreach (var longWay in new[] { true, false })
        {
            var engine = CreateEngine(longWay);
            var constructor = engine.Evaluate(definition);
            var value = engine.Evaluate(argument);
            var exception = Caught.Exception(() => engine.Construct(constructor, value)).Should().BeOfType<JavaScriptException>().Which;
            exception.Error.Get("name").AsString().Should().Be("TypeError");
            results.Add(exception.Message + exception.Location + exception.JavaScriptStackTrace);
        }

        results[1].Should().Be(results[0]);
        results[1].Should().Contain(" at ");
    }

    [Test]
    public void AnErrorRaisedWithoutAnEngineKeepsTheFramesOfTheConstruction() => ShouldBeTheSameBothWays(
        "class K extends Uint8Array { 0 = 10n; } function T(g) { try { g(); } catch (e) { return e.stack; } }",
        "T(function made() { new K(1); }).split('\\n').map(x => x.trim().split(' ')[1]).join()",
        "K,made,T,<anonymous>:1:1");

    public class ThrowingHost
    {
        public ThrowingHost() => throw new ArgumentException("bad");

        public ThrowingHost(double number) : this()
        {
        }
    }

    [Test]
    public void AHostExceptionOfAParentKeepsItsJavaScriptLocation([Values] bool viaScript)
    {
        var results = new List<string>();
        foreach (var longWay in new[] { true, false })
        {
            var engine = CreateEngine(longWay);
            engine.SetValue("Host", TypeReference.CreateTypeReference<ThrowingHost>(engine));
            var constructor = engine.Evaluate("class A extends Host {} class B extends A { x = 1; } B");
            var exception = Caught.Exception(() => _ = viaScript ? engine.Evaluate("new B()") : engine.Construct(constructor))!;

            exception.Should().BeOfType<ArgumentException>();
            JintException.TryGetJavaScriptLocation(exception, out var location).Should().BeTrue();
            results.Add(location.ToString() + exception.Data[JintExceptionDataKeys.CallStack]);
        }

        results[1].Should().Be(results[0]);
    }

    private sealed class UnlocatedThrower : Constructor
    {
        private readonly bool _primitive;

        public UnlocatedThrower(Engine engine, bool primitive) : base(engine, "Host")
        {
            _primitive = primitive;
        }

        public override ObjectInstance Construct(JsValue[] arguments, JsValue newTarget)
            => throw (_primitive ? new JavaScriptException(new JsString("x")) : new JavaScriptException(_engine.Intrinsics.Error, "x"));
    }

    /// <summary>
    /// A host constructor can throw a <see cref="JavaScriptException"/> that names no location. The class below it gives it
    /// one, and with it the stack, which a primitive has nowhere else.
    /// </summary>
    [Test]
    public void AJavaScriptExceptionWithoutALocationGetsTheOneOfTheClass(
        [Values] bool primitive,
        [Values] bool viaScript,
        [Values("class B extends Host { }", "class A extends Host { } class B extends A { }")] string definition)
    {
        var results = new List<string>();
        foreach (var longWay in new[] { true, false })
        {
            var engine = CreateEngine(longWay);
            engine.SetValue("Host", new UnlocatedThrower(engine, primitive));
            engine.Execute("Host.prototype = {}; " + definition);
            var constructor = engine.Evaluate("B");
            var exception = Caught.Exception(() => _ = viaScript ? engine.Evaluate("new B()") : engine.Construct(constructor));

            var error = exception.Should().BeOfType<JavaScriptException>().Which;
            error.Location.Should().NotBe(default(SourceLocation));
            error.JavaScriptStackTrace.Should().StartWith("    at B ");
            results.Add(error.Location + error.JavaScriptStackTrace);
        }

        results[1].Should().Be(results[0]);
    }

    [TestCase("class A { } A")]
    [TestCase("class A { } class B extends A { } class C extends B { x = [1]; } C")]
    public void TheExceptionOfAConstraintKeepsItsJavaScriptLocation(string definition)
    {
        var results = new List<string>();
        foreach (var longWay in new[] { true, false })
        {
            var log = "";
            for (var limit = 0; limit < 8; limit++)
            {
                var budget = new StatementBudget();
                var engine = CreateEngine(longWay, options => options.AddConstraint(budget));
                var constructor = engine.Evaluate(definition);
                budget.Remaining = limit;
                var exception = Caught.Exception(() => engine.Construct(constructor));
                log += $"{limit}: {exception?.GetType().Name} {exception?.Data[JintExceptionDataKeys.CallStack]}\n";
            }

            results.Add(log);
        }

        results[1].Should().Be(results[0]);
    }

    [TestCase("class K extends Number {}", "Symbol()", "TypeError")]
    [TestCase("class K extends Host {}", "1", "ArgumentException")]
    public void AnErrorAtTheEndOfALongChainDoesNotOverflowTheStack(string definition, string argument, string expected)
    {
        DedicatedThread.Run(
            () =>
            {
                foreach (var longWay in new[] { true, false })
                {
                    var engine = CreateEngine(longWay);
                    engine.SetValue("Host", TypeReference.CreateTypeReference<ThrowingHost>(engine));
                    engine.Execute(definition + " for (var i = 0; i < 3000; i++) { K = class extends K { }; }");

                    var exception = Caught.Exception(() => engine.Construct(engine.Evaluate("K"), engine.Evaluate(argument)));

                    var name = exception is JavaScriptException error ? error.Error.Get("name").AsString() : exception?.GetType().Name;
                    name.Should().Be(expected);
                }
            },
            maxStackSize: DedicatedThread.LargeStackSize);
    }

    /// <summary>
    /// A private method that cannot be added sets no node, so its error is at the last node that ran. That was in
    /// Jint's own source when the synthesized body of the class between ran last.
    /// </summary>
    [TestCase("class A { constructor() { return Object.freeze({}); } } class B extends A { } class C extends B { #m() { } }", "1:27")]
    [TestCase("function F(a) { return Object.freeze({}); } class B extends F { } class C extends B { #m() { } }", "1:17")]
    public void AnErrorOfAPrivateMethodIsAtTheLastNodeOfTheScript(string setup, string position)
    {
        foreach (var configure in new Action<Options>[] { _ => { }, options => options.Coverage.Enabled = true, options => options.Debugger.Enabled = true })
        {
            var stack = new Engine(configure).Evaluate(setup + "\ntry { new C(1); } catch (e) { e.stack; }").AsString();

            stack.Should().StartWith($"    at C (<anonymous>:{position})");
        }
    }

    /// <summary>
    /// "Let args be the List of arguments that was passed to this function" (step 14.a.iii of
    /// https://tc39.es/ecma262/#sec-runtime-semantics-classdefinitionevaluation), so no iterator is involved.
    /// </summary>
    [Test]
    public void TheArgumentsArePassedOnWithoutTheArrayIterator() => ShouldBeTheSameBothWays(
        "class A { constructor(a, b) { this.v = a + b; } } class B extends A {} class C extends B {}",
        "Array.prototype[Symbol.iterator] = function () { throw new Error('iterated'); }; new C(1, 2).v",
        "3");

    [Test]
    public void AParentThatWritesAndKeepsItsArgumentsObjectActsAsUnderItsOwnNew([Values("B", "Parent")] string constructor)
    {
        ShouldBeTheSameBothWays(
            $$"""
            var kept = [];
            function Parent(a) { arguments[0] = 'w' + a; kept.push(arguments); this.a = a; this.n = arguments.length; }
            class M extends Parent { m = 1; }
            class B extends M { b = 2; }
            function caller(p, q) {
                var made = new {{constructor}}(p, q);
                var spread = new {{constructor}}(...arguments);
                var reflected = Reflect.construct({{constructor}}, arguments);
                return [made.a, made.n, spread.a, reflected.a, p, q, arguments[0], arguments[1], arguments.length].join();
            }
            """,
            "caller('p', 'q') + '|' + caller('r', 's') + '|' + kept.map(k => k[0] + k[1] + k.length).join()",
            "wp,2,wp,wp,p,q,p,q,2|wr,2,wr,wr,r,s,r,s,2|wpq2,wpq2,wpq2,wrs2,wrs2,wrs2");
    }

    public class HostParent
    {
        public HostParent(string name, int number)
        {
            Text = name + number;
        }

        public string Text { get; }
    }

    [Test]
    public void AHostConstructorAsParentActsAsUnderItsOwnNew([Values("B", "Host")] string constructor) => ShouldBeTheSameBothWays(
        "class B extends Host {} function caller(p, q) { return new " + constructor + "(p, q).Text + arguments[0] + arguments[1]; }",
        "caller('n', 1) + caller('m', 2)",
        "n1n1m2m2",
        engine => engine.SetValue("Host", TypeReference.CreateTypeReference<HostParent>(engine)));

    [TestCase("class B extends Array { f = 1; }", "var b = new B(1, 2, 3); [b.length, b.map(x => x * 2).constructor === B, b.f].join()", "3,true,1")]
    [TestCase("class B extends Map { f = 1; }", "var b = new B([[1, 2]]); [b.get(1), b.f, b instanceof B].join()", "2,1,true")]
    [TestCase("class B extends Function { f = 1; }", "var b = new B('a', 'return a + 1'); [b(1), b.f, b instanceof B].join()", "2,1,true")]
    [TestCase("class A {} class M extends A { constructor() { super(); return 1; } } class B extends M {}", "try { new B(); } catch (e) { e.name; }", "TypeError")]
    [TestCase("class B extends Promise { }", "new B(() => {}) instanceof B", "true")]
    [TestCase("var log = []; class A { constructor(a) { this.a = a; } } var X = new Proxy(A, { construct(t, args, n) { log.push(args.length, n === B); return Reflect.construct(t, args, n); } }); class B extends X { f = 1; }",
        "var b = new B(5, 6); [b.a, b.f, b instanceof B, ...log].join()", "5,1,true,2,true")]
    [TestCase("class A { a = new.target; t = this.constructor.name; } class B extends A { }", "var b = new B(); [b.a, b.t].join()", ",B")]
    [TestCase("class A { constructor() { this.n = new.target.name; } } class B extends A { } class C extends B { }", "[new C().n, Reflect.construct(C, [], B).n].join()", "C,B")]
    [TestCase("class A { a = 1; } class Z { z = 1; } class B extends A { b = 1; }", "new B(); Object.setPrototypeOf(B, Z); Object.keys(new B()).join()", "z,b")]
    [TestCase("class A { a = 1; } class B extends A { b = 1; }", "B.prototype = 1; Object.setPrototypeOf(B.prototype, null); Object.getPrototypeOf(new B()) === B.prototype", "true")]
    public void AnyParentIsConstructedAsBefore(string setup, string script, string expected) => ShouldBeTheSameBothWays(setup, script, expected);

    [TestCase("a = 1; b = -0.5; c = 'text'; d = null; e = true; f = 10n; g = 1.5; h = undefined;", "[o.a, o.b, o.c, o.d, o.e, o.f, o.g, 'h' in o].join()", "1,-0.5,text,,true,10,1.5,true")]
    [TestCase("r = /a/g;", "o.r !== new K().r && o.r.test('a')", "true")]
    [TestCase("#p = 1; q = this.#p + 1; get p() { return this.#p; }", "[o.p, o.q].join()", "1,2")]
    [TestCase("accessor a = 1; accessor #b = 2; get b() { return this.#b; }", "o.a++; [o.a, o.b, new K().a].join()", "2,2,1")]
    [TestCase("['x' + 1] = 1; 7 = 'seven'; 'a b' = 2;", "[o.x1, o[7], o['a b'], Object.keys(o)].join()", "1,seven,2,7,x1,a b")]
    [TestCase("x = 1; x = 2;", "[o.x, Object.keys(o)].join()", "2,x")]
    [TestCase("f = function () {}; g = () => {}; h = class {};", "[o.f.name, o.g.name, o.h.name].join()", "f,g,h")]
    [TestCase("static s = 1; static #t = 'two'; static t() { return K.#t; } static { this.u = this.s + 1; }", "[K.s, K.t(), K.u].join()", "1,two,2")]
    [TestCase("@(() => v => v + 1) d = 1; e = 1;", "[o.d, o.e].join()", "2,1")]
    [TestCase("@(() => ({ init: v => v + 1 })) accessor d = 1; e = 1;", "[o.d, o.e].join()", "2,1")]
    public void AFieldGetsTheValueOfItsInitializer(string elements, string script, string expected) => ShouldBeTheSameBothWays(
        $"class Base {{ }} class K extends Base {{ {elements} }} var o = new K();", script, expected);

    [Test]
    public void ALiteralFieldNeedsNoFunction([Values] bool prepared)
    {
        const string Script = "class K { a = 1; b = 'b'; c = /c/; d; accessor e = 1; } K";
        var engine = new Engine();
        var constructor = prepared ? engine.Evaluate(Engine.PrepareScript(Script)) : engine.Evaluate(Script);

        ((ScriptFunction) constructor).Fields!.Select(x => x.Initializer is not null).Should().Equal(false, false, true, false, false);
        engine.Evaluate("var o = new K(); [o.a, o.b, o.c, o.d, o.e].join()").AsString().Should().Be("1,b,/c/,,1");
    }

    [Test]
    public void TheStrictestRecursionLimitLetsAConstructionThrough()
    {
        var engine = new Engine(options => options.Constraints.MaxRecursionDepth = 0);
        engine.Execute(SixLevels);

        engine.Evaluate("Object.keys(new F()).join()").AsString().Should().Be("x,y,z,x2,x3,x4");
    }

    [Test]
    public void AProfileThatStartsAfterTheClassStillListsTheInitializerOfALiteralField()
    {
        var engine = new Engine(options => options.Profiling.Enabled = true);
        engine.Execute("class A { a = 1; } class B extends A { b = 2; }");

        engine.Diagnostics.StartProfiling();
        engine.Execute("new B();");
        var profile = engine.Diagnostics.StopProfiling();

        // B, and the initializers of a and b
        profile.Events.Count.Should().Be(6);
    }

    /// <summary>
    /// Each default constructor calls the next one natively, with no statement of a script between them. With
    /// <see cref="Options.ConstraintOptions.MaxExecutionStackCount"/> the chain goes on on further threads, and without it
    /// the script gets a RangeError.
    /// </summary>
    [Test]
    public void AChainOfDefaultConstructorsDoesNotEndTheProcess([Values("", "f = 1;", "f = [];")] string field, [Values] bool hops, [Values] bool longWay)
    {
        const int Levels = 6_000;

        DedicatedThread.Run(
            () =>
            {
                var engine = CreateEngine(longWay, options =>
                {
                    if (hops)
                    {
                        options.Constraints.MaxExecutionStackCount = 100_000;
                    }
                });
                engine.Execute($"var K = class {{ {field} }}; for (var i = 0; i < {Levels}; i++) {{ K = class extends K {{ {field} }}; }}");

                var result = engine.Evaluate("try { typeof new K(); } catch (e) { e.name; }").AsString();
                result.Should().Be(hops ? "object" : "RangeError");

                engine.Evaluate("class S { s = 1; } class T extends S { } new T().s").AsNumber().Should().Be(1);
            },
            maxStackSize: 1024 * 1024);
    }
}
