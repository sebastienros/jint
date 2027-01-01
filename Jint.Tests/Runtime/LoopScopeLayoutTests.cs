#nullable enable

using System.Globalization;
using Jint.Native.Function;
using Jint.Runtime.Debugger;
using Jint.Runtime.Environments;
using Environment = Jint.Runtime.Environments.Environment;

namespace Jint.Tests.Runtime;

/// <summary>
/// The scope that <c>for</c>, <c>for-in</c> and <c>for-of</c> make for each round has slots, also when a closure keeps it
/// or the loop suspends. So a site that found a name in one round finds it in the next.
/// </summary>
public class LoopScopeLayoutTests
{
    private static readonly string[] _heads =
    [
        "for (let i = 0; i < 3; i++)",
        "for (let i = 0, other = () => i; i < 3; i++)",
        "for (let { i } = { i: 0 }; i < 3; i++)",
        "for (let i of [0, 1, 2])",
        "for (const i of [0, 1, 2])",
        "for (const { i = 5 } of [{ i: 0 }, { i: 1 }, { i: 2 }])",
        "for (const i in [7, 8, 9])",
    ];

    [TestCaseSource(nameof(_heads))]
    public void TheScopesOfAllRoundsHaveOneLayout(string head)
    {
        var engine = new Engine();
        engine.Execute($"let x = 1; var reads = []; {head} {{ reads.push(() => x + i); }}");
        var scopes = Enumerable.Range(0, 3).Select(round => (DeclarativeEnvironment) ((ScriptFunction) engine.Evaluate($"reads[{round}]"))._environment!).ToArray();
        var segment = engine.Realm.GlobalEnv._declarativeRecord.LastSegment;
        var cache = new SlotLocationCache();

        cache.TryResolve(engine, scopes[0], new Environment.BindingName("x"), out _, out _).Should().BeTrue();

        for (var round = 0; round < 3; round++)
        {
            scopes[round].Should().NotBeSameAs(scopes[(round + 1) % 3]);
            scopes[round]._slotNames.Should().NotBeNull().And.BeSameAs(scopes[0]._slotNames);
            cache.Follow(engine, scopes[round]).Should().BeSameAs(segment);
        }

        engine.Evaluate("reads.map(f => Number(f())).join()").AsString().Should().Be(head.Contains(" in ") ? "10,11,12" : "1,2,3");
    }

    // The value of a round is copied to the next one, and both can change afterwards.
    [TestCase("for (let i = 0; i < 3; i++) { fs.push(() => i++); }", "0,1,2,1,2,3")]
    [TestCase("for (let i = 0; i < 3; fs.push(() => i), i++) { }", "1,2,3,1,2,3")]
    [TestCase("for (let i = 0, first = () => i; i < 2; i++) { fs.push(first, () => i); }", "0,0,0,1,0,0,0,1")]
    [TestCase("for (let n = 0.5; n < 3; n *= 2) { n += 0.25; fs.push(() => n += 1); }", "1.75,2.75,2.75,3.75")]
    [TestCase("for (let s = 'a', i = 0; i < 2; i++, s += 'b') { s += 'c'; fs.push(() => s += 'z'); s += 'd'; }", "acdz,acdbcdz,acdzz,acdbcdzz")]
    [TestCase("for (const x of [1, 2]) { for (let x = 3; x < 5; x++) { fs.push(() => x); } fs.push(() => x); }", "3,4,1,3,4,2,3,4,1,3,4,2")]
    [TestCase("function r(n) { for (let i = 0; i < 2; i++) { if (n) { r(n - 1); } fs.push(() => '' + n + i); } } r(1);", "00,01,10,00,01,11,00,01,10,00,01,11")]

    // The names of the head are uninitialized while its right-hand side and its defaults run.
    [TestCase("let late; for (const x of [late = () => x]) { fs.push(() => 1); } fs.push(() => { try { late(); } catch (e) { return e.name; } });", "1,ReferenceError,1,ReferenceError")]
    [TestCase("try { for (const x in { a: typeof x }) { fs.push(() => x); } } catch (e) { fs.push(() => e.name); }", "ReferenceError,ReferenceError")]
    [TestCase("try { for (const [a = b, b] of [[1, 2], [, 3]]) { fs.push(() => a + b); } } catch (e) { fs.push(() => e.name); }", "3,ReferenceError,3,ReferenceError")]
    [TestCase("try { for (let i = (() => j)(), j = 1; ;) { } } catch (e) { fs.push(() => e.name); }", "ReferenceError,ReferenceError")]

    // Constants, heads without a name, and a head with more names than any pool keeps.
    [TestCase("for (const x of [1, 2]) { fs.push(() => { try { x = 5; } catch (e) { return e.name + x; } }); }", "TypeError1,TypeError2,TypeError1,TypeError2")]
    [TestCase("for (const c = 1; fs.length < 2;) { fs.push(() => { try { c++; } catch (e) { return e.name + c; } }); }", "TypeError1,TypeError1,TypeError1,TypeError1")]
    [TestCase("for (const {} of [1, 2]) { fs.push(() => 1); } for (let [] = []; fs.length < 3;) { fs.push(() => 2); }", "1,1,2,1,1,2")]
    [TestCase("for (let MANY, i = 0; i < 2; i++) { fs.push(() => p0 + p17 + i); p17 += 5; }", "22,28,22,28")]

    // Code that is only known when it runs.
    [TestCase("for (let i = 0; i < 2; i++) { eval('var injected = i'); fs.push(() => i + injected, eval('() => i')); }", "1,0,2,1,1,0,2,1")]
    [TestCase("for (let i = 0; i < 2; i++) { with (i ? { i: 'with' } : {}) { fs.push(() => i); } }", "0,with,0,with")]
    public void ARoundKeepsItsOwnBindings(string loop, string expected)
    {
        loop = loop.Replace("MANY", string.Join(", ", Enumerable.Range(0, 18).Select(static i => string.Format(CultureInfo.InvariantCulture, "p{0} = {0}", i))));

        foreach (var format in new[] { "var fs = []; LOOP fs.map(f => f()).concat(fs.map(f => f())).join();", "(function () { var fs = []; LOOP return fs.map(f => f()).concat(fs.map(f => f())).join(); })()" })
        {
            foreach (var debug in new[] { false, true })
            {
                new Engine(options => options.Debugger.Enabled = debug).Evaluate(format.Replace("LOOP", loop)).AsString().Should().Be(expected);
            }
        }
    }

    [Test]
    public void ResourcesInTheHeadAreDisposedWithTheirRound()
    {
        new Engine().Evaluate("""
            const log = [], make = n => ({ n, [Symbol.dispose]() { log.push('dispose ' + n); } });
            for (using r of [make(1), make(2)]) { const read = () => r.n; log.push('body ' + read()); }
            for (using r = make(3), s = make(4); log.length < 5;) { const read = () => r.n + s.n; log.push('body ' + read()); }
            log.join();
            """).AsString().Should().Be("body 1,dispose 1,body 2,dispose 2,body 7,dispose 4,dispose 3");
    }

    [Test]
    public void TheDebuggerSeesTheScopeOfTheRound()
    {
        var engine = new Engine(options =>
        {
            options.Debugger.Enabled = true;
            options.Debugger.InitialStepMode = StepMode.Into;
        });
        var seen = new List<string>();
        engine.Debugger.Step += (_, e) =>
        {
            foreach (var scope in e.CurrentScopeChain.Where(x => x.ScopeType == DebugScopeType.Block))
            {
                seen.Add(string.Join(" ", scope.BindingNames.Select(name => $"{name}={scope.GetBindingValue(name)?.ToString() ?? "none"}")));
            }

            return StepMode.Over;
        };

        engine.Execute("""
            var fs = [];
            for (let i = 0, j = 5; i < 2; i++) fs.push(() => i);
            for (const x of ['a', 'b']) fs.push(() => x);
            for (const k in { p: 1 }) fs.push(() => k);
            """);

        string.Join("; ", seen).Should().Be(
            "i=none j=none; i=0 j=5; i=0 j=5; i=0 j=5; i=1 j=5; i=1 j=5; i=1 j=5; i=2 j=5; x=none; x=a; "
            + "x=none; x=b; k=none; k=p");
    }
}
