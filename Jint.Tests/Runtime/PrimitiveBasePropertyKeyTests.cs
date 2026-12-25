#nullable enable

using Jint.Native;
using Jint.Runtime;

namespace Jint.Tests.Runtime;

/// <summary>
/// GetValue converts the key with ToPropertyKey once, before the read, whatever the base
/// (https://tc39.es/ecma262/#sec-getvalue step 3.c). <c>Engine.GetValue</c> did that only for an object base,
/// so a primitive base handed its lookups the key as written. A string's own index and <c>length</c> are
/// matched on the converted key, so <c>"abc"[1n]</c> and <c>"abc"[{ toString() { return "length"; } }]</c>
/// read <c>undefined</c>; and every lookup on the way up the prototype chain converted the key again, so an
/// object key's <c>toString</c> ran once per link (sebastienros/jint#4762). Expected values agree with Node
/// except where a test says otherwise.
/// </summary>
public class PrimitiveBasePropertyKeyTests
{
    private const string Counter = """
        var calls = 0;
        function key(name) { return { toString() { calls++; return name; } }; }
        """;

    private static JsValue Run(string script)
    {
        var engine = new Engine();
        engine.Execute(Counter);
        return engine.Evaluate(script);
    }

    /// <summary>The reproduction from the issue.</summary>
    [Test]
    public void AStringReadsItsOwnIndexAndLengthThroughAConvertedKey()
    {
        Run("""
            const s = 'abc';
            [s[1n], s[{ toString() { return 'length'; } }]].join();
            """).AsString().Should().Be("b,3");
    }

    [TestCase("'abc'", "missing", TestName = "string base, absent key")]
    [TestCase("'abc'", "length", TestName = "string base, own length")]
    [TestCase("'abc'", "1", TestName = "string base, own index")]
    [TestCase("'abc'", "charAt", TestName = "string base, prototype member")]
    [TestCase("5", "missing", TestName = "number base, absent key")]
    [TestCase("5", "toFixed", TestName = "number base, prototype member")]
    [TestCase("true", "missing", TestName = "boolean base, absent key")]
    [TestCase("5n", "missing", TestName = "bigint base, absent key")]
    [TestCase("Symbol()", "missing", TestName = "symbol base, absent key")]
    public void AnObjectKeyIsConvertedExactlyOnce(string primitive, string name)
    {
        Run($"({primitive})[key('{name}')]; calls;").AsNumber().Should().Be(1);
    }

    /// <summary>The read happens after the conversion, and with the converted key.</summary>
    [Test]
    public void TheConvertedKeyIsWhatTheReadLooksUp()
    {
        Run("""
            [
              (5)[key('toFixed')] === Number.prototype.toFixed,
              true[key('valueOf')] === Boolean.prototype.valueOf,
              (5n)[key('toString')] === BigInt.prototype.toString,
              Symbol.iterator[key('description')],
              'abc'[true], 'abc'[null], 'abc'[undefined]
            ].join();
            """).AsString().Should().Be("true,true,true,Symbol.iterator,,,");
    }

    [Test]
    public void AStringReadsThroughABigIntKeyOnEveryLane()
    {
        Run("""
            const s = 'abc';
            const k = 2n;
            [s?.[1n], typeof s[1n], s[k], s[{ toString() { return 'charAt'; } }](1)].join();
            """).AsString().Should().Be("b,string,c,b");
    }

    /// <summary>
    /// A compound assignment reads and writes through one reference, and GetValue stores the converted key in it
    /// (step 3.c), so PutValue (https://tc39.es/ecma262/#sec-putvalue) finds a property key there and does not
    /// convert again. This is the specification's count; Node converts twice here, for a primitive base and an
    /// object base alike, while Jint already converted once for an object base.
    /// </summary>
    [Test]
    public void ACompoundAssignmentOnAPrimitiveBaseConvertsItsKeyOnce()
    {
        Run("""
            var s = 'abc';
            s[key('missing')] += 'x';
            var o = {};
            o[key('missing')] += 'x';
            calls;
            """).AsNumber().Should().Be(2);
    }

    /// <summary>The write side converts once already; pinned alongside the read side.</summary>
    [Test]
    public void AnAssignmentToAPrimitiveBaseConvertsItsKeyOnce()
    {
        Run("'abc'[key('missing')] = 1; calls;").AsNumber().Should().Be(1);

        var engine = new Engine();
        var thrown = Caught.Exception(() => engine.Evaluate("(function () { 'use strict'; 'abc'[1n] = 'z'; })()"));
        thrown.Should().BeOfType<JavaScriptException>().Which.Error.AsObject().Get("name").AsString().Should().Be("TypeError");
    }

    [Test]
    public void AnObjectPatternReadsAStringThroughABigIntKey()
    {
        Run("""
            const { [1n]: d1, [{ toString() { return 'length'; } }]: d2 } = 'abc';
            d1 + d2;
            """).AsString().Should().Be("b3");
    }

    [Test]
    public void AHostReadOfAStringThroughABigIntKeyConvertsIt()
    {
        var engine = new Engine();
        engine.GetValue(new JsString("abc"), JsBigInt.Create(new System.Numerics.BigInteger(1))).AsString().Should().Be("b");
    }

    [Test]
    public void AStringReadsThroughABigIntKeyInAnAsyncFunction()
    {
        Run("""
            (async function () { await null; const s = 'abc'; return [s[1n], s[key('length')], calls].join(); })();
            """).UnwrapIfPromise().AsString().Should().Be("b,3,1");
    }

    [Test]
    public void AStringReadsThroughABigIntKeyInAGenerator()
    {
        Run("""
            (function* () { const s = 'abc'; yield [s[1n], s[key('length')], calls].join(); })().next().value;
            """).AsString().Should().Be("b,3,1");
    }
}
