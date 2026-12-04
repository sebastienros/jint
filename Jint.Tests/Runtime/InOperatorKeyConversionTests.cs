#nullable enable

namespace Jint.Tests.Runtime;

/// <summary>
/// <c>lval in rval</c> converts the key once, with ToPropertyKey, before HasProperty
/// (https://tc39.es/ecma262/#sec-relational-operators-runtime-semantics-evaluation). An Array's own HasProperty
/// converted an Object key again. Expected values are Node's.
/// </summary>
public class InOperatorKeyConversionTests
{
    [Theory]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("[1, 2, 3]")]
    [InlineData("new Uint8Array(2)")]
    [InlineData("new Proxy({}, {})")]
    [InlineData("function () {}")]
    [InlineData("new Map()")]
    public void AnObjectKeyIsConvertedOnceWhateverTheRightHandSide(string rhs)
    {
        var engine = new Engine();
        var result = engine.Evaluate($$"""
            var n = 0;
            var key = { toString() { n++; return "foo"; } };
            key in {{rhs}};
            n;
            """);

        result.AsNumber().Should().Be(1);
    }

    [Fact]
    public void TheIssueTraceMatchesNode()
    {
        // the repro of sebastienros/jint#4815: two `in`s, one conversion each
        new Engine().Evaluate("""
            var n = 0;
            var key = { toString() { n++; return "foo"; } };
            key in [];
            key in {};
            "toString calls: " + n;
            """).AsString().Should().Be("toString calls: 2");
    }

    [Fact]
    public void AProxyTrapSeesTheConvertedKeyOnce()
    {
        new Engine().Evaluate("""
            var log = [];
            var p = new Proxy([], { has(t, k) { log.push(typeof k + ":" + String(k)); return false; } });
            var key = { toString() { log.push("toString"); return "foo"; } };
            key in p;
            log.join(", ");
            """).AsString().Should().Be("toString, string:foo");
    }

    [Fact]
    public void TheKeyIsConvertedBeforeTheHasPropertyLookupAndAfterTheNonObjectCheck()
    {
        // right-hand side that is not an object throws TypeError without converting the key
        new Engine().Evaluate("""
            var n = 0;
            var key = { toString() { n++; return "foo"; } };
            var name;
            try { key in 1; } catch (e) { name = e.name; }
            name + " " + n;
            """).AsString().Should().Be("TypeError 0");
    }

    [Fact]
    public void ASymbolOrObjectKeyConvertingToASymbolStaysASymbol()
    {
        new Engine().Evaluate("""
            var s = Symbol("k");
            var a = []; a[s] = 1;
            var key = { [Symbol.toPrimitive]() { return s; } };
            (key in a) + " " + (s in a);
            """).AsString().Should().Be("true true");
    }

    [Fact]
    public void APrimitiveKeyStillFindsItsPropertyInEveryReceiver()
    {
        new Engine().Evaluate("""
            var a = [10, , 30];
            var ta = new Uint8Array(2);
            [0 in a, 1 in a, 2 in a, "2" in a, "length" in a, 1.5 in a, -0 in a,
             1 in ta, 2 in ta, "1" in ta, "-0" in ta, "foo" in {foo: 1}, "foo" in {}].join(" ");
            """).AsString().Should().Be("true false true true true false true true false true false true false");
    }
}
