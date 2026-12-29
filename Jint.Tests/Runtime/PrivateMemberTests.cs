#nullable enable

using Jint.Native;
using Jint.Runtime;
using Jint.Runtime.Interop;

namespace Jint.Tests.Runtime;

/// <summary>
/// A site that reads, writes, updates or calls a private member remembers what its name resolved to and where the
/// element was. These tests change both under a warmed site, and pin the text and the place of every error.
/// </summary>
public class PrivateMemberTests
{
    /// <summary>A class with each kind of private element, whose <c>run</c> has the statement under test on line 2.</summary>
    private static string Class(string statement) => $$"""
        class C { static run(o, v) {
        {{statement}}
          }
          #f = 1;
          #m(...a) { return a.length; }
          get #g() { return 7; }
          set #s(v) { this.#f = v; }
          #a = 1; get #gs() { return this.#a; } set #gs(v) { this.#a = v * 10; }
          static #sf = 3; static #sm() { return this.#sf; }
        }
        """;

    // A brand check that fails is reported where the statement or the expression around the access stands.
    [TestCase("return o.#f;", "{}", "Cannot read private member #f from an object whose class did not declare it", 0, 12)]
    [TestCase("v = [1, o.#f];", "{}", "Cannot read private member #f from an object whose class did not declare it", 4, 13)]
    [TestCase("return o.#f;", "5", "Cannot read private member #f from an object whose class did not declare it", 0, 12)]
    [TestCase("return o.#f;", "new Proxy(new C(), {})", "Cannot read private member #f from an object whose class did not declare it", 0, 12)]
    [TestCase("return o.#sf;", "new C()", "Cannot read private member #sf from an object whose class did not declare it", 0, 13)]
    [TestCase("return o.#s;", "new C()", "'#s' was defined without a getter", 0, 12)]
    [TestCase("return o.#f;", "undefined", "Cannot read properties of undefined (reading 'unknown')", 9, 11)]
    [TestCase("return o.#f.#f;", "{ }", "Cannot read private member #f from an object whose class did not declare it", 7, 14)]
    [TestCase("return o.p.#f;", "undefined", "Cannot read property 'p' of undefined", 7, 13)]
    [TestCase("return o?.#f;", "{}", "Cannot read private member #f from an object whose class did not declare it", 0, 13)]

    [TestCase("v = (o.#f = 2);", "{}", "Not found", 5, 9)]
    [TestCase("o.#f = 2;", "null", "Cannot convert undefined or null to object", 0, 4)]
    [TestCase("o.#m = 2;", "new C()", "Cannot set method", 0, 4)]
    [TestCase("o.#g = 2;", "new C()", "'#g' was defined without a setter", 0, 4)]

    [TestCase("v = (o.#f += 2);", "{}", "Cannot read private member #f from an object whose class did not declare it", 5, 14)]
    [TestCase("o.#s += 2;", "new C()", "'#s' was defined without a getter", 0, 9)]
    [TestCase("o.#m ||= 2; o.#m &&= 2;", "new C()", "Cannot set method", 12, 22)]
    [TestCase("o.#f ??= 2;", "undefined", "Cannot read property 'f' of undefined", 0, 10)]

    [TestCase("v = o.#f++;", "{}", "Cannot read private member #f from an object whose class did not declare it", 4, 10)]
    [TestCase("--o.#m;", "new C()", "Cannot set method", 0, 6)]
    [TestCase("o.#f++;", "undefined", "Cannot read property 'f' of undefined", 0, 6)]

    [TestCase("v = o.#m(1);", "{}", "Cannot read private member #m from an object whose class did not declare it", 4, 11)]
    [TestCase("v = o.#m();", "null", "Cannot read property 'm' of null", 4, 10)]
    [TestCase("v = o.#f(1);", "new C()", "Property 'f' of object is not a function", 4, 11)]
    [TestCase("v = o.#s();", "new C()", "'#s' was defined without a getter", 4, 10)]
    [TestCase("v = o?.#f(1);", "new C()", "Property 'f' of object is not a function", 4, 12)]
    public void AnErrorKeepsItsTextAndItsPlace(string statement, string target, string message, int start, int end)
    {
        var engine = new Engine();
        engine.Execute(Class(statement));

        // the second time over sites that have run, the last over sites that have also succeeded where they can
        for (var i = 0; i < 3; i++)
        {
            var error = Caught.Exception(() => engine.Evaluate($"C.run({target}, 0)")).Should().BeOfType<JavaScriptException>().Subject;
            error.Message.Should().Be(message);
            error.Error.Get("name").AsString().Should().Be("TypeError");
            var location = error.Location;
            (location.Start.Line, location.Start.Column, location.End.Column).Should().Be((2, start, end));

            engine.Execute("try { C.run(new C(), 0); } catch { }");
        }
    }

    [TestCase("return [o.#f, o.#f = 5, o.#f, o.#f += 2, o.#f++, ++o.#f, o.#f--, o.#f].join();", "1,5,5,7,7,9,9,8")]
    [TestCase("return [o.#gs, o.#gs = 5, o.#gs, o.#gs += 2, o.#gs++, --o.#gs, o.#gs].join();", "1,5,50,52,520,5209,52090")]
    [TestCase("return [o.#m(), o.#m(1), o.#m(1, 2, 3), o.#m(1, 2, 3, 4, 5), o.#m(...[1, 2]), o.#m?.(1), o?.#m(1)].join();", "0,1,3,5,2,1,1")]
    [TestCase("return [C.#sf, C.#sm(), C.#sf++, C.#sm(), C.#sf = 3].join();", "3,3,3,4,3")]
    [TestCase("return [#f in o, #m in o, #g in o, #s in o, #sf in o, #sf in C, #f in {}].join();", "true,true,true,true,false,true,false")]
    [TestCase("o.#f = null; return [o.#f ??= 0, o.#f ??= 1, o.#f ||= 2, o.#f ||= 3, o.#f &&= 4, o.#f].join();", "0,0,2,2,4,4")]
    [TestCase("o.#f = '7'; const old = o.#f++; o.#f += 'x'; o.#f += 'y'; return [typeof old, old, o.#f].join();", "number,7,8xy")]
    [TestCase("o.#f = 7n; o.#f++; o.#f **= 2n; return String(o.#f);", "64")]
    [TestCase("[o.#f, ...o.#gs] = [1, 2]; ({ o: o.#s } = { o: 6 }); for (o.#gs of [1, 2]); return [o.#f, o.#gs].join();", "6,20")]
    [TestCase("return eval('o.#f = 3; o.#gs = o.#m(1) + o.#f; [o.#gs, #f in o].join()');", "40,true")]
    [TestCase("return [undefined?.#f, null?.#m(v()), typeof o.#m, `${o.#f}`, o.#m`a${1}b`].join();", ",,function,1,2")]
    [TestCase("const it = { valueOf() { o.#f = 100; return 5; } }; return [o.#f += it, o.#f].join();", "6,6")]
    public void EachKindOfAccessGivesItsValue(string statement, string expected)
    {
        var engine = new Engine();
        engine.Execute(Class(statement));
        for (var i = 0; i < 3; i++)
        {
            engine.Evaluate("C.run(new C())").AsString().Should().Be(expected);
        }
    }

    /// <summary>
    /// Evaluating a class again gives it names of its own, and all its evaluations share the sites.
    /// </summary>
    [Test]
    public void ASiteResolvesItsNameForTheClassEvaluationThatRunsIt()
    {
        const string script = """
            function make(tag) {
              return class {
                #x = tag; #m() { return '#' + this.#x; }
                static read(o) { return o.#x; }
                static write(o) { return o.#x = tag + '!'; }
                static add(o) { return o.#x += '+'; }
                static update(o) { return o.#x++; }
                static call(o) { return o.#m(); }
                static has(o) { return #x in o; }
              };
            }
            var A = make('a'), B = make('b'), out = [];
            function attempt(f) { try { return f(); } catch (e) { return e.name; } }
            for (var i = 0; i < 3; i++) {
              for (var [K, other] of [[A, B], [B, A]]) {
                var o = new K();
                for (var site of ['read', 'call', 'write', 'add', 'has', 'update']) {
                  out.push(K[site](o), attempt(() => other[site](o)));
                }
              }
            }
            var expected = ['a', 'b'].flatMap(t => [t, '#' + t, t + '!', t + '!+', true, NaN].flatMap(v => [v, v === true ? false : 'TypeError']));
            out.every((v, i) => Object.is(v, expected[i % expected.length])) && out.length === 3 * expected.length ? 'ok' : out.join();
            """;
        new Engine().Evaluate(script).AsString().Should().Be("ok");
    }

    /// <summary>
    /// The operand runs the site again, for another evaluation of the class, between the read of the target and the store.
    /// </summary>
    [Test]
    public void AnOperandThatRunsTheSiteForAnotherClassLeavesItsNameAlone()
    {
        const string script = """
            function make(tag) {
              return class {
                #x = tag; #m(v) { return tag + v; }
                static assign(o, f) { o.#x = f(); return o.#x; }
                static add(o, f) { return o.#x += f(); }
                static call(o, f) { return o.#m(f()); }
                static or(o, f) { o.#x = null; o.#x ??= f(); return o.#x; }
              };
            }
            var A = make('a'), B = make('b'), out = [];
            for (var i = 0; i < 3; i++) {
              for (var site of ['assign', 'add', 'call', 'or']) out.push(A[site](new A(), () => B[site](new B(), () => A[site](new A(), () => 'z'))));
            }
            out.join();
            """;
        new Engine().Evaluate(script).AsString().Should().Be("z,abaz,abaz,z,z,abaz,abaz,z,z,abaz,abaz,z");
    }

    /// <summary>
    /// The place of an element in the list of its object is a hint only: here it differs from object to object, and
    /// some are no plain objects.
    /// </summary>
    [Test]
    public void AnElementIsFoundWhereverItsObjectHasIt()
    {
        const string script = """
            class Returns { constructor(o) { return o; } }
            class First extends Returns { #a = 'a'; #b = 'b'; #c = 'c'; #d = 'd'; #e = 'e'; static first(o) { return o.#a + o.#e; } }
            class Second extends Returns {
              #x; #y = 'y';
              constructor(o, x) { super(o); this.#x = x; }
              static read(o) { return o.#x; }
              static write(o, v) { o.#x = v; return o.#x + o.#y; }
              static call(o) { return o.#m(); }
              #m() { return 'm' + this.#x; }
            }
            var out = [];
            var targets = [{}, [], function () { }, new Proxy({}, {}), {}, new Map()];
            targets.forEach((o, i) => { if (i % 2 === 0) new First(o); new Second(o, i); if (i % 2 === 1) new First(o); });
            for (var round = 0; round < 2; round++) {
              targets.forEach((o, i) => out.push(Second.read(o) + Second.write(o, i) + Second.call(o) + First.first(o)));
            }
            out.join();
            """;
        new Engine().Evaluate(script).AsString().Should().Be(
            string.Join(",", Enumerable.Range(0, 12).Select(i => $"{i % 6}{i % 6}ym{i % 6}ae")));
    }

    [Test]
    public void AMemberIsMissingUntilTheConstructorOfItsClassHasRunSuper()
    {
        const string script = """
            var log = [];
            function attempt(f) { try { return String(f()); } catch (e) { return e.name; } }
            class Base { constructor() { log.push(this.probe?.()); } }
            class Leaf extends Base {
              #x = 1; #m() { return 'm'; }
              constructor(warm) { log.push(attempt(() => this.#x), attempt(() => this.#m())); super(); log.push(this.probe()); }
              probe() { return [attempt(() => this.#x), attempt(() => this.#m()), attempt(() => this.#x += 1), #x in this].join('/'); }
            }
            new Leaf(); new Leaf();
            log.join();
            """;
        const string once = "ReferenceError,ReferenceError,TypeError/TypeError/TypeError/false,1/m/2/true";
        new Engine().Evaluate(script).AsString().Should().Be($"{once},{once}");
    }

    [Test]
    public void TwoEnginesThatRunOnePreparedScriptKeepTheirOwnMembers()
    {
        var script = Engine.PrepareScript("""
            (function () {
              class C { #x = seed; #m() { return this.#x++; } run() { return [this.#m(), this.#m(), this.#x].join(); } }
              return new C().run();
            })();
            """);
        var first = new Engine().SetValue("seed", 1);
        var second = new Engine().SetValue("seed", 10);
        for (var i = 0; i < 3; i++)
        {
            first.Evaluate(script).AsString().Should().Be("1,2,3");
            second.Evaluate(script).AsString().Should().Be("10,11,12");
        }
    }

    /// <summary>
    /// A private field may hold any function, so a site of a call goes from one kind of callee to the next.
    /// </summary>
    [Test]
    public void ACallSiteFollowsTheFunctionThatTheFieldHolds()
    {
        const string script = """
            class C {
              #f; constructor(f) { this.#f = f; }
              one(a) { return this.#f(a); }
              none() { return this.#f(); }
              tail(n) { 'use strict'; return n === 0 ? this.#f(1) : this.#tail(n - 1); }
              #tail(n) { 'use strict'; return this.tail(n); }
            }
            var functions = [Math.abs, x => 'arrow' + x, function (x) { return 'this' + (this instanceof C) + x; }, String, Math.max.bind(null, 3), class { }];
            var out = [];
            for (var i = 0; i < 18; i++) {
              var c = new C(functions[(i >> 1) % 6]);
              for (var f of [() => c.one(-2), () => c.none(), () => c.tail(3)]) { try { out.push(f()); } catch (e) { out.push(e.name); } }
            }
            var round = out.slice(0, 36).join();
            [round, round === out.slice(36, 54).concat(out.slice(18, 36)).join() || out.slice(0, 18).join() === out.slice(36).join()].join(' ');
            """;
        var pairs = new[]
        {
            "2,NaN,1", "arrow-2,arrowundefined,arrow1", "thistrue-2,thistrueundefined,thistrue1",
            "-2,,1", "3,3,3", "TypeError,TypeError,TypeError",
        };
        new Engine().Evaluate(script).AsString().Should().Be(
            string.Join(",", pairs.SelectMany(static p => new[] { p, p })) + " true");
    }

    [Test]
    public void ARecursionThroughAPrivateMethodEndsInARangeError()
    {
        const string script = """
            class C { #m() { return 1 + this.#m(); } #n(a) { return 1 + this.#n(a); } run(k) { return k ? this.#m() : this.#n(1); } }
            [0, 1, 0, 1].map(k => { try { return new C().run(k); } catch (e) { return e.name; } }).join();
            """;
        new Engine().Evaluate(script).AsString().Should().Be("RangeError,RangeError,RangeError,RangeError");
    }

    /// <summary>A resolver of the host answers for a base that has no members, by name and in every kind of access.</summary>
    [Test]
    public void AReferenceResolverIsAskedAboutAPrivateMember()
    {
        var engine = new Engine(static options => options.SetReferenceResolver(NullPropagatingReferenceResolver.Instance));
        engine.Execute("""
            class C { #x = 1; static read(o) { return o.#x; } static deep(o) { return o.p.#x; } }
            """);
        for (var i = 0; i < 2; i++)
        {
            engine.Evaluate("C.read(undefined)").IsUndefined().Should().BeTrue();
            engine.Evaluate("C.deep({ })").IsUndefined().Should().BeTrue();
            engine.Evaluate("C.read(new C())").AsNumber().Should().Be(1);
        }
    }

    [Test]
    public void AnUpdateAndACompoundAssignmentUseTheOperatorsOfAHostValue()
    {
        var engine = new Engine(static options =>
        {
            options.Interop.Enabled = true;
            options.Interop.AllowOperatorOverloading = true;
        });
        engine.SetValue("start", new Meters(2));
        engine.SetValue("one", new Meters(1));
        engine.Evaluate("""
            class C { #x = start; run() { this.#x += one; this.#x++; return this.#x.Value; } }
            new C().run();
            """).AsNumber().Should().Be(13);
    }

    private sealed class Meters(int value)
    {
        public int Value { get; } = value;

        public static Meters operator +(Meters left, Meters right) => new(left.Value + right.Value);

        public static Meters operator ++(Meters operand) => new(operand.Value + 10);
    }
}
