#nullable enable

using Jint.Native.Function;
using Jint.Runtime;
using Jint.Runtime.Environments;
using Environment = Jint.Runtime.Environments.Environment;

namespace Jint.Tests.Runtime;

/// <summary>
/// The names that a module declares have a slot each up to a limit, and an import has none. What importers, the
/// namespace object and cycles see has to be the same with slots and, above the limit, without.
/// </summary>
public class ModuleBindingSlotTests
{
    private const int Limit = 64;

    private static readonly string[] _pads = ["", string.Concat(Enumerable.Range(0, Limit + 1).Select(static i => $"var pad{i}; "))];

    private static Engine Load(string pad, params (string Name, string Source)[] modules)
    {
        var engine = new Engine();
        foreach (var (name, source) in modules)
        {
            engine.Modules.Add(name, pad + source);
        }

        return engine;
    }

    private static Environment EnvironmentOf(Engine engine)
        => ((ScriptFunction) engine.Modules.Import("main").Get("f"))._environment!;

    private static void ShouldExport(string expected, params (string Name, string Source)[] modules)
    {
        foreach (var pad in _pads)
        {
            var ns = Load(pad, modules).Modules.Import("main");
            ns.Get("result").ToString().Should().Be(expected, $"with '{pad}'");
        }
    }

    [Test]
    public void TheOwnNamesHaveSlotsAndTheImportsHaveNone()
    {
        var engine = Load("",
            ("lib", "export const x = 1;"),
            ("main", """
                import { x } from 'lib';
                import * as all from 'lib';
                var v; let l; const c = 1; export function f() {} class C {}
                export default 5;
                """));

        EnvironmentOf(engine)._slotNames!.Select(static x => x.Name).Should().BeEquivalentTo("v", "l", "c", "f", "C", "*default*");
    }

    [TestCase("export default 1 + 1;", true)]
    [TestCase("export default class {}", true)]
    [TestCase("export default function () {}", true)]
    [TestCase("export default class Named {}", false)]
    [TestCase("export default function named() {}", false)]
    public void ADefaultExportKeepsTheLayoutOfItsModule(string source, bool hasDefaultBinding)
    {
        var engine = Load("", ("main", "export function f() {} let own = 1; " + source));

        var environment = EnvironmentOf(engine);
        environment._slotNames!.Any(static x => x.Name == "*default*").Should().Be(hasDefaultBinding);
        environment.GetAllBindingNames().Should().HaveCount(environment._slotNames!.Length, "no name is beside the slots");
        environment.Should().BeOfType<ModuleEnvironment>().Which._hasInjectedBindings.Should().BeFalse();
    }

    [TestCase("export default 1 + 1;")]
    [TestCase("export default class {}")]
    [TestCase("export default class Named {}")]
    public void ADefaultExportCannotBeReadBeforeItsStatement(string source) => ShouldExport("ReferenceError,ReferenceError",
        ("main", "import { early } from 'other'; export const result = early; " + source),
        ("other", """
            import value, * as ns from 'main';
            const attempt = read => { try { read(); return 'none'; } catch (e) { return e.name; } };
            export const early = attempt(() => value) + ',' + attempt(() => ns.default);
            """));

    [TestCase("export default await 5;", "5")]
    [TestCase("export default class { static v = 5; static [await 'k'] = 1; }", "5")]
    [TestCase("export default class Named { static v = 5; static [await 'k'] = 1; }", "5")]
    public void ADefaultExportThatSuspendsIsBoundByTheResume(string source, string expected) => ShouldExport(expected,
        ("lib", source),
        ("main", "import value from 'lib'; export const result = value.v ?? value;"));

    [TestCase(63, true)]
    [TestCase(64, true)]
    [TestCase(65, false)]
    public void TheLimitCountsEveryName(int count, bool hasSlots)
    {
        var names = string.Join(", ", Enumerable.Range(0, count - 2).Select(static i => "v" + i));
        var environment = EnvironmentOf(Load("", ("main", $"var {names}; export function f() {{}} export default 1;")));

        (environment._slotNames?.Length ?? 0).Should().Be(hasSlots ? count : 0);
        environment.GetAllBindingNames().Should().HaveCount(count);
    }

    [Test]
    public void AnImporterSeesEveryReassignment() => ShouldExport("0,1,5,ab,abc",
        ("lib", """
            export let n = 0; export var s = 'a';
            export function inc() { for (let i = 0; i < 1; i++) { n++; } }
            export function add(x) { n += x; }
            export function append(x) { s += x; }
            """),
        ("main", """
            import { n, s, inc, add, append } from 'lib';
            const seen = [n]; inc(); seen.push(n); add(4); seen.push(n);
            append('b'); seen.push(s); append('c'); seen.push(s);
            export const result = seen.join();
            """));

    [Test]
    public void AStringThatWasReadDoesNotGrowWithTheBinding() => ShouldExport("603,604,605,606",
        // Long enough to be extended in place, see JsString.MinDeferredConcatenationLength. Each reader gets a string that
        // nobody has read since it was extended: one read is enough to keep a string from being extended again.
        ("lib", """
            export let s = 'x'.repeat(600);
            for (let i = 0; i < 3; i++) { s += 'a'; }
            export function append() { s += 'b'; }
            export function readAndAppend() { const held = s; append(); return held; }
            """),
        ("main", """
            import * as ns from 'lib'; import { s, append, readAndAppend } from 'lib';
            const direct = s; append();
            const viaNamespace = ns.s; append();
            const own = readAndAppend();
            export const result = [direct, viaNamespace, own, s].map(x => x.length).join();
            """));

    [Test]
    public void ACycleReadsFunctionsEarlyAndLexicalNamesOnlyAfterTheirDeclaration() => ShouldExport(
        "hoisted,undefined,ReferenceError,ReferenceError,ReferenceError|1,2",
        ("main", """
            import { early, late } from 'other';
            export function f() { return 'hoisted'; }
            export var v = 1; export let l = 2; export class C {}
            export const result = early + '|' + late();
            """),
        ("other", """
            import * as ns from 'main'; import { f, v, l, C } from 'main';
            const attempt = read => { try { return String(read()); } catch (e) { return e.name; } };
            export const early = [f(), attempt(() => v), attempt(() => l), attempt(() => C), attempt(() => ns.l)].join();
            export const late = () => v + ',' + l;
            """));

    [Test]
    public void TheNamespaceObjectListsAndReadsTheExports() => ShouldExport("C,default,f,l,renamed|1|number|TypeError",
        ("lib", "var v = 1; export { v as renamed }; export let l = 2; export function f() {} export class C {} export default 3;"),
        ("main", """
            import * as ns from 'lib';
            let error; try { ns.l = 5; } catch (e) { error = e.name; }
            export const result = [Object.keys(ns).join(), ns.renamed, typeof ns.default, error].join('|');
            """));

    [TestCase("export default 1 + 1;", "2,default")]
    [TestCase("export default function () { return 1; }", "function,default")]
    [TestCase("export default function named() { return 1; } named = 3;", "3,default")]
    [TestCase("export default class {}", "function,default")]
    [TestCase("export default class Named {}", "function,default")]
    [TestCase("let x = 1; export default x; x = 2;", "1,default")]
    [TestCase("let x = 1; export { x as default }; x = 2;", "2,default")]
    public void EveryFormOfDefaultExport(string source, string expected) => ShouldExport(expected,
        ("lib", source),
        ("main", """
            import value, * as ns from 'lib';
            export const result = (typeof value === 'function' ? 'function' : value) + ',' + Object.keys(ns).join();
            """));

    [Test]
    public void AReExportFollowsTheOriginalBinding() => ShouldExport("1,2,2",
        ("lib", "export let x = 1; export const next = () => { x++; };"),
        ("between", "let own = 0; export { x as y } from 'lib'; export * from 'lib';"),
        ("main", """
            import { x, y, next } from 'between';
            const before = y; next();
            export const result = [before, x, y].join();
            """));

    [Test]
    public void ALoopAroundTopLevelAwaitKeepsItsBindings() => ShouldExport("10,aaaaa",
        ("main", """
            let sum = 0, text = '';
            for (let i = 0; i < 5; i++) { sum += await i; text += 'a'; }
            export const result = sum + ',' + text;
            """));

    [Test]
    public void AnImportAndAConstantCannotBeAssigned() => ShouldExport("TypeError,TypeError,1,1",
        ("lib", "export let x = 1;"),
        ("main", """
            import { x } from 'lib';
            const c = 1;
            const attempt = write => { try { write(); return 'none'; } catch (e) { return e.name; } };
            export const result = [attempt(() => { x = 2; }), attempt(() => { c += 1; }), x, c].join();
            """));

    [Test]
    public void ANamespaceReadsTheCurrentValueEveryTime() => ShouldExport("0,0,0,own,5,3|1,1,1,own,5,3|2,2,2,own,5,3|undefined",
        ("lib", "export let n = 0; export const inc = () => { n++; }; export default 5;"),
        ("between", "import { n } from 'lib'; export { n as renamed }; export * from 'lib'; export * as inner from 'lib'; export const own = 'own';"),
        ("late", "export let z = 3;"),
        ("main", """
            import * as ns from 'between'; import * as lib from 'lib'; import * as late from 'late';
            const rounds = [];
            for (let i = 0; i < 3; i++) {
                rounds.push([ns.n, ns.renamed, ns.inner.n, ns.own, ns.inner.default, late.z].join());
                lib.inc();
            }
            export const result = rounds.join('|') + '|' + ns.missing;
            """));

    [Test]
    public void ANamespaceThrowsUntilTheBindingIsInitialized() => ShouldExport("ReferenceError,ReferenceError|2,2",
        ("main", "import { early, late } from 'other'; export let l = 2; export const result = early + '|' + late() + ',' + late();"),
        ("other", """
            import * as ns from 'main';
            const attempt = () => { try { return ns.l; } catch (e) { return e.name; } };
            export const early = attempt() + ',' + attempt();
            export const late = () => ns.l;
            """));

    [Test]
    public void ANamespaceReadsTheNewBindingsOfAModuleThatStartsOver()
    {
        foreach (var pad in _pads)
        {
            var engine = Load(pad, ("main", """
                import * as self from 'main';
                export let n = globalThis.round;
                globalThis.read = () => self.n;
                if (globalThis.round === 1) { await new Promise(() => {}); }
                """));
            var snapshot = engine.Advanced.CaptureGlobalSnapshot();

            engine.SetValue("round", 1);
            engine.Modules.StartImport("main");
            engine.Tasks.ProcessTasks();
            engine.Evaluate("read()").AsNumber().Should().Be(1);

            engine.Advanced.RestoreGlobalSnapshot(snapshot);
            engine.SetValue("round", 2);
            engine.Modules.Import("main").Get("n").AsNumber().Should().Be(2);
            engine.Evaluate("read()").AsNumber().Should().Be(2);
        }
    }

    [Test]
    public void AReadBeforeTheDeclarationThrows()
    {
        foreach (var pad in _pads)
        {
            var engine = Load(pad, ("main", "x; let x = 1;"));
            engine.Invoking(static e => e.Modules.Import("main")).Should().Throw<JavaScriptException>()
                .Which.Error.Get("name").ToString().Should().Be("ReferenceError");
        }
    }

    [Test]
    public void AFunctionThatRunsManyTimesSeesTheBindingsOfItsModule() => ShouldExport("300,300",
        ("lib", """
            let n = 0; const step = 1;
            function bump() { n += step; return n; }
            export let last = 0;
            for (let i = 0; i < 300; i++) { last = bump(); }
            export { n };
            """),
        ("main", "import { n, last } from 'lib'; export const result = n + ',' + last;"));
}
