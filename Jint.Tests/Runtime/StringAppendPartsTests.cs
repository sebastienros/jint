#nullable enable

using Jint.Native;
using Jint.Runtime;

namespace Jint.Tests.Runtime;

/// <summary>
/// The parts of a template and the number of a <c>+=</c> are written straight into the text that is being built
/// (<see cref="ConcatenationBuilder"/>, <see cref="JsString.ConcatenatedString"/>). What a script sees is what it sees
/// when each part is made a string first: the same text, the same conversions in the same order, and no change to a
/// string that something else holds.
/// </summary>
public class StringAppendPartsTests
{
    private static readonly string[] _numbers =
    [
        "0", "-0", "1", "-1", "7", "1023", "1024", "-1024", "4294967296", "9007199254740991", "-9007199254740991",
        "9007199254740993", "NaN", "Infinity", "-Infinity", "1e21", "-1e21", "1e20", "123456789012345680000", "1e-7", "1e-6",
        "-1.5e-7", "0.1", "0.1 + 0.2", "1.5", "-2.25", "1 / 3", "-1 / 3", "5e-324", "1.7976931348623157e308",
        "-2.2250738585072014e-308", "123456.789",
    ];

    /// <summary>
    /// A local's slot, a binding looked up by name, a variable of the script, which never owns its string, and its <c>let</c>.
    /// </summary>
    private static readonly string[] _scopes =
    [
        "(function () { BODY })()",
        "(function () { eval(''); BODY })()",
        "(function () { eval(\"var s = 'a', r\"); return (function () { REST })(); })()",
        "(0, eval)(`BODY`.replace(/return ([^;]*);$/, '$1'))",
        "let s = 'a', r; REST",
    ];

    private static string InScope(string scope, string rest)
    {
        if (scope.StartsWith("let", StringComparison.Ordinal))
        {
            // a script's completion value in place of the result of a function
            var end = rest.LastIndexOf("return ", StringComparison.Ordinal);
            return scope.Replace("REST", rest.Substring(0, end) + rest.Substring(end + "return ".Length));
        }

        rest = scope.Contains('`') ? rest.Replace("`", "\\`").Replace("${", "\\${") : rest;
        return scope.Replace("BODY", "var s = 'a', r; " + rest).Replace("REST", rest);
    }

    [Test]
    public void ANumberIsWrittenAsItsString([ValueSource(nameof(_numbers))] string number)
    {
        foreach (var scope in _scopes)
        {
            var engine = new Engine();
            engine.Execute($"var n = {number}, text = String(n);");

            engine.Evaluate(InScope(scope, "s += 'b'; s += n; s += ','; s += `<${n}>`; s += `${n}${n}`; return s;")).AsString()
                .Should().Be(engine.Evaluate("'ab' + text + ',<' + text + '>' + text + text").AsString());

            // an engine of its own, for the scope that declares s with let
            engine = new Engine();
            engine.Execute($"var n = {number}, text = String(n);");
            engine.Evaluate(InScope(scope, "s += 'b'; var m = n; for (var k = 0; k < 3; k++) { s += n; s += m; s += m * 1; s += ','; } return s;")).AsString()
                .Should().Be(engine.Evaluate("'ab' + (text + text + text + ',').repeat(3)").AsString());
            engine.Evaluate("`${n}` + `${n}|${-n}|${n}`").AsString()
                .Should().Be(engine.Evaluate("text + text + '|' + String(-n) + '|' + text").AsString());
        }
    }

    /// <summary>One assignment meets a number, which the next pass expects again, and then something else.</summary>
    [Test]
    public void AnAppendThatMetANumberTakesAnyValueNext([Values("v", "values[k]", "(v, values[k])", "give(v)")] string right, [Values("+= ", "= s + ")] string append)
    {
        foreach (var scope in _scopes)
        {
            var engine = new Engine();
            engine.Execute("""
                var values = [5000, 6000.5, 'x', 7, 7000, { valueOf() { return 8000; } }, -9000, null, 1e21, 10n, 2000, true, '', 3000, [1, 2], 4000];
                function give(v) { return v; }
                """);

            engine.Evaluate(InScope(scope, "s += 'b'; for (var k = 0; k < values.length; k++) { var v = values[k]; s " + append + right + "; s += ','; } return s;")).AsString()
                .Should().Be("ab5000,6000.5,x,7,7000,8000,-9000,null,1e+21,10,2000,true,,3000,1,2,4000,", scope);
        }
    }

    /// <summary>A number is written into the room that is left in a chunk, and goes on in the next one where that ends.</summary>
    [TestCase("i * 1001", 0)]
    [TestCase("i / 7", 0)]
    [TestCase("-i * 1e13 / 3", 1)]
    [TestCase("i * 1001", 3)]
    public void ManyNumbersFillOneChunkAfterAnother(string number, int prefix)
    {
        foreach (var scope in _scopes)
        {
            new Engine().Evaluate(InScope(scope, $"s = ''; s += 'p'.repeat({prefix}); var all = []; for (var i = 0; i < 3000; i++) {{ s += {number}; all.push({number}); }} return s === 'p'.repeat({prefix}) + all.join('');"))
                .Should().Be(JsBoolean.True, scope);
        }
    }

    [TestCase("var i = 1, j = 2; s += i + j + ','; s += i + j; s += `${i + j}${i}${j}`;", "a3,3312")]
    [TestCase("var i = 1n, j = 2n; s += i + j + ','; s += i; s += `${i + j}${i}${j}`;", "a3,1312")]
    [TestCase("s += 'b'; s += -0; s += 0 * -1; s += `${-0}`;", "ab000")]
    [TestCase("s += 'b'; s += true; s += null; s += undefined; s += `${true}${null}${undefined}`;", "abtruenullundefinedtruenullundefined")]
    [TestCase("s += 'b'; s += [1, [2, 3]]; s += `${[1, [2, 3]]}`; s += {}; s += `${{}}`;", "ab1,2,31,2,3[object Object][object Object]")]
    [TestCase("s += 'b'; s += ``; s += `${''}`; s += `${``}${'c'}`;", "abc")]
    [TestCase("s += 'b'; s += `-${s}-${s}`; s += `${s.length}`;", "ab-ab-ab8")]
    public void AnAppendGivesTheTextOfItsParts(string statements, string expected)
    {
        foreach (var scope in _scopes)
        {
            new Engine().Evaluate(InScope(scope, statements + " return s;")).AsString().Should().Be(expected, scope);
        }
    }

    /// <summary>
    /// A template converts each substitution with ToString before it evaluates the next one
    /// (https://tc39.es/ecma262/#sec-template-literals-runtime-semantics-evaluation); <c>+=</c> converts with ToPrimitive
    /// without a hint.
    /// </summary>
    [Test]
    public void ConversionsKeepTheirHintsAndTheirOrder()
    {
        foreach (var scope in _scopes)
        {
            var engine = new Engine();
            engine.Execute("""
                var log = [];
                function o(name) { log.push('get ' + name); return { [Symbol.toPrimitive](hint) { log.push(name + ' ' + hint); return hint === 'string' ? name : 5; } }; }
                """);

            engine.Evaluate(InScope(scope, "s += 'b'; s += o('x'); s += `${o('y')}-${o('z')}`; s += o('p') + o('q'); return s;")).AsString()
                .Should().Be("ab5y-z10");
            engine.Evaluate("log.join()").AsString()
                .Should().Be("get x,x default,get y,y string,get z,z string,get p,get q,p default,q default");

            new Engine().Evaluate(InScope(scope, "var d = new Date(0); s += 'b'; s += d; s += `${d}`; return s === 'ab' + d.toString() + d.toString();"))
                .AsBoolean().Should().BeTrue();
        }
    }

    [TestCase("s += Symbol('x');", "")]
    [TestCase("s += `<${Symbol('x')}${log.push('next')}>`;", "")]
    [TestCase("s += `<${log.push('first')}${Symbol('x')}${log.push('next')}>`;", "first")]
    public void ASymbolThrowsBeforeTheNextPartIsEvaluated(string append, string log)
    {
        foreach (var scope in _scopes)
        {
            var engine = new Engine();
            engine.Execute("var log = [];");

            engine.Evaluate(InScope(scope, "s += 'b'; try { " + append + " } catch (e) { r = e.name; } s += 'c'; return r + s;")).AsString()
                .Should().Be("TypeErrorabc");
            engine.Evaluate("log.join()").AsString().Should().Be(log);
        }
    }

    [TestCase("for (var k = 0; k < 3; k++) { s += (r = s, 5000 + k); }", "ab500050015002|ab50005001")]
    [TestCase("for (var k = 0; k < 3; k++) { s += (s += 'z', 5000 + k); }", "ab500050015002|undefined")]
    [TestCase("for (var k = 0; k < 3; k++) { s += (s = 'z', 5000 + k); } r = s;", "ab500050015002|ab500050015002")]
    [TestCase("s += `1${r = s}2`;", "ab1ab2|ab")]
    [TestCase("s += `1${(r = s, 3)}2`;", "ab132|ab")]
    [TestCase("s += `1${(s = 'z', 3)}2`; r = s;", "ab132|ab132")]
    [TestCase("s += `1${(s += 'z', 3)}2`;", "ab132|undefined")]
    [TestCase("s += `1${(s += 4, 3)}2`;", "ab132|undefined")]
    [TestCase("s += `1${(s += 'z', r = s, s = 'q', 3)}2`;", "ab132|abz")]
    [TestCase("s += `1${s += `x${5}`}2`;", "ab1abx52|undefined")]
    [TestCase("s += { valueOf() { r = s; return 7; } };", "ab7|ab")]
    [TestCase("s += `${{ toString() { s += 'z'; r = s; return 't'; } }}`;", "abt|abz")]
    [TestCase("r = s; s += 7; s += `${8}`;", "ab78|ab")]
    [TestCase("r = (s += 7); s += 8; s += `${9}`;", "ab789|ab7")]
    [TestCase("r = (s += `<${7}>`); s += `${8}`;", "ab<7>8|ab<7>")]
    [TestCase("try { s += `1${(s += 'z', r = 3)}2${nope}`; } catch (e) { s += e.name; }", "abzReferenceError|3")]
    [TestCase("try { s += `1${null.x}`; } catch (e) { s += `${1}`; }", "ab1|undefined")]
    public void WhatTheRightSideDoesToTheVariableChangesNoTextSomethingElseHolds(string statements, string expected)
    {
        foreach (var scope in _scopes)
        {
            new Engine().Evaluate(InScope(scope, "s += 'b'; " + statements + " s += ''; return s + '|' + r;")).AsString()
                .Should().Be(expected, scope);
        }
    }

    /// <summary>
    /// A symbol is reported at the statement, and a result that is too long at the part that made it so. Both are where
    /// they are reported when the variable does not own its string.
    /// </summary>
    [TestCase("s += `<${1}${bad}>${2}`;", "s += `<", "TypeError")]
    [TestCase("s += bad;", "s += bad", "TypeError")]
    [TestCase("s += `${1}${big}${second}${2}`;", "second", "RangeError")]
    public void AnErrorOfAnAppendIsReportedWhereItWas(string append, string place, string error)
    {
        foreach (var declaration in new[] { "var s = 'a';", "eval(\"var s = 'a'\");" })
        {
            var engine = new Engine();
            var big = new LengthOnlyString(JsString.MaxLength - 1);
            engine.SetValue("big", big);
            engine.SetValue("second", big);
            engine.Execute("var bad = Symbol('x');");
            var script = "(function () { " + declaration + " s += 'b'; s += 'c'; " + append + " })()";

            var exception = Invoking(() => engine.Evaluate(script)).Should().Throw<JavaScriptException>().Which;

            exception.Error.Get("name").AsString().Should().Be(error);
            exception.Location.Start.Column.Should().Be(script.IndexOf(place, StringComparison.Ordinal), declaration);
        }
    }

    /// <summary>
    /// An assignment that appends to its variable reports an error where the same right-hand side does when another variable
    /// takes the result: at the operator for <c>+</c>, and at the substitution for a template.
    /// </summary>
    [TestCase("s + bad")]
    [TestCase("s + givesBad")]
    [TestCase("s + givesObjects")]
    [TestCase("s + big")]
    [TestCase("`${s}<${bad}>`")]
    [TestCase("`${s}<${givesBad}>`")]
    [TestCase("`${s}<${givesObjects}>`")]
    [TestCase("`${s}${1}${big}${2}`")]
    public void AnAssignmentThatAppendsReportsAnErrorWhereItsRightSideDoes(string right)
    {
        // an operator makes one text of a right side before it extends a string in place, which this one cannot give
        string[] appends = right == "s + big" ? [""] : ["", "s = s + 'b'; ", "s += 'b'; s += 'c'; "];
        foreach (var scope in _scopes)
        {
            foreach (var append in appends)
            {
                ErrorPlace(scope, append + "s = " + right).Should().Be(ErrorPlace(scope, append + "r = " + right), scope + append);
            }
        }

        static string ErrorPlace(string scope, string statements)
        {
            var engine = new Engine();
            engine.SetValue("big", new LengthOnlyString(JsString.MaxLength));
            engine.Execute("var bad = Symbol('x'), givesBad = { toString() { return bad; } }, givesObjects = { toString() { return {}; } };");

            var exception = Invoking(() => engine.Evaluate(InScope(scope, statements + "; return s;"))).Should().Throw<JavaScriptException>().Which;

            return exception.Message + exception.Location.Start + exception.Location.End + exception.JavaScriptStackTrace;
        }
    }

    /// <summary>A long part is kept as it is rather than copied, so what extends the variable later must not reach it.</summary>
    [TestCase("s += `${s}${(s += 'z', 1)}`;")]
    [TestCase("s += `${(s += 'z', 1)}${s}`;")]
    public void ALongStringReadAndExtendedWithinOneTemplateKeepsTheTextThatWasRead(string append)
    {
        foreach (var scope in _scopes)
        {
            new Engine().Evaluate(InScope(scope, "s = ''; for (var i = 0; i < 200; i++) { s += 'abc'; } " + append + " return s;")).AsString()
                .Should().Be(LongResult(append), scope);
        }

        static string LongResult(string append)
        {
            var text = string.Concat(Enumerable.Repeat("abc", 200));
            return append.StartsWith("s += `${s}", StringComparison.Ordinal) ? text + text + "1" : text + "1" + text + "z";
        }
    }

    /// <summary>
    /// <c>s = s + t</c> and a template that begins with <c>s</c> append as <c>s += t</c> does, and convert and read as the
    /// operator and the template do.
    /// </summary>
    [TestCase("s = s + 'b'; s = s + 1.5; s = `${s}<${2000}>`; s = s + 'c';", "ab1.5<2000>c|undefined")]
    [TestCase("s = s + 'b'; r = s; s = s + 'c'; s = `${s}d`;", "abcd|ab")]
    [TestCase("s = `${s}b`; r = s; s = `${s}c`; s = s + 'd';", "abcd|ab")]
    [TestCase("s = s + 'b'; r = (s = s + 'c'); s = s + 'd';", "abcd|abc")]
    [TestCase("s = s + 'b'; r = (s = `${s}c`); s = `${s}d`;", "abcd|abc")]
    [TestCase("s = s + 'b'; s = s + (r = s); s = `${s}${s}`;", "abababab|ab")]
    [TestCase("s = s + 'b'; s = s + s; s = s + s;", "abababab|undefined")]
    [TestCase("s = s + 'b'; s = s + (s += 'z', r = s, 3);", "ab3|abz")]
    [TestCase("s = s + 'b'; s = s + (s = 'q');", "abq|undefined")]
    [TestCase("s = s + 'b'; s = `${s}${(s = s + 'z', r = s, 3)}${s}`;", "ab3abz|abz")]
    [TestCase("s = s + (s = 'q', r = s, 1);", "a1|q")]
    [TestCase("s = `${s}${(s = 'q', r = s, 1)}`;", "a1|q")]
    [TestCase("s = s + 'b'; s = s + { valueOf() { r = s; return 7; }, toString() { return 't'; } };", "ab7|ab")]
    [TestCase("s = s + 'b'; s = `${s}${{ valueOf() { return 7; }, toString() { r = s; return 't'; } }}`;", "abt|ab")]
    [TestCase("s = s + 'b'; s = s + ''; s = `${s}`; r = s; s = s + ''; s = s + 'c';", "abc|ab")]
    [TestCase("s = s + 'b'; try { s = s + Symbol(); } catch (e) { r = e.name; } s = s + 'c';", "abc|TypeError")]
    [TestCase("s = s + 'b'; try { s = `${s}1${Symbol()}`; } catch (e) { r = e.name; } s = s + 'c';", "abc|TypeError")]
    [TestCase("s = 1; s = s + 2; s = s + 'b'; s = s + 3; r = null; r = r + 1; s = s + r;", "3b31|1")]
    [TestCase("s = ''; r = 'b'.concat('c'); s = s + r; s = s + 'd';", "bcd|bc")]
    [TestCase("s = ''; r = ''; r += 'b'; r += 'c'; s = s + r; s = s + 'd'; s = '' ; s = `${s}${r}`; s = s + 'e';", "bce|bc")]
    [TestCase("var big = 'x'.repeat(600); s = ''; s = s + big; s = s + 'd'; r = s === big + 'd' && big.length; s = s.length;", "601|600")]
    [TestCase("var big = ''; big += 'x'.repeat(600); big += 'y'; s = ''; s = s + big; s = s + 'd'; s = `${s}e`; r = big.length; s = s.slice(-3);", "yde|601")]
    public void AnAssignmentThatBeginsWithTheVariableIsAnAppend(string statements, string expected)
    {
        foreach (var scope in _scopes)
        {
            new Engine().Evaluate(InScope(scope, statements + " return s + '|' + r;")).AsString().Should().Be(expected, scope);
        }
    }

    /// <summary>
    /// The variable is a number for two passes and a string from then on, which changes how the assignment runs. What the
    /// operand keeps from one pass to the next has to survive that: the strings object of a tagged template is the same
    /// one in every pass, and everything else is as in an assignment that is not an append.
    /// </summary>
    [TestCase("(seen.add((strings => strings)`x${i}y`), add(i))", 1)]
    [TestCase("add((function () { seen.add(this); return i; }).call(i))", 6)]
    [TestCase("add((() => i)())", 0)]
    [TestCase("add((seen.add(class { static v = i; }), new (class { v = i; })().v))", 6)]
    [TestCase("(seen.add(/a/g), add(/a/g.exec('ba').index))", 6)]
    [TestCase("(t = add(i))", 0)]
    [TestCase("(t += add(i))", 0)]
    [TestCase("(t = t + add(i))", 0)]
    [TestCase("o.p++", 0)]
    [TestCase("o[i % 2 ? 'p' : 'q']", 0)]
    public void AnOperandKeepsItsStateWhenTheVariableBecomesAString(string operand, int distinct)
    {
        Run("s").Should().Be(Run("[s][0]"));

        string Run(string left)
        {
            var engine = new Engine();
            engine.Execute("""
                var seen = new Set(), o = { p: 1, q: 2 };
                function add(v) { return calls++ < 2 ? v : 'v' + v; }
                var calls = 0;
                """);
            var result = engine.Evaluate("(function () { var s = 1, t = 2; for (var i = 0; i < 6; i++) { s = " + left + " + " + operand + "; if (i === 1) { s = s + ''; } } return s + '|' + t + '|' + o.p; })()").AsString();
            engine.Evaluate("seen.size").AsNumber().Should().Be(distinct);
            return result;
        }
    }

    [Test]
    public void CoverageCountsAnOperandOncePerPass()
    {
        const string Code = "function f(i) { return i < 2 ? i : 'x'; } (function () { var s = 1; for (var i = 0; i < 6; i++) { s = s + f(i); } return s; })();";
        var engine = new Engine(options => options.Coverage.Enabled = true);
        engine.Execute(Code, "append.js");

        var hits = engine.Diagnostics.GetCoverage().Sources.SelectMany(source => source.Entries)
            .GroupBy(entry => Code.Substring(entry.Start.Index, entry.End.Index - entry.Start.Index))
            .ToDictionary(group => group.Key, group => group.Sum(entry => entry.HitCount));

        hits["return i < 2 ? i : 'x';"].Should().Be(6);
        hits["s = s + f(i);"].Should().Be(6);
    }

    /// <summary>The first operand of the <c>+</c> is a string here, so the operator of the CLR type still decides.</summary>
    [Test]
    public void AnOverloadedOperatorStillAppliesToAnAssignmentThatBeginsWithTheVariable()
    {
        var engine = new Engine(options => options.Interop.AllowOperatorOverloading = true);
        engine.SetValue("tag", new Tag());

        engine.Evaluate("(function () { var s = 'a'; s = s + 'b'; s = s + tag; return s; })()").AsString().Should().Be("[ab]");
    }

    private sealed class Tag
    {
        public static string operator +(string left, Tag right) => "[" + left + "]";
    }

    /// <summary>Doubling a long string joins it without copying, so 28 steps cost 28 nodes, not half a gigabyte.</summary>
    [Test]
    public void DoublingAStringDoesNotCopyIt()
    {
        new Engine().Evaluate("(function () { var s = 'x'; for (var i = 0; i < 28; i++) { s = s + s; } return s; })()")
            .Should().BeOfType<JsString.RopeString>().Which.Length.Should().Be(1 << 28);
    }

    /// <summary>A called function that changes a captured variable: it replaces its value, or the array of its scope.</summary>
    [TestCase("function f() { let s = 'a'; const g = () => { s += 'z'; return 1; }; s += 'b'; s += `<${g()}>`; s += g(); return s; } f()", "ab<1>1")]
    [TestCase("function f() { let s = 'a'; const g = () => { s = 'z'; return 1; }; s += 'b'; s += `<${g()}>`; s += g(); return s; } f()", "ab<1>1")]
    [TestCase("function f(n) { let s = 'a'; s += n; if (n > 0) { s += `<${f(n - 1)}>`; } s += n; return s; } f(3)", "a3<a2<a1<a00>1>2>3")]
    [TestCase("function f() { const s = 'a'; try { s += `${1}`; } catch (e) { return e.name + s; } } f()", "TypeErrora")]
    [TestCase("function f() { const s = 'a'; try { s += 1; } catch (e) { return e.name + s; } } f()", "TypeErrora")]
    [TestCase("function f() { const s = 'a'.concat('b'); try { s += `${1}`; } catch (e) { return e.name + s; } } f()", "TypeErrorab")]
    [TestCase("var o = { s: 'o' }; function f() { var s = 'a'; with (o) { s += 'b'; s += 1; s += `<${2}>`; } s += 3; return s + o.s; } f()", "a3ob1<2>")]
    [TestCase("var o = {}; function f() { var s = 'a'; with (o) { s += 'b'; s += 1; s += `<${o.s = 2}>`; } return s + o.s; } f()", "ab1<2>2")]
    [TestCase("function f() { s += 1; s += `${2}`; let s = 'a'; } try { f() } catch (e) { e.name }", "ReferenceError")]
    public void AnAppendReachesTheBindingItsNameResolvedTo(string script, string expected)
    {
        new Engine().Evaluate(script).AsString().Should().Be(expected);
    }

    [Test]
    public void ALongPartIsNotCopiedTwiceNorLost()
    {
        foreach (var scope in _scopes)
        {
            new Engine().Evaluate(InScope(scope, """
                var big = 'x'.repeat(600); s += 'b'; s += `<${1}${big}${2}${big}${3}>`; s += `${big}`; s += 4;
                return s === ['ab<1', big, '2', big, '3>', big, '4'].join('') ? 'same' : s;
                """)).AsString().Should().Be("same");
        }
    }

    [Test]
    public void APartThatSuspendsKeepsWhatCameBefore()
    {
        var engine = new Engine();

        engine.Evaluate("""
            (function () {
              function* g() { var s = 'a', i = 5; s += 'b'; s += `<${i}${yield s}${i}>`; s += yield s; s += `${i}`; return s; }
              var it = g(), held = [it.next().value, it.next(7).value, it.next(8).value];
              return held.join('|');
            })()
            """).AsString().Should().Be("ab|ab<575>|ab<575>85");

        engine.Evaluate("""
            (async function () {
              var s = 'a', i = 5.5; s += 'b'; var held = s;
              s += `<${i}${await 7}${i}>`; s += await 8; s += `${i}`;
              return held + '|' + s;
            })()
            """).UnwrapIfPromise().AsString().Should().Be("ab|ab<5.575.5>85.5");
    }

    /// <summary>A literal is one constant on the tree that every engine reads, so no append may extend it.</summary>
    [Test]
    public void EnginesThatShareAPreparedScriptDoNotSeeEachOthersAppends()
    {
        var prepared = Engine.PrepareScript("""
            (function () { var s = 'literal'; s += n; s += `<${n}>`; var t = 'literal'; t += `<${n}>`; return s + t + 'literal'; })()
            """);

        for (var i = 0; i < 3; i++)
        {
            foreach (var n in new[] { 1.5, 20000, 3 })
            {
                var engine = new Engine();
                engine.SetValue("n", n);
                var text = TypeConverter.ToString(n);
                engine.Evaluate(prepared).AsString().Should().Be($"literal{text}<{text}>literal<{text}>literal");
            }
        }
    }

    /// <summary>
    /// The length is checked where a part is added, so a template past the limit throws before its next substitution runs.
    /// </summary>
    [TestCase("s += `${1}${(log += 'x', big)}${big}${log += 'y'}`;", "x")]
    [TestCase("s += `${big}${12}${log += 'y'}`;", "")]
    [TestCase("s += `${big}${'12'}${log += 'y'}`;", "")]
    [TestCase("s += `${big}12${log += 'y'}`;", "")]
    [TestCase("s = `${s}${big}${log += 'y'}`;", "")]
    [TestCase("s = ''; s = `${s}${big}${log += 'x'}${1}${log += 'y'}`;", "x")]
    public void AnAppendPastTheLengthLimitIsACatchableRangeError(string append, string log)
    {
        var engine = new Engine();
        // the longest string there may be, less one character, without its text
        engine.SetValue("big", new LengthOnlyString(JsString.MaxLength - 1));
        engine.Execute("var log = '';");

        engine.Evaluate("(function () { var s = 'a'; s += 'b'; try { " + append + " return 'no error'; } catch (e) { return e.name + ': ' + e.message; } })()")
            .AsString().Should().Be("RangeError: Invalid string length");
        engine.Evaluate("log").AsString().Should().Be(log);
    }

    [TestCase("s += `<${i}>`;")]
    [TestCase("s += `${i},${i + 0.5};`;")]
    [TestCase("s += i;")]
    public void TheMemoryLimitStopsALoopOfAppends(string append)
    {
        if (!GCPolyfills.AllocatedBytesForCurrentThreadIsSupported)
        {
            return;
        }

        var engine = new Engine(options => options.LimitMemory(4_000_000));
        Invoking(() => engine.Execute("(function () { var s = ''; for (var i = 1000000; ; i++) { " + append + " } })()"))
            .Should().Throw<MemoryLimitExceededException>();
    }

    /// <summary>
    /// Counts are of the whole loop. The appended characters take two bytes each; a temporary string for a number or a
    /// template takes at least 32 more per append.
    /// </summary>
    [TestCase("s += i;", 7, TestName = "{m}(number)")]
    [TestCase("s += `<${i}>`;", 9, TestName = "{m}(template)")]
    [TestCase("s += `${i},${i}`;", 15, TestName = "{m}(template of two numbers)")]
    [TestCase("s = s + i;", 7, TestName = "{m}(plus)")]
    [TestCase("s = `${s}${i},`;", 8, TestName = "{m}(template that begins with the variable)")]
    public void AnAppendOfNumbersAllocatesNoTemporaryText(string append, int characters)
    {
        if (!GCPolyfills.AllocatedBytesForCurrentThreadIsSupported)
        {
            return;
        }

        // an assignment appends in place only to a variable with a slot
        string[] declarations = append.StartsWith("s =", StringComparison.Ordinal) ? ["var s = '';"] : ["var s = '';", "eval(\"var s = ''\");"];
        foreach (var declaration in declarations)
        {
            var engine = new Engine();
            engine.Execute("function f(n) { " + declaration + " for (var i = 1000000; i < n; i++) { " + append + " } return s.length; }");
            engine.Evaluate("f(1000100)");

            GCPolyfills.TryGetAllocatedBytesForCurrentThread(out var before);
            engine.Evaluate("f(1020000)").AsNumber().Should().Be(20_000 * characters);
            GCPolyfills.TryGetAllocatedBytesForCurrentThread(out var after);

            // the loop variable of a function with a direct eval is a number object each
            var perAppend = (after - before) / 20_000d - 2 * characters;
            perAppend.Should().BeLessThan(declaration.StartsWith("eval", StringComparison.Ordinal) ? 56 : 24);
        }
    }

    private sealed class LengthOnlyString : LazyJsString
    {
        public LengthOnlyString(int length) : base(length)
        {
        }

        protected override string Materialize() => throw new InvalidOperationException("the text is not needed");
    }
}
