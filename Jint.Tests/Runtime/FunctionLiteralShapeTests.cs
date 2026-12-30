#nullable enable

using System.Collections.Generic;
using Jint.Native;
using Jint.Native.Object;
using Jint.Runtime;

namespace Jint.Tests.Runtime;

/// <summary>
/// An object literal with functions or methods builds a dictionary the first time and a shape from the second
/// time on. Script must not be able to tell the two apart, so most tests here compare the first object of a
/// literal with a later one.
/// </summary>
public class FunctionLiteralShapeTests
{
    private const string Members = "id, value: id * 2, read: function () { return this.value; }, write(v) { this.value = v; return this; }";

    private static bool IsShaped(JsValue value) => ((JsObject) value).ShapeOfOrNull is not null;

    private static List<JsValue> Build(Engine engine, string literal, int count = 3)
    {
        engine.Execute($"function create(id) {{ return ({{ {literal} }}); }}");
        var result = new List<JsValue>();
        for (var i = 0; i < count; i++)
        {
            result.Add(engine.Evaluate("create(7)"));
        }

        return result;
    }

    [Test]
    public void ALiteralWithFunctionsIsShapedFromItsSecondEvaluation()
    {
        var engine = new Engine();
        var objects = Build(engine, Members);

        IsShaped(objects[0]).Should().BeFalse();
        IsShaped(objects[1]).Should().BeTrue();
        ((JsObject) objects[2]).ShapeOfOrNull.Should().BeSameAs(((JsObject) objects[1]).ShapeOfOrNull);
    }

    [Test]
    public void ALiteralThatIsEvaluatedOnceCreatesNoShape()
    {
        var engine = new Engine();
        var root = engine.GetEmptyShape(engine.Intrinsics.Object.PrototypeObject);
        for (var i = 0; i < 100; i++)
        {
            IsShaped(engine.Evaluate($"({{ name{i}() {{ }} }})")).Should().BeFalse();
        }

        root.TreeSize.Should().Be(0);
    }

    [TestCase("a: 1, f() { }, get x() { return 1; }", TestName = "accessor")]
    [TestCase("a: 1, f() { }, ['x']: 1", TestName = "computed key")]
    [TestCase("a: 1, ['f']() { }", TestName = "computed method")]
    [TestCase("a: 1, f() { }, __proto__: { b: 2 }", TestName = "prototype")]
    [TestCase("a: 1, f() { }, a: 2", TestName = "same name twice")]
    [TestCase("f: 1, f() { return 2; }", TestName = "data and method of one name")]
    [TestCase("a: 1, f() { }, 0: 1", TestName = "index")]
    [TestCase("a: 1, 1() { }", TestName = "method with an index")]
    public void ALiteralThatAShapeCannotDescribeKeepsTheDictionary(string literal)
    {
        var engine = new Engine();
        foreach (var value in Build(engine, literal))
        {
            IsShaped(value).Should().BeFalse();
        }
    }

    [Test]
    public void ALiteralWithMoreNamesThanAShapeMayHaveKeepsTheDictionary()
    {
        static string Methods(int count)
        {
            var names = new string[count];
            for (var i = 0; i < count; i++)
            {
                names[i] = $"m{i}() {{ return {i}; }}";
            }

            return string.Join(", ", names);
        }

        IsShaped(Build(new Engine(), Methods(Shape.MaxShapeProperties))[2]).Should().BeTrue();

        var engine = new Engine();
        var wide = Build(engine, Methods(Shape.MaxShapeProperties + 1))[2];
        IsShaped(wide).Should().BeFalse();
        engine.Evaluate("create(1).m64()").AsNumber().Should().Be(64);
    }

    [Test]
    public void ASpentBudgetGivesANewLayoutADictionaryAndAnExistingOneItsShape()
    {
        var engine = new Engine();
        engine.Execute("function early(id) { return { id, read() { return this.id; } }; } early(1); early(2);");

        // The early layout has paid for two shapes, so the round that spends the budget exceeds it a little.
        var last = JsValue.Undefined;
        const int Width = 64;
        const int Spent = 16 * 1024 / Width;
        for (var round = 0; round < Spent + 3; round++)
        {
            var names = new string[Width];
            for (var i = 0; i < Width; i++)
            {
                names[i] = $"r{round}_{i}: " + (i == 0 ? "() => 5" : "0");
            }

            last = Build(engine, string.Join(", ", names))[2];
            IsShaped(last).Should().Be(round < Spent, "of round {0}", round);
        }

        engine.Evaluate($"create(1).r{Spent + 2}_0()").AsNumber().Should().Be(5);
        engine.GetEmptyShape(engine.Intrinsics.Object.PrototypeObject).TreeSize.Should().Be(16 * 1024 + 2);

        // What had a shape keeps it, also at another place in the program, and the host still has its own budget.
        IsShaped(engine.Evaluate("early(3)")).Should().BeTrue();
        IsShaped(Build(engine, "id, read: () => id")[2]).Should().BeTrue();
        IsShaped(Build(engine, "read: () => id, id")[2]).Should().BeFalse();
        IsShaped(JsObject.Create(engine, new JsObjectLayout("host", "row"), [JsNumber.Create(1), JsNumber.Create(2)])).Should().BeTrue();
    }

    [Test]
    public void AFullTreeStillTakesAFactory()
    {
        var engine = new Engine();
        var names = new string[16 * 1024];
        for (var i = 0; i < names.Length; i++)
        {
            names[i] = "k" + i + ": 0";
        }

        engine.Execute("({ " + string.Join(", ", names) + " })");
        IsShaped(engine.Evaluate("Object.fromEntries([['data', 1]])")).Should().BeFalse();
        IsShaped(Build(engine, Members)[2]).Should().BeTrue();
    }

    [TestCase("read() { return 1; }", TestName = "factories")]
    [TestCase("read: 1", TestName = "plain literals")]
    public void ManyLiteralsLeaveRoomForOtherObjects(string member)
    {
        var engine = new Engine();
        for (var i = 0; i < 70; i++)
        {
            IsShaped(Build(engine, $"first{i}: 1, {member}")[2]).Should().BeTrue();
        }

        IsShaped(engine.Evaluate("""JSON.parse('{"parsed":1,"row":2}')""")).Should().BeTrue();
        IsShaped(engine.Evaluate("Object.fromEntries([['entry', 1], ['row', 2]])")).Should().BeTrue();
        IsShaped(JsObject.CreateFromEntries(engine, [new KeyValuePair<string, JsValue>("host", JsNumber.Create(1))])).Should().BeTrue();
    }

    private const string Describe = """
        function describe(o) {
            var parts = [];
            for (var k of Reflect.ownKeys(o)) {
                var d = Object.getOwnPropertyDescriptor(o, k);
                var v = d.value;
                parts.push(String(k) + ':' + [d.writable, d.enumerable, d.configurable, !!d.get, !!d.set].join()
                    + ':' + (typeof v === 'function'
                        ? [v.name, v.length, Reflect.ownKeys(v).join('/'), Object.getPrototypeOf(v)[Symbol.toStringTag], v.toString()].join('|')
                        : String(v)));
            }
            for (var n in o) { parts.push(n); }
            return parts.join('\n') + '\n' + JSON.stringify(o) + Object.isFrozen(o) + Object.isExtensible(o);
        }
        """;

    [TestCase(Members)]
    [TestCase("a: () => 1, b: function () { }, c: function named() { }, d: async () => 1, e: async function () { }, f: function* () { }")]
    [TestCase("a() { }, async b(x) { }, *c(x, y) { }, async *d() { }, 'e e'(z = 1) { }, get(q) { }, set() { }, async() { }")]
    [TestCase("a: class { }, b: class Named { }, c: class { static name = 'own'; }, d: class { static name() { } }, e: class { static { this.seen = this.name; } }")]
    [TestCase("a: (function () { }), b: (0, function () { }), c: id && function () { }, d: 1")]
    [TestCase("constructor() { }, toString() { return 'x'; }, valueOf: () => 3, then: 1")]
    [TestCase("a: { f() { } }, b: [function () { }], c: id > 0 ? 1 : 2, d() { }, e() { }, f() { }")]
    public void ALaterObjectDescribesItselfAsTheFirst(string literal)
    {
        var engine = new Engine();
        engine.Execute(Describe);
        var objects = Build(engine, literal);
        IsShaped(objects[0]).Should().BeFalse();
        IsShaped(objects[2]).Should().BeTrue();

        var expected = engine.Invoke("describe", objects[0]).AsString();
        engine.Invoke("describe", objects[2]).AsString().Should().Be(expected);
    }

    [TestCase("o => { Object.defineProperty(o, 'read', { get() { return 9; } }); return o.read; }")]
    [TestCase("o => { Object.defineProperty(o, 'value', { get() { return 9; }, set(v) { this.id = v; } }); o.write(4); return o.id + o.read(); }")]
    [TestCase("o => { Object.defineProperty(o, 'write', { enumerable: false }); return Object.keys(o).join(); }")]
    [TestCase("o => { Object.freeze(o); try { (function () { 'use strict'; o.write = 1; })(); } catch (e) { return e.name; } }")]
    [TestCase("o => { Object.seal(o); return (delete o.read) + ',' + o.write(3).read(); }")]
    [TestCase("o => { Object.preventExtensions(o); o.extra = 1; return o.extra; }")]
    [TestCase("o => { delete o.read; return typeof o.read; }")]
    [TestCase("o => { delete o.id; o.id = 5; return Object.keys(o).join(); }")]
    [TestCase("o => { o.extra = function () { return this.id; }; return o.extra(); }")]
    [TestCase("o => { o[0] = 1; return Object.keys(o).join(); }")]
    [TestCase("o => { o[Symbol.iterator] = function* () { yield this.id; }; return [...o].join(); }")]
    [TestCase("o => { o.write = o.read; return o.write(); }")]
    [TestCase("o => { var c = { ...o, id: 1 }; return Object.keys(c).join() + c.write(8).read() + o.read() + (c.read === o.read); }")]
    [TestCase("o => { var c = Object.assign({}, o); return Object.keys(c).join() + c.write(8).read(); }")]
    [TestCase("o => { var c = Object.create(o); c.write(6); return c.read() + ',' + o.read() + Object.keys(c).join(); }")]
    [TestCase("o => { Object.setPrototypeOf(o, { inherited() { return this.read(); } }); return o.inherited(); }")]
    [TestCase("o => { var { read, ...rest } = o; return Object.keys(rest).join() + typeof read; }")]
    public void ALaterObjectChangesAsTheFirst(string change)
    {
        var engine = new Engine();
        engine.Execute(Describe);
        var objects = Build(engine, Members);
        IsShaped(objects[2]).Should().BeTrue();

        engine.SetValue("change", engine.Evaluate($"({change})"));
        var expected = engine.Invoke("change", objects[0]).ToString() + engine.Invoke("describe", objects[0]);
        var actual = engine.Invoke("change", objects[2]).ToString() + engine.Invoke("describe", objects[2]);
        actual.Should().Be(expected);
    }

    [Test]
    public void AMethodKeepsItsOwnObjectAsHomeObject()
    {
        var engine = new Engine();
        var result = engine.Evaluate("""
            var base = { who() { return 'base ' + this.id; } };
            function create(id) {
                return { id, who() { return 'own, ' + super.who(); }, later: () => id, async wait() { return super.who(); } };
            }
            var all = [create(1), create(2), create(3)];
            Object.setPrototypeOf(all[1], base);
            Object.setPrototypeOf(all[2], base);
            var missing;
            try { all[0].who(); } catch (e) { missing = e.name; }
            [missing, all[1].who(), all[2].who(), all[1].who.call({ id: 9 }), all[2].later()].join('; ');
            """);

        result.AsString().Should().Be("TypeError; own, base 2; own, base 3; own, base 9; 3");
    }

    [Test]
    public void TheValuesRunInOrderAndAFactoryMayCallItself()
    {
        var engine = new Engine();
        var result = engine.Evaluate("""
            var log = [];
            function create(n) {
                return { a: log.push('a' + n), child: n > 0 ? create(n - 1) : null, depth() { return this.child ? 1 + this.child.depth() : 0; }, b: log.push('b' + n) };
            }
            var o = create(3);
            o.depth() + ' ' + log.join();
            """);

        result.AsString().Should().Be("3 a3,a2,a1,a0,b0,b1,b2,b3");
        IsShaped(engine.Evaluate("o.child")).Should().BeTrue();
    }

    [Test]
    public void AValueThatThrowsLeavesTheNextObjectWhole()
    {
        var engine = new Engine();
        engine.Evaluate("""
            function create(fail) {
                return { a() { return 1; }, b: (() => { if (fail) throw new Error('stop'); return 2; })(), c: () => 3 };
            }
            var seen = [];
            for (var i = 0; i < 6; i++) {
                try { var o = create(i % 2 === 1); seen.push(o.a() + o.b + o.c()); } catch (e) { seen.push(e.message); }
            }
            seen.join();
            """).AsString().Should().Be("6,stop,6,stop,6,stop");
    }

    [Test]
    public void AValueThatSuspendsKeepsTheDictionaryAndItsProgress()
    {
        var engine = new Engine();
        engine.Evaluate("""
            var log = [];
            function* create(n) {
                return { a: log.push('a'), f() { return this.b; }, b: yield n, g: function () { return this.a; } };
            }
            for (var i = 0; i < 3; i++) {
                var it = create(i);
                it.next();
                var o = it.next('v' + i).value;
                log.push(o.f(), o.g(), o.g.name);
            }
            log.join();
            """).AsString().Should().Be("a,v0,1,g,a,v1,5,g,a,v2,9,g");
        IsShaped(engine.GetValue("o")).Should().BeFalse();
    }

    [Test]
    public void ALiteralInAGeneratorIsShapedWhenNothingInItSuspends()
    {
        var engine = new Engine();
        engine.Evaluate("""
            function* create() {
                for (var i = 0; i < 3; i++) { yield { i, read() { return this.i; }, *all() { yield this.i; } }; }
            }
            var list = [...create()];
            list.map(o => o.read() + [...o.all()].join()).join();
            """).AsString().Should().Be("00,11,22");
        IsShaped(engine.Evaluate("list[2]")).Should().BeTrue();
    }

    [Test]
    public void AModuleObjectSurvivesTheRedefinitionThatBundlersDo()
    {
        // What a bundler makes per module. A shape for this literal once lost the other members when `exports`
        // became a getter.
        var engine = new Engine();
        engine.Evaluate("""
            function create(path) {
                return { path, exports: {}, require: function (p, base) { return p + (base === undefined ? path : base); } };
            }
            var out = [];
            for (var i = 0; i < 3; i++) {
                var m = create('p' + i);
                Object.defineProperty(m, 'exports', { enumerable: true, configurable: true, get: function () { return 'lazy'; } });
                out.push(Object.keys(m).join('/') + m.path + m.exports + m.require('x'));
            }
            out.join();
            """).AsString().Should().Be("path/exports/requirep0lazyxp0,path/exports/requirep1lazyxp1,path/exports/requirep2lazyxp2");
    }

    [Test]
    public void APreparedScriptShapesInEachEngineByItself()
    {
        var script = Engine.PrepareScript("function create(id) { return { id, read() { return this.id; } }; } create(1); create(2);");
        var first = new Engine();
        var second = new Engine();
        var one = (JsObject) first.Evaluate(script);
        var two = (JsObject) second.Evaluate(script);

        one.ShapeOfOrNull.Should().NotBeNull();
        two.ShapeOfOrNull.Should().NotBeNull();
        two.ShapeOfOrNull.Should().NotBeSameAs(one.ShapeOfOrNull);
        ((JsObject) one).Engine.Should().BeSameAs(first);
        second.Evaluate("create(4).read()").AsNumber().Should().Be(4);
    }
}
