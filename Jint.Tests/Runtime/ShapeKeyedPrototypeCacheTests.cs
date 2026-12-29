#nullable enable

using Jint.Native;
using Jint.Native.Object;
using Jint.Runtime;
using Jint.Runtime.Descriptors;
using Jint.Runtime.Interpreter.Expressions;

namespace Jint.Tests.Runtime;

/// <summary>
/// The inherited half of the member cache in <c>JintMemberExpression</c>, for receivers in shape mode: one entry serves
/// every object of a layout, and it can say that no object of the chain has the name. So a change on one object, on a
/// prototype or of a prototype has to be seen by the next read of <em>every</em> receiver.
/// <see cref="PrototypeMethodCacheTests"/> has the same questions for one receiver.
/// </summary>
public class ShapeKeyedPrototypeCacheTests
{
    /// <summary>
    /// <c>P</c> is the prototype of the objects that <c>make</c> returns, and <c>R</c> is the prototype of <c>P</c>.
    /// </summary>
    private static readonly Dictionary<string, string> _hierarchies = new()
    {
        ["class"] = """
            class Base { }
            class Leaf extends Base { constructor(a) { super(); this.a = a; } }
            var P = Leaf.prototype, R = Base.prototype;
            function make(a) { return new Leaf(a); }
            """,
        ["constructor function"] = """
            function Base() { }
            function Leaf(a) { this.a = a; }
            Object.setPrototypeOf(Leaf.prototype, Base.prototype);
            var P = Leaf.prototype, R = Base.prototype;
            function make(a) { return new Leaf(a); }
            """,
        ["Object.create"] = """
            var R = { r: 1 }, P = Object.create(R);
            function make(a) { var o = Object.create(P); o.a = a; return o; }
            """,
        ["literal"] = """
            var R = { r: 1 }, P = { p: 1 };
            Object.setPrototypeOf(P, R);
            function make(a) { var o = { a: a }; Object.setPrototypeOf(o, P); return o; }
            """,
        // The objects of these take turns, so a site has an entry for one of them while it reads the others.
        ["two layouts"] = """
            class Base { }
            class Leaf extends Base { constructor(a) { super(); this.a = a; if (a % 2 === 1) this.b = 1; } }
            var P = Leaf.prototype, R = Base.prototype;
            function make(a) { return new Leaf(a); }
            """,
        ["two classes of one layout"] = """
            var R = { r: 1 }, P = Object.create(R), Q = Object.create(R);
            function make(a) { var o = { a: a }; Object.setPrototypeOf(o, a % 2 === 1 ? P : Q); return o; }
            """,
        ["pairs of three layouts"] = """
            class Base { }
            class Leaf extends Base { constructor(a) { super(); this.a = a; var k = (a >> 1) % 3; if (k > 0) this['b' + k] = 1; } }
            var P = Leaf.prototype, R = Base.prototype;
            function make(a) { return new Leaf(a); }
            """,
    };

    /// <summary>What <c>m</c> is before the sites are warmed.</summary>
    private static readonly Dictionary<string, string> _members = new()
    {
        ["absent"] = "",
        ["method on P"] = "P.m = function () { return 'P' + this.a; };",
        ["getter on P"] = "Object.defineProperty(P, 'm', { get() { return 'P' + this.a; }, configurable: true });",
        ["method on R"] = "R.m = function () { return 'R' + this.a; };",
        ["getter on R"] = "Object.defineProperty(R, 'm', { get() { return 'R' + this.a; }, configurable: true });",
        ["data on Object.prototype"] = "Object.prototype.m = 'O';",
    };

    /// <summary>
    /// Everything that can change what <c>items[i].m</c> is. <c>one</c> is one of the items.
    /// </summary>
    private static readonly string[] _changes =
    [
        "Object.defineProperty(one, 'm', { value: () => 'own', writable: true, enumerable: true, configurable: true })",
        "Object.defineProperty(one, 'm', { get() { return 'own getter' + this.a; }, configurable: true })",
        "one.m = 'assigned'",
        "one.other = 1",
        "delete one.m",
        "delete one.a",
        "Object.freeze(one)",
        "P.m = () => 'P changed'",
        "P.m = 'P data'",
        "P.other = 1",
        "Object.defineProperty(P, 'm', { get() { return 'P getter' + this.a; }, configurable: true })",
        "Object.defineProperty(P, 'm', { value: 'P fixed', writable: false, configurable: true })",
        "delete P.m",
        "Object.freeze(P)",
        "R.m = () => 'R changed'",
        "R.m = 'R data'",
        "Object.defineProperty(R, 'm', { get() { return 'R getter' + this.a; }, configurable: true })",
        "delete R.m",
        "Object.freeze(R)",
        "Object.prototype.m = 'O changed'",
        "Object.defineProperty(Object.prototype, 'm', { get() { return 'O getter' + this.a; }, configurable: true })",
        "delete Object.prototype.m",
        "Object.setPrototypeOf(one, { m: 'new prototype' })",
        "Object.setPrototypeOf(one, Object.create({ m: 'deep in the new prototype' }))",
        "Object.setPrototypeOf(one, R)",
        "Object.setPrototypeOf(one, null)",
        "Object.setPrototypeOf(one, new Proxy({}, { get(t, k, r) { return 'trap ' + String(k) + Object.hasOwn(r, 'a'); } }))",
        "Object.setPrototypeOf(P, { m: 'new root' })",
        "Object.setPrototypeOf(P, Object.create(R))",
        "Object.setPrototypeOf(P, null)",
        "Object.setPrototypeOf(P, new Proxy({}, { get(t, k, r) { return 'trap ' + String(k) + Object.hasOwn(r, 'a'); } }))",
        "Object.setPrototypeOf(R, { m: 'behind the root' })",
        "Object.setPrototypeOf(R, null)",
        "Object.setPrototypeOf(R, [])",
    ];

    /// <summary>
    /// <c>read</c> and <c>call</c> are the sites under test. <c>mismatches</c> compares both with <c>Reflect.get</c>,
    /// which has no cache, for every item.
    /// </summary>
    private const string Sites = """
        function read(o) { return o.m; }
        function call(o) { return o.m(); }
        function outcome(f) { try { return f(); } catch (e) { return e.name; } }
        function mismatches() {
            var wrong = [];
            for (var i = 0; i < items.length; i++) {
                var o = items[i], m = Reflect.get(o, 'm');
                var expected = typeof m === 'function' ? m.call(o) : 'TypeError';
                var read1 = read(o), call1 = outcome(() => call(o));
                if (!Object.is(read1, m)) wrong.push(i + ': read ' + String(read1) + ' and not ' + String(m));
                if (call1 !== expected) wrong.push(i + ': called ' + String(call1) + ' and not ' + String(expected));
            }
            return wrong.join('; ');
        }
        """;

    private static Engine CreateWarmEngine(string hierarchy, string member)
    {
        var engine = new Engine();
        engine.Execute(_hierarchies[hierarchy]);
        engine.Execute(_members[member]);
        engine.Execute("""
            for (var w = 0; w < 40; w++) make(w); // a constructor's first objects have a dictionary
            var items = [];
            for (var n = 0; n < 6; n++) items.push(make(n));
            var one = items[3];
            """);
        engine.Execute(Sites);
        engine.Evaluate("mismatches() + mismatches()").AsString().Should().Be("");
        return engine;
    }

    [Test]
    public void AWarmedSiteAgreesWithAnUncachedReadAfterEveryChange(
        [Values("class", "constructor function", "Object.create", "literal", "two layouts", "two classes of one layout", "pairs of three layouts")] string hierarchy,
        [Values("absent", "method on P", "getter on P", "method on R", "getter on R", "data on Object.prototype")] string member)
    {
        foreach (var change in _changes)
        {
            using var engine = CreateWarmEngine(hierarchy, member);
            engine.Execute(change + ";");
            engine.Evaluate("mismatches() + mismatches()").AsString().Should().Be("", $"the change was {change}");
        }
    }

    /// <summary>
    /// Several changes after each other on one engine, so that an entry made after one change meets the next one.
    /// </summary>
    [Test]
    public void AWarmedSiteAgreesWithAnUncachedReadThroughASeriesOfChanges(
        [Values("class", "constructor function", "Object.create", "literal", "two layouts", "two classes of one layout", "pairs of three layouts")] string hierarchy,
        [Values("absent", "getter on P", "method on R")] string member)
    {
        for (var seed = 0; seed < 25; seed++)
        {
            var random = new Random(seed);
            using var engine = CreateWarmEngine(hierarchy, member);
            var history = "";
            for (var step = 0; step < 12; step++)
            {
                var change = _changes[random.Next(_changes.Length)];
                history += change + ";\n";
                engine.Execute($"one = items[{random.Next(6)}]; try {{ {change}; }} catch (e) {{ }}");
                engine.Evaluate("mismatches() + mismatches()").AsString().Should().Be("", $"the changes were\n{history}");
            }
        }
    }

    /// <summary>
    /// The objects of the tests above have one shape, or they would not test the entry that is keyed on it.
    /// </summary>
    [TestCase("class")]
    [TestCase("constructor function")]
    [TestCase("literal")]
    public void TheObjectsOfAHierarchyShareOneShape(string hierarchy)
    {
        using var engine = CreateWarmEngine(hierarchy, "absent");
        var shape = ((JsObject) engine.Evaluate("items[0]")).ShapeOfOrNull;
        shape.Should().NotBeNull();
        ((JsObject) engine.Evaluate("items[5]")).ShapeOfOrNull.Should().BeSameAs(shape);
    }

    /// <summary>
    /// And those of a mixed hierarchy have not, or they would not test what happens between two entries.
    /// </summary>
    [TestCase("two layouts", false)]
    [TestCase("two classes of one layout", true)]
    [TestCase("pairs of three layouts", false)]
    public void TheObjectsOfAMixedHierarchyDifferInShapeOrPrototype(string hierarchy, bool sameShape)
    {
        using var engine = CreateWarmEngine(hierarchy, "absent");
        var first = (JsObject) engine.Evaluate("items[1]");
        var second = (JsObject) engine.Evaluate("items[2]");
        first.ShapeOfOrNull.Should().NotBeNull();
        second.ShapeOfOrNull.Should().NotBeNull();
        ReferenceEquals(first.ShapeOfOrNull, second.ShapeOfOrNull).Should().Be(sameShape);
        ReferenceEquals(first.Prototype, second.Prototype).Should().Be(!sameShape);
    }

    /// <summary>
    /// Objects <c>a1</c>, <c>a2</c>, <c>b1</c>, <c>b2</c>, <c>c1</c> and <c>c2</c> of three kinds, which differ in the
    /// layout or only in the prototype. Every kind has <c>direct</c> on its own prototype and <c>deep</c> two objects
    /// further up; nothing has <c>absent</c>.
    /// </summary>
    private static Engine CreateKinds(string kinds)
    {
        var engine = new Engine();
        engine.Execute("""
            class Base { deep() { return 'base'; } }
            class Middle extends Base { }
            """);
        engine.Execute(kinds == "layouts"
            ? """
              class A extends Middle { constructor(x) { super(); this.x = x; } direct() { return 'A'; } }
              const PA = A.prototype, PB = PA;
              const make = (kind, x) => { const o = new A(x); if (kind !== 'a') o[kind] = x; return o; };
              """
            : """
              class A extends Middle { direct() { return 'A'; } }
              class B extends Middle { direct() { return 'B'; } }
              class C extends Middle { direct() { return 'C'; } }
              const PA = A.prototype, PB = B.prototype;
              const make = (kind, x) => Object.setPrototypeOf({ x }, { a: PA, b: PB, c: C.prototype }[kind]); // keeps the shape
              """);
        engine.Execute("""
            for (let w = 0; w < 40; w++) for (const kind of 'abc') make(kind, w); // the first objects have a dictionary
            var a1 = make('a', 1), a2 = make('a', 2), b1 = make('b', 1), b2 = make('b', 2), c1 = make('c', 1), c2 = make('c', 2);
            var item;
            """);

        JsObject[] items = [Item(engine, "a1"), Item(engine, "b1"), Item(engine, "c1")];
        items.Select(static o => o.ShapeOf).Distinct().Should().HaveCount(kinds == "layouts" ? 3 : 1);
        items.Select(static o => o.Prototype).Distinct().Should().HaveCount(kinds == "layouts" ? 1 : 3);
        return engine;
    }

    private static JsObject Item(Engine engine, string name) => (JsObject) engine.Evaluate(name);

    /// <summary>The handler of <c>item.name</c>, with nothing in its caches.</summary>
    private static JintMemberExpression CreateSite(string name)
        => (JintMemberExpression) JintExpression.Build(new Parser().ParseExpression("item." + name));

    /// <summary>
    /// Reads <paramref name="item"/> at the site and compares with a read that has no cache. Returns whether an entry of
    /// the site answered.
    /// </summary>
    private static bool ReadAt(JintMemberExpression site, Engine engine, JsObject item, string name)
    {
        var expected = item.Get(name);
        var answers = item.ShapeOfOrNull is { } shape && site.TryReadInherited(item, shape, out _);
        engine.SetValue("item", item);
        site.GetValue(engine._evaluationContext).Should().BeSameAs(expected);
        return answers;
    }

    /// <summary>
    /// Which reads of a new site an entry answers (<c>e</c>), and which walk the prototype chain (<c>-</c>). Two kinds
    /// have an entry each, in whatever order they come. A third one gets in when it misses twice in a row, and the site
    /// then keeps the entry it had first.
    /// </summary>
    [Test]
    public void ASiteAnswersTwoKindsOfObjectsFromItsEntries(
        [Values("layouts", "prototypes")] string kinds,
        [Values("absent", "direct", "deep")] string name,
        [Values(
            "ABABABAB --eeeeee",
            "AABBAABB -e-eeeee",
            "ABCABCABCABC ---ee-e-ee-e",
            "AABBCCAABBCC -e-e--ee--ee",
            "ABABCABAB --ee-eeee",
            "ABABCCCCABAB --ee--eee-e-")] string orderAndAnswers)
    {
        using var engine = CreateKinds(kinds);
        var site = CreateSite(name);
        var order = orderAndAnswers.Split(' ')[0];

        var answers = "";
        for (var i = 0; i < order.Length; i++)
        {
            var item = Item(engine, char.ToLowerInvariant(order[i]) + (i % 2 == 0 ? "1" : "2"));
            answers += ReadAt(site, engine, item, name) ? 'e' : '-';
        }

        answers.Should().Be(orderAndAnswers.Split(' ')[1]);
    }

    /// <summary>
    /// A change while both entries answer. The next read of every object sees it, and an entry whose chain has changed
    /// is replaced by that read, so the one after it finds an entry again.
    /// </summary>
    [Test]
    public void AChangeIsSeenWhileASiteHasTwoEntries(
        [Values("layouts", "prototypes")] string kinds,
        [Values("absent", "direct", "deep")] string name,
        [Values(
            "PA.{0} = () => 'replaced'",
            "PB.{0} = () => 'replaced'",
            "Object.defineProperty(PA, '{0}', {{ value: () => 'defined', configurable: true }})",
            "Middle.prototype.{0} = () => 'in between'",
            "Base.prototype.{0} = () => 'at the root'",
            "delete PA.{0}",
            "delete PB.{0}",
            "delete Base.prototype.{0}",
            "Object.setPrototypeOf(PA, {{ {0}: 'new parent' }})",
            "Object.setPrototypeOf(Middle.prototype, null)",
            "a1.{0} = 'own'",
            "Object.setPrototypeOf(a1, {{ {0}: 'other' }})",
            "Object.setPrototypeOf(b1, {{ {0}: 'other' }})",
            "Object.setPrototypeOf(a1, PB)")] string change)
    {
        using var engine = CreateKinds(kinds);
        var site = CreateSite(name);
        JsObject[] items = [Item(engine, "a1"), Item(engine, "b1"), Item(engine, "a2"), Item(engine, "b2")];
        foreach (var item in items)
        {
            ReadAt(site, engine, item, name);
        }

        foreach (var item in items)
        {
            ReadAt(site, engine, item, name).Should().BeTrue("both kinds have an entry before the change");
        }

        engine.Execute(string.Format(System.Globalization.CultureInfo.InvariantCulture, change, name));

        foreach (var item in items)
        {
            ReadAt(site, engine, item, name);
        }

        // a2 and b2 still have the layout and prototype of the entries
        ReadAt(site, engine, items[2], name).Should().BeTrue();
        ReadAt(site, engine, items[3], name).Should().BeTrue();
        ReadAt(site, engine, items[0], name);
        ReadAt(site, engine, items[1], name);
    }

    /// <summary>
    /// An object whose prototype is a function, a class or an array gets an entry of its own although it has a layout.
    /// Reading it again leaves that entry alone, also when the entry of the layout is there for another prototype.
    /// </summary>
    [TestCase("class { static m() { return 'R'; } }")]
    [TestCase("Object.assign(function () { }, { m() { return 'R'; } })")]
    [TestCase("Object.assign([], { m() { return 'R'; } })")]
    public void AnObjectKeepsItsEntryBesideTheEntryOfItsLayout(string prototype)
    {
        using var engine = new Engine();
        engine.Execute($$"""
            const make = p => Object.setPrototypeOf({ a: 1 }, p);
            var s = make({ m() { return 'S'; } }), r = make({{prototype}});
            """);
        var s = Item(engine, "s");
        var r = Item(engine, "r");
        r.ShapeOf.Should().BeSameAs(s.ShapeOf);
        var site = CreateSite("m");
        ReadAt(site, engine, s, "m");
        ReadAt(site, engine, r, "m");

        for (var i = 0; i < 3; i++)
        {
            // asks the entries of the layout, as the read does before it comes to the entry of the object
            site.TryReadInherited(r, r.ShapeOf, out _).Should().BeFalse();
            site.HasInheritedEntryOf(r).Should().BeTrue();
            ReadAt(site, engine, r, "m");
        }

        ReadAt(site, engine, s, "m").Should().BeTrue();
        site.HasInheritedEntryOf(r).Should().BeFalse();
    }

    /// <summary>
    /// An object with a dictionary has an entry of its own, which leaves the entry of a layout in place.
    /// </summary>
    [Test]
    public void AnObjectWithoutALayoutLeavesTheEntryOfALayout()
    {
        using var engine = CreateKinds("layouts");
        engine.Execute("var d1 = make('a', 1), d2 = make('a', 2); delete d1.x; delete d2.x;");
        Item(engine, "d1").ShapeOfOrNull.Should().BeNull();
        var site = CreateSite("deep");

        ReadAt(site, engine, Item(engine, "a1"), "deep");
        for (var i = 0; i < 3; i++)
        {
            ReadAt(site, engine, Item(engine, "d1"), "deep");
            ReadAt(site, engine, Item(engine, "a2"), "deep").Should().BeTrue();
            ReadAt(site, engine, Item(engine, "d2"), "deep");
            ReadAt(site, engine, Item(engine, "a1"), "deep").Should().BeTrue();
        }
    }

    [Test]
    public void AChangeInTheMiddleOfALoopIsSeenByTheNextInstance()
    {
        const string script = """
            class Base { tag() { return 'base'; } }
            class Leaf extends Base { constructor(n) { super(); this.n = n; } }
            for (var w = 0; w < 40; w++) new Leaf(w);
            var items = [], out = [];
            for (var n = 0; n < 12; n++) items.push(new Leaf(n));
            for (var i = 0; i < items.length; i++) {
                if (i === 2) items[3].tag = () => 'own';
                if (i === 4) Object.setPrototypeOf(items[5], { tag: () => 'other' });
                if (i === 6) Leaf.prototype.tag = () => 'leaf';
                if (i === 8) delete Leaf.prototype.tag;
                if (i === 10) Object.setPrototypeOf(Leaf.prototype, { tag: () => 'moved' });
                out.push(items[i].tag());
            }
            out.join();
            """;
        new Engine().Evaluate(script).AsString().Should()
            .Be("base,base,base,own,base,other,leaf,leaf,base,base,moved,moved");
    }

    [TestCase("items[2].late = 'x'", "-,-,x,-")]
    [TestCase("Leaf.prototype.late = 'x'", "x,x,x,x")]
    [TestCase("Base.prototype.late = 'x'", "x,x,x,x")]
    [TestCase("Object.prototype.late = 'x'", "x,x,x,x")]
    [TestCase("Object.setPrototypeOf(items[2], { late: 'x' })", "-,-,x,-")]
    [TestCase("Object.setPrototypeOf(Base.prototype, { late: 'x' })", "x,x,x,x")]
    [TestCase("Object.defineProperty(Base.prototype, 'late', { get() { return 'x' + this.n; } })", "x0,x1,x2,x3")]
    public void AnAbsentNameIsFoundOnceSomethingHasIt(string change, string expected)
    {
        var engine = new Engine();
        engine.Execute("""
            class Base { }
            class Leaf extends Base { constructor(n) { super(); this.n = n; } }
            for (var w = 0; w < 40; w++) new Leaf(w);
            var items = [0, 1, 2, 3].map(n => new Leaf(n));
            function read() { return items.map(o => o.late ?? '-').join(); }
            """);
        engine.Evaluate("read() + '|' + read()").AsString().Should().Be("-,-,-,-|-,-,-,-");

        engine.Execute(change);

        engine.Evaluate("read() + '|' + read()").AsString().Should().Be($"{expected}|{expected}");
    }

    /// <summary>
    /// An entry for an absent name ends at an object without a prototype. That object can get one, and moves no version
    /// for it.
    /// </summary>
    [Test]
    public void AnAbsentNameIsLookedUpAgainWhenTheEndOfTheChainGetsAPrototype()
    {
        const string script = """
            var root = Object.create(null), middle = Object.create(root);
            function make() { var o = { a: 1 }; Object.setPrototypeOf(o, middle); return o; }
            function read(o) { return String(o.late); }
            var out = [read(make()), read(make()), read(make())];
            Object.setPrototypeOf(root, { late: 'found' });
            out.push(read(make()), read(make()));
            out.join();
            """;
        new Engine().Evaluate(script).AsString().Should().Be("undefined,undefined,undefined,found,found");
    }

    [Test]
    public void AGetterRunsOnEveryReadWithTheObjectThatWasRead()
    {
        const string script = """
            var runs = 0;
            class Base { get next() { runs++; return this.n + 1; } }
            class Leaf extends Base { constructor(n) { super(); this.n = n; } }
            for (var w = 0; w < 40; w++) new Leaf(w);
            var items = [10, 20, 30].map(n => new Leaf(n)), out = [];
            for (var i = 0; i < 6; i++) out.push(items[i % 3].next);
            out.join() + ':' + runs;
            """;
        new Engine().Evaluate(script).AsString().Should().Be("11,21,31,11,21,31:6");
    }

    /// <summary>
    /// The getter runs the site it was found by again, on an object of another class.
    /// </summary>
    [Test]
    public void AGetterThatReadsThroughTheSameSiteGetsItsOwnAnswer()
    {
        const string script = """
            function read(o) { return o.value; }
            class Inner { constructor(v) { this.v = v; } get value() { return 'inner' + this.v; } }
            class Outer { constructor(i) { this.i = i; } get value() { return 'outer(' + read(this.i) + ')'; } }
            for (var w = 0; w < 40; w++) { new Inner(w); new Outer(w); }
            var out = [];
            for (var i = 0; i < 4; i++) out.push(read(new Outer(new Inner(i))), read(new Inner(i)));
            out.join();
            """;
        new Engine().Evaluate(script).AsString().Should().Be(
            "outer(inner0),inner0,outer(inner1),inner1,outer(inner2),inner2,outer(inner3),inner3");
    }

    /// <summary>
    /// Classes of different depth at one site, with the name on some of them, in both orders of discovery. Each object
    /// is read twice in a row, so that an entry is used before the next class replaces it.
    /// </summary>
    [TestCase("0, 1, 2, 3")]
    [TestCase("3, 2, 1, 0")]
    public void ASiteThatSeesSeveralClassesAnswersEachOfThem(string order)
    {
        var script = $$"""
            class A { constructor() { this.a = 1; } }
            class B extends A { get kind() { return 'B' + this.a; } }
            class C extends B { }
            class D extends A { }
            class E extends D { }
            var classes = [A, C, E, B], out = [];
            for (var w = 0; w < 40; w++) classes.forEach(c => new c());
            var items = classes.map(c => new c());
            for (var i = 0; i < 24; i++) { var at = [{{order}}][(i >> 1) % 4]; out[at] = (out[at] ?? '') + (items[at].kind ?? '-'); }
            out.join();
            """;
        new Engine().Evaluate(script).AsString().Should().Be("------,B1B1B1B1B1B1,------,B1B1B1B1B1B1");
    }

    /// <summary>
    /// An object whose layout has lazy slots takes its own arm of the read, and inherits like any other.
    /// </summary>
    [Test]
    public void AnObjectWithLazySlotsInheritsThroughTheSameEntries()
    {
        var layout = JsObjectLayout.CreateBuilder()
            .Add("id")
            .AddLazy("text", static (_, state) => JsString.Create((string) state!))
            .Build();
        var engine = new Engine();
        engine.Execute("""
            function read(o) { return o.late; }
            function call(o) { return o.late(); }
            function text(o) { return o.text; }
            """);
        JsValue Item(int id) => JsObject.Create(engine, layout, [JsNumber.Create(id), null], "text" + id);

        for (var i = 0; i < 3; i++)
        {
            engine.Invoke("read", Item(i)).IsUndefined().Should().BeTrue();
        }

        engine.Execute("Object.prototype.late = function () { return 'late' + this.id; };");

        for (var i = 0; i < 3; i++)
        {
            engine.Invoke("read", Item(i)).IsUndefined().Should().BeFalse();
            engine.Invoke("call", Item(i)).AsString().Should().Be("late" + i);
            engine.Invoke("text", Item(i)).AsString().Should().Be("text" + i);
        }
    }

    [Test]
    public void TwoEnginesThatRunOnePreparedScriptKeepTheirOwnAnswers()
    {
        var script = Engine.PrepareScript("""
            var out = '';
            for (var i = 0; i < items.length; i++) out += items[i].tag() + (items[i].late ?? '-');
            out;
            """);
        Engine Create(string name)
        {
            var engine = new Engine();
            engine.Execute($$"""
                class Leaf { constructor() { this.a = 1; } tag() { return '{{name}}'; } }
                for (var w = 0; w < 40; w++) new Leaf();
                var items = [new Leaf(), new Leaf()];
                """);
            return engine;
        }

        var first = Create("a");
        var second = Create("b");
        for (var i = 0; i < 3; i++)
        {
            first.Evaluate(script).AsString().Should().Be("a-a-");
            second.Evaluate(script).AsString().Should().Be("b-b-");
        }

        first.Execute("Leaf.prototype.late = '!'");

        first.Evaluate(script).AsString().Should().Be("a!a!");
        second.Evaluate(script).AsString().Should().Be("b-b-");
    }

    /// <summary>
    /// A host object answers from storage of its own, so nothing in the engine changes when it gets a member. One object
    /// has sites of its own, because an entry of the receiver would not outlive another object.
    /// </summary>
    [TestCase("host")]
    [TestCase("Object.create(host)")]
    public void AHostObjectInTheChainIsAskedEveryTime(string prototype)
    {
        var engine = new Engine();
        var host = new HostLink(engine);
        engine.SetValue("host", host);
        engine.Execute($$"""
            var P = {{prototype}};
            function make() { var o = { a: 1 }; Object.setPrototypeOf(o, P); return o; }
            function read(o) { return String(o.late); }
            function inherited(o) { return o.hasOwnProperty; }
            var one = make();
            function readOne(o) { return String(o.late); }
            function inheritedOne(o) { return o.hasOwnProperty; }
            function all() { return [read(make()), typeof inherited(make()), readOne(one), typeof inheritedOne(one)].join(); }
            """);
        for (var i = 0; i < 3; i++)
        {
            engine.Evaluate("all()").AsString().Should().Be("undefined,function,undefined,function");
        }

        host.Members["late"] = "x";
        host.Members["hasOwnProperty"] = "y";
        engine.Evaluate("all()").AsString().Should().Be("x,string,x,string");

        host.Members.Clear();
        engine.Evaluate("all()").AsString().Should().Be("undefined,function,undefined,function");
    }

    private sealed class HostLink : ObjectInstance
    {
        internal HostLink(Engine engine) : base(engine)
        {
        }

        internal Dictionary<string, string> Members { get; } = [];

        public override PropertyDescriptor GetOwnProperty(JsValue property)
            => property.IsString() && Members.TryGetValue(property.ToString(), out var value)
                ? new PropertyDescriptor(value, PropertyFlag.ConfigurableEnumerableWritable)
                : base.GetOwnProperty(property);

        public override List<JsValue> GetOwnPropertyKeys(Jint.Runtime.Types types = Jint.Runtime.Types.String | Jint.Runtime.Types.Symbol)
            => [.. Members.Keys.Select(static x => (JsValue) x), .. base.GetOwnPropertyKeys(types)];
    }

    /// <summary>
    /// A script that declares a name gives the global object a property. An object that inherits from the global has to
    /// see it, whether nobody had the name before (<c>late</c>) or an object behind the global (<c>valueOf</c>). The
    /// site that reads one object and the site that reads a new object each time are two sites, because an entry of the
    /// receiver would not outlive another object.
    /// </summary>
    [Test]
    public void ANameThatAScriptDeclaresIsFoundThroughTheGlobal(
        [Values("built-in", "built-in without its shared layout", "host", "host with a layout", "empty host")] string global,
        [Values("var {0} = 1;", "var {0};", "{0} = 1;", "function {0}() {{ }}")] string declaration,
        [Values("late", "valueOf")] string name)
    {
        var engine = global.StartsWith("built-in")
            ? new Engine()
            : new Engine(options => options.UseHostFactory(_ => new GlobalReplacingHost(global)));
        if (global == "built-in without its shared layout")
        {
            engine.Execute("delete globalThis.escape;");
        }

        var layout = JsObjectLayout.CreateBuilder().Add("a").Build();
        JsObject Make()
        {
            var o = JsObject.Create(engine, layout, [JsNumber.Create(1)]);
            o.Prototype = engine.Realm.GlobalObject;
            return o;
        }

        var one = Make();
        var readOne = engine.Evaluate($"(function (o) {{ return o.{name}; }})");
        var readNew = engine.Evaluate($"(function (o) {{ return o.{name}; }})");
        var before = one.Get(name);
        for (var i = 0; i < 3; i++)
        {
            engine.Invoke(readOne, one).Should().BeSameAs(before);
            engine.Invoke(readNew, Make()).Should().BeSameAs(before);
        }

        engine.Execute(string.Format(System.Globalization.CultureInfo.InvariantCulture, declaration, name));

        engine.Realm.GlobalObject.HasOwnProperty(name).Should().BeTrue();
        var after = one.Get(name);
        for (var i = 0; i < 3; i++)
        {
            engine.Invoke(readOne, one).Should().BeSameAs(after);
            engine.Invoke(readNew, Make()).Should().BeSameAs(after);
        }
    }

    /// <summary>
    /// <c>first</c> is a property of the host's global before a script runs. Its name reads it, whether the property is
    /// in a dictionary or in a layout, and a <c>var</c> of that name leaves its value alone.
    /// </summary>
    [TestCase("first", "1")]
    [TestCase("typeof first", "number")]
    [TestCase("(function () { return first; })()", "1")]
    [TestCase("var first; first", "1")]
    [TestCase("var first; var first; first", "1")]
    [TestCase("var late; first", "1")]
    [TestCase("var first = 2; first", "2")]
    [TestCase("first = 2; first", "2")]
    [TestCase("first++; first", "2")]
    [TestCase("function first() { } typeof first", "function")]
    public void AScriptReadsAndDeclaresANameThatTheGlobalOfTheHostHas(string script, string expected)
    {
        foreach (var global in new[] { "host", "host with a layout" })
        {
            var engine = new Engine(options => options.UseHostFactory(_ => new GlobalReplacingHost(global)));

            engine.Evaluate(script).ToString().Should().Be(expected, $"the global is of the kind {global}");
        }
    }

    /// <summary>
    /// A host whose global is an ordinary object. The empty one has no property at all before the script declares one.
    /// </summary>
    private sealed class GlobalReplacingHost(string kind) : Jint.Runtime.Host
    {
        protected override ObjectInstance CreateGlobalObject(Realm realm)
        {
            var layout = JsObjectLayout.CreateBuilder().Add("first").Build();
            var global = kind == "host with a layout"
                ? JsObject.Create(Engine, layout, [JsNumber.Create(1)])
                : new JsObject(Engine);
            if (kind == "host")
            {
                global.DefineOwnDataPropertyUnchecked("first", JsNumber.Create(1));
            }

            global.Prototype = realm.Intrinsics.Object.PrototypeObject;
            return global;
        }
    }

#if NET8_0_OR_GREATER
    /// <summary>
    /// A stored key becomes a property of the storage object, and the engine does not see it appear.
    /// </summary>
    [Test]
    public void AnAbsentNameIsFoundWhenAStorageObjectInTheChainGetsIt()
    {
        var engine = new Engine(options => options.UseWebApis(WebApiFeatures.Storage));
        engine.Execute("""
            function make() { var o = { a: 1 }; Object.setPrototypeOf(o, sessionStorage); return o; }
            function read(o) { return String(o.late); }
            """);
        for (var i = 0; i < 3; i++)
        {
            engine.Evaluate("read(make())").AsString().Should().Be("undefined");
        }

        engine.Execute("sessionStorage.setItem('late', 'x')");
        engine.Evaluate("read(make())").AsString().Should().Be("x");

        engine.Execute("sessionStorage.removeItem('late')");
        engine.Evaluate("read(make())").AsString().Should().Be("undefined");
    }
#endif

    /// <summary>
    /// What the entry is for: the first object pays for the lookup, and the others of its layout do not. The prototype
    /// counts how often it is asked for <c>m</c>.
    /// </summary>
    [TestCase("function read(o) { return o.m; }", "", false, "undefined")]
    [TestCase("function read(o) { return o.m; }", "", true, "undefined")]
    [TestCase("function read(o) { return o.m; }", "Object.defineProperty(counting, 'm', { get() { return 'm' + this.a; } });", false, "m1")]
    [TestCase("function read(o) { return o.m; }", "Object.defineProperty(counting, 'm', { get() { return 'm' + this.a; } });", true, "m1")]
    [TestCase("function read(o) { return o.m(); }", "counting.m = function () { return 'm' + this.a; };", false, "m1")]
    [TestCase("function read(o) { return o.m(); }", "counting.m = function () { return 'm' + this.a; };", true, "m1")]
    public void OneLookupServesAllObjectsOfALayout(string site, string member, bool deep, string expected)
    {
        var engine = new Engine();
        var counting = new CountingPrototype(engine);
        engine.SetValue("counting", counting);
        engine.Execute(site);
        engine.Execute(member);
        engine.Execute($$"""
            var P = {{(deep ? "Object.create(Object.create(counting))" : "counting")}};
            function make() { var o = { a: 1 }; Object.setPrototypeOf(o, P); return o; }
            """);
        counting.Lookups = 0;

        for (var i = 0; i < 50; i++)
        {
            engine.Evaluate("String(read(make()))").AsString().Should().Be(expected);
        }

        counting.Lookups.Should().Be(1);
    }

    /// <summary>
    /// An array is not on the list of objects whose own properties are known to be in the engine. A chain through one
    /// keeps an entry of the receiver: it serves the same object again, and no other.
    /// </summary>
    [TestCase("var one = make(); function next() { return one; }", 1)]
    [TestCase("function next() { return make(); }", 50)]
    public void AChainThroughAnArrayIsRememberedForOneReceiver(string receivers, int lookups)
    {
        var engine = new Engine();
        var counting = new CountingPrototype(engine);
        engine.SetValue("counting", counting);
        engine.Execute("""
            counting.m = function () { return 'm' + this.a; };
            var P = [];
            Object.setPrototypeOf(P, counting);
            function make() { var o = { a: 1 }; Object.setPrototypeOf(o, P); return o; }
            function read(o) { return o.m(); }
            """);
        engine.Execute(receivers);
        counting.Lookups = 0;

        for (var i = 0; i < 50; i++)
        {
            engine.Evaluate("read(next())").AsString().Should().Be("m1");
        }

        counting.Lookups.Should().Be(lookups);
    }

    private sealed class CountingPrototype : Prototype
    {
        internal CountingPrototype(Engine engine) : base(engine, engine.Realm)
        {
            _prototype = engine.Realm.Intrinsics.Object.PrototypeObject;
        }

        internal int Lookups { get; set; }

        public override PropertyDescriptor GetOwnProperty(JsValue property)
        {
            if (property.IsString() && property.ToString() == "m")
            {
                Lookups++;
            }

            return base.GetOwnProperty(property);
        }
    }
}
