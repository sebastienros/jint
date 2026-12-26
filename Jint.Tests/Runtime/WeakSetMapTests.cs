using Jint.Native;
using Jint.Runtime;

namespace Jint.Tests.Runtime;

public class WeakSetMapTests
{
    [Fact]
    public void WeakMapShouldThrowWhenCalledWithoutNew()
    {
        var engine = new Engine();
        var e = Invoking(() => engine.Execute("{ const m = new WeakMap(); WeakMap.call(m,[]); }")).Should().ThrowExactly<JavaScriptException>().Which;
        e.Message.Should().Be("Constructor WeakMap requires 'new'");
    }

    [Fact]
    public void WeakSetShouldThrowWhenCalledWithoutNew()
    {
        var engine = new Engine();
        var e = Invoking(() => engine.Execute("{ const s = new WeakSet(); WeakSet.call(s,[]); }")).Should().ThrowExactly<JavaScriptException>().Which;
        e.Message.Should().Be("Constructor WeakSet requires 'new'");
    }

    public static TheoryData<JsValue> PrimitiveKeys = new()
    {
        JsValue.Null,
        JsValue.Undefined,
        0,
        100.04,
        double.NaN,
        "hello",
        true
    };

    [Theory]
    [MemberData(nameof(PrimitiveKeys))]
    public void WeakSetAddShouldThrowForPrimitiveKey(JsValue key)
    {
        var engine = new Engine();
        var weakSet = new JsWeakSet(engine);

        var e = Invoking(() => weakSet.WeakSetAdd(key)).Should().ThrowExactly<JavaScriptException>().Which;
        e.Message.Should().StartWith("WeakSet value must be an object or symbol, got ");

        weakSet.WeakSetHas(key).Should().BeFalse();
    }

    [Theory]
    [MemberData(nameof(PrimitiveKeys))]
    public void WeakMapSetShouldThrowForPrimitiveKey(JsValue key)
    {
        var engine = new Engine();
        var weakMap = new JsWeakMap(engine);

        var e = Invoking(() => weakMap.WeakMapSet(key, new JsObject(engine))).Should().ThrowExactly<JavaScriptException>().Which;
        e.Message.Should().StartWith("WeakMap key must be an object, got ");

        weakMap.WeakMapHas(key).Should().BeFalse();
    }

    [Fact]
    public void AKeyKeepsTheValuesOfManyWeakMapsApart()
    {
        new Engine().Evaluate("""
            var result = [];
            for (var key of [{}, [], () => {}, new Proxy({}, {}), Symbol(), Symbol.iterator, Object.freeze({})]) {
                var maps = Array.from({ length: 40 }, () => new WeakMap());
                maps.forEach((map, i) => map.set(key, i));
                maps.forEach((map, i) => { if (i % 3 === 0) map.delete(key); });
                maps.forEach((map, i) => { if (i % 6 === 0) map.set(key, -i); });
                result.push(maps.every((map, i) => {
                    var present = i % 3 !== 0 || i % 6 === 0;
                    return map.has(key) === present
                        && map.get(key) === (present ? (i % 6 === 0 ? -i : i) : undefined)
                        && map.delete(key) === present
                        && !map.has(key);
                }));
            }
            result.join();
            """).AsString().Should().Be("true,true,true,true,true,true,true");
    }

    [Fact]
    public void AWellKnownSymbolAsAKeyDoesNotCarryItsValueToAnotherEngine()
    {
        const string Script = "var map = new WeakMap(); var before = map.has(Symbol.iterator); map.set(Symbol.iterator, 1); before";

        new Engine().Evaluate(Script).AsBoolean().Should().BeFalse();
        new Engine().Evaluate(Script).AsBoolean().Should().BeFalse();
    }

    /// <summary>
    /// The value is stored on its key, beside the symbol properties. Those are replaced as a whole when an intrinsic
    /// fills in its properties on first use.
    /// </summary>
    [Theory]
    [InlineData("Math")]
    [InlineData("JSON")]
    [InlineData("Array.prototype")]
    [InlineData("Promise")]
    public void AKeyKeepsItsValuesWhenItsPropertiesAreCreated(string key)
    {
        new Engine().Evaluate($$"""
            class ReturnsItsArgument { constructor(o) { return o; } }
            class Stamp extends ReturnsItsArgument { #value = 2; static read(o) { return o.#value; } }

            var map = new WeakMap();
            map.set({{key}}, 1);
            new Stamp({{key}});
            var symbols = Object.getOwnPropertySymbols({{key}}).length;
            [map.get({{key}}), Stamp.read({{key}}), symbols > 0].join();
            """).AsString().Should().Be("1,2,true");
    }

    [Fact]
    public void TheGlobalObjectKeepsItsValuesWhenASnapshotIsRestored()
    {
        var engine = new Engine();
        var snapshot = engine.Advanced.CaptureGlobalSnapshot();
        var map = engine.Evaluate("globalThis[Symbol()] = 2; new WeakMap([[globalThis, 1]])");

        engine.Advanced.RestoreGlobalSnapshot(snapshot);

        engine.Evaluate("Object.getOwnPropertySymbols(globalThis).length").AsNumber().Should().Be(0);
        engine.Invoke(engine.Evaluate("map => map.get(globalThis)"), map).AsNumber().Should().Be(1);
    }

    [Fact]
    public void ScriptDoesNotSeeThatAnObjectIsAKey()
    {
        new Engine().Evaluate("""
            var key = { a: 1 };
            new WeakMap().set(key, 2);
            [Reflect.ownKeys(key), JSON.stringify(key), Reflect.ownKeys({ ...key }), Reflect.ownKeys(Object.assign({}, key))].join(' ');
            """).AsString().Should().Be("a {\"a\":1} a a");
    }

    [Fact]
    public void WeakSetWithInteropObject()
    {
        var engine = new Engine(options => options.Interop.TrackObjectWrapperIdentity = true);

        engine.SetValue("context", new { Item = new Item { Value = "Test" } });

        engine.Evaluate(@"
		    var set1 = new WeakSet();
		    set1.add(context.Item);
		    return set1.has(context.Item);
	    ").Should().BeTrue();

        engine.Evaluate(@"
		    var item = context.Item;
		    var set2 = new WeakSet();
		    set2.add(item);
		    return set2.has(item);
    	").Should().BeTrue();
    }

    [Fact]
    public void RecentObjectWrapperCacheMaintainsIdentityForRepeatedWraps()
    {
        var engine = new Engine(options => options.Interop.CacheRecentObjectWrappers = true);

        engine.SetValue("context", new { Item = new Item { Value = "Test" } });

        engine.Evaluate("return context.Item === context.Item;").Should().BeTrue();

        engine.Evaluate(@"
		    var set1 = new WeakSet();
		    set1.add(context.Item);
		    return set1.has(context.Item);
	    ").Should().BeTrue();
    }

    [Fact]
    public void RecentObjectWrapperCacheIsBounded()
    {
        var engine = new Engine(options => options.Interop.CacheRecentObjectWrappers = true);

        var items = new List<Item>();
        for (var i = 0; i < 16; i++)
        {
            items.Add(new Item { Value = i.ToString() });
        }

        engine.SetValue("items", items);

        // touching more distinct objects than the cache holds must stay correct (oldest evicted)
        engine.Evaluate(@"
		    for (var i = 0; i < 16; i++) {
		      if (items[i].Value !== '' + i) {
		        return false;
		      }
		    }
		    return items[15] === items[15];
	    ").Should().BeTrue();
    }

    [Fact]
    public void StringifyWithoutCircularReferences()
    {
        var parent = new Parent { Value = "Parent" };
        var child = new Child { Value = "Child" };
        parent.Child = child;
        child.Parent = parent;

        var engine = new Engine(options => options.Interop.TrackObjectWrapperIdentity = true);

        engine.SetValue("context", new { Parent = parent });

        engine.Execute(@"
		    function stringifyWithoutCircularReferences(obj, setConstructor) {
		      var getCircularReplacer = () => {
			    var seen = new setConstructor();
			    return (key, value) => {
			      if (typeof value === ""object"" && value !== null) {
				    if (seen.has(value)) {
				      return undefined;
				    }
				    seen.add(value);
			      }
			      return value;
			    };
		      };
		      return JSON.stringify(obj, getCircularReplacer());
		    }
	    ");

        // If I use Set, everything works as expected
        const string Expected = "{\"Value\":\"Parent\",\"Child\":{\"Value\":\"Child\"}}";
        engine.Evaluate("stringifyWithoutCircularReferences(context.Parent, Set)").Should().Be(Expected);

        // With WeakSet I get an error
        engine.Evaluate("stringifyWithoutCircularReferences(context.Parent, WeakSet)").Should().Be(Expected);
    }

    private class Item
    {
        public string Value { get; set; }
    }

    private class Parent
    {
        public string Value { get; set; }
        public Child Child { get; set; }
    }

    private class Child
    {
        public string Value { get; set; }
        public Parent Parent { get; set; }
    }
}
