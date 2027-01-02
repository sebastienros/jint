#nullable enable
#pragma warning disable JINT0002 // the compiler is a preview area

using System.Globalization;
using Jint.Native;
using Jint.Native.Function;
using Jint.Runtime;

namespace Jint.Tests.Runtime.Compilation;

/// <summary>
/// Compiled code gives what the interpreter gives: the same value or error, at the same place, after the same number of
/// statements. Each function here runs in both for every pair of arguments.
/// </summary>
public class CompiledFunctionTests
{
    private const string Setup = """
        var outer = 3;
        function text() { return 'text'; }
        function thrower() { throw new TypeError('thrown'); }
        function symbol() { return Symbol(); }
        var elsewhere = new Function('\n\n\n\n\n  return Symbol();');
        """;

    private static readonly string[] _arguments =
    [
        "1", "2.5", "-0", "NaN", "Infinity", "4294967297", "'7'", "'q'", "''", "true", "null", "undefined", "3n", "0n", "({})", "[]",
        "({ valueOf() { log += 'v'; return 4; } })",
        "({ valueOf() { throw new Error('valueOf'); } })",
        "({ valueOf: Symbol.prototype.valueOf })",
        "Symbol('s')",
    ];

    private static readonly string[] _binaryOperators =
    [
        "+", "-", "*", "/", "%", "**", "&", "|", "^", "<<", ">>", ">>>", "<", "<=", ">", ">=", "==", "!=", "===", "!==", "&&", "||", "??",
    ];

    private static IEnumerable<string> Bodies()
    {
        foreach (var op in _binaryOperators)
        {
            yield return $"return a {op} b;";
            yield return $"return a {op} 2;";
            yield return $"return 2 {op} a;";
            yield return $"let x = 5;\nlet y = a {op} x;\nreturn y;";
            yield return $"if (a {op} b) {{ return 'yes'; }}\nreturn 'no';";
        }

        foreach (var op in _binaryOperators.Where(x => x is not ("<" or "<=" or ">" or ">=" or "==" or "!=" or "===" or "!==" or "&&" or "||" or "??")))
        {
            yield return $"let x = 7;\nx {op}= 3;\nx {op}= a;\nreturn x;";
            yield return $"return a {op}= b;";
        }

        foreach (var op in new[] { "-", "+", "~", "!", "typeof " })
        {
            yield return $"return {op}a;";
            yield return $"let x = 2.5;\nreturn {op}x;";
        }

        foreach (var update in new[] { "x++", "x--", "++x", "--x" })
        {
            yield return $"let x = a;\nlet y = {update};\nreturn typeof y + String(outer) + (typeof x);";
            yield return $"let x = a;\nlet y = {update};\nreturn y;";
            yield return $"let x = a;\n{update};\nreturn x;";
            yield return $"let x = 4;\nreturn {update} + x;";
        }

        string[] others =
        [
            // the order of evaluation, where an operand is assigned after it is read
            "return a + (a = 5) + a;",
            "let x = 1;\nreturn (x = 2) * (x = 3) + x++ - x;",
            "let x = 1;\nreturn x + (x = a) + x;",
            "let x = 1;\nx += (x = 5);\nreturn x;",
            "let x = 1;\nreturn x < (x = 2);",
            "return (a, b);",
            "return (a = 1, a + 1);",

            // mixed with expressions that stay with their handlers
            "return outer + a;",
            "return a + text();",
            "return a - 1 + missing;",
            "return a +\n  thrower();",
            "outer = 3;\nreturn a === undefined ? 'u' : a === null ? 'n' : a;",
            "if (text()) return a;\nthrower();",
            "return typeof missing + typeof a;",
            "return [1, 2].length * a;",

            // an error that a built-in raises after a callback returned, which is located at the statement
            "a++;\nreturn 'x'.replace('x', symbol) + a;",
            "a;\nreturn 'x'.replace('x', elsewhere) + a;",
            "a;\nreturn a +\n 'x'.replace('x', function () {\n  1;\n  return Symbol();\n });",
            "if (a) {\n a;\n 'x'.replace('x', symbol);\n}\nelse {\n 'x'.replace('x', symbol);\n}",
            "{\n a;\n { a; a; }\n if (a)\n  'x'.replace('x', symbol);\n}",
            "{\n { a; a; }\n}\nif ('x'.replace('x', symbol)) return a;",

            // the same where the callback is compiled as well and runs no handler
            "a;\nreturn Object.keys(new Proxy({}, { ownKeys: function (t) {\n  let n = 0;\n  n++;\n } }));",
            "a;\nreturn Object.keys(new Proxy({}, { ownKeys: function (t) {\n  let n = 0;\n  if (t) { n++; t; }\n } }));",

            // nested choices
            "return a ? b : 3;",
            "return a < b ? a > 1 ? 1 : 'x' : 2;",
            "return (a < b) + (b < a);",
            "return (a && b) || 3;",
            "if (a < b && b < 10 || !a) return 1;\nelse return 2;",
            "return !(a && b) ? (a || 1) : (b ?? 2);",
            "let x = 7;\nreturn (x % 4 || a) + (x % 7 || a) + (x * 2 && a);",
            "let t = a < b;\nt = !t;\nreturn t;",
            "return (1 < 2) ?? a;",

            // statements
            "a;\nb;",
            "return;",
            ";\nreturn 5;",
            "{ }\n{ let x = a; }\n{ let x = b; return x; }",
            "const k = 2;\n{\n const k = a * 3;\n if (k > 4) return k;\n}\nreturn k;",
            "var x;\nif (a) { var x = b; }\nreturn x;",
            "let s = 0;\nfor (let i = 0; i < 10; i++) {\n if (i == 3) continue;\n if (i == 8) break;\n s += i * 2;\n}\nreturn s + a;",
            "let s = 0, i = 0;\nwhile (i < 5) {\n s += i;\n i++\n}\ndo { s -= 1; if (s === 7) continue; } while (s > 3);\nreturn s;",
            "let s = 0;\nfor (let i = 0, j = 5; i < j; i++, j--) for (;;) { s += i; break; }\nreturn s + a;",
            "let s = 0;\nfor (let i = 0; i < 3; i++) { s = s + a; s += b; }\nreturn s;",
            "let n = 0;\nfor (var i = 0; i < 3; ++i) { let x; n += x === a ? 1 : 0; x = 1; }\nreturn n + i;",
            "let s = 0;\nfor (let i = 0; i < 6; i++) { s += i % 2 === 0 ? i : -i; s = s * 31 | 0; s ^= i << 3; s >>>= 1; }\nreturn s;",
            "let z = -0;\nreturn 1 / z + 1 / (z * a);",
            "while (true) { if (a) return a; a = b; b = 1; }",
        ];
        foreach (var body in others)
        {
            yield return body;
        }
    }

    [TestCaseSource(nameof(Bodies))]
    public void GivesWhatTheInterpreterGives(string body)
    {
        var script = Setup + "\nfunction f(a, b) {\n" + body + "\n}";

        // A constraint that counts turns off some of the faster ways of the interpreter, so both are compared with one and without.
        foreach (var counts in new[] { true, false })
        {
            // Without one, a simple loop of the interpreter locates an error at the loop, where #5360 will name the statement.
            if (!counts && body.Contains("s = s + a; s += b;"))
            {
                continue;
            }

            var interpreted = new Runner(script, isCompiled: false, counts);
            var compiled = new Runner(script, isCompiled: true, counts);

            foreach (var a in _arguments)
            {
                foreach (var b in body.Contains('b') ? _arguments : ["1"])
                {
                    compiled.Call(a, b).Should().Be(interpreted.Call(a, b), $"of a = {a} and b = {b}");
                }
            }

            compiled.IsCompiled.Should().BeTrue();
            interpreted.IsCompiled.Should().BeFalse();
        }
    }

    [TestCase("function f(a) { let s = 0; for (let i = 0; i < 2; i++) { s += i; if (s) { } } return s; }")]
    [TestCase("var f = (a) => a + 1;")]
    [TestCase("class A { x = [1]; } var f = function () { return new A().x; }")]
    [TestCase("function f(a) { return g() + a; } function g() { return 1; }")]
    public void ALimitOfTheHostEndsItAtTheSamePlace(string script)
    {
        for (var limit = 1; limit < 20; limit++)
        {
            new Runner(script, isCompiled: true).CallUntil(limit).Should().Be(new Runner(script, isCompiled: false).CallUntil(limit), $"at statement {limit}");
        }
    }

#if NET
    /// <summary>The variables in this are numbers and never objects, so nothing may allocate.</summary>
    [TestCase("let s = 0.5; for (let i = 0; i < n; i++) { s = s * 1.0001 + i % 7; } return s;")]
    [TestCase("var s = 0.5; for (var i = 0; i < n; i++) { if (i & 1) s -= i; else s += i / 3; } return s;")]
    [TestCase("for (let i = 0; i < n; i++) { total += 1.5; if (total % 2 === 0) { } if (total > i) { } }")]
    public void ACalculationAllocatesNothing(string body)
    {
        using var engine = new Engine(options =>
        {
            options.Compilation.Enabled = true;
            options.Compilation.CallThreshold = 1;
        });
        engine.Execute("let total = 5000.5; function f(n) { " + body + " }");
        engine.Invoke("f", 100);

        var before = GC.GetAllocatedBytesForCurrentThread();
        engine.Invoke("f", 20_000);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        allocated.Should().BeLessThan(20_000);
    }
#endif

    [TestCase("(a, b) => a * 2 + b")]
    [TestCase("a => a")]
    [TestCase("() => 7")]
    [TestCase("a => this === undefined ? 1 : a")]
    [TestCase("function (a, b, c, d) { return a + c; }")]
    [TestCase("function g(a) { return typeof g + a; }")]
    [TestCase("function (a) { 'use strict'; a += 1; return a; }")]
    public void OtherKindsOfFunctionsAreCompiled(string function)
    {
        var script = Setup + "\nvar f = " + function + ";";
        var interpreted = new Runner(script, isCompiled: false);
        var compiled = new Runner(script, isCompiled: true);

        compiled.Call("3", "4").Should().Be(interpreted.Call("3", "4"));
        compiled.Call("'x'").Should().Be(interpreted.Call("'x'"));
        compiled.Call().Should().Be(interpreted.Call());
        compiled.IsCompiled.Should().BeTrue();
    }

    [TestCase("function (a) { return () => a; }")]
    [TestCase("function (a) { return x; let x = a; }", Description = "a read before the declaration")]
    [TestCase("function (a) { const x = a; x = 1; }")]
    [TestCase("function (a) { const x = a; x++; }")]
    [TestCase("function (a) { let x = function () { }; return x.name; }")]
    [TestCase("function (a) { return a.length; }")]
    [TestCase("function (a) { return eval('a'); }")]
    [TestCase("function (a) { return arguments[0]; }")]
    [TestCase("function (a) { return this === a; }")]
    [TestCase("function (a) { try { return a; } finally { } }")]
    [TestCase("function (a) { l: for (;;) { break l; } return a; }")]
    [TestCase("function (a) { let { x } = { x: 1 }; return x; }")]
    [TestCase("function (a) { a ||= 2; return a; }")]
    [TestCase("function (a = 1) { return a; }")]
    [TestCase("function (...a) { return a.length; }")]
    [TestCase("function (a) { return g(); function g() { return 1; } }")]
    [TestCase("function (a, b, c, d, e) { return e; }")]
    [TestCase("function (a) { return new.target; }")]
    [TestCase("function (a) { let s = ''; for (let i = 0; i < 9; i++) { s += i; } return s; }", Description = "the interpreter appends in place")]
    [TestCase("function (a) { let s = ''; let i = 0; while ((s = s + i) < '0123') { i++; } return s; }")]
    [TestCase("function (a, b) { for (let i = 0; i < 9; i++, a += b) { } return a; }")]
    public void TheRestStaysWithTheInterpreter(string function)
    {
        var script = Setup + "\nvar f = " + function + ";";
        var interpreted = new Runner(script, isCompiled: false);
        var compiled = new Runner(script, isCompiled: true);

        compiled.Call("3", "4").Should().Be(interpreted.Call("3", "4"));
        compiled.Call("'x'").Should().Be(interpreted.Call("'x'"));
        compiled.IsCompiled.Should().BeFalse();
    }

    private sealed class Runner
    {
        private readonly Engine _engine;
        private readonly StatementCounter _counter = new();

        internal Runner(string script, bool isCompiled, bool counts = true)
        {
            _engine = new Engine(options =>
            {
                options.Compilation.Enabled = isCompiled;
                options.Compilation.CallThreshold = 1;
                if (counts)
                {
                    options.AddConstraint(_counter);
                }
            });
            _engine.Execute("var log = '';\n" + script);
        }

        internal bool IsCompiled => ((ScriptFunction) _engine.GetValue("f"))._functionDefinition!._compiledCode is not null;

        /// <summary>The result of a call as text, with all that a host could see of it.</summary>
        internal string Call(params string[] arguments)
        {
            string result;
            try
            {
                var value = _engine.Evaluate("log = ''; f(" + string.Join(", ", arguments) + ")");
                result = value.Type + " " + Describe(value);
            }
            catch (JavaScriptException e)
            {
                result = e.Message + " " + e.Location.Start + e.JavaScriptStackTrace;
            }

            return result + " log:" + _engine.GetValue("log") + " statements:" + _counter.Statements.ToString(CultureInfo.InvariantCulture);
        }

        /// <summary>Where the call is when the host ends it before the given statement.</summary>
        internal string CallUntil(int statement)
        {
            _counter.Limit = statement;
            var exception = Caught.Exception(() => _engine.Invoke("f", 3));
            return exception?.GetType().Name + " " + exception?.Data[JintExceptionDataKeys.Location] + exception?.Data[JintExceptionDataKeys.CallStack];
        }

        private static string Describe(JsValue value)
            => value.IsNumber() && value.AsNumber() == 0 && 1 / value.AsNumber() < 0 ? "-0" : value.ToString();
    }

    private sealed class StatementCounter : Constraint
    {
        internal int Statements { get; private set; }

        internal int Limit { get; set; } = int.MaxValue;

        public override void Check()
        {
            if (++Statements >= Limit)
            {
                throw new NotSupportedException("The host ends the script.");
            }
        }

        public override void Reset() => Statements = 0;
    }
}
