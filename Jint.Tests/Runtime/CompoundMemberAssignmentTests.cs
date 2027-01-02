#nullable enable

using Jint.Native;
using Jint.Runtime;
using Jint.Runtime.Descriptors;

namespace Jint.Tests.Runtime;

/// <summary>
/// <c>obj.prop op= rhs</c> and <c>arr[i] op= rhs</c> may read and store without materializing a Reference. These pin
/// what has to stay observably the same when they do: the old value and the property key are taken before the
/// right-hand side runs, and the store meets whatever the right-hand side left behind.
/// https://tc39.es/ecma262/#sec-assignment-operators-runtime-semantics-evaluation
/// </summary>
public class CompoundMemberAssignmentTests
{
    [Test]
    public void NullValuedDescriptorReadsAsUndefined()
    {
        // A host may construct a data descriptor with a null value, which every read turns into undefined.
        var engine = new Engine();
        var o = new JsObject(engine);
        o.DefineOwnPropertyUnchecked("x", new PropertyDescriptor(null, PropertyFlag.ConfigurableEnumerableWritable));
        engine.SetValue("o", o);

        var result = engine.Evaluate("o.x += 'a'; o.x");

        result.AsString().Should().Be("undefineda");
    }

    [Test]
    public void DeleteInRhs()
    {
        var result = new Engine().Evaluate("(function(){var o={x:1,y:2};o.x+=(delete o.x,5);return o.x+','+Object.keys(o)})()");

        result.AsString().Should().Be("6,y,x");
    }

    [Test]
    public void FreezeInRhs()
    {
        var result = new Engine().Evaluate("(function(){var o={x:1};o.x+=(Object.freeze(o),5);return o.x})()");

        result.AsNumber().Should().Be(1);
    }

    [Test]
    public void FreezeInRhsStrict()
    {
        var engine = new Engine(static options => options.Strict = true);

        var ex = Invoking(() => engine.Evaluate("(function(){var o={x:1};o.x+=(Object.freeze(o),5);return o.x})()"))
            .Should().ThrowExactly<JavaScriptException>().Which;

        ex.Error.InstanceofOperator(engine.Intrinsics.TypeError).Should().BeTrue();
    }

    [Test]
    public void AccessorInRhs()
    {
        var result = new Engine().Evaluate("""
            (function () {
                var s, o = {};
                Object.defineProperty(o, 'x', { value: 1, writable: true, configurable: true });
                o.x += (Object.defineProperty(o, 'x', { set(v) { s = v } }), 5);
                return s;
            })()
            """);

        result.AsNumber().Should().Be(6);
    }

    [Test]
    public void ValueOfDeletes()
    {
        var result = new Engine().Evaluate("(function(){var o={x:{valueOf(){delete o.x;return 2}}};o.x*=3;return o.x})()");

        result.AsNumber().Should().Be(6);
    }

    [Test]
    public void ArrayTruncated()
    {
        var result = new Engine().Evaluate("(function(){var a=[1,2,3];a[2]+=(a.length=1,5);return a.length+','+a[2]})()");

        result.AsString().Should().Be("3,8");
    }

    [Test]
    public void IndexChanged()
    {
        var result = new Engine().Evaluate("(function(){var a=[1,2],i=0;a[i]+=(i=1,5);return a.join()})()");

        result.AsString().Should().Be("6,2");
    }

    [Test]
    public void HoleReadsPrototype()
    {
        var result = new Engine().Evaluate("""
            (function () {
                Array.prototype[0] = 7;
                try {
                    var a = [, 1];
                    a[0] += 1;
                    return a[0];
                } finally {
                    delete Array.prototype[0];
                }
            })()
            """);

        result.AsNumber().Should().Be(8);
    }

    [Test]
    public void ProxyTraps()
    {
        var result = new Engine().Evaluate("""
            (function () {
                var log = [];
                var p = new Proxy({ x: 1 }, {
                    get(t, k, r) { log.push('get'); return Reflect.get(t, k, r) },
                    set(t, k, v, r) { log.push('set'); return Reflect.set(t, k, v, r) }
                });
                p.x += 2;
                return log.join();
            })()
            """);

        result.AsString().Should().Be("get,set");
    }

    [Test]
    public void KeyConvertedOnce()
    {
        // https://tc39.es/ecma262/#sec-getvalue converts the key and keeps it in the Reference for the store.
        // V8 calls toString twice here and answers "2,2".
        var result = new Engine().Evaluate("(function(){var n=0,o={x:1};o[{toString(){n++;return 'x'}}]+=1;return n+','+o.x})()");

        result.AsString().Should().Be("1,2");
    }

    [Test]
    public void NegativeZero()
    {
        var result = new Engine().Evaluate("(function(){var o={x:0};o.x*=-5;return Object.is(o.x,-0)})()");

        result.AsBoolean().Should().BeTrue();
    }

    [TestCase("+=", "9.5")]
    [TestCase("-=", "5.5")]
    [TestCase("*=", "15")]
    [TestCase("/=", "3.75")]
    [TestCase("%=", "1.5")]
    [TestCase("**=", "56.25")]
    [TestCase("&=", "2")]
    [TestCase("|=", "7")]
    [TestCase("^=", "5")]
    [TestCase("<<=", "28")]
    [TestCase(">>=", "1")]
    [TestCase(">>>=", "1")]
    public void EveryOperatorOnEveryKindOfTargetAndOperand(string op, string expected)
    {
        // a shape, a descriptor, a dense element, an accessor and a private field; an identifier, an operator, a member, a unary
        // operator, a string and an object on the right
        new Engine().Evaluate($$"""
            (function () {
                var one = 1, two = 2, text = '2', object = { valueOf() { return 2; } }, member = { two: 2 }, results = [];
                var described = { get y() { return 1; } }, stored = 7.5;
                Object.defineProperty(described, 'x', { value: 0, writable: true });
                var accessor = { get x() { return stored; }, set x(v) { stored = v; } };
                var rights = [
                    (o, i) => o.x {{op}} two, (o, i) => o.x {{op}} one + one, (o, i) => o.x {{op}} member.two, (o, i) => o.x {{op}} -(-two),
                    (o, i) => o[i] {{op}} two, (o, i) => o[i] {{op}} one + one, (o, i) => o[i] {{op}} member.two, (o, i) => o[i] {{op}} -(-two),
                ];
                if ('{{op}}' !== '+=') rights.push((o, i) => o.x {{op}} text, (o, i) => o[i] {{op}} object);
                for (var right of rights) {
                    for (var target of [{ x: 0 }, described, accessor]) {
                        target.x = 7.5;
                        var value = right(target, 'x');
                        results.push(value === target.x ? value : 'differs');
                    }
                }
                for (var right of rights.slice(4, 8)) {
                    var array = [0, 7.5];
                    results.push(right(array, 1), array[1]);
                }
                results.push(...new (class {
                    #x = 7.5;
                    run() {
                        var a = this.#x {{op}} two, b = this.#x;
                        this.#x = 7.5;
                        return [a, b, this.#x {{op}} one + one, this.#x];
                    }
                })().run());
                return [...new Set(results)].join();
            })()
            """).AsString().Should().Be(expected);
    }

    [Test]
    public void ANumberMeetsAValueThatIsNoNumber()
    {
        new Engine().Evaluate("""
            (function () {
                var o = { x: 1 }, a = [1], s = 'a', n = 2n, results = [];
                o.x += s; a[0] += s + 'b'; results.push(o.x, a[0]);
                o.x = 1; o.x += undefined; results.push(o.x);
                o.x = 1; o.x += null; results.push(o.x);
                for (var f of [() => o.x += n, () => o.x -= n * n, () => o.x **= n]) {
                    try { f(); results.push('none'); } catch (e) { results.push(e.name, o.x); }
                }
                return results.join();
            })()
            """).AsString().Should().Be("1a,1ab,NaN,1,TypeError,1,TypeError,1,TypeError,1");
    }

    [TestCase("o.x += s;", "o.x")]
    [TestCase("o.x += s * 1;", "s * 1")]
    [TestCase("a[0] -= s;", "a[0]")]
    [TestCase("o.x += -s;", "-s")]
    [TestCase("o.x += n;", "o.x")]
    [TestCase("o.x += n * n;", "o.x")]
    [TestCase("a[0] += n * n;", "a[0]")]
    [TestCase("f.x += (Object.freeze(f), 1) * 2;", "x")]
    public void AnErrorIsReportedAtTheOperatorThatThrows(string statement, string node)
    {
        var engine = new Engine(static options => options.Strict = true);
        engine.Execute("function run(s, n) { var o = { x: 1 }, f = { x: 1 }, a = [1];\n" + statement + " }");

        var error = Invoking(() => engine.Execute("run(Symbol(), 1n)")).Should().ThrowExactly<JavaScriptException>().Which;

        // The position of the innermost frame; the Location of a conversion that fails is that of its statement.
        error.JavaScriptStackTrace.Should().StartWith($"    at run (<anonymous>:2:{statement.IndexOf(node, StringComparison.Ordinal) + 1})");
    }

    [TestCase("o.x += a * b")]
    [TestCase("o.x += y")]
    [TestCase("e[1] -= a * b")]
    [TestCase("private")]
    public void ANumberIsBoxedOnlyForTheStore(string assignment)
    {
        var engine = new Engine();
        engine.Execute($$"""
            class P { #x = 0.5; run(n) { var a = 1.25, b = 0.3; for (var i = 0; i < n; i++) this.#x += a * b; } }
            function run(n) {
                if ('{{assignment}}' === 'private') return new P().run(n);
                var o = { x: 0.5 }, e = [0, 0.5], a = 1.25, b = 0.3, y = 0.7;
                for (var i = 0; i < n; i++) { y = i + 0.7; {{assignment}}; }
            }
            """);
        var run = engine.GetValue("run");
        engine.Call(run, JsNumber.Create(100));

        var before = GC.GetAllocatedBytesForCurrentThread();
        engine.Call(run, JsNumber.Create(10_000));

        // one box of 32 bytes for each round, and not two
        (GC.GetAllocatedBytesForCurrentThread() - before).Should().BeLessThan(480_000);
    }
}
