#nullable enable

namespace Jint.Tests.Runtime;

/// <summary>
/// The target of a pattern is a reference that knows whether its code is strict
/// (https://tc39.es/ecma262/#sec-putvalue). Strict code therefore fails to write to the name of a function expression or
/// to a read-only global, and sloppy code writes in vain
/// (https://tc39.es/ecma262/#sec-declarative-environment-records-setmutablebinding-n-v-s).
/// </summary>
public class StrictPatternTargetTests
{
    [Test]
    public void OnlyStrictCodeFailsToWriteToTheName(
        [Values(
            "c = 17;",
            "c += 1;",
            "c++;",
            "({ c } = { c: 17 });",
            "({ c = 17 } = {});",
            "({ a: c } = { a: 17 });",
            "({ ...c } = {});",
            "[c] = [17];",
            "[c = 17] = [];",
            "[...c] = [];",
            "[[c]] = [[17]];",
            "for (c of [17]) { }",
            "for (c in { a: 1 }) { }",
            "for ({ c = 17 } of [{}]) { }",
            "for ([c] of [[17]]) { }")]
        string code,
        [Values("FORM", "eval(`FORM`);", "(() => { FORM })();", "{ let own = 1; FORM }")] string form,
        [Values] bool strict)
    {
        var body = form.Replace("FORM", code);
        var script = $$"""
            (function c() {
                {{(strict ? "'use strict';" : "")}}
                try { {{body}} } catch (e) { return e.name + ' ' + typeof c; }
                return typeof c;
            })()
            """;

        new Engine().Evaluate(script).AsString().Should().Be(strict ? "TypeError function" : "function");
    }

    [TestCase("var { c = 17 } = {};")]
    [TestCase("var [c] = [17];")]
    [TestCase("for (var { c = 17 } of [{}]) { }")]
    public void AVarHidesTheName(string code)
    {
        new Engine().Evaluate($"(function c() {{ 'use strict'; {code} return c; }})()").AsNumber().Should().Be(17);
        new Engine().Evaluate($"(function c() {{ {code} return c; }})()").AsNumber().Should().Be(17);
    }

    [Test]
    public void OnlyStrictCodeFailsToWriteToAReadOnlyGlobal(
        [Values("[NaN] = [1];", "({ NaN } = { NaN: 1 });", "[fixed] = [1];", "({ a: fixed = 1 } = {});", "for ([fixed] of [[1]]) { }")] string code,
        [Values] bool strict)
    {
        var script = $$"""
            Object.defineProperty(globalThis, 'fixed', { value: 0 });
            (function () {
                {{(strict ? "'use strict';" : "")}}
                try { {{code}} } catch (e) { return e.name + fixed; }
                return 'none' + fixed;
            })()
            """;

        new Engine().Evaluate(script).AsString().Should().Be(strict ? "TypeError0" : "none0");
    }

    /// <summary>The name is found before the value is read, and gone when it is written.</summary>
    [TestCase(true, "ReferenceError undefined")]
    [TestCase(false, "none number")]
    public void OnlyStrictCodeFailsToWriteToAGlobalThatIsGone(bool strict, string expected)
    {
        var script = $$"""
            globalThis.late = 0;
            (function () {
                {{(strict ? "'use strict';" : "")}}
                const source = { get a() { Reflect.deleteProperty(globalThis, 'late'); return 1; } };
                try { ({ a: late } = source); } catch (e) { return e.name + ' ' + typeof late; }
                return 'none ' + typeof late;
            })()
            """;

        new Engine().Evaluate(script).AsString().Should().Be(expected);
    }
}
