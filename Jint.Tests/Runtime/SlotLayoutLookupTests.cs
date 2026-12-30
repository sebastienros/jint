#nullable enable

using Jint.Native;
using Jint.Native.Function;
using Jint.Runtime;
using Jint.Runtime.Environments;
using Environment = Jint.Runtime.Environments.Environment;

namespace Jint.Tests.Runtime;

/// <summary>
/// A site finds a slot by the layout of the environments on its scope chain, so what one activation learned serves the
/// next one, whose environments are all new. These tests hold the two sides of that: a fresh activation costs the site
/// nothing, and no site ever reads or writes the slot of another activation, another scope or another layout.
/// </summary>
public class SlotLayoutLookupTests
{
    private const string Locals = "var a = n * 7 + 3, b = 5 - n, r = 0, s = '', i = 0, m = [[1, 2], [3, n]]; let c = n + 0.5; const d = n * n;";
    private const string State = "[a, b, c, d, r, s, i].join()";

    // The same nodes run before and after the inner call, which has moved every site to its own activation.
    private const string Recursion = "function f(n) { EVAL " + Locals + " var below = ''; for (var k = 0; k < 2; k++) { LANE if (k === 0 && n > 0) { below = f(n - 1); } } return " + State + " + '/' + below; } f(5)";
    private const string NestedScope = "function f(n) { EVAL " + Locals + " var below = ''; for (let k = 0; k < 2; k++) { const e = k + n; LANE r += e; if (k === 0 && n > 0) { below = f(n - 1); } } return " + State + " + '/' + below; } f(5)";
    private const string ClosurePerCall = "function f(n) { EVAL " + Locals + " var below = ''; const g = () => { var own = n; LANE r += own; }; g(); if (n > 0) { below = f(n - 1); } g(); return " + State + " + '/' + below; } f(5)";
    private const string InterleavedClosures = "function f(n) { EVAL " + Locals + " return function () { var own = n; LANE r += own; return " + State + "; }; } var gs = [f(0), f(1), f(2), f(3)], out = ''; for (var q = 0; q < 3; q++) { for (var g of gs) { out += g() + '|'; } } out";

    private const string FiveScopesAway = "function f(n) { EVAL " + Locals + " var below = ''; const g = () => { const z1 = n; return (() => { const z2 = z1; return (() => { const z3 = z2; return (() => { const z4 = z3; return (() => { var own = z4; LANE r += own; })(); })(); })(); })(); }; g(); if (n > 0) { below = f(n - 1); } g(); return " + State + " + '/' + below; } f(5)";
    private const string SwitchBlock = "function f(n) { EVAL " + Locals + " var below = ''; for (var k = 0; k < 2; k++) { switch (k) { case 0: let e = k + n; LANE r += e; if (n > 0) { below = f(n - 1); } break; default: let h = n; LANE r -= h; } } return " + State + " + '/' + below; } f(5)";
    private const string FunctionConstructor = "var f = new Function('n', `EVAL " + Locals + " var below = ''; for (var k = 0; k < 2; k++) { LANE if (k === 0 && n > 0) { below = f(n - 1); } } return " + State + " + '/' + below;`); f(5)";
    private const string InterleavedGenerators = "function* f(n) { EVAL " + Locals + " for (var k = 0; k < 2; k++) { LANE yield r; } return " + State + "; } var gs = [f(0), f(1), f(2), f(3)], out = []; for (var q = 0; q < 3; q++) { for (var g of gs) { out.push(g.next().value); } } out";
    private const string InterleavedAsyncFunctions = "var out = []; async function f(n) { EVAL " + Locals + " for (var k = 0; k < 2; k++) { LANE await null; } out.push(" + State + "); } for (var q = 0; q < 4; q++) { f(q); } out";

    private static readonly string[] _shapes =
        [Recursion, NestedScope, ClosurePerCall, InterleavedClosures, FiveScopesAway, SwitchBlock, FunctionConstructor, InterleavedGenerators, InterleavedAsyncFunctions];

    /// <summary>
    /// One script per lane that reads or writes slots, over the names that <see cref="Locals"/> declares.
    /// </summary>
    internal static IEnumerable<TestCaseData> Lanes()
    {
        yield return Lane("comparison", "if (a < b) { r += 1; } if (a >= 10) { r += 2; } if (b === 4) { r += 10; } if (a !== b) { r -= 1; } if (c <= d) { r += 100; } r += a > b ? 1 : 2;");
        yield return Lane("modulo equality", "if (a % 4 === 3) { r++; } if (b % 2 != 0) { r += 10; }");
        yield return Lane("bitwise", "r ^= a; r = r | b; i = a & 6; i <<= 1; r += (a ^ b) >>> 1;");
        yield return Lane("arithmetic", "r = a * b - c; r = r / 2 + a % 4; r = r + (a - b) * (c + d);");
        yield return Lane("sum of products", "r = a * b + c * d - a * c; r += m[0][1] * a + m[1][0] * b;");
        yield return Lane("update", "i++; --b; r = r + i-- + ++b; i += 2; b--;");
        yield return Lane("plain assignment", "r = a; b = d; c = 'text' + n; i = c.length;");
        yield return Lane("string append", "s += a; s += ','; var t = s; s += 'x'; r += t.length;");
        yield return Lane("var with an initializer", "var v = a + 1; var w = s; r = v; s = w + v;");
        yield return Lane("for-of target", "for (var o of [a, b, c]) { r += o; } for (i of [n, a]) { s += i; } for (var p in { x: 1 }) { s += p; }");
        yield return Lane("loop bounds", "for (i = 0; i < a; i++) { r += i; if (i === b) { break; } } for (i = 0; i < m.length; i++) { r += m[i][1]; }");
        yield return Lane("loop that takes over the names of its body", "for (let j = 0; j < 3; j++) { const x = j * a; r += x; s += j; }");
        yield return Lane("loop with an environment per iteration", "for (let j = 0; j < 3; j++) { const x = j * a; const read = () => x + j + b; r += read(); }");
        yield return Lane("catch parameter and shadowing block", "try { throw a; } catch (e) { let z = e + b; r += z; s += e; } { let a = s; let b = r; r = b + 1; s = a + '.'; }");

        static TestCaseData Lane(string name, string script) => new TestCaseData(script).SetArgDisplayNames(name);
    }

    /// <summary>
    /// The expected answer comes from the same function with a direct eval in it, which keeps the function off fixed slots,
    /// so that no site finds one of its locals with this cache.
    /// </summary>
    [TestCaseSource(nameof(Lanes))]
    public void EveryActivationUsesItsOwnBindings(string lane)
    {
        foreach (var shape in _shapes)
        {
            var slots = new Engine();
            var dictionaries = new Engine();
            var script = shape.Replace("LANE", lane);

            // An array is joined here, after the jobs of the async functions have run.
            var actual = TypeConverter.ToString(slots.Evaluate(script.Replace("EVAL", "")));

            actual.Should().NotBeEmpty();
            actual.Should().Be(TypeConverter.ToString(dictionaries.Evaluate(script.Replace("EVAL", "eval('');"))), $"the script is {script}");
            UsesSlots(slots).Should().BeTrue();
            UsesSlots(dictionaries).Should().BeFalse();
        }
    }

    private static bool UsesSlots(Engine engine)
        => ((ScriptFunction) engine.GetValue("f"))._functionDefinition!.Initialize().UseFixedSlots;

    private static readonly string[] _touches = ["x + 1", "x++", "--x", "x += 1", "x = 5", "x < 3", "x === 3", "x % 2 === 0", "x ^ 1", "x * 2 + x * 3", "x", "typeof x"];

    /// <summary>
    /// https://tc39.es/ecma262/#sec-declarative-environment-records-getbindingvalue-n-s: a site that has read or written
    /// the binding in other activations still finds it uninitialized in this one.
    /// </summary>
    [TestCaseSource(nameof(_touches))]
    public void AWarmSiteStillSeesTheTemporalDeadZoneOfAFreshActivation(string touch)
    {
        var engine = new Engine();
        engine.Execute($$"""
            function closure(early) {
                const touch = () => { var own = 0; own = ({{touch}}); return own; };
                if (early) { touch(); }
                let x = 3;
                return touch();
            }
            function recursive(n) { var own = 0; if (n > 0) { recursive(n - 1); } own = ({{touch}}); let x = 3; return own; }
            """);

        var expected = engine.Evaluate("closure(false)").ToString();
        for (var round = 0; round < 3; round++)
        {
            Invoking(() => engine.Evaluate("closure(true)")).Should().ThrowExactly<JavaScriptException>()
                .Which.Error.Get("name").AsString().Should().Be("ReferenceError");
            Invoking(() => engine.Evaluate("recursive(3)")).Should().ThrowExactly<JavaScriptException>()
                .Which.Error.Get("name").AsString().Should().Be("ReferenceError");
            engine.Evaluate("closure(false)").ToString().Should().Be(expected);
        }
    }

    [TestCase("x = 5"), TestCase("x++"), TestCase("--x"), TestCase("x += 1"), TestCase("x ^= 1"), TestCase("[x] = [5]")]
    public void EveryActivationRefusesAWriteToItsConstant(string write)
    {
        var engine = new Engine();
        engine.Execute($$"""
            function hop0(n) { const x = n; if (n > 0) { hop0(n - 1); } try { {{write}}; } catch (e) { return e.name + x; } return 'written'; }
            function hop1(n) { const x = n; const g = () => { var own = n; {{write}}; return own; }; if (n > 0) { hop1(n - 1); } try { g(); } catch (e) { return e.name + x; } return 'written'; }
            """);

        for (var n = 0; n < 4; n++)
        {
            engine.Evaluate($"hop0({n})").AsString().Should().Be("TypeError" + n);
            engine.Evaluate($"hop1({n})").AsString().Should().Be("TypeError" + n);
        }
    }

    [Test]
    public void AGlobalReadFromEveryActivationFollowsTheGlobal()
    {
        var engine = new Engine();
        engine.Execute("""
            globalThis.limit = 1;
            function f(n) { const g = () => { var own = n; return limit; }; return n === 0 ? limit + ',' + g() : f(n - 1) + ',' + g(); }
            """);

        engine.Evaluate("f(2)").AsString().Should().Be("1,1,1,1");
        engine.Evaluate("limit = 2; f(2)").AsString().Should().Be("2,2,2,2");
        engine.Evaluate("Object.defineProperty(globalThis, 'limit', { get() { return 3; }, configurable: true }); f(2)").AsString().Should().Be("3,3,3,3");
        engine.Evaluate("Object.defineProperty(globalThis, 'limit', { value: 4, writable: false }); f(2)").AsString().Should().Be("4,4,4,4");
        engine.Evaluate("let limit = 5; f(2)").AsString().Should().Be("5,5,5,5");
    }

    [Test]
    public void AGlobalReadUnderTheSameFunctionsSeesTheObjectOfAWithStatement()
    {
        // make's closures have the same definitions whether or not the with statement ran, and one site serves both.
        new Engine().Evaluate("""
            var limit = 'global';
            var make = (o) => { var read = () => { var own = 0; return limit; }; if (!o) { return read; } with (o) { return (() => limit); } };
            var o = {}, plain = make(null), scoped = make(o), out = '';
            for (var i = 0; i < 4; i++) { if (i === 2) { o.limit = 'with'; } out += plain() + '/' + scoped() + '/' + make(null)() + ' '; }
            out
            """).AsString().Should().Be("global/global/global global/global/global global/with/global global/with/global ");
    }

    [Test]
    public void AWithObjectBetweenAReaderAndItsSlotCanGainTheName()
    {
        // The environments stay the same ones; only the object behind one of them changes.
        var engine = new Engine();
        engine.Evaluate("""
            function f() { var x = 'slot'; const read = o => { with (o) { return () => { var own = 0; return x; }; } }; return read; }
            var o = {}, read = f()(o), out = '';
            for (var i = 0; i < 4; i++) { if (i === 2) { o.x = 'with'; } out += read() + ' '; }
            out + (delete o.x) + ' ' + read()
            """).AsString().Should().Be("slot slot with with true slot");
        UsesSlots(engine).Should().BeTrue();
    }

    [Test]
    public void ARestoredSnapshotLeavesNoSiteWithTheOldGlobal()
    {
        var engine = new Engine();
        engine.Execute("""
            var limit = 1;
            function f(n) { const g = () => { var own = n; return own + limit; }; if (n > 0) { f(n - 1); } return g() + n * limit; }
            """);
        var snapshot = engine.Advanced.CaptureGlobalSnapshot();

        for (var round = 0; round < 6; round++)
        {
            engine.Evaluate("f(3)").AsNumber().Should().Be(3 + 1 + 3);
            engine.Evaluate("limit = 10; f(3)").AsNumber().Should().Be(3 + 10 + 30);
            engine.Advanced.RestoreGlobalSnapshot(snapshot);
        }
    }

    [Test]
    public void EnginesThatShareAPreparedScriptKeepTheirOwnBindings()
    {
        var script = Engine.PrepareScript("""
            function f(n) { var x = base + n; const g = () => { var own = 1; x += own; return x; }; if (n > 0) { f(n - 1); } return g() + g(); }
            f(3)
            """);
        var first = new Engine().SetValue("base", 100);
        var second = new Engine().SetValue("base", 1000);

        for (var round = 0; round < 3; round++)
        {
            first.Evaluate(script).AsNumber().Should().Be(104 + 105);
            second.Evaluate(script).AsNumber().Should().Be(1004 + 1005);
        }
    }

    [Test]
    public void AModuleFunctionReadsItsOwnBindingsAndTheModules()
    {
        var engine = new Engine();
        engine.Modules.Add("counter", """
            let calls = 0;
            export function f(n) { var x = n; const g = () => { var own = 1; calls++; x += own; return x; }; if (n > 0) { f(n - 1); } return g() * 100 + calls; }
            """);
        var exports = engine.Modules.Import("counter");

        engine.Invoke(exports.Get("f"), 3).AsNumber().Should().Be(404);
        engine.Invoke(exports.Get("f"), 1).AsNumber().Should().Be(206);
    }

    /// <summary>
    /// A scope that the site has only recognised by its layout gains the name, or one that it passed the first time does.
    /// </summary>
    [TestCase(0), TestCase(1), TestCase(2)]
    public void AScopeThatGainsTheNameEndsAPathThatPassedIt(int chain)
    {
        var engine = new Engine();
        var name = new Environment.BindingName("x");
        var pool = new List<DeclarativeEnvironment>();
        Key[] holder = ["x"], first = ["a"], second = ["b"];
        var chains = new List<DeclarativeEnvironment[]>();
        for (var i = 0; i < 3; i++)
        {
            var outer = NewScope(engine, holder, pool, engine.Realm.GlobalEnv);
            var middle = NewScope(engine, first, pool, outer);
            chains.Add([outer, middle, NewScope(engine, second, pool, middle)]);
        }

        for (var passed = 1; passed <= 2; passed++)
        {
            var cache = new SlotLocationCache();
            for (var i = 0; i <= chain; i++)
            {
                cache.TryResolve(engine, chains[i][2], name, out var found, out _).Should().BeTrue();
                found.Should().BeSameAs(chains[i][0]);
            }

            chains[chain][passed].CreateMutableBindingAndInitialize("x", canBeDeleted: true, JsNumber.Create(1), DisposeHint.Normal);

            // the name is beside the slots now, where this cache does not look
            cache.TryResolve(engine, chains[chain][2], name, out _, out _).Should().BeFalse();
            chains[chain][passed].DeleteBinding("x").Should().BeTrue();
        }
    }

    /// <summary>
    /// A path has as many links as there are scopes between the site and its binding: the site finds the binding of another
    /// activation of the same functions with it, at every distance, and stops when any scope on the way has the name.
    /// </summary>
    [Test]
    public void APathPassesAnyNumberOfScopes([Range(1, 12)] int distance, [Values] bool endsInGlobal)
    {
        var engine = new Engine();
        var pool = new List<DeclarativeEnvironment>();
        Key[] holder = ["x"];
        var layouts = Enumerable.Range(0, Math.Max(distance, 5)).Select(static i => new Key[] { "a" + i.ToString(System.Globalization.CultureInfo.InvariantCulture) }).ToArray();
        var chains = Enumerable.Range(0, 3).Select(_ => NewChain(distance)).ToArray();
        ScopePath? path = null;

        Remember(chains[0]).Should().BeTrue();
        var first = path;
        for (var round = 0; round < 2; round++)
        {
            foreach (var chain in chains)
            {
                path!.Follow(engine, chain[distance]).Should().BeSameAs(chain[0]);
                path.Follow(engine, chain[distance]).Should().BeSameAs(chain[0], "the same activation reads again");
                path.IsPinned(engine, chain[distance]).Should().Be(distance <= 3);
            }
        }

        // The site of an eval source also runs elsewhere, and no link of the longer chain may stay behind: with one, the path
        // would be refused at every read there.
        foreach (var other in new[] { 1, 4, 5 })
        {
            var chain = NewChain(other);
            Remember(chain).Should().BeTrue();
            path!.Follow(engine, chain[other]).Should().BeSameAs(chain[0]);
            chain = NewChain(other);
            path.Follow(engine, chain[other]).Should().BeSameAs(chain[0]);
            Remember(chains[1]).Should().BeTrue();
            path.Follow(engine, chains[2][distance]).Should().BeSameAs(chains[2][0]);
        }

        path.Should().BeSameAs(first);

        for (var scope = 1; scope <= distance; scope++)
        {
            // recognised by its layout alone, and one that the path has passed
            foreach (var chain in new[] { NewChain(distance), chains[1] })
            {
                Remember(chains[1]).Should().BeTrue();
                ((DeclarativeEnvironment) chain[scope]).CreateMutableBindingAndInitialize("x", canBeDeleted: true, JsNumber.Create(1), DisposeHint.Normal);
                path!.IsPinned(engine, chain[distance]).Should().BeFalse();
                path.Follow(engine, chain[distance]).Should().BeNull();
            }

            chains[1] = NewChain(distance);
        }

        bool Remember(Environment[] chain) => ScopePath.TryRemember(ref path, engine, chain[chain.Length - 1], chain[0], chain[0]);

        Environment[] NewChain(int length)
        {
            var chain = new Environment[length + 1];
            chain[0] = endsInGlobal ? engine.Realm.GlobalEnv : NewScope(engine, holder, pool, engine.Realm.GlobalEnv);
            for (var i = 0; i < length; i++)
            {
                chain[i + 1] = NewScope(engine, layouts[i], pool, chain[i]);
            }

            return chain;
        }
    }

    /// <summary>
    /// The scopes that script can build today share few sites between layouts, so this drives one site over chains
    /// built by hand: fresh and reused environments of five layouts, two of which hold the name at different places,
    /// with names that are added and deleted beside the slots, a with object, and environments without slots. The chains
    /// end in the global environment, for which a script may have declared the name. Whatever the site was shown before, it
    /// answers with the slot that a full walk finds, or declines.
    /// </summary>
    [Test]
    public void ASiteNeverAnswersWithAnotherSlotThanAFullWalkFinds([Values(1, 2, 3, 4)] int seed, [Values] bool declaredByAScript)
    {
        var random = new Random(seed);
        var engine = new Engine();
        var undeclared = engine.Advanced.CaptureGlobalSnapshot();
        if (declaredByAScript)
        {
            engine.Execute("let x = 1;");
        }

        var name = new Environment.BindingName("x");
        Key[][] layouts = [["x"], ["a", "x"], ["a"], ["b", "c"], ["c"]];
        var pool = new List<DeclarativeEnvironment>();
        var resolved = 0;

        for (var site = 0; site < 200; site++)
        {
            var cache = new SlotLocationCache();
            var chains = new List<Environment>();
            for (var step = 0; step < 60; step++)
            {
                Environment env;
                if (chains.Count > 0 && random.Next(3) > 0)
                {
                    env = chains[random.Next(chains.Count)];
                }
                else
                {
                    // Most chains lead to a scope that holds the name: a site gives up at the first one that does not.
                    env = engine.Realm.GlobalEnv;
                    if (random.Next(declaredByAScript ? 3 : 30) > 0)
                    {
                        env = NewScope(engine, layouts[random.Next(2)], pool, env);
                    }

                    for (var depth = random.Next(10); depth > 0; depth--)
                    {
                        env = NextScope(engine, random, layouts, pool, env);
                    }

                    chains.Add(env);
                }

                if (random.Next(20) == 0)
                {
                    ChangeNames(random, chains[random.Next(chains.Count)]);
                }

                if (declaredByAScript && random.Next(40) == 0)
                {
                    // the name moves to another segment, or to another slot of one
                    engine.Advanced.RestoreGlobalSnapshot(undeclared);
                    engine.Execute(random.Next(2) == 0 ? "let x = 1;" : "const w = 1; class x { }");
                }

                var expected = Walk(env, name, out var expectedIndex);
                if (cache.TryResolve(engine, env, name, out var holder, out var index))
                {
                    resolved++;
                    holder.Should().BeSameAs(expected, $"site {site}, step {step}");
                    index.Should().Be(expectedIndex);
                }
            }
        }

        resolved.Should().BeGreaterThan(500, "the sites have to find slots for this to mean anything");
    }

    private static Environment NextScope(Engine engine, Random random, Key[][] layouts, List<DeclarativeEnvironment> pool, Environment outer)
    {
        var kind = random.Next(60);
        if (kind == 0)
        {
            var target = new JsObject(engine);
            return JintEnvironment.NewObjectEnvironment(engine, target, outer, provideThis: true, withEnvironment: true);
        }

        if (kind == 1)
        {
            return JintEnvironment.NewDeclarativeEnvironment(engine, outer);
        }

        // A pooled environment keeps its layout and is attached under another outer one.
        if (kind < 20 && pool.Count > 0)
        {
            var pooled = pool[random.Next(pool.Count)];
            if (!IsOnChain(pooled, outer))
            {
                pooled._outerEnv = outer;
                return pooled;
            }
        }

        // Weighted towards layouts without the name, so that most chains have something to pass.
        return NewScope(engine, layouts[Math.Min(random.Next(12), layouts.Length - 1)], pool, outer);
    }

    private static DeclarativeEnvironment NewScope(Engine engine, Key[] layout, List<DeclarativeEnvironment> pool, Environment outer)
    {
        var scope = JintEnvironment.NewDeclarativeEnvironment(engine, outer);
        scope._slotNames = layout;
        scope._slots = new Binding[layout.Length];
        if (pool.Count == 40)
        {
            pool.RemoveAt(0);
        }

        pool.Add(scope);
        return scope;
    }

    private static bool IsOnChain(Environment environment, Environment? start)
    {
        for (var record = start; record is not null; record = record._outerEnv)
        {
            if (ReferenceEquals(record, environment))
            {
                return true;
            }
        }

        return false;
    }

    // What a sloppy direct eval, `delete` and an assignment to the deleted variable do to an existing scope.
    private static void ChangeNames(Random random, Environment env)
    {
        for (var skip = random.Next(3); skip > 0 && env._outerEnv is DeclarativeEnvironment outer; skip--)
        {
            env = outer;
        }

        if (env is not DeclarativeEnvironment declarative)
        {
            return;
        }

        Key name = "x";
        if (declarative.HasBinding(name))
        {
            declarative.DeleteBinding(name);
        }
        else if (random.Next(2) == 0)
        {
            declarative.CreateMutableBindingAndInitialize(name, canBeDeleted: true, JsValue.Undefined, DisposeHint.Normal);
        }
        else
        {
            declarative.SetMutableBinding(name, JsValue.Undefined, strict: false);
        }
    }

    private static DeclarativeEnvironment? Walk(Environment env, Environment.BindingName name, out int index)
    {
        index = -1;
        for (var record = env; record is not null; record = record._outerEnv!)
        {
            if (record is GlobalEnvironment global)
            {
                return global._declarativeRecord.TryFind(name.Key, out var segment, out index) ? segment : null;
            }

            if (record is not DeclarativeEnvironment declarative)
            {
                return null;
            }

            if (declarative.HasBinding(name.Key))
            {
                index = declarative.FindSlotIndex(name.Key);
                return index >= 0 ? declarative : null;
            }
        }

        return null;
    }

#if NET
    /// <summary>
    /// What the lookup by layout is for: a site that has found its binding once finds it in every later activation without
    /// a new memo of the chain.
    /// </summary>
    [TestCase("function f(n) { return n < 2 ? n : f(n - 1) + f(n - 2); }", TestName = "{m}(recursion through a global name)")]
    [TestCase("function f(n) { var read = 0; for (let k = 0; k < 1; k++) { const x = k; read = n + x; } return n < 2 ? n : f(n - 1) + f(n - 2); }", TestName = "{m}(recursion that reads from a nested scope)")]
    public void AWarmSiteAllocatesNothingForAFreshActivation(string function)
    {
        var engine = new Engine();
        engine.Execute(function);
        var call = Engine.PrepareScript("f(15)");
        for (var i = 0; i < 5; i++)
        {
            engine.Evaluate(call).AsNumber().Should().Be(610);
        }

        var before = GC.GetAllocatedBytesForCurrentThread();
        engine.Evaluate(call);
        var perCall = (GC.GetAllocatedBytesForCurrentThread() - before) / 1973d;

        perCall.Should().BeLessThan(1, "f(15) makes 1973 calls, and no call should allocate for finding its bindings");
    }

    [Test]
    public void ASiteFollowsFreshChainsOfTheSameLayoutsWithoutAllocating()
    {
        var engine = new Engine();
        var name = new Environment.BindingName("x");
        Key[] inner = ["a"], outer = ["b", "x"];
        var chains = new Environment[100];
        for (var i = 0; i < chains.Length; i++)
        {
            var holder = JintEnvironment.NewDeclarativeEnvironment(engine, engine.Realm.GlobalEnv);
            holder._slotNames = outer;
            holder._slots = new Binding[outer.Length];
            var reader = JintEnvironment.NewDeclarativeEnvironment(engine, holder);
            reader._slotNames = inner;
            reader._slots = new Binding[inner.Length];
            chains[i] = reader;
        }

        var cache = new SlotLocationCache();
        cache.TryResolve(engine, chains[0], name, out _, out _).Should().BeTrue();

        var found = 0;
        var before = GC.GetAllocatedBytesForCurrentThread();
        foreach (var env in chains)
        {
            if (cache.TryResolve(engine, env, name, out var holder, out var index) && ReferenceEquals(holder, env._outerEnv) && index == 1)
            {
                found++;
            }
        }
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        found.Should().Be(chains.Length);
        allocated.Should().Be(0);
    }
#endif
}
