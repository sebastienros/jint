#nullable enable

using Jint.Native;
using Jint.Runtime;

namespace Jint.Tests.Runtime;

/// <summary>
/// An object that starts as <c>{}</c> gets a shape with its first property when a write with a fixed name adds it, from the
/// second time that the write runs (<c>JintMemberExpression.TryAddFirstProperty</c>). So the first object of a loop is a
/// dictionary and the later ones have a shape, and script must not be able to tell them apart.
/// https://tc39.es/ecma262/#sec-ordinarysetwithowndescriptor
/// </summary>
public class GrowingObjectShapeTests
{
    private static JsObject[] Build(string body, int count = 4)
    {
        var array = new Engine().Evaluate($"var key = 'k', all = []; for (var i = 0; i < {count}; i++) {{ {body} all.push(o); }} all;").AsArray();
        return array.Select(x => (JsObject) x).ToArray();
    }

    private static bool HasShape(JsObject o) => (o._type & InternalTypes.ShapeMode) != InternalTypes.Empty;

    [TestCase("var o = {}; o.a = 1; o.b = 2;")]
    [TestCase("var o = new Object(); o.a = 1; o.b = 2;")]
    public void FixedNamesShareAShapeFromTheSecondObject(string body)
    {
        var objects = Build(body);

        objects.Select(HasShape).Should().Equal(false, true, true, true);
        objects[1].ShapeOf.Should().BeSameAs(objects[3].ShapeOf);
    }

    [TestCase("var o = {}; o[key] = 1;")]
    [TestCase("var o = {}; o[key] = 1; o.a = 2;")]
    [TestCase("var o = {}; o[Symbol.iterator] = 1; o.a = 2;")]
    [TestCase("var o = {}; Object.defineProperty(o, 'x', { value: 1 }); o.a = 2;")]
    [TestCase("var o = Object.create(null); o.a = 1;")]
    [TestCase("var o = Object.create({}); o.a = 1;")]
    [TestCase("var o = Object.preventExtensions({}); o.a = 1;")]
    public void OtherObjectsKeepTheirProperties(string body)
        => Build(body).Select(HasShape).Should().AllBeEquivalentTo(false);

    [Test]
    public void AWriteThatRunsOnceCreatesNoShape()
    {
        var engine = new Engine();
        var o = (JsObject) engine.Evaluate("var o = {}; o.a = 1; o.b = 2; o.c = 3; o;");

        HasShape(o).Should().BeFalse();
        engine.GetEmptyShape(engine.Realm.Intrinsics.Object.PrototypeObject).TreeSize.Should().Be(0);
    }

    [TestCase("for (var i = 0; i < 70; i++) { var f = new Function('var o = {}; o.name' + i + ' = 1; return o;'); f(); f(); }", true)]
    [TestCase("function m(k) { var o = {}; o.__proto__ = null; o[k] = 1; return o; } for (var i = 0; i < 100; i++) m('k' + i);", false)]
    [TestCase("function m(k) { var o = {}; o.__proto__ = { p: 1 }; o[k] = 1; return o; } for (var i = 0; i < 100; i++) m('k' + i);", false)]
    public void TheWritesOfAProgramLeaveRoomForNamesFromData(string script, bool shaped)
    {
        var engine = new Engine();
        engine.Execute(script);

        var late = engine.Evaluate("[JSON.parse('{\"late\":1}'), { ...{ late2: 1 } }, Object.fromEntries([['late3', 1]])]").AsArray();

        late.Select(x => HasShape((JsObject) x)).Should().AllBeEquivalentTo(true);
        HasShape((JsObject) engine.Evaluate(shaped ? "f()" : "m('k5')")).Should().Be(shaped);
    }

    [Test]
    public void AComputedNameFollowsATransitionThatExistsAndCreatesNone()
    {
        var engine = new Engine();
        engine.Execute("""
            function fixed() { var o = {}; o.a = 1; o.b = 2; return o; }
            function computed(key) { var o = {}; o.a = 1; o[key] = 2; return o; }
            fixed(); fixed(); computed('b');
            """);
        var root = engine.GetEmptyShape(engine.Realm.Intrinsics.Object.PrototypeObject);
        var shapes = root.TreeSize;

        var known = (JsObject) engine.Evaluate("computed('b')");
        var unknown = (JsObject) engine.Evaluate("computed('c')");

        HasShape(known).Should().BeTrue();
        known.ShapeOf.Should().BeSameAs(((JsObject) engine.Evaluate("fixed()")).ShapeOf);
        HasShape(unknown).Should().BeFalse();
        root.TreeSize.Should().Be(shapes);
        engine.Evaluate("JSON.stringify([computed('b'), computed('c')])").AsString().Should().Be("""[{"a":1,"b":2},{"a":1,"c":2}]""");
    }

    [TestCase(64, true)]
    [TestCase(65, false)]
    [TestCase(1000, false)]
    public void AnObjectDoesNotFollowTheShapesOfAWideLiteralPastTheLimit(int names, bool shaped)
    {
        var engine = new Engine();
        var literal = string.Join(",", Enumerable.Range(0, names).Select(x => $"name{x}: 1"));
        engine.Execute($$"""
            var keys = Object.keys({ {{literal}} });
            function copy() { var o = {}; o.name0 = 1; for (var i = 1; i < keys.length; i++) o[keys[i]] = 1; return o; }
            copy();
            """);

        var result = (JsObject) engine.Evaluate("copy()");

        HasShape(result).Should().Be(shaped);
        result.GetOwnPropertyKeys().Count.Should().Be(names);
    }

    [Test]
    public void MapsThatStartWithAFixedNameLeaveTheTreeAlone()
    {
        var engine = new Engine();
        engine.Execute("""
            function count(i) { var o = {}; o.total = 0; o['w' + (i % 8)] = 1; for (var j = 0; j < 60; j++) o['d' + i + '_' + j] = 1; return o; }
            for (var i = 0; i < 300; i++) count(i);
            """);

        engine.GetEmptyShape(engine.Realm.Intrinsics.Object.PrototypeObject).TreeSize.Should().Be(1);
        HasShape((JsObject) engine.Evaluate("JSON.parse('{\"late\":1}')")).Should().BeTrue();
        engine.Evaluate("Object.keys(count(3)).length").AsNumber().Should().Be(62);
    }

    [Test]
    public void ASetterThatIsRemovedLeavesTheWritesRight()
    {
        var engine = new Engine();

        engine.Evaluate("""
            var seen = [];
            function make(v) { var o = {}; o.a = v; o.b = v; return JSON.stringify(o); }
            Object.defineProperty(Object.prototype, 'a', { set(v) { seen.push(v); }, configurable: true });
            for (var i = 0; i < 4; i++) make(i);
            delete Object.prototype.a;
            [seen.join(), make(4), make(5), make(6)].join('|');
            """).AsString().Should().Be("""0,1,2,3|{"a":4,"b":4}|{"a":5,"b":5}|{"a":6,"b":6}""");
    }

    [Test]
    public void AShapeComesFromTheTreeOfObjectPrototype()
    {
        var engine = new Engine();
        engine.Execute("""
            function set(o) { o.a = 1; return o; }
            function Other() { this.__proto__ = Object.prototype; }
            set({});
            for (var i = 0; i < 5; i++) set(new Other());
            """);

        var result = (JsObject) engine.Evaluate("set({})");

        HasShape(result).Should().BeTrue();
        result.ShapeOf.Parent.Should().BeSameAs(engine.GetEmptyShape(engine.Realm.Intrinsics.Object.PrototypeObject));
    }

    [Test]
    public void FirstNamesStopAtTheBudgetOfTheLiterals()
    {
        var engine = new Engine();
        var prototype = engine.Realm.Intrinsics.Object.PrototypeObject;
        engine.Execute("function make() { var o = {}; o.first = 1; return o; } make();");
        for (var i = 0; i < Engine.LiteralShapeBudget; i++)
        {
            engine.TryGetLiteralShape(prototype, ["n" + i], hasFunctions: false);
        }

        HasShape((JsObject) engine.Evaluate("make(); make();")).Should().BeFalse();
        engine.GetEmptyShape(prototype).TreeSize.Should().Be(Engine.LiteralShapeBudget);
    }

    [TestCase("o.a = 1; o.b = 2; o.a = 3;", "a,b|3,2")]
    [TestCase("o.b = 1; o[2] = 2; o.a = 3; o[1] = 4;", "1,2,b,a|4,2,1,3")]
    [TestCase("o.a = 1; o.b = 2; delete o.a; o.a = 3;", "b,a|2,3")]
    [TestCase("o.a = 1; delete o.a; o.b = 2;", "b|2")]
    [TestCase("o.a = 1; o.b = 2; Object.freeze(o); o.a = 3; o.c = 4;", "a,b|1,2")]
    [TestCase("o.a = 1; Object.seal(o); o.a = 3; o.c = 4;", "a|3")]
    [TestCase("o.a = 1; Object.preventExtensions(o); o.b = 2;", "a|1")]
    [TestCase("o.a = 1; Object.defineProperty(o, 'a', { get() { return 7; } }); o.a = 2; o.b = 3;", "a,b|7,3")]
    [TestCase("o.a = 1; Object.defineProperty(o, 'h', { value: 5, writable: false }); o.h = 6; o.b = o.h;", "a,b|1,5")]
    [TestCase("o.a = 1; o.__proto__ = { get b() { return 9; } }; o.b = 2; o.c = o.b;", "a,c|1,9")]
    [TestCase("o.__proto__ = { set a(v) { this.c = v; } }; o.a = 1; o.b = 2;", "c,b|1,2")]
    [TestCase("o.a = 1; Object.setPrototypeOf(o, null); o.b = 2; o.toString = 3;", "a,b,toString|1,2,3")]
    [TestCase("o.toString = 1; o.hasOwnProperty = 2; o.constructor = 3;", "toString,hasOwnProperty,constructor|1,2,3")]
    [TestCase("o.a = (o.b = 1, 2); o.c = o;  o.c = 3;", "b,a,c|1,2,3")]
    [TestCase("o.a = Object.freeze(o) && 1; o.b = 2;", "|")]
    [TestCase("o.a = (Object.defineProperty(o, 'a', { value: 5, enumerable: true }), 1);", "a|5")]
    [TestCase("o.a = 1; o.b = 2; o.c = 3; o.d = 4; o.e = 5; o.f = 6; for (var k = 0; k < 80; k++) o['p' + k] = k; for (k = 0; k < 80; k++) delete o['p' + k];", "a,b,c,d,e,f|1,2,3,4,5,6")]
    [TestCase("o.a = undefined; o.b ??= 2; o.a ||= 3; o.c = o.b++;", "a,b,c|3,3,2")]
    public void EveryObjectOfALoopBehavesTheSame(string body, string expected)
    {
        var results = new Engine().Evaluate($$"""
            var results = [];
            for (var i = 0; i < 5; i++) {
                var o = {};
                {{body}}
                results.push(Object.keys(o).join() + '|' + Object.keys(o).map(k => o[k]).join());
            }
            results;
            """).AsArray().Select(x => x.ToString());

        results.Should().AllBeEquivalentTo(expected);
    }

    [TestCase("Object.defineProperty(Object.prototype, 'a', { set(v) { seen.push(v); }, configurable: true });", "7|false")]
    [TestCase("Object.defineProperty(Object.prototype, 'a', { value: 1, configurable: true });", "|false")]
    [TestCase("Object.prototype.a = 1;", "|true")]
    public void AnAnswerOnThePrototypeIsSeenByTheFirstWrite(string change, string expected)
    {
        var engine = new Engine();
        engine.Execute("var seen = []; function make(v) { var o = {}; o.a = v; return o; } for (var i = 0; i < 5; i++) make(i);");
        engine.Execute(change);

        engine.Evaluate("var o = make(7); seen.join() + '|' + Object.hasOwn(o, 'a');").AsString().Should().Be(expected);
    }

    [Test]
    public void AStrictWriteToAnObjectThatIsNotExtensibleThrowsEachTime()
    {
        var engine = new Engine(o => o.Strict = true);

        engine.Evaluate("""
            var errors = 0;
            for (var i = 0; i < 5; i++) { const o = {}; if (i > 2) Object.freeze(o); try { o.a = 1; } catch (e) { errors += e instanceof TypeError; } }
            errors;
            """).AsNumber().Should().Be(2);
    }

    [Test]
    public void AnObjectWithAnotherPrototypeKeepsItsProperties()
    {
        var engine = new Engine();
        engine.Execute("function set(o) { o.a = 1; o.b = 2; return o; } for (var i = 0; i < 3; i++) set({});");
        var other = new JsObject(engine) { Prototype = (Native.Object.ObjectInstance) engine.Evaluate("({ inherited: 5 })") };

        var result = (JsObject) engine.Invoke("set", other);

        HasShape(result).Should().BeFalse();
        result.Get("inherited").AsNumber().Should().Be(5);
    }
}
