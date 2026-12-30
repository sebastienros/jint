// Reads a Jint diagnostic API declared outside the compatibility contract; see Jint/JintDiagnosticIds.cs.
#pragma warning disable JINT0001

using System.Collections.Generic;
using Jint.Native;
using Jint.Native.Object;
using Jint.Runtime;

namespace Jint.Tests.Runtime;

/// <summary>
/// <see cref="Engine.DiagnosticOperations.GetObjectRepresentation"/> is a diagnostic, so its whole value is
/// that it cannot disagree with reality. These tests cross-check every answer it gives against the internal
/// state it claims to describe; the behavior a host can actually observe is covered in
/// Jint.Tests.PublicInterface/ObjectRepresentationTests.cs.
/// </summary>
public class ObjectRepresentationTests
{
    private static readonly JsObjectLayout Layout = new("id", "name", "active");

    private static JsObject CreateSample(Engine engine) => JsObject.Create(
        engine,
        Layout,
        [JsNumber.Create(1), JsString.Create("sample"), JsBoolean.True]);

    [Test]
    public void ShapedAndDeoptedObjectsAgreeWithTheShapeFlag()
    {
        var engine = new Engine();
        var obj = CreateSample(engine);
        engine.SetValue("o", obj);

        (obj._type & InternalTypes.ShapeMode).Should().NotBe(InternalTypes.Empty);
        engine.Diagnostics.GetObjectRepresentation(obj).Should().Be(ObjectRepresentation.HiddenClass);

        engine.Execute("o.extra = 1;");

        (obj._type & InternalTypes.ShapeMode).Should().Be(InternalTypes.Empty);
        obj._properties.Should().NotBeNull();
        engine.Diagnostics.GetObjectRepresentation(obj).Should().Be(ObjectRepresentation.Dictionary);
    }

    [Test]
    public void BuiltinsAgreeWithTheBuiltinShapeFlag()
    {
        var engine = new Engine();
        engine.Execute("Math.abs(1);");

        var math = engine.Evaluate("Math").AsObject();
        (math._type & InternalTypes.BuiltinShapeMode).Should().NotBe(InternalTypes.Empty);
        engine.Diagnostics.GetObjectRepresentation(math).Should().Be(ObjectRepresentation.SharedBuiltinLayout);
    }

    [Test]
    public void EachFallbackTriggerAgreesWithTheShapeFlag()
    {
        var engine = new Engine();

        // integer-index-like key
        var indexLike = JsObject.CreateFromEntries(engine,
        [
            new KeyValuePair<string, JsValue>("a", JsNumber.Create(1)),
            new KeyValuePair<string, JsValue>("0", JsNumber.Create(2))
        ]);
        (indexLike._type & InternalTypes.ShapeMode).Should().Be(InternalTypes.Empty);
        engine.Diagnostics.GetObjectRepresentation(indexLike).Should().Be(ObjectRepresentation.Dictionary);

        // more properties than a hidden class can describe
        var entries = new KeyValuePair<string, JsValue>[Shape.MaxShapeProperties + 1];
        for (var i = 0; i < entries.Length; i++)
        {
            entries[i] = new KeyValuePair<string, JsValue>("k" + i, JsNumber.Create(i));
        }

        var tooWide = JsObject.CreateFromEntries(engine, entries);
        (tooWide._type & InternalTypes.ShapeMode).Should().Be(InternalTypes.Empty);
        engine.Diagnostics.GetObjectRepresentation(tooWide).Should().Be(ObjectRepresentation.Dictionary);
    }

    [Test]
    public void TheFanoutGuardIsReportedExactlyWhereItTrips()
    {
        // Only the first MaxFanout distinct first-keys can branch off the empty root shape; the very next
        // object is refused and finishes as a dictionary. The diagnostic must flip at exactly that boundary.
        var engine = new Engine();

        JsObject Build(int i) => JsObject.CreateFromEntries(engine,
        [
            new KeyValuePair<string, JsValue>("k" + i, JsNumber.Create(i)),
            new KeyValuePair<string, JsValue>("shared", JsNumber.Create(i))
        ]);

        var shaped = 0;
        for (var i = 0; i < Shape.MaxFanout * 2; i++)
        {
            var representation = engine.Diagnostics.GetObjectRepresentation(Build(i));
            var expected = i < Shape.MaxFanout
                ? ObjectRepresentation.HiddenClass
                : ObjectRepresentation.Dictionary;

            representation.Should().Be(expected, "object {0} of an ever-widening fan-out", i);
            if (representation == ObjectRepresentation.HiddenClass)
            {
                shaped++;
            }
        }

        shaped.Should().Be(Shape.MaxFanout);
    }

    [Test]
    public void AFullFanoutStillReachesTheLayoutsThatExist()
    {
        // The guard is there to stop the tree from growing. An object that takes transitions which exist adds
        // nothing to it, so a program with many layouts keeps the ones it had first.
        var engine = new Engine();

        JsObject Build(string first, string second) => JsObject.CreateFromEntries(engine,
        [
            new KeyValuePair<string, JsValue>(first, JsNumber.Create(1)),
            new KeyValuePair<string, JsValue>(second, JsNumber.Create(1))
        ]);

        var original = Build("k0", "shared");
        for (var i = 1; i < Shape.MaxFanout * 2; i++)
        {
            Build("k" + i, "shared");
        }

        var again = Build("k0", "shared");
        again.ShapeOfOrNull.Should().NotBeNull().And.BeSameAs(original.ShapeOfOrNull);

        // Below a transition that exists the tree still grows, as far as that shape has room for it.
        Build("k0", "other").ShapeOfOrNull.Should().NotBeNull();
        Build("unseen", "shared").ShapeOfOrNull.Should().BeNull();
    }

    private static Shape ShapeOf(JsValue value) => ((JsObject) value).ShapeOfOrNull;

    [TestCase("names => Object.fromEntries(names.map(n => [n, 1]))", 1000, 25000, TestName = "fromEntries, many names")]
    [TestCase("names => JSON.parse('{' + names.map(n => '\"' + n + '\":1').join() + '}')", 1000, 25000, TestName = "JSON.parse, many names")]
    [TestCase("names => Object.fromEntries(names.map(n => [n, 1]))", 100, 3000, TestName = "fromEntries, few names")]
    [TestCase("names => { var source = {}; for (var n of names) source[n] = 1; return { ...source }; }", 100, 3000, TestName = "spread, few names")]
    [TestCase("names => { var source = {}; for (var n of names) source[n] = 1; return Object.assign({}, source); }", 100, 3000, TestName = "assign, few names")]
    public void VaryingNamesDoNotGrowTheTreeWithoutEnd(string build, int pool, int objects)
    {
        // Every shape has room for 64 children of its own, so each object that gets past the root would add most
        // of its shapes to the tree of Object.prototype. JSON.parse has a budget, but a new one for each call.
        var engine = new Engine();
        engine.Execute($$"""
            var build = {{build}};
            var seed = 1;
            function names() {
                var chosen = [];
                for (var i = 0; i < 20; i++) {
                    seed = seed * 48271 % 2147483647;
                    chosen.push('n' + seed % {{pool}});
                }
                return chosen;
            }
            function known() { return build(['first', 'second', 'third']); }
            function Point(x) { this.x = x; this.y = x; }
            """);

        var known = ShapeOf(engine.Evaluate("known()"));
        known.Should().NotBeNull();

        var seen = new HashSet<Shape>();
        for (var i = 0; i < objects; i++)
        {
            for (var shape = ShapeOf(engine.Evaluate("build(names())")); shape is not null; shape = shape.Parent)
            {
                seen.Add(shape);
            }
        }

        // The number is the limit itself, and one more for the root.
        seen.Count.Should().BeGreaterThan(8000).And.BeLessThanOrEqualTo(16384 + 1);

        // A full tree keeps the layouts it has, still takes a literal, whose shapes have a budget of their own, and
        // takes nothing from the tree of another prototype.
        ShapeOf(engine.Evaluate("known()")).Should().BeSameAs(known);
        ShapeOf(engine.Evaluate("({ literal: 1, only: 2 })")).Should().NotBeNull();
        ShapeOf(engine.Evaluate("var p; for (var i = 0; i < 50; i++) { p = new Point(i); } p")).Should().NotBeNull();
    }

    [Test]
    public void ManyWideTablesOfAHostAllGetAShape()
    {
        // 400 tables of 40 columns need nearly the whole budget of a host. The tree has to take all of it.
        var engine = new Engine();
        for (var table = 0; table < 400; table++)
        {
            var row = new KeyValuePair<string, JsValue>[40];
            row[0] = new KeyValuePair<string, JsValue>("schema" + table / 20, JsNumber.Create(1));
            for (var column = 1; column < row.Length; column++)
            {
                row[column] = new KeyValuePair<string, JsValue>("t" + table + "_" + column, JsNumber.Create(column));
            }

            ShapeOf(JsObject.CreateFromEntries(engine, row)).Should().NotBeNull("table {0} is within the budget", table);
        }
    }

    [Test]
    public void TheShapesOfLiteralsCountForTheTree()
    {
        var engine = new Engine();
        engine.Execute("function build(name) { return Object.fromEntries([[name, 1]]); }");
        ShapeOf(engine.Evaluate("build('before')")).Should().NotBeNull();

        var names = new string[16384];
        for (var i = 0; i < names.Length; i++)
        {
            names[i] = "k" + i + ": 0";
        }

        ShapeOf(engine.Evaluate("({ " + string.Join(", ", names) + " })")).Should().NotBeNull();

        ShapeOf(engine.Evaluate("build('after')")).Should().BeNull();
        ShapeOf(engine.Evaluate("build('before')")).Should().NotBeNull();
    }

    [Test]
    public void EverNewLiteralsGrowTheTreeOnlyToTheirBudget()
    {
        // A host that turns records into source text, in one engine.
        var engine = new Engine();
        engine.Execute("function early(id) { return { id, name: id }; }");
        var early = ShapeOf(engine.Evaluate("early(1)"));

        for (var i = 0; i < 20_000; i++)
        {
            engine.Evaluate($"({{ n{i}: {i} }})");
        }

        engine.GetEmptyShape(engine.Intrinsics.Object.PrototypeObject).TreeSize.Should().Be(16384);

        // What had a shape keeps it, also at another place in the program.
        ShapeOf(engine.Evaluate("early(2)")).Should().NotBeNull().And.BeSameAs(early);
        ShapeOf(engine.Evaluate("({ id: 3, name: 4 })")).Should().BeSameAs(early);

        // Literals with functions and layouts of the host have budgets of their own.
        ShapeOf(engine.Evaluate("function factory(id) { return { id, read: () => id }; } factory(1); factory(2)")).Should().NotBeNull();
        ShapeOf(CreateSample(engine)).Should().NotBeNull();
    }

    [Test]
    public void ALiteralThatGetsNoShapeBuildsTheSameObjects()
    {
        const string Script = """
            var log = [];
            function late(id) { return { zeta: log.push('zeta'), id, inner: { deep: id }, alpha: log.push('alpha'), 'two words': null }; }
            function describe(o) {
                return Reflect.ownKeys(o).map(k => k + JSON.stringify(Object.getOwnPropertyDescriptor(o, k))).join() + JSON.stringify(o) + log;
            }
            var first = late(1), second = late(2);
            second.added = 1;
            delete first.id;
            first.id = 5;
            describe(first) + describe(second) + describe({ ...second, id: 9 }) + describe(late(3));
            """;

        var fresh = new Engine();
        var expected = fresh.Evaluate(Script).AsString();
        ShapeOf(fresh.Evaluate("late(4)")).Should().NotBeNull();

        // One literal may have more names than the budget allows for; only the next new layout is refused.
        var engine = new Engine();
        var names = new string[16384 + 100];
        for (var i = 0; i < names.Length; i++)
        {
            names[i] = "k" + i + ": 0";
        }

        ShapeOf(engine.Evaluate("({ " + string.Join(", ", names) + " })")).Should().NotBeNull();

        engine.Evaluate(Script).AsString().Should().Be(expected);
        ShapeOf(engine.Evaluate("late(4)")).Should().BeNull();
        ShapeOf(engine.Evaluate("late(4).inner")).Should().BeNull();
    }

    [Test]
    public void TheHostLayoutBudgetIsReportedExactlyWhereItRunsOut()
    {
        var engine = new Engine();

        const int Width = 64; // the widest layout a hidden class can describe: fewest iterations to spend the budget
        var values = new JsValue[Width];
        for (var i = 0; i < Width; i++)
        {
            values[i] = JsNumber.Create(i);
        }

        JsObjectLayout WideLayout(string prefix)
        {
            var names = new string[Width];
            for (var i = 0; i < Width; i++)
            {
                names[i] = prefix + i;
            }

            return new JsObjectLayout(names);
        }

        var layouts = new List<JsObjectLayout>();
        for (var iteration = 0; iteration < Engine.HostShapeTransitionBudget / Width; iteration++)
        {
            var layout = WideLayout("L" + iteration + "_");
            layouts.Add(layout);
            engine.Diagnostics.GetObjectRepresentation(JsObject.Create(engine, layout, values))
                .Should().Be(ObjectRepresentation.HiddenClass);
        }

        // Budget spent: a layout the engine has not seen before can no longer be interned.
        engine.Diagnostics.GetObjectRepresentation(JsObject.Create(engine, WideLayout("overflow_"), values))
            .Should().Be(ObjectRepresentation.Dictionary);

        // An already-resolved layout still hits its memo, which never consults the budget.
        engine.Diagnostics.GetObjectRepresentation(JsObject.Create(engine, layouts[0], values))
            .Should().Be(ObjectRepresentation.HiddenClass);
    }
}
