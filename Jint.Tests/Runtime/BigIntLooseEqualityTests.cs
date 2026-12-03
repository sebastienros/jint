#nullable enable

namespace Jint.Tests.Runtime;

/// <summary>
/// IsLooselyEqual converts an Object operand against a String, Number, BigInt or Symbol with ToPrimitive and no preferred
/// type, so Symbol.toPrimitive sees the hint "default" whichever side the BigInt is on
/// (https://tc39.es/ecma262/#sec-islooselyequal, https://tc39.es/ecma262/#sec-toprimitive). Expected values are Node's.
/// </summary>
public class BigIntLooseEqualityTests
{
    private const string Setup = """
        var log = [];
        function make(result) { return { [Symbol.toPrimitive](hint) { log.push(hint); return result; } }; }
        """;

    [Theory]
    [InlineData("var o = make(1n); [1n == o, o == 1n, 1n != o, o != 1n, log.join(', ')].join(' ')", "true true false false default, default, default, default")]
    [InlineData("var o = make(1); [1n == o, o == 1n, 1 == o, o == 1, log.join(', ')].join(' ')", "true true true true default, default, default, default")]
    [InlineData("var o = make('1'); [1n == o, o == 1n, '1' == o, log.join(', ')].join(' ')", "true true true default, default, default")]
    [InlineData("var o = make(2n); [1n == o, log.join(', ')].join(' ')", "false default")]
    [InlineData("var o = make(Symbol.iterator); [Symbol.iterator == o, o == Symbol.iterator, log.join(', ')].join(' ')", "true true default, default")]
    public void AnObjectIsConvertedWithTheDefaultHint(string expression, string expected)
    {
        var engine = new Engine();
        engine.Execute(Setup);

        engine.Evaluate(expression).AsString().Should().Be(expected);
    }

    [Fact]
    public void ADateIsConvertedAsAStringWhichTheNumberHintWouldHaveHidden()
    {
        // Date.prototype[@@toPrimitive] maps "default" to "string", so 0n == new Date(0) compares 0n with a date string
        new Engine().Evaluate("[0n == new Date(0), new Date(0) == 0n, 0 == new Date(0)].join(' ')")
            .AsString().Should().Be("false false false");
    }
}
