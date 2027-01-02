#nullable enable

using Jint.Native;
using Jint.Runtime;

namespace Jint.Tests.Runtime;

/// <summary>
/// An operator has several forms in the interpreter: on raw numbers, on evaluated values, as a condition, and as a
/// compound assignment to each kind of target. Whatever form runs, the result, the error and the order in which the
/// operands are converted are the same.
/// </summary>
public class OperatorFormsTests
{
    // Each text is an expression. The objects write down their conversions.
    private static readonly string[] _values =
    [
        "0", "-0", "1", "-7", "2.5", "-2.5", "33", "2147483647", "-2147483648", "4294967295", "1e300", "NaN", "Infinity", "-Infinity",
        "'5'", "'abc'", "''", "true", "false", "null", "undefined", "0n", "3n", "-7n", "'7n'", "Symbol.iterator", "Object(2n)", "Object(3)", "[4]", "{}",
        "new Date(5)", "({ valueOf() { log.push(side + 'v'); return 6; }, toString() { log.push(side + 's'); return 'text'; } })",
        "({ valueOf() { log.push(side + 'v'); return 6n; } })", "({ valueOf() { log.push(side + 'v'); throw new RangeError(side); } })", "host",
    ];

    /// <summary>A host operand, with a CLR operator for some of the operators and some of the operands.</summary>
    public sealed class HostNumber(double value)
    {
        public static double operator +(HostNumber left, double right) => left.Value + right;
        public static double operator -(HostNumber left, double right) => left.Value - right;
        public static double operator *(HostNumber left, HostNumber right) => left.Value * right.Value;
        public static bool operator <(HostNumber left, double right) => left.Value < right;
        public static bool operator >(HostNumber left, double right) => left.Value > right;
        public static double operator -(HostNumber operand) => -operand.Value;

        private double Value { get; } = value;

        public override string ToString() => "host";
    }

    private const string Prelude = """
        var log = [], side = '', g;
        function show(v) {
            if (typeof v === 'string') return 'string ' + v;
            if (Object.is(v, -0)) return 'number -0';
            return typeof v + ' ' + String(v);
        }
        function run(form, left, right) {
            log = [];
            var result;
            try { result = show(form(left, right)); } catch (e) { result = e.name + ': ' + e.message; }
            return result + ' [' + log + ']';
        }
        function operand(name, make) {
            var value = make();
            if (value !== null && typeof value === 'object' && value !== host) {
                for (const key of ['valueOf', 'toString']) {
                    if (Object.hasOwn(value, key)) {
                        const original = value[key];
                        value[key] = function () { side = name; return original.call(this); };
                    }
                }
            }
            return value;
        }

        """;

    [TestCase("+")]
    [TestCase("-")]
    [TestCase("*")]
    [TestCase("/")]
    [TestCase("%")]
    [TestCase("**")]
    [TestCase("&")]
    [TestCase("|")]
    [TestCase("^")]
    [TestCase("<<")]
    [TestCase(">>")]
    [TestCase(">>>")]
    public void AnArithmeticOperatorMeansTheSameInEveryForm(string op)
    {
        CompareForms($$"""
            [
                (a, b) => a {{op}} b,
                (a, b) => { var r = a {{op}} b; return r; },
                (a, b) => [a][0] {{op}} [b][0],
                (a, b) => { a {{op}}= b; return a; },
                (a, b) => a {{op}}= b,
                (a, b) => { var o = { x: a }; o.x {{op}}= b; return o.x; },
                (a, b) => { var o = [a]; return o[0] {{op}}= b; },
                (a, b) => { g = a; g {{op}}= b; return g; },
                (a, b) => { class C { #x = a; f() { return this.#x {{op}}= b; } } return new C().f(); },
                (a, b) => { var it = (function* () { return (yield) {{op}} (yield); })(); it.next(); it.next(a); return it.next(b).value; },
            ]
            """);
    }

    [TestCase("<")]
    [TestCase(">")]
    [TestCase("<=")]
    [TestCase(">=")]
    [TestCase("==")]
    [TestCase("!=")]
    [TestCase("===")]
    [TestCase("!==")]
    public void AComparisonMeansTheSameInEveryForm(string op)
    {
        CompareForms($$"""
            [
                (a, b) => a {{op}} b,
                (a, b) => { if (a {{op}} b) return true; return false; },
                (a, b) => a {{op}} b ? true : false,
                (a, b) => !!([a][0] {{op}} [b][0]),
                (a, b) => { var it = (function* () { return (yield) {{op}} (yield); })(); it.next(); it.next(a); return it.next(b).value; },
                (a, b) => { var it = (function* () { if ((yield) {{op}} (yield)) return true; return false; })(); it.next(); it.next(a); return it.next(b).value; },
            ]
            """);
    }

    [TestCase("-")]
    [TestCase("~")]
    public void AUnaryOperatorMeansTheSameInEveryForm(string op)
    {
        CompareForms($$"""
            [
                (a) => {{op}}a,
                (a) => { var r = {{op}}a; return r; },
                (a) => { var it = (function* () { return {{op}}(yield); })(); it.next(); return it.next(a).value; },
            ]
            """);
    }

    [TestCase("++")]
    [TestCase("--")]
    public void AnUpdateMeansTheSameForEveryTarget(string op)
    {
        CompareForms($$"""
            [
                (a) => { var r = a{{op}}; return show(r) + ' ' + show(a); },
                (a) => { var o = { x: a }; var r = o.x{{op}}; return show(r) + ' ' + show(o.x); },
                (a) => { var o = [a]; var r = o[0]{{op}}; return show(r) + ' ' + show(o[0]); },
                (a) => { g = a; var r = g{{op}}; return show(r) + ' ' + show(g); },
                (a) => { class C { #x = a; f() { var r = this.#x{{op}}; return show(r) + ' ' + show(this.#x); } } return new C().f(); },
                (a) => { var r = eval('a{{op}}'); return show(r) + ' ' + show(a); },
            ]
            """);
    }

    /// <summary>
    /// What the specification says, so that the forms do not only agree with each other.
    /// </summary>
    [TestCase("a + b", "1", "'2'", "string 12")]
    [TestCase("a + b", "null", "true", "number 1")]
    [TestCase("a + b", "[1]", "{}", "string 1[object Object]")]
    [TestCase("a - b", "'5'", "true", "number 4")]
    [TestCase("a - b", "-0", "0", "number -0")]
    [TestCase("a * b", "0", "-5", "number -0")]
    [TestCase("a * b", "3n", "-7n", "bigint -21")]
    [TestCase("a / b", "1", "-0", "number -Infinity")]
    [TestCase("a / b", "0", "0", "number NaN")]
    [TestCase("a / b", "-7n", "2n", "bigint -3")]
    [TestCase("a / b", "1n", "0n", "RangeError")]
    [TestCase("a % b", "-4", "2", "number -0")]
    [TestCase("a % b", "5", "-Infinity", "number 5")]
    [TestCase("a % b", "-2147483648", "-1", "number -0")]
    [TestCase("a % b", "-7n", "2n", "bigint -1")]
    [TestCase("a % b", "1n", "0n", "RangeError")]
    [TestCase("a ** b", "1", "Infinity", "number NaN")]
    [TestCase("a ** b", "NaN", "0", "number 1")]
    [TestCase("a ** b", "2n", "-1n", "RangeError")]
    [TestCase("a & b", "4294967295", "-1", "number -1")]
    [TestCase("a | b", "2147483648", "0", "number -2147483648")]
    [TestCase("a ^ b", "NaN", "5.9", "number 5")]
    [TestCase("a << b", "1", "33", "number 2")]
    [TestCase("a >> b", "-8", "1", "number -4")]
    [TestCase("a >>> b", "-1", "0", "number 4294967295")]
    [TestCase("a >>> b", "1n", "0n", "TypeError")]
    [TestCase("a * b", "1n", "1", "TypeError")]
    [TestCase("a < b", "'10'", "'9'", "boolean true")]
    [TestCase("a < b", "'10'", "9", "boolean false")]
    [TestCase("a <= b", "undefined", "undefined", "boolean false")]
    [TestCase("a >= b", "null", "0", "boolean true")]
    [TestCase("a < b", "2n", "2.5", "boolean true")]
    [TestCase("a > b", "1n", "-Infinity", "boolean true")]
    [TestCase("a < b", "-Infinity", "Infinity", "boolean true")]
    [TestCase("a <= b", "1n", "'x'", "boolean false")]
    [TestCase("a == b", "null", "undefined", "boolean true")]
    [TestCase("a == b", "'1'", "1n", "boolean true")]
    [TestCase("a == b", "NaN", "NaN", "boolean false")]
    [TestCase("-a", "0", "", "number -0")]
    [TestCase("-a", "'3'", "", "number -3")]
    [TestCase("~a", "4294967295", "", "number 0")]
    [TestCase("~a", "5n", "", "bigint -6")]
    [TestCase("+a", "1n", "", "TypeError")]
    public void AnOperatorGivesWhatTheSpecificationSays(string expression, string left, string right, string expected)
    {
        var engine = new Engine();
        engine.Evaluate(Prelude + $"run((a, b) => {expression}, {left}, {(right.Length == 0 ? "0" : right)})").AsString()
            .Should().MatchRegex("^" + System.Text.RegularExpressions.Regex.Escape(expected) + "(:.*)? \\[\\]$");
    }

    [Test]
    public void MinusOneIsNotAllocated()
    {
        JsNumber.Create(-1L).Should().BeSameAs(JsNumber.Create(-1));
        JsNumber.Create(-1d).Should().BeSameAs(JsNumber.Create(-1));
    }

    /// <summary>
    /// Two BigInt objects are BigInts once they are converted, so <c>+=</c> adds them, as <c>+</c> does
    /// (https://tc39.es/ecma262/#sec-applystringornumericbinaryoperator).
    /// </summary>
    [TestCase("let a = Object(1n); a += Object(2n); a", "3")]
    [TestCase("let o = { x: Object(1n) }; o.x += Object(2n); o.x", "3")]
    public void AdditionAssignmentTakesTwoBigIntObjects(string script, string expected)
    {
        new Engine().Evaluate(script).ToString().Should().Be(expected);
    }

    /// <summary>
    /// What an operator throws while it converts its operands is reported at the operator's own expression, whatever
    /// form runs.
    /// </summary>
    [TestCase("return  (s OP b);")]
    [TestCase("if (   (s OP b)) return 1;")]
    [TestCase("return  [  s OP b][0];")]
    public void AnErrorIsReportedAtTheOperator(string statement)
    {
        foreach (var op in new[] { "+", "-", "*", "/", "%", "**", "&", "|", "^", "<<", ">>", ">>>", "<", ">", "<=", ">=", "in" })
        {
            ErrorPosition(statement.Replace("OP", op)).Should().Be(statement.IndexOf("s OP", StringComparison.Ordinal) + 1, op);
        }
    }

    [TestCase("  s OP= b;")]
    [TestCase("  o.x OP= b;")]
    [TestCase("  a[0] OP= b * 1;")]
    [TestCase("  g OP= b;")]
    [TestCase("return  (s OP= b);")]
    public void AnErrorIsReportedAtTheAssignment(string statement)
    {
        foreach (var op in new[] { "+", "-", "*", "/", "%", "**", "&", "|", "^", "<<", ">>", ">>>" })
        {
            var column = statement.StartsWith("return", StringComparison.Ordinal) ? 10 : 3;
            ErrorPosition(statement.Replace("OP", op)).Should().Be(column, op);
        }
    }

    [TestCase("return  'a' + 'b' + s;", "'a'")]
    [TestCase("return  'a' + 'b' + 'c' + 'd' + s;", "'a'")]
    [TestCase("return  b + b + s + b;", "b + b")]
    [TestCase("var t = 'a';   t += s;", "t += s")]
    [TestCase("var t = 'a';  t += 'b'; t += s;", "t += s")]
    [TestCase("var t = 'a';   t = t + s;", "t + s")]
    [TestCase("var t = 'a';  t = t + 'b'; t = t + s;", "t + s")]
    [TestCase("  ++s;", "++s")]
    [TestCase("  s--;", "s--")]
    [TestCase("  ++o.x;", "++o.x")]
    [TestCase("  return  --a[0];", "--a[0]")]
    [TestCase("  ++g;", "++g")]
    [TestCase("  return  (s instanceof b);", "s instanceof")]
    [TestCase("  if (  s instanceof b) return 1;", "s instanceof")]
    public void AnErrorIsReportedAtTheExpressionOfTheOperator(string statement, string expression)
    {
        ErrorPosition(statement).Should().Be(statement.IndexOf(expression, StringComparison.Ordinal) + 1);
    }

    /// <summary>
    /// A call is no operator: its own frame and the frames above it stay where they were.
    /// </summary>
    [Test]
    public void AnErrorInACalledFunctionKeepsItsPositions()
    {
        var engine = new Engine();
        engine.Execute("function inner() {\n  throw new Error('x'); }\nfunction run(b) {\n  return b <   inner(); }");
        var error = Invoking(() => engine.Execute("run(1)")).Should().ThrowExactly<JavaScriptException>().Which;

        error.JavaScriptStackTrace!.Replace("\r", "").Should().StartWith(
            "    at inner (<anonymous>:2:9)\n    at run (<anonymous>:4:16)");
    }

    [TestCase("return  -s;")]
    [TestCase("return  ~s;")]
    [TestCase("return  +s;")]
    [TestCase("var x = [-s];")]
    [TestCase("var x = [~s];")]
    [TestCase("o.x *= ~s;")]
    public void AnErrorIsReportedAtTheUnaryOperator(string statement)
    {
        ErrorPosition(statement).Should().Be(statement.IndexOf('s', statement.IndexOf(" ", StringComparison.Ordinal)));
    }

    /// <summary>
    /// Converting an operand can run script, which has positions of its own. What fails after it is still the operator's.
    /// </summary>
    [TestCase("o", "Symbol()")]
    [TestCase("Symbol()", "o")]
    [TestCase("o", "1n")]
    [TestCase("returnsSymbol", "1")]
    [TestCase("1", "returnsSymbol")]
    [TestCase("returnsObjects", "1")]
    [TestCase("1", "returnsObjects")]
    [TestCase("exotic", "Symbol()")]
    [TestCase("exoticReturnsObject", "1")]
    [TestCase("getsNoMethod", "1")]
    [TestCase("getsNumberToPrimitive", "1")]
    [TestCase("1", "getsNumberToPrimitive")]
    [TestCase("getsValueOfThatThrows", "1")]
    [TestCase("getsNumberValueOf", "1")]
    public void AnErrorAfterAnOperandRanScriptIsReportedAtTheOperator(string left, string right)
    {
        string[] arithmetic = ["+", "-", "*", "/", "%", "**", "&", "|", "^", "<<", ">>", ">>>"];
        var statements = new List<(string Text, string Expression)>();
        foreach (var op in arithmetic)
        {
            statements.Add(($"return  [l {op} r][0];", "l " + op));
            statements.Add(($"  l {op}= r;", "l " + op));
            statements.Add(($"var p = {{ x: l }};  p.x {op}= r;", "p.x " + op));
        }

        statements.Add(("var s = 'begin';  s += 'more'; s += l;  s += r;", "s += " + (left == "o" || left == "exotic" || left == "1" ? "r" : "l")));
        statements.Add(("return  (l + r) + 'x';", "l + r"));
        if (right != "1n")
        {
            foreach (var op in new[] { "<", ">", "<=", ">=" })
            {
                statements.Add(($"return  [l {op} r][0];", "l " + op));
                statements.Add(($"if (  l {op} r) return 1;", "l " + op));
            }
        }

        foreach (var (text, expression) in statements)
        {
            var engine = new Engine();
            engine.Execute($$"""
                function returns(value) {
                    return function () {
                        var v = value;
                        return v; };
                }
                var o = { valueOf: returns(2) };
                var returnsSymbol = { valueOf: returns(Symbol()) };
                var returnsObjects = { valueOf: returns({}), toString: returns({}) };
                var exotic = { [Symbol.toPrimitive]: returns(2) };
                var exoticReturnsObject = { [Symbol.toPrimitive]: returns({}) };
                function gets(key, value, rest) { return Object.defineProperty(rest, key, { get: returns(value) }); }
                var getsNoMethod = gets(Symbol.toPrimitive, undefined, { valueOf: returns({}), toString: returns({}) });
                var getsNumberToPrimitive = gets(Symbol.toPrimitive, 1, {});
                var getsValueOfThatThrows = gets('valueOf', Symbol.prototype.valueOf, {});
                var getsNumberValueOf = gets('valueOf', 1, { toString: Symbol.prototype.toString });
                function run(l, r) {
                {{text}} }
                """);

            // twice: a chain of + remembers what its first run gave
            for (var i = 0; i < 2; i++)
            {
                if (text.Contains("s += l") && right == "1n")
                {
                    continue;
                }

                var error = Invoking(() => engine.Execute($"run({left}, {right})")).Should().ThrowExactly<JavaScriptException>(text).Which;
                error.JavaScriptStackTrace.Should().StartWith($"    at run (<anonymous>:17:{text.IndexOf(expression, StringComparison.Ordinal) + 1})", text);
            }
        }
    }

    [TestCase("1")]
    [TestCase("undefined")]
    public void AnErrorAfterAGetterOfHasInstanceIsReportedAtTheOperator(string handler)
    {
        var engine = new Engine();
        engine.Execute($$"""
            var target = { get [Symbol.hasInstance]() {
                return {{handler}}; } };
            """);

        var error = Invoking(() => engine.Execute("var r =   1 instanceof target;")).Should().ThrowExactly<JavaScriptException>().Which;
        error.JavaScriptStackTrace.Should().StartWith("    at <anonymous>:1:11");
    }

    private static int ErrorPosition(string statement)
    {
        var engine = new Engine();
        engine.Execute("var g; function run(s, b) { g = s; var o = { x: s }, a = [s];\n" + statement + " }");
        var error = Invoking(() => engine.Execute("run(Symbol(), 2)")).Should().ThrowExactly<JavaScriptException>().Which;
        var position = error.JavaScriptStackTrace!.Split('\n')[0];
        position.Should().Contain("at run (<anonymous>:2:");
        return int.Parse(position[(position.LastIndexOf(':') + 1)..].TrimEnd(')', '\r'));
    }

    private static void CompareForms(string forms)
    {
        // Operator overloading takes the lanes on evaluated values, and no operand here is an object of the host.
        foreach (var overloading in new[] { false, true })
        {
            var engine = new Engine(options => options.Interop.AllowOperatorOverloading = overloading);
            engine.SetValue("host", new HostNumber(4));
            var differences = engine.Evaluate(Prelude + $$"""
                var forms = {{forms}};
                var values = [{{string.Join(",\n", _values.Select(static v => $"() => ({v})"))}}];
                var texts = {{System.Text.Json.JsonSerializer.Serialize(_values)}};
                var differences = [];
                for (var l = 0; l < values.length; l++) {
                    for (var r = 0; r < (forms[0].length === 2 ? values.length : 1); r++) {
                        var expected = run(forms[0], operand('left ', values[l]), operand('right ', values[r]));
                        for (var f = 1; f < forms.length; f++) {
                            // twice, because the second run finds what the first one remembered
                            for (var n = 0; n < 2; n++) {
                                var actual = run(forms[f], operand('left ', values[l]), operand('right ', values[r]));
                                if (actual !== expected) {
                                    differences.push(texts[l] + ' and ' + texts[r] + ', form ' + f + ': ' + actual + ', not ' + expected);
                                }
                            }
                        }
                    }
                }
                differences.slice(0, 20).join('\n');
                """).AsString();

            differences.Should().BeEmpty(overloading ? "operator overloading is on" : "operator overloading is off");
        }
    }
}
