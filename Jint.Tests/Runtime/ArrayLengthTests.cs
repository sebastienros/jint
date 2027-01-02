#nullable enable

using Jint.Native;
using Jint.Runtime;

namespace Jint.Tests.Runtime;

/// <summary>
/// The length of an array is a raw number until something reads it as a value, and <c>array.push(x)</c> makes no result
/// when it is a statement. Neither may show. Each script runs its sites several times, because a call site takes the
/// short way from its second call on.
/// </summary>
public class ArrayLengthTests
{
    // past the numbers the engine keeps ready, so that every length is an object of its own
    private const int Long = 20_000;

    private static string Run(string body)
    {
        using var engine = new Engine(options => options.Strict = true);
        return engine.Evaluate("(function () {\n" + body + "\n})()").ToString();
    }

    [Test]
    public void PushingAndPoppingALongArrayMakesNoNumbers()
    {
        using var engine = new Engine();
        engine.Execute($$"""
            var a = new Array({{Long}}).fill(null), o = {};
            function run(n) { for (let i = 0; i < n; i++) { a.push(o); a.pop(); } }
            function read(n) { let last = 0; for (let i = 0; i < n; i++) { last = a.length; } return last; }
            """);

        Allocated(engine, "run").Should().BeLessThan(1_000);
        Allocated(engine, "read").Should().BeLessThan(1_000);
    }

    private static long Allocated(Engine engine, string name)
    {
        var function = engine.GetValue(name);
        engine.Call(function, JsNumber.Create(1_000));
        var before = GC.GetAllocatedBytesForCurrentThread();
        engine.Call(function, JsNumber.Create(1_000));
        return GC.GetAllocatedBytesForCurrentThread() - before;
    }

    [TestCase("var x = a.push(i); r.push(x);", "1,2,3,4")]
    [TestCase("r.push(a.push(i));", "1,2,3,4")]
    [TestCase("if (a.push(i) === i + 1) r.push('y');", "y,y,y,y")]
    [TestCase("r[i] = a.push(i) ? a.push(i) : 0;", "2,4,6,8")]
    [TestCase("r[i] = (a.push(i), a.push(i));", "2,4,6,8")]
    [TestCase("a.push(i), r.push(a.length);", "1,2,3,4")]
    [TestCase("r.push((() => a.push(i))());", "1,2,3,4")]
    [TestCase("r.push((() => { return a.push(i); })());", "1,2,3,4")]
    [TestCase("r.push(`${a.push(i)}`);", "1,2,3,4")]
    [TestCase("a.push(a.push(a.push(i))); if (i === 3) r = a;", "0,1,2,1,4,5,2,7,8,3,10,11")]
    [TestCase("a.push(i, i); r.push(a.length);", "2,4,6,8")]
    [TestCase("a.push(); r.push(a.length);", "0,0,0,0")]
    [TestCase("a.push(...[i, i]); r.push(a.length);", "2,4,6,8")]
    public void AResultThatIsReadIsTheLength(string statement, string expected)
        => Run("var a = [], r = []; for (var i = 0; i < 4; i++) { " + statement + " } return r.join();").Should().Be(expected);

    [TestCase("a.push(7)", 1, 2, 3)]
    [TestCase("for (var i = 0; i < 3; i++) a.push(i);", 3, 6, 9)]
    [TestCase("if (true) { a.push(7); }", 1, 2, 3)]
    [TestCase("eval('a.push(7)')", 1, 2, 3)]
    [TestCase("a.push(6), a.push(7)", 2, 4, 6)]
    public void TheCompletionValueOfAScriptIsTheLength(string script, int first, int second, int third)
    {
        using var engine = new Engine();
        engine.Execute("var a = [];");
        var prepared = Engine.PrepareScript(script);

        engine.Evaluate(prepared).Should().Be(first);
        engine.Evaluate(prepared).Should().Be(second);
        engine.Evaluate(prepared).Should().Be(third);
    }

    [Test]
    public void OneSiteServesAStatementAndAValue()
    {
        // the argument of the inner run is this very node, once with a result that is read and once without
        Run("""
            var a = [], r = [];
            function add(depth) { a.push(depth > 0 ? add(depth - 1) : 'x'); return a.length; }
            for (var i = 0; i < 3; i++) r.push(add(2));
            return r.join() + '|' + a.join();
            """).Should().Be("3,6,9|x,1,2,x,4,5,x,7,8");
    }

    [Test]
    public void AGeneratorKeepsTheValuesItPushes()
        => Run("""
            var a = [];
            function* g() { for (var i = 0; i < 3; i++) { a.push(i); a.push(yield a.length); (yield a).push('b'); } }
            var it = g(), r = [it.next().value];
            for (var i = 0; i < 3; i++) { it.next('v' + i); r.push(it.next(a).value); }
            return r.join() + '|' + a.join();
            """).Should().Be("1,4,7,|0,v0,b,1,v1,b,2,v2,b");

    [Test]
    public void TheArgumentMayChangeTheArrayOrTheFunction()
        => Run("""
            var r = [], own = Array.prototype.push;
            function site(a, f) { a.push(f(a)); return a.length; }
            r.push(site([], () => 1), site([], () => 1));
            r.push(site([1, 2, 3], a => { a.length = 1; return 9; }));
            try { site([1], a => { Object.freeze(a); return 9; }); } catch (e) { r.push(e.name); }
            try { site([1], a => { Object.preventExtensions(a); return 9; }); } catch (e) { r.push(e.name); }
            try { site([1], a => { Object.defineProperty(a, 'length', { writable: false }); return 9; }); } catch (e) { r.push(e.name); }
            r.push(site([1], a => { site([], () => 1); a.push = () => r.push('own'); return 9; }));
            return r.join();
            """).Should().Be("1,1,2,TypeError,TypeError,TypeError,2");

    /// <summary>
    /// The site is warm and the argument makes the array refuse the element, so the built-in has to report it: with its
    /// own message, in a frame of its own.
    /// </summary>
    [TestCase("Object.freeze(a)")]
    [TestCase("Object.preventExtensions(a)")]
    [TestCase("Object.defineProperty(a, 'length', { writable: false })")]
    public void AnArrayThatRefusesTheElementIsReportedByTheBuiltIn(string refuse)
    {
        using var engine = new Engine();
        engine.Execute($$"""
            function site(a, f) {
              a.push(f(a));
            }
            site([], () => 1); site([], () => 1); site([], () => 1);
            function refuse(a) { {{refuse}}; return 9; }
            """, "a.js");

        var exception = Assert.Throws<JavaScriptException>(() => engine.Evaluate("site([1], refuse)", "b.js"))!;

        exception.Error.Get("name").Should().Be("TypeError");
        exception.Location.SourceFile.Should().Be("a.js");
        exception.Location.Start.Should().Be(Position.From(2, 2));
        exception.Message.Should().Be("Cannot assign to read only property '1' of object '#<Object>'");
        exception.JavaScriptStackTrace!.Replace("\r\n", "\n").Should().Be("    at push (a.js:2:5)\n    at site (a.js:2:5)\n    at b.js:1:1");
    }

    [Test]
    public void AReplacedPushIsCalled()
    {
        using var engine = new Engine();
        var seen = new List<string>();
        engine.SetValue("host", new Func<JsValue, string>(value =>
        {
            seen.Add(value.ToString());
            return "host";
        }));

        engine.Evaluate("""
            (function () {
                var a = [], gets = 0, own = Array.prototype.push;
                function site(x) { a.push(x); }
                site(1); site(2);
                Array.prototype.push = host;
                site(3); site(4); site(5);
                Object.defineProperty(Array.prototype, 'push', { get() { gets++; return own; }, configurable: true });
                site(6); site(7); site(8);
                Array.prototype.push = own;
                return a.join() + '|' + gets;
            })()
            """).Should().Be("1,2,6,7,8|3");
        seen.Should().Equal("3", "4", "5");
    }

    /// <summary>
    /// A site knows the built-in by identity, whether the replacement is there before its first call, comes once it is
    /// warm, or is another built-in.
    /// </summary>
    [TestCase(0)]
    [TestCase(1)]
    [TestCase(4)]
    public void TheSiteFollowsAPushThatIsReplacedAndPutBack(int callsBefore)
        => Run($$"""
            var own = Array.prototype.push, log = [], a = [];
            function site(x) { a.push(x); }
            function run(name, push, calls) {
                Array.prototype.push = push;
                a = [];
                for (var i = 0; i < calls; i++) site(i);
                log[log.length] = name + a.join('');
            }
            run('own', own, {{callsBefore}});
            run('script', function (x) { this[this.length] = 's' + x; }, 3);
            run('own', own, 3);
            run('unshift', Array.prototype.unshift, 3);
            run('concat', Array.prototype.concat, 3);
            run('own', own, 3);
            return log.join();
            """).Should().Be($"own{"0123".Substring(0, callsBefore)},scripts0s1s2,own012,unshift210,concat,own012");

    [Test]
    public void APushOfAnotherRealmPushes()
    {
        using var engine = new Engine();
        Test262Object.Install(engine);
        engine.Evaluate($$"""
            (function () {
                var other = $262.createRealm().global, r = [];
                var make = { here: () => new Array({{Long}}), there: () => new other.Array({{Long}}) };
                for (var array of ['here', 'there']) {
                    for (var push of [Array.prototype.push, other.Array.prototype.push]) {
                        var site = new Function('a', 'x', 'a.push(x); return a.length;'), a = make[array]();
                        a.push = push;
                        site(a, 0); site(a, 1);
                        r.push(site(a, 'x') - {{Long}} + a[{{Long}} + 2]);
                        Object.freeze(a);
                        try { site(a, 3); } catch (e) { r.push(e.name); }
                    }
                }
                return r.join();
            })()
            """).Should().Be("3x,TypeError,3x,TypeError,3x,TypeError,3x,TypeError");
    }

    [Test]
    public void APushOfSomethingElseIsNotThatOfAnArray()
        => Run("""
            var r = [], log = [];
            function site(o, x) { o.push(x); return o.length; }
            site([], 0); site([], 0);
            class Sub extends Array { }
            class Own extends Array { push(x) { log.push('own' + x); return super.push(x * 2); } }
            var sub = new Sub(), own = new Own();
            r.push(site(sub, 1), site(sub, 2), sub instanceof Sub, site(own, 1), site(own, 2), own.join('/'));

            var like = { push: Array.prototype.push, n: 5, get length() { log.push('get'); return this.n; }, set length(v) { log.push('set' + v); this.n = v; } };
            r.push(site(like, 'x'), like[5]);

            var proxy = new Proxy([], { set(t, k, v) { log.push(k + '=' + v); t[k] = v; return true; } });
            r.push(site(proxy, 'p'));
            return r.join() + '|' + log.join();
            """).Should().Be("1,2,true,1,2,2/4,6,x,1|own1,own2,get,set6,get,0=p,length=1");

    [Test]
    public void AListOfTheHostTakesAPush()
    {
        using var engine = new Engine(options => options.Interop.AllowWrite = true);
        var list = new List<int> { 1 };
        engine.SetValue("list", list);
        engine.Evaluate("(function () { for (var i = 2; i < 5; i++) list.push(i); return list.length; })()").Should().Be(4);
        list.Should().Equal(1, 2, 3, 4);
    }

    [Test]
    public void TheLengthsOfStringsAndTypedArraysStay()
        => Run($"var s = 'x'.repeat({Long}), t = new Uint8Array({Long}), r = []; for (var i = 0; i < 3; i++) r.push(s.length, t.length); return r.join();")
            .Should().Be("20000,20000,20000,20000,20000,20000");

    [Test]
    public void ALengthPastInt32IsExact()
        => Run("""
            var a = [], r = [];
            function add(x) { a.push(x); }
            add(0); add(1);
            a.length = 2147483653; r.push(a.length);
            add('x'); r.push(a.length, a[2147483653]);
            r.push(a.pop(), a.length);
            a.length = 4294967294; add('y'); r.push(a.length);
            try { add('z'); } catch (e) { r.push(e.name, a.length, a[4294967295]); }
            r.push(JSON.stringify(Object.getOwnPropertyDescriptor(a, 'length')));
            return r.join();
            """).Should().Be("2147483653,2147483654,x,x,2147483653,4294967295,RangeError,4294967295,z,"
                             + "{\"value\":4294967295,\"writable\":true,\"enumerable\":false,\"configurable\":false}");

    [Test]
    public void TheLengthFollowsAGetterThatChangesIt()
        => Run($$"""
            var a = new Array({{Long}}).fill(0), r = [];
            Object.defineProperty(a, 3, { get() { a.length = a.length - 1; return 'g'; } });
            r.push(a.length, a[3], a.length, a[3], a.length);
            var b = new Array({{Long}}).fill(0);
            var index = { get i() { b.push(1); return 0; } };
            r.push(b.length + b[index.i] + b.length);
            return r.join();
            """).Should().Be("20000,g,19999,g,19998,40001");

    [Test]
    public void ADescriptorTakesTheLengthOver()
        => Run($$"""
            var a = new Array({{Long}}).fill(0), r = [];
            r.push(Object.getOwnPropertyDescriptor(a, 'length').value);
            a.push(1); r.push(a.length, Object.getOwnPropertyDescriptor(a, 'length').value);
            a.pop(); a.pop(); r.push(a.length);
            a.length = 5; r.push(a.length);
            Object.freeze(a); r.push(Object.getOwnPropertyDescriptor(a, 'length').writable, a.length);
            return r.join();
            """).Should().Be("20000,20001,20001,19999,5,false,5");

    [Test]
    public void TheHostReadsTheSameLength()
    {
        using var engine = new Engine();
        var array = new JsArray(engine);
        for (var i = 0; i < 3; i++)
        {
            array.Push(JsNumber.Create(i));
        }

        array.Length.Should().Be(3);
        array.Get("length").Should().Be(3);
        array.Set("length", 1);
        array.Length.Should().Be(1);
        array.GetOwnProperty("length").Value.Should().Be(1);
        array.Pop();
        array.Length.Should().Be(0);
        array.Pop().Should().Be(JsValue.Undefined);
        Assert.That(array.Get("length"), Is.EqualTo(JsNumber.Create(0)));
    }
}
