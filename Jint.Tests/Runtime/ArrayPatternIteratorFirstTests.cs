#nullable enable

using Jint.Native;
using Jint.Native.Object;
using Jint.Runtime.Descriptors;

namespace Jint.Tests.Runtime;

/// <summary>
/// Pins what an array pattern asks of the value it destructures before it has an iterator: nothing but
/// <c>@@iterator</c>. <a href="https://tc39.es/ecma262/#sec-runtime-semantics-bindinginitialization">BindingInitialization</a>
/// and <a href="https://tc39.es/ecma262/#sec-runtime-semantics-destructuringassignmentevaluation">DestructuringAssignmentEvaluation</a>
/// both open with <a href="https://tc39.es/ecma262/#sec-getiterator">GetIterator</a>, whose first observable step is
/// <a href="https://tc39.es/ecma262/#sec-getmethod">GetMethod</a>(value, <c>@@iterator</c>); <c>length</c> is read only
/// by <a href="https://tc39.es/ecma262/#sec-%arrayiteratorprototype%.next">%ArrayIteratorPrototype%.next</a>, once per
/// step, and never at all by an iterator of the script's own.
/// <para>
/// Jint's index lane asked whether the value was array-like before asking for its <c>@@iterator</c>, and for anything
/// but an array, an arguments object, a typed array or a host collection that question read <c>length</c>: a Proxy's
/// <c>getOwnPropertyDescriptor</c> and <c>get</c> traps saw it first (sebastienros/jint#4814), and a <c>length</c>
/// getter ran — or threw — before an iterator of the object's own was ever asked for. Every expected value is
/// Node 26's, which V8, SpiderMonkey and JavaScriptCore agree on. Parameters, the patterns that may suspend and the
/// lanes that always took GetIterator are the controls; sync, generator and async forms run side by side.
/// </para>
/// </summary>
/// <remarks>
/// Every case builds its own <see cref="Engine"/> and the fixture holds no mutable state, so its cases run in parallel;
/// the harness is parsed once and shared by all of them, which a <see cref="Prepared{T}"/> allows.
/// </remarks>
[Parallelizable(ParallelScope.All)]
public class ArrayPatternIteratorFirstTests
{
    private const string Harness = """
        function* one(v) { yield v; }

        const lanes = {
            varPattern: arr => { var [a, b] = arr; return a + ',' + b; },
            letPattern: arr => { let [a, b] = arr; return a + ',' + b; },
            onePattern: arr => { var [a] = arr; return String(a); },
            emptyPattern: arr => { var [] = arr; return 'e'; },
            constRest: arr => { const [a, ...r] = arr; return a + ',' + r.join(','); },
            elision: arr => { const [, b] = arr; return String(b); },
            defaults: arr => { const [a = 'd', b = 'd', c = 'd'] = arr; return a + ',' + b + ',' + c; },
            nestedInObjectPattern: arr => { const { p: [a, b] } = { p: arr }; return a + ',' + b; },
            nestedInArrayPattern: arr => { const [[a, b]] = [arr]; return a + ',' + b; },
            assignment: arr => { let a, b; [a, b] = arr; return a + ',' + b; },
            assignmentRest: arr => { let a, r; [a, ...r] = arr; return a + ',' + r.join(','); },
            assignmentMembers: arr => { const o = {}; [o.a, o.b] = arr; return o.a + ',' + o.b; },
            forOfHead: arr => { let out; for (const [a, b] of one(arr)) { out = a + ',' + b; } return out; },
            forOfHeadVar: arr => { let out; for (var [a, b] of one(arr)) { out = a + ',' + b; } return out; },
            forOfHeadAssignment: arr => { let a, b; for ([a, b] of one(arr)) { } return a + ',' + b; },
            forAwaitHead: arr => (async function () { let out; for await (const [[a, b]] of [[arr]]) { out = a + ',' + b; } return out; })(),
            catchParameter: arr => { try { throw arr; } catch ([a, b]) { return a + ',' + b; } },
            generatorPattern: arr => (function* () { const [a, b] = arr; yield a + ',' + b; })().next().value,
            generatorAssignment: arr => (function* () { let a, b; [a, b] = arr; yield a + ',' + b; })().next().value,
            asyncPattern: arr => (async function () { await 0; const [a, b] = arr; return a + ',' + b; })(),
            asyncAssignment: arr => (async function () { await 0; let a, b; [a, b] = arr; return a + ',' + b; })(),
            asyncGeneratorPattern: arr => (async function* () { const [a, b] = arr; yield a + ',' + b; })().next().then(r => r.value),
            // Already right: parameters, patterns that may suspend, and the lanes that always took GetIterator.
            parameter: arr => (([a, b]) => a + ',' + b)(arr),
            parameterDefault: arr => (function ([a, b] = arr) { return a + ',' + b; })(),
            generatorParameter: arr => (function* ([a, b]) { yield a + ',' + b; })(arr).next().value,
            asyncArrowParameter: arr => (async ([a, b]) => a + ',' + b)(arr),
            generatorPatternThatMaySuspend: arr => (function* () { const [a = yield 'paused', b] = arr; return a + ',' + b; })().next().value,
            asyncPatternThatMaySuspend: arr => (async function () { const [a = await 'd', b] = arr; return a + ',' + b; })(),
            arraySpread: arr => [...arr].join(','),
            callSpread: arr => ((...a) => a)(...arr).join(','),
            forOf: arr => { const out = []; for (const x of arr) { out.push(x); } return out.join(','); },
            arrayFrom: arr => Array.from(arr).join(','),
            setConstructor: arr => Array.from(new Set(arr).values()).join(','),
            yieldStar: arr => { const out = []; const it = (function* () { yield* arr; })(); for (let s = it.next(); !s.done; s = it.next()) { out.push(s.value); } return out.join(','); },
            promiseAll: arr => Promise.all(arr).then(v => v.join(',')),
        };

        // What the lane is handed, each logging what it is asked into `log`:
        //   proxy            a Proxy over [1, 2] logging every trap but apply and construct;
        //   ownLength        an object with a `length` getter and a Symbol.iterator generator of its own, logging both;
        //   inheritedLength  the same, both inherited from a class;
        //   throwingLength   ownLength, with a `length` getter that throws.
        const subjects = {
            proxy: log => {
                const handler = {};
                ['get', 'getOwnPropertyDescriptor', 'has', 'ownKeys', 'defineProperty', 'set', 'deleteProperty', 'getPrototypeOf', 'setPrototypeOf', 'isExtensible', 'preventExtensions'].forEach(t => {
                    handler[t] = function (o, k) { log.push(t + (typeof k === 'string' || typeof k === 'symbol' ? ' ' + String(k) : '')); return Reflect[t].apply(null, arguments); };
                });
                return new Proxy([1, 2], handler);
            },
            ownLength: log => ({
                get length() { log.push('length'); return 2; },
                *[Symbol.iterator]() { log.push('iterate'); yield 1; yield 2; },
            }),
            inheritedLength: log => {
                class List {
                    get length() { log.push('length'); return 2; }
                    *[Symbol.iterator]() { log.push('iterate'); yield 1; yield 2; }
                }
                return new List();
            },
            throwingLength: log => ({
                get length() { log.push('length'); throw new Error('length was read'); },
                *[Symbol.iterator]() { log.push('iterate'); yield 1; yield 2; },
            }),
        };

        // Runs the lane over the subject and answers "<what the lane produced> | <what the subject was asked>".
        async function trace(lane, subject) {
            const log = [];
            let result;
            try { result = await lanes[lane](subjects[subject](log)); }
            catch (e) { result = e.name + ': ' + e.message; }
            return result + ' | ' + log.join(', ');
        }
        """;

    // What each lane produces over [1, 2], and how many steps it takes of the iterator (the last one finding it done,
    // where the lane runs it out).
    private static readonly Dictionary<string, (string Result, int Steps)> Lanes = new()
    {
        ["varPattern"] = ("1,2", 2),
        ["letPattern"] = ("1,2", 2),
        ["onePattern"] = ("1", 1),
        ["emptyPattern"] = ("e", 0),
        ["constRest"] = ("1,2", 3),
        ["elision"] = ("2", 2),
        ["defaults"] = ("1,2,d", 3),
        ["nestedInObjectPattern"] = ("1,2", 2),
        ["nestedInArrayPattern"] = ("1,2", 2),
        ["assignment"] = ("1,2", 2),
        ["assignmentRest"] = ("1,2", 3),
        ["assignmentMembers"] = ("1,2", 2),
        ["forOfHead"] = ("1,2", 2),
        ["forOfHeadVar"] = ("1,2", 2),
        ["forOfHeadAssignment"] = ("1,2", 2),
        ["forAwaitHead"] = ("1,2", 2),
        ["catchParameter"] = ("1,2", 2),
        ["generatorPattern"] = ("1,2", 2),
        ["generatorAssignment"] = ("1,2", 2),
        ["asyncPattern"] = ("1,2", 2),
        ["asyncAssignment"] = ("1,2", 2),
        ["asyncGeneratorPattern"] = ("1,2", 2),
        ["parameter"] = ("1,2", 2),
        ["parameterDefault"] = ("1,2", 2),
        ["generatorParameter"] = ("1,2", 2),
        ["asyncArrowParameter"] = ("1,2", 2),
        ["generatorPatternThatMaySuspend"] = ("1,2", 2),
        ["asyncPatternThatMaySuspend"] = ("1,2", 2),
        ["arraySpread"] = ("1,2", 3),
        ["callSpread"] = ("1,2", 3),
        ["forOf"] = ("1,2", 3),
        ["arrayFrom"] = ("1,2", 3),
        ["setConstructor"] = ("1,2", 3),
        ["yieldStar"] = ("1,2", 3),
        ["promiseAll"] = ("1,2", 3),
    };

    private static readonly string[] Subjects = ["proxy", "ownLength", "inheritedLength", "throwingLength"];

    // GetIterator's one read of @@iterator, then what the iterator asks: %ArrayIteratorPrototype%.next reads `length`
    // and then the element on each step, and only `length` on the step that finds it done. The script's own iterator
    // reads nothing, and its body runs from the first step.
    private static string Expected(string lane, string subject)
    {
        var (result, steps) = Lanes[lane];
        if (subject != "proxy")
        {
            return result + " | " + (steps > 0 ? "iterate" : "");
        }

        var trace = "get Symbol(Symbol.iterator)";
        for (var step = 0; step < steps; step++)
        {
            trace += step < 2 ? ", get length, get " + step : ", get length";
        }

        return result + " | " + trace;
    }

    public static TestCases<string, string, string> EveryLaneOverEverySubject
    {
        get
        {
            var rows = new TestCases<string, string, string>();
            foreach (var subject in Subjects)
            {
                foreach (var lane in Lanes.Keys)
                {
                    rows.Add(lane, subject, Expected(lane, subject));
                }
            }

            return rows;
        }
    }

    private static readonly Prepared<Script> PreparedHarness = Engine.PrepareScript(Harness);

    /// <summary>
    /// The issue's own repro.
    /// </summary>
    [Test]
    public void TheIssueReproMatchesNode()
    {
        new Engine().Evaluate("""
            var log = [];
            var h = {};
            ["get", "getOwnPropertyDescriptor", "has"].forEach(function (t) {
              h[t] = function (o, k) { log.push(t + " " + String(k)); return Reflect[t].apply(null, arguments); };
            });
            var p = new Proxy([1, 2], h);
            var [a] = p;
            a + " | " + log.join(", ");
            """).AsString().Should().Be("1 | get Symbol(Symbol.iterator), get length, get 0");
    }

    /// <summary>
    /// Each lane asks the value it destructures for <c>@@iterator</c> first and for nothing else before it: a Proxy sees
    /// that one <c>get</c>, then the array iterator's steps; an object with an iterator of its own never has its
    /// <c>length</c> read, so a getter there neither runs nor throws.
    /// </summary>
    [TestCaseSource(nameof(EveryLaneOverEverySubject))]
    public void AnArrayPatternAsksForTheIteratorFirst(string lane, string subject, string expected)
    {
        var engine = new Engine();
        engine.Execute(PreparedHarness);
        engine.Evaluate($"trace('{lane}', '{subject}')").UnwrapIfPromise().AsString().Should().Be(expected);
    }

    /// <summary>
    /// A host object is asked for <c>@@iterator</c> and never for <c>length</c>: the pattern's GetIterator reads the
    /// iterator the script gave it, and that iterator reads nothing off the host.
    /// </summary>
    [TestCase("var [a, b] = host; a + ',' + b")]
    [TestCase("let a, b; [a, b] = host; a + ',' + b")]
    [TestCase("(function* () { const [a, b] = host; yield a + ',' + b; })().next().value")]
    [TestCase("(async function () { await 0; const [a, b] = host; return a + ',' + b; })()")]
    public void AHostObjectIsNotAskedForItsLength(string script)
    {
        var engine = new Engine();
        var host = new RecordingHost(engine);
        engine.SetValue("host", host);
        engine.Execute("host.length = 2; host[Symbol.iterator] = function* () { yield 1; yield 2; };");
        host.Probes.Clear();

        engine.Evaluate(script).UnwrapIfPromise().AsString().Should().Be("1,2");

        host.Probes.Should().Contain("Symbol(Symbol.iterator)").And.NotContain("length");
    }

    private sealed class RecordingHost : ObjectInstance
    {
        public RecordingHost(Engine engine) : base(engine)
        {
        }

        public List<string> Probes { get; } = [];

        public override PropertyDescriptor GetOwnProperty(JsValue property)
        {
            Probes.Add(property.ToString());
            return base.GetOwnProperty(property);
        }
    }
}
