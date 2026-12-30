#nullable enable

namespace Jint.Tests.Runtime;

/// <summary>
/// Pins how the fused numeric lanes of <c>JintBinaryExpression</c> read an identifier operand: every lane, over every
/// place a binding can live in, answers what the generic path answers for the same operands. The generic answer comes
/// from the same expressions over member reads, a shape that arms no lane.
/// </summary>
public class SlotOperandLaneTests
{
    // One statement list with every lane in it. A and B stand for the operands; m is an array of arrays.
    private const string Lanes = """
        out.push(show(A < B), show(A > B), show(A <= B), show(A >= B), show(A == B), show(A != B), show(A === B), show(A !== B));
        out.push(show(A < 3), show(A > 3), show(A <= 3), show(A >= 3), show(A == 3), show(A != 3), show(A === 3), show(A !== 3));
        if (A < B) out.push('lt'); if (A >= B) out.push('ge'); if (A == B) out.push('eq'); if (A !== B) out.push('sne');
        if (A % 4 == 3) out.push('mod'); if (B % 4 !== 3) out.push('nmod'); out.push(show(A % 4 === 3), show(B % 4 != 3));
        out.push(show(A + B), show(A - B), show(A * B), show(A / B), show(A % B), show(2 - A), show(2 * B), show((A - B) * (B / A)));
        out.push(show(A & B), show(A | B), show(A ^ B), show(A << B), show(A >> B), show(A >>> B), show(A & 6), show((A | B) - 1));
        sink[0] = A * B - B * 2 + A * A; out.push(show(sink[0]));
        sink[0] = m[1][0] * A + m[0][1] * B; out.push(show(sink[0]));
        for (var i = 0; i < 2; i++) { sink[0] = m[i][0] * A - m[0][i] * B; out.push(show(sink[0])); }
        """;

    private const string Prelude = """
        var show = v => typeof v + ':' + (Object.is(v, -0) ? '-0' : String(v));
        var m = [[1.5, 2], [3, 4]], sink = [0];
        """;

    private static readonly string[] _values = ["7, 3", "3, 3", "-0, 0", "NaN, 1", "2.5, -7", "4294967298, 2", "'5', 2", "3, '3'", "undefined, 1", "null, true"];

    private static string Read(string a, string b) => Lanes.Replace("A", a).Replace("B", b);

    private static string Generic(string operands) => new Engine().Evaluate($$"""
        {{Prelude}}
        (function () {
            var out = [], v = [{{operands}}], o = { a: v[0], b: v[1] };
            for (var round = 0; round < 3; round++) { {{Read("o.a", "o.b")}} }
            return out.join();
        })()
        """).AsString();

    [Theory]
    [InlineData("function f(v) { var out = [], a = v[0], b = v[1]; for (var r = 0; r < 3; r++) { LANES } return out.join(); }", TestDisplayName = "Var slots")]
    [InlineData("function f(v) { const out = [], a = v[0]; let b = v[1]; for (let r = 0; r < 3; r++) { LANES } return out.join(); }", TestDisplayName = "Lexical slots, read from a nested scope")]
    [InlineData("function f(v) { var out = [], a = v[0], b = v[1]; function g() { LANES } g(); g(); g(); return out.join(); }", TestDisplayName = "Slots of an enclosing function")]
    [InlineData("var out, a, b; function f(v) { out = []; a = v[0]; b = v[1]; for (var r = 0; r < 3; r++) { LANES } return out.join(); }", TestDisplayName = "Global vars, read from a function")]
    [InlineData("let out, a, b; function f(v) { out = []; a = v[0]; b = v[1]; for (var r = 0; r < 3; r++) { LANES } return out.join(); }", TestDisplayName = "Global lexical bindings")]
    [InlineData("var a; function f(v) { var out = [], b = v[1]; a = v[0]; for (var r = 0; r < 3; r++) { LANES } return out.join(); }", TestDisplayName = "A global and a slot")]
    [InlineData("function f(v) { var out = []; function* g() { var a = v[0], b = v[1]; for (var r = 0; r < 3; r++) { LANES yield; } } for (var _ of g()) { } return out.join(); }", TestDisplayName = "A generator's slots")]
    [InlineData("function f(v) { var out = []; (async function () { var a = v[0], b = v[1]; for (var r = 0; r < 3; r++) { LANES } })(); return out.join(); }", TestDisplayName = "An async function's slots")]
    public void EveryLaneReadsAnOperandAsTheGenericPathDoes(string function)
    {
        var engine = new Engine();
        engine.Execute(Prelude + function.Replace("LANES", Read("a", "b")));

        // One engine for every pair, so that a site warmed by numbers also meets the operands it has to decline.
        foreach (var operands in _values)
        {
            engine.Evaluate($"f([{operands}])").AsString().Should().Be(Generic(operands), $"the operands are {operands}");
        }
    }

    [Fact]
    public void EveryLaneReadsTopLevelVarsFromTopLevelCode()
    {
        foreach (var operands in _values)
        {
            new Engine().Evaluate($$"""
                {{Prelude}}
                var out = [], v = [{{operands}}], a = v[0], b = v[1];
                for (var round = 0; round < 3; round++) { {{Read("a", "b")}} }
                out.join();
                """).AsString().Should().Be(Generic(operands), $"the operands are {operands}");
        }
    }

    [Theory]
    [InlineData("a < b"), InlineData("b > a"), InlineData("a === 7"), InlineData("a % 4 == 3"), InlineData("a - b"), InlineData("b * a"), InlineData("a ^ b"), InlineData("b & a")]
    [InlineData("(sink[0] = a * b + b * 2)"), InlineData("(sink[0] = m[0][0] * b + m[1][1] * a)")]
    public void AGlobalThatBecomesAnAccessorIsCalledOncePerRead(string expression)
    {
        new Engine().Evaluate($$"""
            {{Prelude}}
            globalThis.a = 7;
            var b = 3, reads = 0, first;
            function f() { return {{expression}}; }
            for (var i = 0; i < 3; i++) { first = f(); }
            Object.defineProperty(globalThis, 'a', { get() { reads++; return 7; } });
            f() === first && f() === first && reads === 2;
            """).Should().Be(true);
    }

    [Theory]
    [InlineData("a < b"), InlineData("b < a"), InlineData("a === 7"), InlineData("a % 4 == 3"), InlineData("a - b"), InlineData("b * a"), InlineData("a ^ b"), InlineData("b & a")]
    [InlineData("(sink[0] = a * b + b * 2)"), InlineData("(sink[0] = m[0][0] * b + m[1][1] * a)"), InlineData("(sink[0] = m[a][0] * b + b * 2)"), InlineData("b < a.length")]
    public void ABindingInItsDeadZoneThrowsFromEveryLane(string expression)
    {
        new Engine().Evaluate($$"""
            {{Prelude}}
            function f() {
                var b = 3;
                {
                    let read = () => {{expression}}, thrown = '';
                    for (var i = 0; i < 2; i++) { try { read(); } catch (e) { thrown += e.name; } }
                    let a = 1;
                    read();
                    return thrown;
                }
            }
            f() + f();
            """).Should().Be("ReferenceErrorReferenceErrorReferenceErrorReferenceError");
    }
}
