#nullable enable

using Jint.Native;
using Jint.Native.Object;
using Jint.Runtime;
using Jint.Runtime.Interop;
using Jint.Runtime.Interpreter;

namespace Jint.Tests.Runtime;

/// <summary>
/// <c>sort</c> and <c>toSorted</c> by <c>(a, b) => a.price - b.price</c> read the property once per element and do not call
/// the function (https://tc39.es/ecma262/#sec-sortindexedproperties), unless reading it could run code or find something
/// else than an own Number. <see cref="ArraySortByDifferenceTests"/> has the function without a property.
/// </summary>
public class ArraySortByPropertyTests
{
    // Each element has an id, to see which of two equal ones comes first.
    private static readonly string[] _sources =
    [
        "[3, 1, 2].map(make)",
        "[2, 1, 2, 1, 2, 1, 0, 2].map(make)",
        "[0, 1, -0, -1, 0, -0].map(make)",
        "[Infinity, 1, -Infinity, Infinity, 0.5, 0.25, -Infinity].map(make)",
        "[3, NaN, 1, NaN, 2].map(make)",
        "[3, '1', 2, null, true, undefined].map(make)",
        "Array.from({ length: 1000 }, (_, i) => make((i * 7919) % 101, i))",
        "JSON.parse('[{\"price\":2,\"id\":0},{\"price\":1,\"id\":1},{\"id\":2,\"price\":1}]')",
        "[{ price: 2, id: 0 }, { id: 1, price: 1 }, { id: 2, other: 1, price: 1 }, new Product(0, 3), new Product(1, 4)]",
        // one object in several places
        "(() => { var x = make(1, 0), y = make(0, 1), z = make(1, 2); return [x, z, y, x, y, z, x]; })()",
        // dictionary storage
        "[3, 1, 2, 1].map((p, i) => { var o = make(p, i); o.gone = 1; delete o.gone; return o; })",
        "[3, 1, 2].map((p, i) => Object.freeze(make(p, i)))",
        "[3, 1, 2].map((price, id) => Object.defineProperty({ id }, 'price', { value: price }))",
        // the property is not an own data property of an ordinary object
        "[make(3, 0), { id: 1 }, make(2, 2)]",
        "[make(3, 0), Object.create(make(1, 1)), make(2, 2)]",
        "[make(3, 0), { get price() { return 1; }, id: 1 }, make(2, 2)]",
        "[make(3, 0), new Proxy(make(1, 1), {}), make(2, 2)]",
        "[make(3, 0), new Proxy(make(1, 1), { get: (t, k) => k === 'price' ? 9 : t[k] }), make(2, 2)]",
        "[make(3, 0), Object.assign([], { price: 1, id: 1 }), Object.assign(() => 0, { price: 2, id: 2 })]",
        "[make(3, 0), undefined, make(2, 2)]",
        "[make(3, 0), , make(2, 2)]",
        "[make(3, 0), 5, 'text', make(2, 2)]",
    ];

    private static readonly (string Function, string Called, bool Recognized)[] _functions =
    [
        ("(a, b) => a.price - b.price", "(a, b) => { var r = a.price - b.price; return r; }", true),
        ("(a, b) => b.price - a.price", "(a, b) => { var r = b.price - a.price; return r; }", true),
        ("function (x, y) { return x.price - y.price; }", "(a, b) => { var r = a.price - b.price; return r; }", true),
        ("(a, b) => a.price - b.id", "(a, b) => { var r = a.price - b.id; return r; }", false),
        ("(a, b) => a.price - b", "(a, b) => { var r = a.price - b; return r; }", false),
        ("(a, b) => a.price - a.price", "(a, b) => { var r = a.price - a.price; return r; }", false),
        ("(a, b) => a?.price - b?.price", "(a, b) => { var r = a?.price - b?.price; return r; }", false),
        ("(a, b) => a[key] - b[key]", "(a, b) => { var r = a[key] - b[key]; return r; }", false),
        ("(a, b) => a.price.x - b.price.x", "(a, b) => { var r = a.price.x - b.price.x; return r; }", false),
        ("(a, b) => a.price() - b.price()", "(a, b) => { var r = a.price() - b.price(); return r; }", false),
    ];

    private const string Setup = """
        var key = 'price';
        function make(price, id) { return { price, id }; }
        class Product { constructor(price, id) { this.price = price; this.id = id; } }
        function ids(f) {
            try { return f().map(x => x === undefined ? 'undefined' : typeof x === 'object' || typeof x === 'function' ? x.id : x).join(); }
            catch (e) { return String(e); }
        }
        """;

    [Test]
    public void TheOrderIsThatOfTheCalls([ValueSource(nameof(_sources))] string source, [Range(0, 9)] int function)
    {
        var (recognized, called, _) = _functions[function];
        var engine = new Engine();
        engine.Execute(Setup);

        foreach (var method in new[] { "sort", "toSorted" })
        {
            engine.Evaluate($"ids(() => {source}.{method}({recognized}))").AsString()
                .Should().Be(engine.Evaluate($"ids(() => {source}.{method}({called}))").AsString());
        }
    }

    [Test]
    public void OnlyTheSamePropertyOfBothParametersIsRecognized([Range(0, 9)] int function)
    {
        var engine = new Engine();
        IsRecognized(engine, _functions[function].Function).Should().Be(_functions[function].Recognized);
    }

    private static bool IsRecognized(Engine engine, string function)
        => SortExtensions.GetDirectOrder(engine, (ICallable) engine.Evaluate($"({function})"), 3) != ParameterDifference.None;

    [Test]
    public void AGetterRunsAsOftenAsTheFunctionReadsIt()
    {
        var engine = new Engine();
        engine.Execute("""
            var reads;
            function count(f) {
                reads = 0;
                [3, 1, 2, 5, 4].map(p => ({ get price() { reads++; return p; } })).sort(f);
                return reads;
            }
            """);

        engine.Evaluate("count((a, b) => a.price - b.price)").Should().Be(engine.Evaluate("count((a, b) => +a.price - b.price)"));
        engine.Evaluate("reads").AsNumber().Should().BeGreaterThan(5);
    }

    /// <summary>The engine does not know how a host object answers a read, whatever its stored property says.</summary>
    [Test]
    public void AHostObjectAnswersEachRead()
    {
        var engine = new Engine();
        var host = new NegatingObject(engine);
        host.Set("price", 2);
        engine.SetValue("host", host);

        engine.Evaluate("[{ price: 1 }, host, { price: 3 }].sort((a, b) => a.price - b.price).indexOf(host)").AsNumber().Should().Be(0);
        host.Reads.Should().BeGreaterThan(0);
    }

    [Test]
    public void AResolverThatWatchesObjectsSeesEachRead()
    {
        var resolver = new NegatingResolver();
        var engine = new Engine(options => options.SetReferenceResolver(resolver, ReferenceResolverInterests.ObjectPropertyBase));

        IsRecognized(engine, "(a, b) => a.price - b.price").Should().BeFalse();
        IsRecognized(engine, "(a, b) => a - b").Should().BeTrue();

        engine.Execute("var prices = [{ price: 1 }, { price: 3 }, { price: 2 }].sort((a, b) => a.price - b.price);");
        resolver.Reads.Should().BeGreaterThan(0);
        engine.Evaluate("JSON.stringify(prices)").AsString().Should().Be("""[{"price":3},{"price":2},{"price":1}]""");
    }

    [Test]
    public void AResolverForOtherReadsChangesNothing()
    {
        var engine = new Engine(options => options.SetReferenceResolver(new NegatingResolver(), ReferenceResolverInterests.NullishPropertyBase));

        IsRecognized(engine, "(a, b) => a.price - b.price").Should().BeTrue();
    }

    /// <summary>A value that the host computes on the first read is not there yet, so the function is called and reads it.</summary>
    [Test]
    public void ALazyValueIsComputedByTheFunction()
    {
        var computed = 0;
        var layout = JsObjectLayout.CreateBuilder().AddLazy("price", (_, _) => JsNumber.Create(++computed)).Build();
        var engine = new Engine();
        engine.SetValue("lazy", JsObject.Create(engine, layout, [null], null));

        engine.Evaluate("[{ price: 2 }, lazy].sort((a, b) => a.price - b.price)[0] === lazy").AsBoolean().Should().BeTrue();
        computed.Should().Be(1);
    }

    private sealed class NegatingObject(Engine engine) : ObjectInstance(engine)
    {
        public int Reads { get; private set; }

        public override JsValue Get(JsValue property, JsValue receiver)
        {
            Reads++;
            var value = base.Get(property, receiver);
            return value.IsNumber() ? JsNumber.Create(-value.AsNumber()) : value;
        }
    }

    private sealed class NegatingResolver : IReferenceResolver
    {
        public int Reads { get; private set; }

        public bool TryUnresolvableReference(Engine engine, Reference reference, out JsValue value)
        {
            value = JsValue.Undefined;
            return false;
        }

        public bool TryPropertyReference(Engine engine, Reference reference, ref JsValue value)
        {
            if (reference.ReferencedName.ToString() != "price")
            {
                return false;
            }

            Reads++;
            value = JsNumber.Create(-reference.Base.AsObject().Get("price").AsNumber());
            return true;
        }

        public bool TryGetCallable(Engine engine, object callee, out JsValue value)
        {
            value = JsValue.Undefined;
            return false;
        }

        public bool CheckCoercible(JsValue value) => false;
    }
}
