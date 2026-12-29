#nullable enable

using Jint.Native;

namespace Jint.Tests.Runtime;

/// <summary>
/// <a href="https://tc39.es/ecma262/#sec-iterator.prototype-%symbol.dispose%">Iterator.prototype[%Symbol.dispose%]</a>
/// takes every receiver that GetMethod takes. A primitive, <c>undefined</c> and <c>null</c> used to raise a CLR
/// <see cref="ArgumentException"/>, which script cannot catch.
/// <a href="https://tc39.es/ecma262/#sec-%asynciteratorprototype%-%symbol.asyncdispose%">The asynchronous one</a> reads
/// <c>return</c> in the same way, but took every primitive, <c>undefined</c> and <c>null</c> for an iterator without one.
/// The expected values are those of Node 26.
/// </summary>
public class IteratorPrototypeDisposeTests
{
    private const string Prelude = "const dispose = Iterator.prototype[Symbol.dispose];";

    [TestCase("undefined")]
    [TestCase("null")]
    [TestCase("{ return: 1 }")]
    public void AReceiverWithoutAMethodToReadIsATypeError(string receiver)
    {
        new Engine().Evaluate($$"""
            {{Prelude}}
            let caught = 'nothing thrown';
            try { dispose.call({{receiver}}); } catch (e) { caught = e.constructor === TypeError; }
            String(caught)
            """).AsString().Should().Be("true");
    }

    [TestCase("1")]
    [TestCase("true")]
    [TestCase("1n")]
    [TestCase("'text'")]
    [TestCase("Symbol()")]
    [TestCase("{}")]
    [TestCase("{ return: null }")]
    public void AReceiverWithoutReturnIsLeftAlone(string receiver)
    {
        new Engine().Evaluate($"{Prelude} dispose.call({receiver})").Should().Be(JsValue.Undefined);
    }

    [TestCase("1", "Number")]
    [TestCase("true", "Boolean")]
    [TestCase("'text'", "String")]
    public void ReturnOfAPrimitiveGetsThePrimitive(string receiver, string constructor)
    {
        new Engine().Evaluate($$"""
            'use strict';
            {{Prelude}}
            const seen = [];
            Object.defineProperty({{constructor}}.prototype, 'return', {
                get() {
                    seen.push(this === {{receiver}});
                    return function () { seen.push(this === {{receiver}}, arguments.length); return 1; };
                },
            });
            seen.push(dispose.call({{receiver}}));
            seen.map(String).join()
            """).AsString().Should().Be("true,true,0,undefined");
    }

    [TestCase("undefined", "TypeError")]
    [TestCase("null", "TypeError")]
    [TestCase("{ return: 1 }", "TypeError")]
    [TestCase("1", "undefined")]
    [TestCase("{}", "undefined")]
    [TestCase("'text'", "called with a string, undefined")]
    public void TheAsynchronousOneRejectsForTheSameReceivers(string receiver, string expected)
    {
        var engine = new Engine();
        engine.Execute($$"""
            'use strict';
            const asyncIteratorPrototype = Object.getPrototypeOf(Object.getPrototypeOf(async function* () { }.prototype));
            let outcome = '';
            String.prototype.return = function () { outcome += 'called with a ' + typeof this + ', '; };
            asyncIteratorPrototype[Symbol.asyncDispose].call({{receiver}}).then(v => { outcome += v; }, e => { outcome += e.name; });
            """);
        engine.Evaluate("outcome").AsString().Should().Be(expected);
    }
}
