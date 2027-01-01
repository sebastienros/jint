#nullable enable

using Jint.Native;
using Jint.Runtime;
using Jint.Runtime.Debugger;

namespace Jint.Tests.Runtime;

/// <summary>
/// The handler that every destructuring pattern shares: in a declaration, an assignment, a parameter, a <c>catch</c>
/// and the head of a loop. It is built once and keeps caches, so these tests run one pattern many times.
/// </summary>
// One test measures allocations.
[NonParallelizable]
public class DestructuringPatternHandlerTests
{
    /// <summary>A pattern in every place one can stand in, each with a default, a key, a nested pattern and a rest.</summary>
    private const string EveryPlace = """
        const log = [], t = x => { log.push(x); return x; };
        function parameters({ a = t('pa'), [t('pk')]: b, ...c }, [d = t('pd'), { e = t('pe') } = {}] = [], ...[f = t('pf')]) {
          return [a, b, c.z, d, e, f].join();
        }
        function places(s) {
          const { a = t('ca'), [t('ck')]: [b = t('cb')] = [], ...c } = s;
          var [d, , e = t('ve'), ...[f = t('vf')]] = [t('vd')];
          let g, h; const q = {};
          ({ a: g = t('ag'), [t('ak')]: q[t('at')] = t('av'), ...q.rest } = s);
          [h = t('ah'), q.x = t('ax'), ...q.y] = [];
          try { throw s; } catch ({ a: i = t('ei'), ...j }) { log.push(i, j.z); }
          for (const { a: k = t('fk') } of [s, { a: 1 }]) { log.push(k); }
          for ([q.l = t('fl')] of [[], [2]]) { log.push(q.l); }
          for (const [m, n = t('fn')] in { x: 1, yz: 2 }) { log.push(m + n); }
          for (let { o = t(0) } = {}; o < 2; o++) { log.push(o); }
          return [a, b, c.z, d, e, f, g, h, JSON.stringify(q)].join();
        }
        for (let round = 0; round < 3; round++) { log.push(parameters({ z: 1 }), places({ z: 2 })); }
        log.join(' ');
        """;

    private const string Round = """
        pa pk pd pe pf ca ck cb vd ve vf ag ak at av ah ax ei ei 2 fk fk 1 fl fl 2 fn xfn yz 0 0 1 pa,,1,pd,pe,pf ca,cb,2,vd,ve,vf,ag,ah,{"at":"av","rest":{"z":2},"x":"ax","y":[],"l":2}
        """;

    private static readonly string EveryPlaceResult = string.Join(" ", Enumerable.Repeat(Round, 3));

    [Test]
    public void APatternInEveryPlaceTakesItsStepsInOrder()
    {
        new Engine().Evaluate(EveryPlace).AsString().Should().Be(EveryPlaceResult);
    }

    [Test]
    public void APatternChargesNoStatementOfItsOwn()
    {
        new Engine(options => options.LimitStatements(285)).Evaluate(EveryPlace).AsString().Should().Be(EveryPlaceResult);
        Invoking(() => new Engine(options => options.LimitStatements(284)).Evaluate(EveryPlace))
            .Should().ThrowExactly<StatementsCountOverflowException>();
    }

    [Test]
    public void TheDebuggerStopsInTheDefaultsOfAPattern()
    {
        var engine = new Engine(options =>
        {
            options.Debugger.Enabled = true;
            options.Debugger.InitialStepMode = StepMode.Into;
        });
        var steps = 0;
        engine.Debugger.Step += (_, _) =>
        {
            steps++;
            return StepMode.Into;
        };

        engine.Evaluate(EveryPlace).AsString().Should().Be(EveryPlaceResult);
        steps.Should().Be(325);
    }

    [Test]
    public void CoverageCountsTheStatementsAroundAPattern()
    {
        var engine = new Engine(options => options.Coverage.Enabled = true);

        engine.Evaluate(EveryPlace).AsString().Should().Be(EveryPlaceResult);
        engine.Diagnostics.GetCoverage().Sources.Single().Entries.Sum(x => x.HitCount).Should().Be(285);
    }

    [TestCase("const { a, b } = o;")]
    [TestCase("const { a = 1, missing = 2 } = o;")]
    [TestCase("const { n: { c } } = o;")]
    [TestCase("const [x, y] = list;")]
    [TestCase("({ a: p, b: q } = o);")]
    [TestCase("[p, q] = list;")]
    public void APatternOfPlainNamesDoesNotAllocate(string statement)
    {
#if NET
        const int Rounds = 2000;
        var engine = new Engine();
        var run = engine.Evaluate($$"""
            (function (rounds) {
              const o = { a: 1, b: 2, n: { c: 3 } }, list = [1, 2];
              let p, q;
              for (let i = 0; i < rounds; i++) { {{statement}} }
            })
            """);
        engine.Call(run, Rounds);
        engine.Call(run, Rounds);

        var before = GC.GetAllocatedBytesForCurrentThread();
        engine.Call(run, Rounds);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        // The call itself allocates its frame and the two literals.
        (allocated / Rounds).Should().Be(0);
#endif
    }

    /// <summary>The same property read of a pattern meets objects whose layout, or kind of property, differs.</summary>
    [Test]
    public void APropertyOfAPatternReadsWhatTheObjectHasNow()
    {
        new Engine().Evaluate("""
            const read = ({ a = 'default' }) => a;
            const make = a => ({ z: 0, a });
            const changed = make(3), deleted = make(4), accessor = make(5), undef = make(6);
            const out = [read(make(1)), read(make(2)), read({ a: 'first', z: 0 })];
            out.push(read(changed)); changed.a = 'changed'; out.push(read(changed));
            out.push(read(deleted)); delete deleted.a; out.push(read(deleted));
            Object.prototype.a = 'inherited'; out.push(read(deleted)); delete Object.prototype.a; out.push(read(deleted));
            out.push(read(accessor)); Object.defineProperty(accessor, 'a', { get() { return 'getter'; } }); out.push(read(accessor));
            out.push(read(undef)); undef.a = undefined; out.push(read(undef));
            out.push(read('text'), read(Object.assign([], { a: 'array' })), read(new Proxy({}, { get: (_, k) => 'proxy ' + k })), read(make(7)));
            out.join();
            """).AsString().Should().Be(
            "1,2,first,3,changed,4,default,inherited,default,5,getter,6,default,default,array,proxy a,7");
    }

    /// <summary>A pattern runs again while it runs, in a default, a getter and a nested call.</summary>
    [Test]
    public void APatternCanRunInsideItself()
    {
        new Engine().Evaluate("""
            function f({ n, a = n > 0 ? f({ n: n - 1 }) : 'end', b = n }, [c = b] = []) {
              let x, y;
              [x, y = n > 0 ? f({ n: n - 1, a: 'inner' }) : '-'] = [n];
              ({ x, y } = { x: y, y: x });
              return `(${n}${a}${b}${c}${x}${y})`;
            }
            f({ n: 2 });
            """).AsString().Should().Be("(2(1(0end00-0)11(0inner00-0)1)22(1inner11(0inner00-0)1)2)");
    }

    /// <summary>The failure of one round leaves nothing for the next: an abrupt completion at every step of a pattern.</summary>
    [Test]
    public void AFailedPatternStartsOverInTheNextRound()
    {
        new Engine().Evaluate("""
            const log = [], q = {};
            const list = { [Symbol.iterator]: () => ({ next: () => ({ value: undefined, done: false }), return() { log.push('close'); return {}; } }) };
            for (let round = 0; round < 4; round++) {
              const t = (at, value) => { if (at === round) throw 'at ' + at; return value; };
              try { [(t(0, q)).a = t(1, round), { b: q.b = t(2, round) } = {}] = list; log.push(q.a + q.b); } catch (e) { log.push(e); }
            }
            log.join();
            """).AsString().Should().Be("close,at 0,close,at 1,close,at 2,close,6");
    }

    /// <summary>
    /// A parameter takes a collection of the host through its enumerator, and every other pattern through its indexer, so
    /// they differ when a default adds to the list. A host sees both.
    /// </summary>
    [TestCase("(([{ q = (l.Add(9), 'd') }, b, c]) => [q, b, c])(l)", null)]
    [TestCase("(({ n: [{ q = (l.Add(9), 'd') }, b, c] }) => [q, b, c])({ n: l })", null)]
    [TestCase("(() => { const [{ q = (l.Add(9), 'd') }, b, c] = l; return [q, b, c]; })()", "d,2,9")]
    [TestCase("(() => { let q, b, c; [{ q = (l.Add(9), 'd') }, b, c] = l; return [q, b, c]; })()", "d,2,9")]
    public void AParameterReadsAHostCollectionThroughItsEnumerator(string code, string? expected)
    {
        var engine = new Engine().SetValue("l", new List<object> { new Dictionary<string, object>(), 2 });

        if (expected is null)
        {
            Invoking(() => engine.Evaluate(code)).Should().ThrowExactly<InvalidOperationException>();
        }
        else
        {
            engine.Evaluate($"{code}.join()").AsString().Should().Be(expected);
        }
    }

    /// <summary>A rest element runs no statement, so it checks the constraints itself while it collects.</summary>
    [TestCase("(([...rest]) => rest.length)(endless)")]
    [TestCase("(() => { const [...rest] = endless; return rest.length; })()")]
    public void ARestElementStopsAtALimitWhileItCollects(string code)
    {
        const int Available = 100_000;
        var read = 0;
        using var cancellation = new CancellationTokenSource();
        IEnumerable<int> Endless()
        {
            while (read < Available)
            {
                if (++read == 5)
                {
                    cancellation.Cancel();
                }

                yield return read;
            }
        }

        var engine = new Engine(options => options.ObserveCancellation(cancellation.Token)).SetValue("endless", Endless());

        Invoking(() => engine.Evaluate(code)).Should().ThrowExactly<ExecutionCanceledException>();
        read.Should().BeLessThan(Available);
    }

    /// <summary>The steps of all parameter patterns count together, so many short ones are checked as one long one is.</summary>
    [TestCase("([a, b]) => a", 4)]
    [TestCase("([, b]) => b", 4)]
    [TestCase("([...rest]) => 1", 8)]
    public void TheStepsOfAParameterPatternCountTowardsTheNextCheck(string callback, int expected)
    {
        var constraint = new CountingConstraint();
        var engine = new Engine(options => options.AddConstraint(constraint));
        engine.Execute("var sets = Array.from({ length: 20000 }, () => new Set([1, 2, 3]));");

        int ChecksOf(string code)
        {
            constraint.Checks = 0;
            engine.Execute(code);
            return constraint.Checks;
        }

        (ChecksOf($"sets.map({callback})") - ChecksOf("sets.map(x => 1)")).Should().Be(expected);
    }

    /// <summary>
    /// A host may pass an array of a narrower element type, of which there is no span of values.
    /// </summary>
    [TestCase("(...rest) => rest.join()", "a,b,c")]
    [TestCase("(first, ...[second, third]) => first + third + second", "acb")]
    [TestCase("(a, b, c, d, ...rest) => rest.length", "0")]
    public void ARestParameterTakesTheArrayOfAHostAsItIs(string function, string expected)
    {
        JsValue[] arguments = new[] { new JsString("a"), new JsString("b"), new JsString("c") };

        var engine = new Engine();

        engine.Call(engine.Evaluate(function), arguments).ToString().Should().Be(expected);
    }

    private sealed class CountingConstraint : Constraint
    {
        public int Checks { get; set; }

        public override void Check() => Checks++;

        public override void Reset()
        {
        }
    }
}
