namespace Jint.Tests.Runtime;

public class DestructuringTests
{
    private readonly Engine _engine;

    public DestructuringTests()
    {
        _engine = new Engine()
            .SetValue("equal", new Action<object, object>(static (expected, actual) =>
                    actual.Should().BeEquivalentTo(expected, static options => options.WithStrictOrdering())));
    }

    [Fact]
    public void WithParameterStrings()
    {
        const string Script = @"
            return function([a, b, c]) {
              equal('a', a);
              equal('b', b);
              return c === void undefined;
            }('ab');";

        _engine.Evaluate(Script).AsBoolean().Should().BeTrue();
    }

    [Fact]
    public void WithParameterObjectPrimitives()
    {
        const string Script = @"
            return function({toFixed}, {slice}) {
              equal(Number.prototype.toFixed, toFixed);
              equal(String.prototype.slice, slice);
              return true;
            }(2,'');";

        _engine.Evaluate(Script).AsBoolean().Should().BeTrue();
    }

    [Fact]
    public void WithParameterComputedProperties()
    {
        const string Script = @"
            var qux = 'corge';
            return function({ [qux]: grault }) {
              equal('garply', grault);
            }({ corge: 'garply' });";

        _engine.Execute(Script);
    }

    [Fact]
    public void WithParameterFunctionLengthProperty()
    {
        _engine.Execute("equal(0, ((x = 42, y) => {}).length);");
        _engine.Execute("equal(1, ((x, y = 42, z) => {}).length);");
        _engine.Execute("equal(1, ((a, b = 39,) => {}).length);");
        _engine.Execute("equal(2, function({a, b}, [c, d]){}.length);");
    }

    [Fact]
    public void WithNestedRest()
    {
        _engine.Execute("return function([x, ...[y, ...z]]) { equal(1, x); equal(2, y); equal('3,4', z + ''); }([1, 2, 3, 4]);");
    }

    [Fact]
    public void EmptyRest()
    {
        _engine.Execute("function test({ ...props }){}; test({});");
    }

    [Fact]
    public void ObjectRestFromPrimitiveCopiesOwnEnumerableProperties()
    {
        // RestBindingInitialization / RestDestructuringAssignmentEvaluation perform
        // CopyDataProperties(restObj, value, excludedNames), whose step 2 ToObject's the
        // primitive source (https://tc39.es/ecma262/#sec-copydataproperties) — so a string's
        // index properties are copied while already-destructured keys are excluded.
        _engine.Evaluate("var { ...r1 } = 'ab'; JSON.stringify(r1)").AsString().Should().Be("""{"0":"a","1":"b"}""");
        _engine.Evaluate("var { 0: first, ...r2 } = 'ab'; first + '|' + JSON.stringify(r2)").AsString().Should().Be("a|{\"1\":\"b\"}");
        _engine.Evaluate("var { ...r3 } = 42; JSON.stringify(r3)").AsString().Should().Be("{}");

        // Destructuring assignment (non-declaration) form.
        _engine.Evaluate("var q; (({ ...q } = 'ab')); JSON.stringify(q)").AsString().Should().Be("""{"0":"a","1":"b"}""");

        // Function parameter rest.
        _engine.Evaluate("(function({ ...p }) { return JSON.stringify(p); })('ab')").AsString().Should().Be("""{"0":"a","1":"b"}""");
    }

    [Fact]
    public void VarDestructuringInForOfShouldHoistInStrictMode()
    {
        // Nested destructuring var names must be hoisted to function scope.
        // Previously only Identifier bindings were collected; patterns like [[x]] were skipped,
        // causing ReferenceError in strict mode.
        var result = _engine.Evaluate("""
            'use strict';
            (function() {
                var results = [];
                for (var [[x, y, z] = [4, 5, 6]] of [[]]) {
                    results.push(x, y, z);
                }
                return results.join(',');
            })()
            """);

        result.AsString().Should().Be("4,5,6");
    }

    [Fact]
    public void VarObjectDestructuringInForOfShouldHoistInStrictMode()
    {
        var result = _engine.Evaluate("""
            'use strict';
            (function() {
                for (var { a, b } of [{ a: 1, b: 2 }]) {}
                return a + ',' + b;
            })()
            """);

        result.AsString().Should().Be("1,2");
    }

    [Fact]
    public void VarDestructuringInForAwaitOfShouldHoistInStrictMode()
    {
        var engine = new Engine();
        var result = engine.Evaluate("""
            'use strict';
            (async function() {
                for await (var [[x] = [1]] of [[]]) {}
                return x;
            })()
            """);

        result = result.UnwrapIfPromise();
        result.AsInteger().Should().Be(1);
    }

    [Fact]
    public void ComputedKeysEvaluateAnyExpressionType()
    {
        // TryGetComputedPropertyKey used to have a node-type allowlist with a silent Undefined
        // fallback: computed keys like a parenthesized sequence or `new` expression bound the
        // property "undefined" and never ran the key expression (side effects were skipped).
        var engine = new Engine();

        // SequenceExpression key in parameter-position destructuring — must evaluate (side effect!)
        // and bind the right property.
        var result = engine.Evaluate("""
            var calls = 0;
            function fb(x, { [(calls++, "k")]: v }) { return v; }
            fb(1, { k: 6 }) + ':' + calls;
            """);
        result.AsString().Should().Be("6:1");

        // NewExpression key (key comes from the constructed object's toString).
        result = engine.Evaluate("""
            function KeyObj() {} KeyObj.prototype.toString = function() { return 'nk'; };
            function fc(x, { [new KeyObj()]: v }) { return v; }
            fc(1, { nk: 7 });
            """);
        result.AsNumber().Should().Be(7);

        // Same expression types in object literals and non-parameter destructuring.
        result = engine.Evaluate("""
            var calls2 = 0;
            var o = { [(calls2++, 'a')]: 1, [new KeyObj()]: 2 };
            var { [(calls2++, 'a')]: a } = o;
            [o.a, o.nk, a, calls2].join(',');
            """);
        result.AsString().Should().Be("1,2,1,2");

        // ChainExpression (optional chaining) and TaggedTemplateExpression keys.
        result = engine.Evaluate("""
            var holder = { key: 'c' };
            function tag(strings) { return 't' + strings[0]; }
            var o2 = { [holder?.key]: 3, [tag`x`]: 4 };
            [o2.c, o2.tx].join(',');
            """);
        result.AsString().Should().Be("3,4");
    }

    [Fact]
    public void FunctionShapedDefaultDoesNotClaimASuppliedNonFunction()
    {
        // The one-liner from the report: the initializer is syntactically a function, the supplied
        // value is not, and the initializer is therefore never evaluated. Naming used to be selected
        // on the initializer's syntax alone and applied to whatever got bound, so the cast to
        // Function threw an InvalidCastException straight out of Evaluate — past any script catch.
        new Engine().Evaluate("var { a = () => {} } = { a: 1 }; a").AsNumber().Should().Be(1);

        new Engine().Evaluate("""
            var caught = 'nothing';
            try { var { a = () => {} } = { a: 1 }; } catch (e) { caught = 'caught'; }
            caught;
            """).AsString().Should().Be("nothing");
    }

    /// <summary>
    /// Initializer kinds a destructuring default can be written as, paired with the name the bound
    /// function ends up carrying when the default *is* taken. Anonymous definitions get the bound
    /// name (NamedEvaluation); a definition that names itself keeps its own name. Every expectation
    /// here is node v24's answer.
    /// </summary>
    private static readonly (string Initializer, string NameWhenTaken)[] DefaultInitializers =
    [
        ("() => {}", "a"),
        ("function () {}", "a"),
        ("function foo() {}", "foo"),
        ("function* () {}", "a"),
        ("function* gen() {}", "gen"),
        ("class {}", "a"),
        ("class Kls {}", "Kls"),
        ("async () => {}", "a"),
    ];

    /// <summary>
    /// The five destructuring shapes that share
    /// <c>DestructuringPatternAssignmentExpression.ProcessPatterns</c>. <c>#DEFAULT#</c> is the
    /// element carrying the initializer, <c>#VALUE#</c> the value the pattern is fed.
    /// </summary>
    public static TheoryData<string> PatternShapes() =>
    [
        "var { #DEFAULT# } = { a: #VALUE# }; describe(a)",
        "var [ #DEFAULT# ] = [ #VALUE# ]; describe(a)",
        "var a; ({ #DEFAULT# } = { a: #VALUE# }); describe(a)",
        "var a; ([ #DEFAULT# ] = [ #VALUE# ]); describe(a)",
        "var r; for (var { #DEFAULT# } of [{ a: #VALUE# }]) { r = a; } describe(r)",
    ];

    private const string Describe =
        "function describe(v) { return typeof v === 'function' ? 'fn:' + v.name : typeof v + ':' + String(v); } ";

    [Theory]
    [MemberData(nameof(PatternShapes))]
    public void ADefaultIsOnlyNamedWhenTheDefaultIsWhatGotBound(string shape)
    {
        // NamedEvaluation applies when the initializer is an anonymous function definition *and* the
        // supplied value was undefined, so the initializer is the value being bound. A supplied value
        // is bound as it stands, whatever the initializer looks like.
        // https://tc39.es/ecma262/#sec-runtime-semantics-keyedbindinginitialization
        var supplied = new[]
        {
            ("1", "number:1"),
            ("'s'", "string:s"),
            ("({})", "object:[object Object]"),
            ("(function supplied() {})", "fn:supplied"),
        };

        var expected = new List<string>();
        var actual = new List<string>();

        foreach (var (initializer, nameWhenTaken) in DefaultInitializers)
        {
            foreach (var (source, description) in supplied)
            {
                Record(initializer, source, description);
            }

            // undefined is the one supplied value that lets the initializer run.
            Record(initializer, "undefined", "fn:" + nameWhenTaken);
        }

        string.Join("\n", actual).Should().Be(string.Join("\n", expected));

        void Record(string initializer, string suppliedSource, string description)
        {
            var script = shape
                .Replace("#DEFAULT#", "a = " + initializer)
                .Replace("#VALUE#", suppliedSource);

            expected.Add(script + "  =>  " + description);

            string outcome;
            try
            {
                outcome = new Engine().Evaluate(Describe + script).AsString();
            }
            catch (Exception ex)
            {
                outcome = ex.GetType().Name + ": " + ex.Message;
            }

            actual.Add(script + "  =>  " + outcome);
        }
    }

    [Fact]
    public void NamedEvaluationOfADefaultFollowsTheBindingTarget()
    {
        // Expectations are node v24's. The bound name — not the source key — is what names the
        // function, a member-expression target is not an identifier reference so nothing is named,
        // and only undefined lets the initializer run at all.
        var engine = new Engine();
        string Describe(string script) => engine.Evaluate(DestructuringTests.Describe + script).AsString();

        Describe("var { a: b = () => {} } = {}; describe(b)").Should().Be("fn:b");
        Describe("var { a: b = () => {} } = { a: 1 }; describe(b)").Should().Be("number:1");
        Describe("var b; ({ a: b = () => {} } = {}); describe(b)").Should().Be("fn:b");
        Describe("var b; ({ a: b = () => {} } = { a: 1 }); describe(b)").Should().Be("number:1");

        Describe("var k = 'a'; var { [k]: a = () => {} } = {}; describe(a)").Should().Be("fn:a");
        Describe("var k = 'a'; var { [k]: a = () => {} } = { a: 1 }; describe(a)").Should().Be("number:1");

        // A member-expression target gets no NamedEvaluation, so the arrow stays nameless.
        Describe("var o = {}; ({ a: o.x = () => {} } = {}); describe(o.x)").Should().Be("fn:");
        Describe("var o = {}; ([ o.x = () => {} ] = []); describe(o.x)").Should().Be("fn:");
        Describe("var o = {}; ({ a: o.x = () => {} } = { a: 1 }); describe(o.x)").Should().Be("number:1");

        // Nested pattern with its own default.
        Describe("var [ { a = () => {} } = {} ] = []; describe(a)").Should().Be("fn:a");
        Describe("var [ { a = () => {} } = {} ] = [{ a: 1 }]; describe(a)").Should().Be("number:1");

        // null is not undefined — the initializer never runs.
        Describe("var { a = () => {} } = { a: null }; describe(a)").Should().Be("object:null");

        // An initializer that merely produces a function is not a function *definition*, so it is
        // never a NamedEvaluation candidate and stays nameless even when taken.
        Describe("var { a = 0 || (() => {}) } = {}; describe(a)").Should().Be("fn:");
        Describe("var { a = 0 || (() => {}) } = { a: 1 }; describe(a)").Should().Be("number:1");

        // for-of over an array pattern, both ways round.
        Describe("var r; for (var [ a = () => {} ] of [[]]) { r = a; } describe(r)").Should().Be("fn:a");
        Describe("var r; for (var [ a = () => {} ] of [[1]]) { r = a; } describe(r)").Should().Be("number:1");

        // Parameter defaults were already correct; pinned so the two paths cannot drift.
        Describe("function f(a = () => {}) { return a; } describe(f())").Should().Be("fn:a");
        Describe("function g(a = () => {}) { return a; } describe(g(1))").Should().Be("number:1");
        Describe("function h({ a = () => {} } = {}) { return a; } describe(h())").Should().Be("fn:a");
        Describe("function i({ a = () => {} } = {}) { return a; } describe(i({ a: 1 }))").Should().Be("number:1");
    }

    /// <summary>
    /// The default is a NamedEvaluation of the class, so the name is there before the static elements run, whatever
    /// the target is, declared or not (https://tc39.es/ecma262/#sec-runtime-semantics-keyeddestructuringassignmentevaluation).
    /// </summary>
    [Theory]
    [InlineData("[K = #CLASS#] = []; show(K)")]
    [InlineData("({ K = #CLASS# } = {}); show(K)")]
    [InlineData("({ a: K = #CLASS# } = {}); show(K)")]
    [InlineData("[[K = #CLASS#] = []] = []; show(K)")]
    [InlineData("for ([K = #CLASS#] of [[]]) ; show(K)")]
    [InlineData("for ({ K = #CLASS# } of [{}]) ; show(K)")]
    [InlineData("for ([, K = #CLASS#] in { a: 1 }) ; show(K)")]
    [InlineData("with ({}) { [K = #CLASS#] = []; } show(K)")]
    [InlineData("(function () { eval('[K = #CLASS#] = []'); return show(K); })()")]
    [InlineData("var K; [K = #CLASS#] = []; show(K)")]
    [InlineData("var K; ({ K = #CLASS# } = {}); show(K)")]
    [InlineData("let [K = #CLASS#] = []; show(K)")]
    [InlineData("const { a: K = #CLASS# } = {}; show(K)")]
    [InlineData("var { a: K = #CLASS# } = {}; show(K)")]
    [InlineData("(function (K = #CLASS#) { return show(K); })()")]
    [InlineData("(function ({ K = #CLASS# }) { return show(K); })({})")]
    [InlineData("(({ a: K = #CLASS# }) => show(K))({})")]
    [InlineData("(([K = #CLASS#]) => show(K))([])")]
    [InlineData("(([K = #CLASS#]) => show(K))(new Set())")]
    [InlineData("var r; for (let [K = #CLASS#] of [[]]) r = show(K); r")]
    [InlineData("var r; try { throw []; } catch ([K = #CLASS#]) { r = show(K); } r")]
    public void AClassDefaultHasItsNameBeforeItsStaticElementsRun(string source)
    {
        new Engine().Evaluate("function show(c) { return c.x + ',' + c.name; }" + source.Replace("#CLASS#", "class { static x = this.name; }"))
            .AsString().Should().Be("K,K");
    }

    [Theory]
    [InlineData("[f = () => {}] = []; f.name", "f")]
    [InlineData("({ f = () => {} } = {}); f.name", "f")]
    [InlineData("({ a: f = () => {} } = {}); f.name", "f")]
    [InlineData("for ([f = () => {}] of [[]]) ; f.name", "f")]
    [InlineData("[f = class { static name = ''; }] = []; f.name", "")]
    [InlineData("({ f = class { static name = ''; } } = {}); f.name", "")]
    [InlineData("(function (f = class { static name = ''; }) { return f.name; })()", "")]
    [InlineData("[(f) = () => {}] = []; f.name", "")]
    [InlineData("({ a: (f) = () => {} } = {}); f.name", "")]
    [InlineData("[(f) = class { static x = this.name; }] = []; f.x + f.name", "")]
    [InlineData("({ a: (f) = class { static x = this.name; } } = {}); f.x + f.name", "")]
    public void ADefaultIsNamedOnlyAfterAnIdentifierReference(string source, string expected)
    {
        new Engine().Evaluate(source).AsString().Should().Be(expected);
    }

    [Fact]
    public void StrictCodeNamesTheClassDefaultAndThenRefusesTheUndeclaredTarget()
    {
        new Engine().Evaluate("""
            'use strict';
            var log = [];
            try { [K = class { static { log.push(this.name); } }] = []; } catch (e) { log.push(e.name); }
            try { ({ L = class { static { log.push(this.name); } } } = {}); } catch (e) { log.push(e.name); }
            log.join();
            """).AsString().Should().Be("K,ReferenceError,L,ReferenceError");
    }

    /// <summary>
    /// The rest object leaves out the property keys that the pattern has already read, a symbol as much as a string:
    /// https://tc39.es/ecma262/#sec-copydataproperties.
    /// </summary>
    [Theory]
    [InlineData("(function ({ [s]: a, ...rest }) { return show(rest); })(source)")]
    [InlineData("(({ [s]: a, ...rest }) => show(rest))(source)")]
    [InlineData("(async ({ [s]: a, ...rest }) => { result = show(rest); })(source); result")]
    [InlineData("(function* ({ [s]: a, ...rest }) { yield show(rest); })(source).next().value")]
    [InlineData("({ m({ [s]: a, ...rest }) { return show(rest); } }).m(source)")]
    [InlineData("(function ({ [s]: a = 5, ...rest } = source) { return show(rest); })()")]
    [InlineData("(function ({ inner: { [s]: a, ...rest } }) { return show(rest); })({ inner: source })")]
    [InlineData("(function ([{ [s]: a, ...rest }]) { return show(rest); })([source])")]
    [InlineData("(function (...[{ [s]: a, ...rest }]) { return show(rest); })(source)")]
    [InlineData("const { [s]: a, ...rest } = source; show(rest)")]
    [InlineData("let a, rest; ({ [s]: a, ...rest } = source); show(rest)")]
    [InlineData("for (const { [s]: a, ...rest } of [source]) { result = show(rest); } result")]
    [InlineData("try { throw source; } catch ({ [s]: a, ...rest }) { result = show(rest); } result")]
    public void AnObjectRestLeavesOutASymbolKey(string source)
    {
        new Engine().Evaluate("""
            const s = Symbol('s'), other = Symbol('other');
            const source = { [s]: 1, [other]: 2, s: 3, 'Symbol(s)': 4 };
            const show = rest => Reflect.ownKeys(rest).map(key => typeof key + ' ' + String(key)).join();
            var result;
            """ + source).AsString().Should().Be("string s,string Symbol(s),symbol Symbol(other)");
    }

    [Theory]
    [InlineData("[5]", "s,k")]
    [InlineData("5", "s,k")]
    [InlineData("['k']", "5,s")]
    [InlineData("[String.fromCharCode(107)]", "5,s")]
    [InlineData("['' + part]", "5,s")]
    [InlineData("[{ toString() { return 'k'; } }]", "5,s")]
    public void AnObjectRestOfAParameterLeavesOutAKeyThatBecomesAString(string key, string expected)
    {
        new Engine().Evaluate($$"""
            const part = 'k';
            (function ({ {{key}}: a, ...rest }) { return Object.keys(rest).join(); })({ 5: 1, s: 2, k: 3 })
            """).AsString().Should().Be(expected);
    }
}
