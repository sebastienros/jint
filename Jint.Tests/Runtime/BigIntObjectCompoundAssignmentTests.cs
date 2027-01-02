#nullable enable

using Jint.Runtime;

namespace Jint.Tests.Runtime;

/// <summary>
/// A compound assignment decides between Number and BigInt by the primitive values of its operands, not by the operands
/// themselves: https://tc39.es/ecma262/#sec-applystringornumericbinaryoperator
/// </summary>
public class BigIntObjectCompoundAssignmentTests
{
    /// <summary>Each way to run the assignment: a value or a statement, and a local, a global, a property or an element.</summary>
    private static readonly string[] _forms =
    [
        "(function () { var x = LEFT; return x OP= RIGHT; })()",
        "(function () { var x = LEFT; x OP= RIGHT; return x; })()",
        "(function () { var x = LEFT; for (var i = 0; i < 1; i++) { x OP= RIGHT; } return x; })()",
        "(function* () { var x = LEFT; x OP= RIGHT; yield x; })().next().value",
        "(function () { var o = { x: LEFT }; o.x OP= RIGHT; return o.x; })()",
        "(function () { var o = [LEFT]; o[0] OP= RIGHT; return o[0]; })()",
        "globalThis.g = LEFT; g OP= RIGHT; g",
        "LEFT OP RIGHT",
    ];

    private static IEnumerable<string> Scripts(string op, string left, string right)
        => _forms.Select(form => form.Replace("LEFT", left).Replace("OP", op).Replace("RIGHT", right));

    [Theory]
    [InlineData("+", "9")]
    [InlineData("-", "5")]
    [InlineData("*", "14")]
    [InlineData("/", "3")]
    [InlineData("%", "1")]
    [InlineData("**", "49")]
    [InlineData("&", "2")]
    [InlineData("|", "7")]
    [InlineData("^", "5")]
    [InlineData("<<", "28")]
    [InlineData(">>", "1")]
    public void ACompoundAssignmentTakesBigIntObjects(string op, string expected)
    {
        foreach (var (left, right) in new[]
        {
            ("7n", "2n"),
            ("Object(7n)", "2n"),
            ("7n", "Object(2n)"),
            ("Object(7n)", "Object(2n)"),
            ("({ valueOf() { return 7n; } })", "({ valueOf() { return 2n; } })"),
        })
        {
            foreach (var script in Scripts(op, left, right))
            {
                new Engine().Evaluate("var result = (() => eval(" + Quote(script) + "))(); typeof result + ' ' + result")
                    .ToString().Should().Be("bigint " + expected, script);
            }
        }
    }

    [Theory]
    [InlineData("+")]
    [InlineData("-")]
    [InlineData("*")]
    [InlineData("/")]
    [InlineData("%")]
    [InlineData("**")]
    [InlineData("&")]
    [InlineData("|")]
    [InlineData("^")]
    [InlineData("<<")]
    [InlineData(">>")]
    public void ACompoundAssignmentDoesNotMixABigIntObjectWithANumber(string op)
    {
        foreach (var (left, right) in new[]
        {
            ("Object(7n)", "2"),
            ("7", "Object(2n)"),
            ("Object(7n)", "Object(2)"),
            ("Object(7)", "Object(2n)"),
            ("Object(7)", "2n"),
            ("Object(7n)", "undefined"),
            ("true", "Object(2n)"),
        })
        {
            foreach (var script in Scripts(op, left, right))
            {
                var error = Record.Exception(() => new Engine().Evaluate(script)).Should().BeOfType<JavaScriptException>(script).Subject;
                error.Error.Get("name").ToString().Should().Be("TypeError", script);
                error.Message.Should().Be("Cannot mix BigInt and other types, use explicit conversions", script);
            }
        }
    }

    [Fact]
    public void AnAdditionAssignmentKeepsStringsAndNumbers()
    {
        foreach (var (left, right, expected) in new[]
        {
            ("Object(7n)", "'a'", "string 7a"),
            ("'a'", "Object(2n)", "string a2"),
            ("Object(7)", "Object(2)", "number 9"),
            ("Object(7)", "null", "number 7"),
            ("undefined", "2", "number NaN"),
            ("Object('a')", "2", "string a2"),
        })
        {
            foreach (var script in Scripts("+", left, right))
            {
                new Engine().Evaluate("var result = (() => eval(" + Quote(script) + "))(); typeof result + ' ' + result")
                    .ToString().Should().Be(expected, script);
            }
        }
    }

    private static string Quote(string script) => "\"" + script + "\"";
}
