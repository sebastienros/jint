#nullable enable

using System.Globalization;
using Jint.Native;
using Jint.Native.Function;
using Jint.Runtime.Environments;
using Jint.Runtime.Interpreter.Statements;
using Environment = Jint.Runtime.Environments.Environment;

namespace Jint.Tests.Runtime;

/// <summary>
/// The scope of a block has slots whatever declares its names, so that a site inside it recognises the scope of the next
/// entry. Only a block that nothing can keep uses the environment itself again.
/// </summary>
public class BlockScopeLayoutTests
{
    /// <summary>
    /// With these a block has more names than slots are made for, so it binds them all in a dictionary.
    /// </summary>
    private static readonly string _seventeenNames = "let " + string.Join(", ", Enumerable.Range(0, 17).Select(static i => "p" + i.ToString(CultureInfo.InvariantCulture))) + ";";

    private static readonly string[] _blocks =
    [
        // closures over the bindings of each entry
        "var fs = []; for (var i = 0; i < 4; i++) { PAD const own = i; let n = own * 2; fs.push(() => own + '/' + n++); } out += fs.map(f => f() + f()).join();",
        "for (var i = 0; i < 3; i++) { PAD let n = 0.5; const add = () => { n += 1; }; add(); add(); out += n + ','; }",
        "for (var i = 0; i < 3; i++) { PAD let s = ''; for (var k = 0; k < 3; k++) { s += 'a' + i; } const read = () => s; var t = s; s += 'b'; out += t + read(); }",
        "function r(n) { { PAD const own = n; const read = () => own; if (n > 0) { r(n - 1); } out += read(); } } r(4); r(2);",

        // functions of the block, before and after the statements they depend on
        "for (var i = 0; i < 3; i++) { PAD try { f(); } catch (e) { out += e.name; } const own = i; out += f() + g(); function f() { return own; } function g() { return f() + 1; } }",
        "for (var i = 0; i < 2; i++) { PAD out += f(); function f() { return 1; } function f() { return 2; } } out += f();",
        "for (var i = 0; i < 2; i++) { PAD function f() { return 1; } out += f(); f = 5; out += f; } out += typeof f;",
        "out += typeof g; for (var i = 0; i < 2; i++) { PAD { PAD function g() { return i; } } out += g(); }",
        "for (var i = 0; i < 2; i++) { PAD l: function f() { return i; } out += f(); }",
        "class A { #p = 7; static m(o) { { PAD out += f(); function f() { return o.#p; } } } } A.m(new A()); A.m(new A());",
        "for (var i = 0; i < 2; i++) { PAD function f() { return typeof undefined; } let undefined = 1; out += f(); }",

        // classes and errors
        "for (var i = 0; i < 2; i++) { PAD try { new C(); } catch (e) { out += e.name; } class C { static m() { return C.name + i; } } out += C.m(); var D = C; C = 1; out += C + D.m(); }",
        "for (var i = 0; i < 2; i++) { PAD const c = i; const write = () => { c = 5; }; try { write(); } catch (e) { out += e.name + c; } }",

        // code that is only known when it runs
        "for (var i = 0; i < 3; i++) { PAD let own = i; eval('var injected = own; own += 1;'); const read = () => own; out += read() + injected; }",
        "for (var i = 0; i < 2; i++) { PAD let own = i; const read = () => own; try { eval('var own = 2;'); } catch (e) { out += e.name; } out += read(); }",
        "for (var i = 0; i < 2; i++) { PAD let own = i; with (i ? { own: 'with' } : {}) { out += own; own = 'set'; } out += own; }",

        // every way out of a block
        "a: for (var i = 0; i < 6; i++) { PAD const own = i; const read = () => own; if (i === 1) { continue; } if (i === 4) { break a; } out += read(); }",
        "function leave(n) { for (var i = 0; i < 6; i++) { PAD const own = i; function read() { return own; } if (i === n) { return read(); } if (read() === 3) { throw own; } } } out += leave(1) + leave(2); try { leave(5); } catch (e) { out += e; }",
        "for (var i = 0; i < 2; i++) { PAD using r = { [Symbol.dispose]() { out += 'disposed' + own; } }; const own = i; const read = () => r; out += typeof read(); function f() { } }",

        // suspended inside the block
        "function* gen() { for (var i = 0; i < 3; i++) { PAD const own = i; const read = () => own; yield read; out += read() + later(); function later() { return own; } } } var fs = [...gen()]; out += fs.map(f => f()).join(); var x = gen(), y = gen(); x.next(); y.next(); x.next(); out += y.next().value();",

        // names from outside, from a scope that is another one each time
        "const step = 7; let sum = 0; for (var i = 0; i < 5; i++) { PAD function next() { return sum + step; } sum = next() + step; } out += sum;",
        "const step = 7; let sum = 0; for (var i = 0; i < 5; i++) { PAD const own = () => step; { PAD const inner = () => own(); sum += step + inner(); if (i === 2) { let step = 100; const shadow = () => step; sum += shadow() + step; } } } out += sum;",
    ];

    [TestCaseSource(nameof(_blocks))]
    public void ABlockWithSlotsBehavesAsOneWithoutThem(string block)
    {
        foreach (var script in new[] { $"var out = ''; {block} out", $"(function () {{ var out = ''; {block} return out; }})()" })
        {
            var expected = new Engine().Evaluate(script.Replace("PAD", _seventeenNames)).AsString();
            var engine = new Engine();

            engine.Evaluate(script.Replace("PAD", "")).AsString().Should().Be(expected);
            expected.Should().NotBeEmpty();
        }
    }

    [Test]
    public void ABlockOfAnAsyncFunctionKeepsItsBindingsOverAnAwait()
    {
        const string Script = """
            var out = [];
            async function f(n) { for (var i = 0; i < 3; i++) { PAD const own = n + i; out.push(before()); await null; out.push(own + before()); function before() { return own; } } }
            f(10); f(20);
            """;

        string Run(string script)
        {
            var engine = new Engine();
            engine.Execute(script);
            return engine.Evaluate("out.join()").AsString();
        }

        Run(Script.Replace("PAD", "")).Should().Be(Run(Script.Replace("PAD", _seventeenNames)));
    }

    [TestCase("const a = 1; let b = 2; use(a, b);", true, true)]
    [TestCase("const a = 1; use(() => a);", true, false)]
    [TestCase("const a = 1; use(() => 1);", true, false)]
    [TestCase("function f() { } const a = 1;", true, false)]
    [TestCase("l: function f() { }", true, false)]
    [TestCase("class C { }", true, false)]
    [TestCase("let a; eval('');", true, false)]
    [TestCase("let a; with (a) { }", true, false)]
    [TestCase("function f() { } function f() { }", false, false)]
    [TestCase("let { } = {};", false, false)]
    [TestCase("var a;", false, false)]
    public void OnlyABlockThatNothingCanKeepIsUsedAgain(string statements, bool hasSlots, bool canReuse)
    {
        var block = (NestedBlockStatement) new Acornima.Parser().ParseScript("{ " + statements + " }").Body[0];

        var state = JintBlockStatement.BuildState(block);

        (state.SlotNames is not null).Should().Be(hasSlots);
        state.CanReuseEnvironment.Should().Be(canReuse);

        block = (NestedBlockStatement) new Acornima.Parser().ParseScript("{ " + _seventeenNames + statements + " }").Body[0];
        JintBlockStatement.BuildState(block).SlotNames.Should().BeNull();
    }

    /// <summary>
    /// The scopes of two entries are different ones with one layout, and a site that has found a name through the first
    /// follows its path through the second.
    /// </summary>
    [TestCase("function local() { }")]
    [TestCase("const own = i;")]
    [TestCase("class Local { }")]
    public void ASiteFollowsItsPathThroughTheScopeOfTheNextEntry(string declaration)
    {
        var engine = new Engine();
        engine.Execute($"let x = 1; var reads = []; for (var i = 0; i < 3; i++) {{ {declaration} reads.push(() => x); }}");
        var scopes = Enumerable.Range(0, 3).Select(i => (DeclarativeEnvironment) ((ScriptFunction) engine.Evaluate($"reads[{i}]"))._environment!).ToArray();
        var segment = engine.Realm.GlobalEnv._declarativeRecord.LastSegment;
        var cache = new SlotLocationCache();

        cache.TryResolve(engine, scopes[0], new Environment.BindingName("x"), out _, out _).Should().BeTrue();

        for (var i = 0; i < 3; i++)
        {
            scopes[i].Should().NotBeSameAs(scopes[(i + 1) % 3]);
            scopes[i]._slotNames.Should().NotBeNull().And.BeSameAs(scopes[0]._slotNames);
            cache.Follow(engine, scopes[i]).Should().BeSameAs(segment);
        }
    }
}
