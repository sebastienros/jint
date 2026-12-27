#nullable enable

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

    public static TheoryData<string> Evaluators() => new(_evaluators);

    public static TheoryData<string, string, bool> Identities()
    {
        var cases = new TheoryData<string, string, bool>();
        foreach (var evaluator in _evaluators)
        {
            foreach (var expression in _expressions)
            {
                cases.Add(evaluator, expression, false);
                cases.Add(evaluator, expression, true);
            }
        }

        return cases;
    }

    [Theory]
    [MemberData(nameof(Identities))]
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

    [Theory]
    [MemberData(nameof(Evaluators))]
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

    [Fact]
    public void ASourceWithoutATaggedTemplateIsStillCached()
    {
        var engine = new Engine();
        engine.Execute("""
            for (var i = 0; i < 3; i++) { new Function('return `a${1}`'); }
            for (var i = 0; i < 3; i++) { new Function('return (t => t)`a`'); }
            """);

        engine.Realm._dynamicFunctionCache.Should().ContainSingle();
    }
}
