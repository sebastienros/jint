#nullable enable

using Jint.Native;

namespace Jint.Tests.Runtime;

/// <summary>
/// GetValue (https://tc39.es/ecma262/#sec-getvalue) converts a computed key with ToPropertyKey (step 3.c)
/// and then reads with <c>GetThisValue(V)</c> as the receiver (step 3.d). <c>Engine.GetValue</c> handed the
/// rented <see cref="Jint.Runtime.Reference"/> back to its pool before doing either, so a key whose
/// <c>toString</c> called a function — which rents a reference of its own and returns it — had that call
/// overwrite the record mid-read: the <c>[[Get]]</c> was given the inner call's reference state, and a getter
/// reached through <c>super[key]</c> or <c>obj[key]</c> ran with an environment record as its <c>this</c>
/// (sebastienros/jint#4756). Expected values agree with Node.
/// </summary>
public class ReferencePoolKeyConversionTests
{
    private const string Setup = """
        function noop() {}
        function key(name) { return { toString() { noop(); return name; } }; }
        """;

    private static JsValue Run(string script)
    {
        var engine = new Engine();
        engine.Execute(Setup);
        return engine.Evaluate(script);
    }

    /// <summary>The reproduction from the issue.</summary>
    [Test]
    public void ASuperGetterReadThroughAConvertingKeyIsCalledWithAnObjectThis()
    {
        Run("""
            const proto = { get x() { return Object.prototype.toString.call(this); } };
            const obj = { __proto__: proto, m(k) { return super[k]; } };
            obj.m(key('x'));
            """).AsString().Should().Be("[object Object]");
    }

    /// <summary>GetThisValue of a super reference is the method's <c>this</c>, not the home object's prototype.</summary>
    [Test]
    public void ASuperGetterReadThroughAConvertingKeyIsCalledWithTheMethodsThis()
    {
        Run("""
            const proto = { get x() { return this === obj; } };
            const obj = { __proto__: proto, m(k) { return super[k]; } };
            obj.m(key('x'));
            """).AsBoolean().Should().BeTrue();
    }

    [Test]
    public void AnObjectGetterReadThroughAConvertingKeyIsCalledWithItsObject()
    {
        Run("""
            const o = { get x() { return this === o; } };
            o[key('x')];
            """).AsBoolean().Should().BeTrue();
    }

    [Test]
    public void AProxyGetTrapReadThroughAConvertingKeyReceivesTheProxyAsReceiver()
    {
        Run("""
            const p = new Proxy({}, { get(target, name, receiver) { return name === 'x' && receiver === p; } });
            p[key('x')];
            """).AsBoolean().Should().BeTrue();
    }

    [Test]
    public void AnOptionalChainReadThroughAConvertingKeyIsCalledWithItsObject()
    {
        Run("""
            const o = { get x() { return this === o; } };
            o?.[key('x')];
            """).AsBoolean().Should().BeTrue();
    }

    /// <summary><c>typeof</c> completes the read through the same pooled lane as a plain read.</summary>
    [Test]
    public void TypeofASuperGetterReadThroughAConvertingKeySeesTheGettersResult()
    {
        Run("""
            const proto = { get x() { return this === obj ? 'same' : 0; } };
            const obj = { __proto__: proto, m(k) { return typeof super[k]; } };
            obj.m(key('x'));
            """).AsString().Should().Be("string");
    }

    [Test]
    public void ASuperGetterReadThroughAConvertingKeyInAnAsyncMethodIsCalledWithTheMethodsThis()
    {
        Run("""
            const proto = { get x() { return this === obj; } };
            const obj = { __proto__: proto, async m(k) { await null; return super[k]; } };
            obj.m(key('x'));
            """).UnwrapIfPromise().AsBoolean().Should().BeTrue();
    }

    [Test]
    public void ASuperGetterReadThroughAConvertingKeyInAGeneratorIsCalledWithTheMethodsThis()
    {
        Run("""
            const proto = { get x() { return this === obj; } };
            const obj = { __proto__: proto, *g(k) { yield super[k]; } };
            obj.g(key('x')).next().value;
            """).AsBoolean().Should().BeTrue();
    }

    /// <summary>
    /// Keeping the reference until the key is converted must still hand it back: reads through a converting key
    /// rent and return in balance, so the pool stops creating instances almost at once.
    /// </summary>
    [Test]
    public void ReadsThroughAConvertingKeyStillRecycleThePooledReference()
    {
        var engine = new Engine();
        engine.Execute(Setup);
        engine.Execute("""
            const proto = { get x() { return 1; } };
            const obj = { __proto__: proto, m(k) { return super[k]; } };
            const o = { get x() { return 1; } };
            var t = 0;
            for (var i = 0; i < 50; i++) { t += obj.m(key('x')) + o[key('x')]; }
            """);
        var createdBefore = engine._referencePool.CreatedCount;

        engine.Execute("for (var i = 0; i < 1000; i++) { t += obj.m(key('x')) + o[key('x')]; }");

        engine.Evaluate("t").AsNumber().Should().Be(2100);
        engine._referencePool.CreatedCount.Should().Be(createdBefore);
    }
}
