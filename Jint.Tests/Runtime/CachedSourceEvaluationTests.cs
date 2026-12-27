#nullable enable

using Jint.Native;
using Jint.Runtime;

namespace Jint.Tests.Runtime;

/// <summary>
/// <c>eval</c> and <c>new Function</c> parse their source on every call
/// (https://tc39.es/ecma262/#sec-performeval, https://tc39.es/ecma262/#sec-createdynamicfunction), and the caches that
/// spare the parse must not let script see that they do. So whatever the specification ties to one parse or to one
/// evaluation is new each time, also once the source is cached.
/// </summary>
public class CachedSourceEvaluationTests
{
    private const int Evaluations = 5;

    private static readonly string[] _evaluators =
    [
        "source => eval(source)",
        "source => (0, eval)(source)",
        "source => new Function('return ' + source)()",
        "source => new Function('unused', 'other = 1', 'return ' + source)()",
    ];

    /// <summary>
    /// Expressions whose value is an object of its own in each evaluation. A tagged template is the one that hangs on the
    /// parse alone: GetTemplateObject (https://tc39.es/ecma262/#sec-gettemplateobject) looks its object up by Parse Node.
    /// </summary>
    private static readonly string[] _expressions =
    [
        "(t => t)`a${1}b`",
        "(function () { return (t => t)`nested`; })()",
        "(() => { class C { static s = (t => t)`field`; } return C.s; })()",
        "((p = (t => t)`parameter`) => p)()",
        "`${1}` && (t => t)`beside an untagged one`",
        "(function f() {})",
        "(() => {})",
        "(class { #x; static has(o) { return #x in o; } })",
        "/x/g",
        "[1]",
        "({ a: 1 })",
    ];

    private static IEnumerable<object[]> Identities() =>
        from evaluator in _evaluators
        from expression in _expressions
        from inTurn in new[] { false, true }
        select new object[] { evaluator, expression, inTurn };

    [TestCaseSource(nameof(Identities))]
    public void EachEvaluationHasItsOwnObjects(string evaluator, string expression, bool inTurn)
    {
        var engine = new Engine();
        engine.SetValue("source", expression);
        engine.Execute($$"""
            var evaluate = {{evaluator}};
            var results = [];
            for (var i = 0; i < {{Evaluations}}; i++) {
                results.push(evaluate(source));
                if ({{(inTurn ? "true" : "false")}}) {
                    evaluate('[2]');
                }
            }
            """);

        engine.Evaluate("new Set(results).size").AsNumber().Should().Be(Evaluations);
    }

    [TestCaseSource(nameof(_evaluators))]
    public void OneSiteInOneEvaluationKeepsItsTemplateObject(string evaluator)
    {
        var engine = new Engine();
        engine.Execute($$"""
            var evaluate = {{evaluator}};
            var sites = [];
            for (var i = 0; i < {{Evaluations}}; i++) {
                sites.push(evaluate('(() => (t => t)`x`)'));
            }
            """);

        engine.Evaluate("sites.every(site => site() === site())").AsBoolean().Should().BeTrue();
        engine.Evaluate("new Set(sites.map(site => site())).size").AsNumber().Should().Be(Evaluations);
    }

    [TestCaseSource(nameof(_evaluators))]
    public void EnginesThatShareASourceHaveTheirOwnTemplateObjects(string evaluator)
    {
        // A source another engine admitted is served from the first evaluation on.
        var source = $"(t => t)`{Guid.NewGuid():N}`";
        for (var i = 0; i < 3; i++)
        {
            var engine = new Engine();
            engine.SetValue("source", source);
            engine.Execute($"var evaluate = {evaluator};");
            engine.Evaluate("evaluate(source) === evaluate(source)").AsBoolean().Should().BeFalse();
        }
    }

    [TestCaseSource(nameof(_evaluators))]
    public void AClassOfOneEvaluationDoesNotKnowThePrivateNamesOfAnother(string evaluator)
    {
        var engine = new Engine();
        engine.Execute($$"""
            var evaluate = {{evaluator}};
            var classes = [];
            for (var i = 0; i < {{Evaluations}}; i++) {
                classes.push(evaluate('(class { #x = 1; static has(o) { return #x in o; } static read(o) { return o.#x; } })'));
            }
            var instances = classes.map(C => new C());
            """);

        engine.Evaluate("classes.every((C, i) => instances.every((o, j) => C.has(o) === (i === j)))").AsBoolean().Should().BeTrue();
        Invoking(() => engine.Evaluate($"classes[{Evaluations - 1}].read(instances[{Evaluations - 2}])"))
            .Should().ThrowExactly<JavaScriptException>().Which.Error.Get("name").AsString().Should().Be("TypeError");
    }

    /// <summary>
    /// Sources that are valid in one place and an early error in another
    /// (https://tc39.es/ecma262/#sec-performeval), with a place of each kind.
    /// </summary>
    [TestCase("this.#x", "new (class { #x = 7; m() { return eval(source); } })().m()", "eval(source)")]
    [TestCase("new.target === undefined && 7", "(function () { return eval(source); })()", "eval(source)")]
    [TestCase("super.toString && 7", "({ m() { return eval(source); } }).m()", "eval(source)")]
    [TestCase("arguments.length + 7", "(function () { return eval(source); })()", "new (class { f = eval(source); })()")]
    public void WhetherASourceIsAllowedIsDecidedByEachEvaluation(string source, string allowed, string refused)
    {
        foreach (var allowedFirst in new[] { true, false })
        {
            var engine = new Engine();
            engine.SetValue("source", source);
            engine.Execute($$"""
                var attempt = {
                    allowed: () => {{allowed}},
                    refused: () => { try { return {{refused}}; } catch (e) { return e.name; } },
                };
                """);

            for (var i = 0; i < Evaluations * 2; i++)
            {
                if (i % 2 == 0 == allowedFirst)
                {
                    engine.Evaluate("attempt.allowed()").AsNumber().Should().Be(7);
                }
                else
                {
                    engine.Evaluate("attempt.refused()").AsString().Should().Be("SyntaxError");
                }
            }
        }
    }

    [TestCaseSource(nameof(_evaluators))]
    public void AnErrorReportsTheSamePlaceFromEveryEvaluation(string evaluator)
    {
        var engine = new Engine();
        engine.SetValue("source", "(() => {\n  missing.call();\n})()");
        engine.Execute($$"""
            var evaluate = {{evaluator}};
            var stacks = [];
            for (var i = 0; i < {{Evaluations}}; i++) {
                try { evaluate(source); } catch (e) { stacks.push(e.stack); }
            }
            """);

        engine.Evaluate("stacks.length").AsNumber().Should().Be(Evaluations);
        engine.Evaluate("new Set(stacks).size").AsNumber().Should().Be(1);
    }

    [Test]
    public void ASourceWithoutATaggedTemplateIsStillCached()
    {
        var engine = new Engine();
        engine.Execute("for (var i = 0; i < 3; i++) { new Function('return `a${1}`'); new Function('return (t => t)`a`'); }");

        engine.Realm._dynamicFunctionCache.Should().ContainSingle();
    }
}
