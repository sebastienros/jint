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
}
