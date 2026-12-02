#nullable enable

using Jint.Native;

namespace Jint.Tests.Runtime;

/// <summary>
/// A string primitive owns its <c>length</c> and an index only inside <c>[0, length)</c>
/// (https://tc39.es/ecma262/#sec-stringgetownproperty), so any other integer key is an own-property miss, and
/// OrdinaryGet continues on the prototype with the primitive as the receiver
/// (https://tc39.es/ecma262/#sec-ordinaryget). Jint's two string-index fast lanes answered <c>undefined</c>
/// for an index outside the string instead, so <c>s[-1]</c> or <c>s[5]</c> never saw what
/// <c>String.prototype</c> or <c>Object.prototype</c> held under that key — while <c>s["5"]</c> and
/// <c>Object(s)[5]</c> did (sebastienros/jint#4759). Expected values agree with Node.
/// </summary>
public class StringPrimitiveOutOfRangeIndexTests
{
    private const string Setup = """
        String.prototype['-1'] = 'last char';
        String.prototype['5'] = 'five';
        Object.defineProperty(String.prototype, '9', { get: function () { 'use strict'; return typeof this; } });
        Object.prototype[7] = 'seven';
        String.prototype[1] = 'shadowed';
        const s = 'abc';
        """;

    private static JsValue Run(string script)
    {
        var engine = new Engine();
        engine.Execute(Setup);
        return engine.Evaluate(script);
    }

    /// <summary>The reproduction from the issue.</summary>
    [Fact]
    public void AnIndexOutsideTheStringIsReadFromItsPrototype()
    {
        Run("[s[-1], s[5], Object(s)[-1], Object(s)[5]].join();").AsString().Should().Be("last char,five,last char,five");
    }

    /// <summary>A getter found that way is called with the primitive itself as its receiver.</summary>
    [Fact]
    public void APrototypeGetterAtAnOutOfRangeIndexReceivesThePrimitive()
    {
        Run("s[9];").AsString().Should().Be("string");
    }

    [Fact]
    public void TheWalkContinuesToObjectPrototype()
    {
        Run("s[7];").AsString().Should().Be("seven");
    }

    /// <summary>Controls: an index inside the string is still its own, and an index nobody holds is still undefined.</summary>
    [Fact]
    public void AnIndexInsideTheStringStillShadowsThePrototype()
    {
        Run("[s[1], s[3] === undefined, s[100] === undefined, s[-2] === undefined].join();").AsString().Should().Be("b,true,true,true");
    }

    [Fact]
    public void EveryReadLaneWalksThePrototypeForAnOutOfRangeIndex()
    {
        Run("""
            String.prototype[6] = function () { return 'called ' + this.length; };
            const i = 5;
            let t = 'abc';
            [s[i], s?.[5], typeof s[5], (t[5] += '!'), s[6]()].join();
            """).AsString().Should().Be("five,five,string,five!,called 3");
    }

    [Fact]
    public void AHostReadOfAnIndexOutsideTheStringWalksThePrototype()
    {
        var engine = new Engine();
        engine.Execute(Setup);
        engine.GetValue(new JsString("abc"), 5).AsString().Should().Be("five");
    }

    [Fact]
    public void AnAsyncFunctionReadsAnOutOfRangeIndexFromThePrototype()
    {
        Run("(async function () { await null; return [s[-1], s[5]].join(); })();")
            .UnwrapIfPromise().AsString().Should().Be("last char,five");
    }

    [Fact]
    public void AGeneratorReadsAnOutOfRangeIndexFromThePrototype()
    {
        Run("(function* () { yield [s[-1], s[5]].join(); })().next().value;").AsString().Should().Be("last char,five");
    }
}
