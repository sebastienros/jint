#nullable enable

namespace Jint.Tests.Runtime;

/// <summary>
/// The name that <c>x = await y</c> stores to is looked up once, before <c>y</c>. What happens to the bindings until
/// the value is there must not change where it goes. The same holds for the names in a pattern.
/// </summary>
/// <remarks>
/// These cases change the global object or run a direct <c>eval</c>, so each has an engine of its own. The cases for
/// other scopes are in <see cref="SuspensionAtEveryOperandTests"/>.
/// </remarks>
public class SuspendedAssignmentTargetTests
{
    private const string UnresolvableNameThatAppears = """
        'use strict';
        x = «globalThis.x = 1, 2»;
        return x;
        """;

    private const string UnresolvableNameThatAppearsInSloppyCode = """
        x = «globalThis.x = 1, 2»;
        return x;
        """;

    private const string GlobalThatDisappears = """
        'use strict';
        globalThis.x = 1;
        x = «delete globalThis.x, 2»;
        """;

    private const string GlobalThatBecomesReadOnly = """
        'use strict';
        globalThis.x = 1;
        x = «Object.defineProperty(globalThis, 'x', { writable: false }), 2»;
        """;

    // The assignment runs more than once, so that the later rounds find the global through the cache of the name.
    private const string CachedGlobalThatDisappears = """
        'use strict';
        globalThis.x = 0;
        for (let i = 1; i < 4; i++) x = «i === 3 && delete globalThis.x, i»;
        """;

    private const string CachedGlobalThatDisappearsAndReturns = """
        'use strict';
        globalThis.x = 0;
        for (let i = 1; i < 4; i++) x = («delete globalThis.x», globalThis.x = 5, i);
        const once = x;
        for (let i = 1; i < 4; i++) x = («delete globalThis.x», «globalThis.x = 5», i + 1);
        return [once, x];
        """;

    private const string GlobalHiddenByEval = """
        globalThis.x = 0;
        for (let i = 1; i < 4; i++) x = «i === 3 && eval('var x = 9'), i»;
        return [x, globalThis.x];
        """;

    private const string OuterVariableHiddenByEval = """
        let x = 0;
        const inner = FUNCTION() { x = «eval('var x = 9'), 1»; return x; };
        return [(CALL inner()), x];
        """;

    // The default gives the variables of the function an environment of their own.
    private const string VariableOfEvalThatDisappears = """
        let x = 0;
        const inner = FUNCTION(a = 1) { eval('var x = 1'); x = «delete x, 2»; return x; };
        return [(CALL inner()), x];
        """;

    private const string ClassForAnUnresolvableName = """
        x = class { static n = this.name; [«'m'»]() {} };
        return [x.name, x.n];
        """;

    private const string NamesOfPatterns = """
        const hide = () => { scope.x = 5; return 1; };
        const lazy = () => Object.defineProperty([], 0, { get: hide });
        const steps = { *[Symbol.iterator]() { yield; yield hide(); } };
        const show = (x, scope) => JSON.stringify([x, scope]);
        let scope = {}, d;
        """;

    private const string UnresolvableNameInAPattern = """
        'use strict';
        [x = «globalThis.x = 1, 2»] = [];
        return x;
        """;

    [Theory]
    [InlineData(NamesOfPatterns + "let x = 0; with (scope) { [x = «hide()»] = []; } return show(x, scope);", """[1,{"x":5}]""")]
    [InlineData(NamesOfPatterns + "let x = 0; with (scope) { [x, d = «2»] = lazy(); } return show(x, scope);", """[1,{"x":5}]""")]
    [InlineData(NamesOfPatterns + "let x = 0; with (scope) { [d = «2», x] = steps; } return show(x, scope);", """[1,{"x":5}]""")]
    [InlineData(NamesOfPatterns + "let x = 0; with (scope) { [[d = «2»] = [], ...x] = steps; } return show(x, scope);", """[[1],{"x":5}]""")]
    [InlineData(NamesOfPatterns + "let x = 0; with (scope) { [...x] = lazy(); } return show(x, «scope»);", """[[1],{"x":5}]""")]
    [InlineData(NamesOfPatterns + "let x = 0; with (scope) { ({ d = «2», ...x } = { get a() { return hide(); } }); } return show(x, scope);", """[{"a":1},{"x":5}]""")]
    [InlineData(NamesOfPatterns + "let x = 0; with (scope) { ({ a: x = «hide()» } = {}); } return show(x, scope);", """[1,{"x":5}]""")]
    [InlineData(NamesOfPatterns + "with (scope) { var [x = «hide()»] = []; } return show(x, scope);", """[1,{"x":5}]""")]
    [InlineData(NamesOfPatterns + "with (scope) { for (var [x = «hide()»] of [[]]); } return show(x, scope);", """[1,{"x":5}]""")]
    [InlineData(UnresolvableNameInAPattern, "ReferenceError")]
    [InlineData(UnresolvableNameThatAppears, "ReferenceError")]
    [InlineData(UnresolvableNameThatAppearsInSloppyCode, "2")]
    [InlineData(GlobalThatDisappears, "ReferenceError")]
    [InlineData(GlobalThatBecomesReadOnly, "TypeError")]
    [InlineData(CachedGlobalThatDisappears, "ReferenceError")]
    [InlineData(CachedGlobalThatDisappearsAndReturns, "3,4")]
    [InlineData(GlobalHiddenByEval, "9,3")]
    [InlineData(OuterVariableHiddenByEval, "9,1")]
    [InlineData(VariableOfEvalThatDisappears, "2,0")]
    [InlineData(ClassForAnUnresolvableName, "x,x")]
    public void AnAssignmentStoresWhereItsNameWasBoundBeforeTheValue(string body, string expected)
    {
        Run(body, "function", "", "f()").Should().Be(expected, "that is the answer without a suspension");
        Run(body, "async function", "await", "f()").Should().Be(expected, "an await changes nothing");
        Run(body, "function*", "yield", "drive(f())").Should().Be(expected, "a yield changes nothing");
        Run(body, "async function*", "yield", "driveAsync(f())").Should().Be(expected, "a yield in an async generator changes nothing");
    }

    /// <summary>
    /// Runs the body as a function of the kind <paramref name="function"/>, with <paramref name="suspend"/> before each
    /// value in <c>«…»</c>. In a body, FUNCTION starts another function of that kind and CALL runs it to its end.
    /// </summary>
    private static string Run(string body, string function, string suspend, string start)
    {
        var code = body
            .Replace("FUNCTION", function)
            .Replace("CALL", function.EndsWith("*", StringComparison.Ordinal) ? "yield*" : suspend)
            .Replace("«", $"({suspend} (")
            .Replace("»", "))");

        return new Engine().Evaluate($$"""
            const drive = it => { let step = it.next(); while (!step.done) step = it.next(step.value); return step.value; };
            const driveAsync = async it => { let step = await it.next(); while (!step.done) step = await it.next(step.value); return step.value; };
            const f = {{function}} () { {{code}} };
            (async () => { try { return String(await {{start}}); } catch (e) { return e.name; } })();
            """).UnwrapIfPromise(TestBudgets.WedgeCeiling).AsString();
    }
}
