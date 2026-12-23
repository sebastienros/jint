using Jint.Native;
using Jint.Native.Json;
using Jint.Native.Object;
using Jint.Runtime;

namespace Jint.Tests.Runtime;

public class JsonSerializerTests
{
    [Fact]
    public void CanStringifyBasicTypes()
    {
        using var engine = new Engine();
        var serializer = new JsonSerializer(engine);

        serializer.Serialize(JsValue.Null).ToString().Should().Be("null");
        serializer.Serialize(JsBoolean.True).ToString().Should().Be("true");
        serializer.Serialize(JsBoolean.False).ToString().Should().Be("false");
        serializer.Serialize(new JsString("")).ToString().Should().Be("\"\"");
        serializer.Serialize(new JsString("abc")).ToString().Should().Be("\"abc\"");
        serializer.Serialize(new JsNumber(1)).ToString().Should().Be("1");
        serializer.Serialize(new JsNumber(0.5)).ToString().Should().Be("0.5");
        serializer.Serialize(new JsObject(engine)).ToString().Should().Be("{}");
        serializer.Serialize(new JsArray(engine)).ToString().Should().Be("[]");

        serializer.Serialize(JsValue.Undefined).Should().BeSameAs(JsValue.Undefined);
    }

    [Fact]
    public void EmptyObjectHasNoLineBreakWithSpaceDefined()
    {
        using var engine = new Engine();
        var serializer = new JsonSerializer(engine);
        serializer.Serialize(new JsObject(engine), JsValue.Undefined, new JsString("  ")).ToString().Should().Be("{}");
    }

    [Fact]
    public void EmptyArrayHasNoLineBreakWithSpaceDefined()
    {
        using var engine = new Engine();
        var serializer = new JsonSerializer(engine);
        serializer.Serialize(new JsArray(engine), JsValue.Undefined, new JsString("  ")).ToString().Should().Be("[]");
    }

    [Fact]
    public void StringCharactersGetEscaped()
    {
        using var engine = new Engine();
        var serializer = new JsonSerializer(engine);

        string actual = serializer.Serialize(new JsString("\"\\\t\r\n\f\r\b\ud834")).ToString();
        actual.Should().Be("\"\\\"\\\\\\t\\r\\n\\f\\r\\b\\ud834\"");
    }

    [Fact]
    public void JsonStringOutputIsIndentedWhenSpacerDefined()
    {
        using var engine = new Engine();
        var serializer = new JsonSerializer(engine);

        JsObject instance = new JsObject(engine);
        instance["a"] = "b";
        instance["b"] = 2;
        instance["c"] = new JsArray(engine, [new JsNumber(4), new JsNumber(5), new JsNumber(6)]);
        instance["d"] = true;

        string actual = serializer.Serialize(instance, JsValue.Undefined, new JsNumber(2)).ToString();
        actual.Should().Be("{\n  \"a\": \"b\",\n  \"b\": 2,\n  \"c\": [\n    4,\n    5,\n    6\n  ],\n  \"d\": true\n}");
    }

    [Fact]
    public void JsonStringOutputIsCompactWithoutSpacer()
    {
        using var engine = new Engine();
        var serializer = new JsonSerializer(engine);

        JsObject instance = new JsObject(engine);
        instance["a"] = "b";
        instance["b"] = 2;
        instance["c"] = new JsArray(engine, [new JsNumber(4), new JsNumber(5), new JsNumber(6)]);
        instance["d"] = true;

        string actual = serializer.Serialize(instance, JsValue.Undefined, JsValue.Undefined).ToString();
        actual.Should().Be("{\"a\":\"b\",\"b\":2,\"c\":[4,5,6],\"d\":true}");
    }

    [Fact]
    public void ArrayWithUndefinedWillBeNull()
    {
        using var engine = new Engine();
        var serializer = new JsonSerializer(engine);

        JsArray array = new JsArray(engine, [JsValue.Undefined, new JsNumber(42)]);
        string actual = serializer.Serialize(array, JsValue.Undefined, JsValue.Undefined).ToString();
        actual.Should().Be("[null,42]");
    }

    [Fact]
    public void ObjectPropertyWithUndefinedWillBeSkipped()
    {
        using var engine = new Engine();
        var serializer = new JsonSerializer(engine);

        JsObject instance = new JsObject(engine);
        instance["a"] = JsValue.Undefined;
        instance["b"] = 42;
        string actual = serializer.Serialize(instance, JsValue.Undefined, JsValue.Undefined).ToString();
        actual.Should().Be("{\"b\":42}");
    }

    [Fact]
    public void NonStringObjectKeyWillSerializedAsString()
    {
        using var engine = new Engine();
        var serializer = new JsonSerializer(engine);

        JsObject instance = new JsObject(engine);
        instance[JsValue.Undefined] = 10;
        instance[JsValue.Null] = 21;
        instance[new JsNumber(10)] = 42;
        string actual = serializer.Serialize(instance, JsValue.Undefined, JsValue.Undefined).ToString();
        actual.Should().Be("{\"10\":42,\"undefined\":10,\"null\":21}");
    }

    [Fact]
    public void InfinityAndNaNGetsSerializedAsNull()
    {
        using var engine = new Engine();
        var serializer = new JsonSerializer(engine);
        JsArray array = new JsArray(engine, [JsNumber.DoubleNegativeInfinity, JsNumber.DoublePositiveInfinity, JsNumber.DoubleNaN]);
        string actual = serializer.Serialize(array, JsValue.Undefined, JsValue.Undefined).ToString();
        actual.Should().Be("[null,null,null]");
    }

    [Fact]
    public void ArrayAsReplacedDictatesPropertiesToSerializer()
    {
        using var engine = new Engine();
        var serializer = new JsonSerializer(engine);

        JsObject instance = new JsObject(engine);
        instance["a"] = 21;
        instance["b"] = 42;
        JsValue replacer = new JsArray(engine, [new JsString("b"), new JsString("z")]);
        string actual = serializer.Serialize(instance, replacer, JsValue.Undefined).ToString();
        actual.Should().Be("{\"b\":42}");
    }

    [Theory]
    [InlineData("test123\n456", "\"test123\\n456\"")]
    [InlineData("test123456\n", "\"test123456\\n\"")]
    [InlineData("\u0002test\u0002", "\"\\u0002test\\u0002\"")]
    [InlineData("\u0002tes\tt\u0002", "\"\\u0002tes\\tt\\u0002\"")]
    [InlineData("t\u0002est\u0002", "\"t\\u0002est\\u0002\"")]
    [InlineData("test😀123456\n", "\"test😀123456\\n\"")]
    public void JsonStringEncodingFormatsContentCorrectly(string inputString, string expectedOutput)
    {
        using var engine = new Engine();
        var serializer = new JsonSerializer(engine);

        string actual = serializer.Serialize(new JsString(inputString)).ToString();
        actual.Should().Be(expectedOutput);
    }

    [Fact]
    public void ReplacerArrayOverParsedShapedRecordsUsesPropertyListOrder()
    {
        // A replacer array installs a PropertyList that dictates both the key set and their order,
        // so shape-mode objects must take the generic path.
        using var engine = new Engine();
        var ok = engine.Evaluate("""
            var a = JSON.parse('[{"a":1,"b":2,"c":3},{"a":4,"b":5,"c":6}]');
            JSON.stringify(a, ["b", "a"]) === '[{"b":2,"a":1},{"b":5,"a":4}]';
            """).AsBoolean();

        ok.Should().BeTrue();
    }

    [Fact]
    public void ToJsonOnShapedObjectIsInvoked()
    {
        using var engine = new Engine();
        var ok = engine.Evaluate("""
            var a = JSON.parse('[{"x":1,"y":2},{"x":3,"y":4}]');
            a[0].toJSON = function (k) { return 'record-' + k; };
            JSON.stringify(a) === '["record-0",{"x":3,"y":4}]';
            """).AsBoolean();

        ok.Should().BeTrue();
    }

    [Fact]
    public void ToJsonMutatingShapedHolderMidSerializationFallsBackSafely()
    {
        // A member value's toJSON deopts the holder mid-serialization (delete converts it to
        // dictionary mode); the remaining snapshotted keys must be read live like the generic path
        // reads its snapshotted key list — the removed key serializes as absent.
        using var engine = new Engine();
        var ok = engine.Evaluate("""
            var o = JSON.parse('{"a":1,"b":2,"c":3}');
            o.b = { toJSON: function () { delete o.c; o.a = 100; return 'B'; } };
            JSON.stringify(o) === '{"a":1,"b":"B"}';
            """).AsBoolean();

        ok.Should().BeTrue();
    }

    [Fact]
    public void ShapedAndDictionaryObjectsSerializeIdentically()
    {
        using var engine = new Engine();
        var ok = engine.Evaluate("""
            var shaped = JSON.parse('{"a":1,"b":"x","c":[1,2],"d":{"e":null},"f":1.5,"g":true}');
            var dict = JSON.parse('{"a":1,"b":"x","c":[1,2],"d":{"e":null},"f":1.5,"g":true}');
            delete dict.g;              // deopts to dictionary mode
            dict.g = true;              // re-added at the same (last) position
            JSON.stringify(shaped) === JSON.stringify(dict)
                && JSON.stringify(shaped, null, 2) === JSON.stringify(dict, null, 2)
                && JSON.stringify(shaped) === '{"a":1,"b":"x","c":[1,2],"d":{"e":null},"f":1.5,"g":true}';
            """).AsBoolean();

        ok.Should().BeTrue();
    }

    [Fact]
    public void UnserializableShapedMembersAreSkipped()
    {
        using var engine = new Engine();
        var ok = engine.Evaluate("""
            var o = JSON.parse('{"a":1,"b":2}');
            o.fn = function () {};      // stays shaped: post-parse adds transition the shape
            o.u = undefined;
            JSON.stringify(o) === '{"a":1,"b":2}';
            """).AsBoolean();

        ok.Should().BeTrue();
    }

    [Fact]
    public void ShapedObjectWithDigitLeadingKeyFallsBackToSpecOrder()
    {
        // A digit-leading key added post-parse lives in the shape, but own-key order places integer
        // indices first, which slot order cannot express — stringify must fall back and sort.
        using var engine = new Engine();
        var ok = engine.Evaluate("""
            var o = JSON.parse('{"b":1,"c":2}');
            o['3'] = 3;
            JSON.stringify(o) === '{"3":3,"b":1,"c":2}' && Object.keys(o).join() === '3,b,c';
            """).AsBoolean();

        ok.Should().BeTrue();
    }

    [Fact]
    public void AReusedSerializerDoesNotCarryReplacerOrSpaceIntoTheNextCall()
    {
        // JSON.stringify allocates a serializer per call, but the type is public and a host may hold one.
        using var engine = new Engine();
        var serializer = new JsonSerializer(engine);

        var instance = new JsObject(engine);
        instance["a"] = 21;
        instance["b"] = 42;

        var replacerArray = new JsArray(engine, [new JsString("b")]);
        serializer.Serialize(instance, replacerArray, new JsNumber(2)).ToString().Should().Be("{\n  \"b\": 42\n}");
        serializer.Serialize(instance).ToString().Should().Be("{\"a\":21,\"b\":42}");

        var replacerFunction = engine.Evaluate("(function (k, v) { return k === 'a' ? undefined : v; })");
        serializer.Serialize(instance, replacerFunction, JsValue.Undefined).ToString().Should().Be("{\"b\":42}");
        serializer.Serialize(instance).ToString().Should().Be("{\"a\":21,\"b\":42}");
    }

    [Fact]
    public void ReplacerFunctionAppliesToShapedObjects()
    {
        using var engine = new Engine();
        var ok = engine.Evaluate("""
            var a = JSON.parse('[{"a":1,"b":2},{"a":3,"b":4}]');
            JSON.stringify(a, function (k, v) { return k === 'b' ? undefined : v; }) === '[{"a":1},{"a":3}]';
            """).AsBoolean();

        ok.Should().BeTrue();
    }

    private const string TracedPrelude = """
        function traced(target, log, name) {
            var prefix = name ? name + ' ' : '';
            var handler = {};
            ['getPrototypeOf', 'setPrototypeOf', 'isExtensible', 'preventExtensions', 'getOwnPropertyDescriptor',
                'defineProperty', 'has', 'get', 'set', 'deleteProperty', 'ownKeys'].forEach(function (trap) {
                handler[trap] = function (t, key) {
                    log.push(prefix + (trap === 'getOwnPropertyDescriptor' ? 'gopd' : trap) + (typeof key === 'string' ? ' ' + key : ''));
                    return Reflect[trap].apply(null, arguments);
                };
            });
            return new Proxy(target, handler);
        }
        function run(value, log, replacer, space) {
            try { JSON.stringify(value, replacer, space); return 'no error'; } catch (e) { return e.name + ': ' + log.join(); }
        }
        function space(s) { return JSON.stringify([1], null, s); }

        """;

    /// <summary>
    /// SerializeJSONObject and SerializeJSONArray look for the value on the stack in step 1, before they list its
    /// keys or read its length (https://tc39.es/ecma262/#sec-serializejsonobject,
    /// https://tc39.es/ecma262/#sec-serializejsonarray). The expected traces are what Node prints.
    /// </summary>
    [Theory]
    [InlineData("var log = [], t = {}; t[0] = traced(t, log); run(t, log)",
        "TypeError: get toJSON,ownKeys,gopd 0,get 0,get toJSON")] // object
    [InlineData("var log = [], t = []; t[0] = traced(t, log); run(t, log)",
        "TypeError: get toJSON,get length,get 0,get toJSON")] // array
    [InlineData("var log = [], t = {}; t.a = traced(t, log); run(t.a, log, null, 2)",
        "TypeError: get toJSON,ownKeys,gopd a,get a,get toJSON")] // indented
    [InlineData("""
        var log = [], a = {}, b = [], c = {};
        var A = traced(a, log, 'A'), B = traced(b, log, 'B'), C = traced(c, log, 'C');
        a.b = B; b[0] = C; c.a = A;
        run(A, log)
        """,
        "TypeError: A get toJSON,A ownKeys,A gopd b,A get b,B get toJSON,B get length,B get 0,C get toJSON,C ownKeys,C gopd a,C get a,A get toJSON")] // several objects
    [InlineData("var log = [], t = { x: 1 }, p = traced(t, log); t.y = { toJSON(k) { log.push('toJSON ' + k); return p; } }; run(p, log)",
        "TypeError: get toJSON,ownKeys,gopd x,gopd y,get x,get y,toJSON y")] // toJSON result, object
    [InlineData("var log = [], t = [], p = traced(t, log); t[0] = { toJSON(k) { log.push('toJSON ' + k); return p; } }; run(p, log)",
        "TypeError: get toJSON,get length,get 0,toJSON 0")] // toJSON result, array
    [InlineData("var log = [], t = { a: 1 }, p = traced(t, log); run(p, log, function (k, v) { log.push('replacer ' + k); return k === 'a' ? p : v; })",
        "TypeError: get toJSON,replacer ,ownKeys,gopd a,get a,replacer a")] // replacer result, object
    [InlineData("var log = [], t = [1], p = traced(t, log); run(p, log, function (k, v) { log.push('replacer ' + k); return k === '0' ? p : v; })",
        "TypeError: get toJSON,replacer ,get length,get 0,replacer 0")] // replacer result, array
    [InlineData("var log = [], t = { b: 1 }, p = traced(t, log); t.a = p; run(p, log, ['a'])",
        "TypeError: get toJSON,get a,get toJSON")] // replacer array
    [InlineData("""
        var log = [];
        var p = new Proxy([], {
            get(t, k) {
                if (k === 'length') { log.push('length'); return { valueOf() { log.push('valueOf'); return 1; } }; }
                if (k === '0') return p;
            }
        });
        run(p, log)
        """,
        "TypeError: length,valueOf")] // length coercion
    public void CycleIsFoundBeforeItIsRead(string script, string expected)
    {
        using var engine = new Engine();
        engine.Evaluate(TracedPrelude + script).AsString().Should().Be(expected);
    }

    /// <summary>
    /// The length is read once, for the first visit. It comes from <c>Length</c> itself, which no verifier checks, so the
    /// count is the same with host-contract verification on.
    /// </summary>
    [Fact]
    public void CycleThroughAHostArrayLikeIsFoundBeforeItsLengthIsRead()
    {
        using var engine = new Engine();

        var list = new CountingList(engine);
        list.Item = list;
        Invoking(() => new JsonSerializer(engine).Serialize(list)).Should().ThrowExactly<JavaScriptException>()
            .WithMessage("Cyclic reference detected.");
        list.LengthReads.Should().Be(1);
    }

    /// <summary>
    /// The keys are listed once, for the first visit. No verifier lists them, so the count is the same with
    /// host-contract verification on.
    /// </summary>
    [Fact]
    public void CycleThroughAHostObjectIsFoundBeforeItsKeysAreListed()
    {
        using var engine = new Engine();

        var keyed = new CountingKeys(engine);
        keyed.Set("self", keyed);
        Invoking(() => new JsonSerializer(engine).Serialize(keyed)).Should().ThrowExactly<JavaScriptException>()
            .WithMessage("Cyclic reference detected.");
        keyed.KeyReads.Should().Be(1);
    }

    /// <summary>
    /// Every way out of a container takes it off the stack again: one left behind would make its next appearance
    /// a cycle, and one taken off twice would hide a real one.
    /// </summary>
    [Fact]
    public void EveryContainerLeavesTheStackAsItFoundIt()
    {
        using var engine = new Engine();
        const string Containers = """
            var s = { x: 1 }, e = {}, a = [], n = [1], d = { b: 1, 3: 2 }, u = { f: undefined }, g = Object.create(null);
            g.k = 1;
            var px = new Proxy({ q: 1 }, {}), pe = new Proxy({}, {}), pa = new Proxy([], {});
            var all = [[s, s], [e, e], [a, a], [n, n], [d, d], [u, u], [g, g], [px, px], [pe, pe], [pa, pa]];

            """;
        const string Expected =
            "[[{\"x\":1},{\"x\":1}],[{},{}],[[],[]],[[1],[1]],[{\"3\":2,\"b\":1},{\"3\":2,\"b\":1}],[{},{}],[{\"k\":1},{\"k\":1}],[{\"q\":1},{\"q\":1}],[{},{}],[[],[]]]";

        engine.Evaluate(Containers + "JSON.stringify(all)").AsString().Should().Be(Expected);
        engine.Evaluate("JSON.stringify([s, s, e, e, { y: s, x: s }], ['x']) + JSON.stringify([s, s, e, e], [])").AsString()
            .Should().Be("[{\"x\":1},{\"x\":1},{},{},{\"x\":{\"x\":1}}][{},{},{},{}]");

        // Each of them, once left, still counts as an ancestor of nothing but its own members.
        engine.Evaluate("""
            [s, e, n, d, u, g].map(function (c) {
                var inner = Array.isArray(c) ? c.slice() : Object.assign({}, c);
                inner[Array.isArray(c) ? 1 : 'z'] = [{}, [], { 1: 1 }, inner];
                try { return JSON.stringify(inner); } catch (e) { return e.name; }
            }).join()
            """).AsString().Should().Be("TypeError,TypeError,TypeError,TypeError,TypeError,TypeError");
    }

    /// <summary>
    /// The shape-mode arm does not enter or leave a container itself: one it serializes, and one it refuses and
    /// hands to the generic path, are each entered once and left once by its caller. A key that starts with a digit
    /// outside 0-9 is what keeps an object shaped and still makes the arm refuse it.
    /// </summary>
    [Fact]
    public void AShapedObjectIsEnteredAndLeftOnce()
    {
        using var engine = new Engine();
        engine.Execute("""
            var one = JSON.parse('{"a":1}');
            var skipped = { f: undefined };
            var refused = { b: 1, '\u0663': 2 };
            var none = Object.fromEntries([]);
            var shaped = [one, skipped, refused, none];
            """);

        foreach (var name in new[] { "one", "skipped", "refused", "none" })
        {
            engine.Advanced.HasSharedShape((ObjectInstance) engine.GetValue(name)).Should().BeTrue(name);
        }

        engine.Evaluate("JSON.stringify([one, one, skipped, skipped, refused, refused, none, none])").AsString()
            .Should().Be("[{\"a\":1},{\"a\":1},{},{},{\"b\":1,\"\u0663\":2},{\"b\":1,\"\u0663\":2},{},{}]");

        engine.Evaluate("""
            shaped.map(function (c) {
                var copy = [c, c];
                c.z = [copy, c];
                try { return JSON.stringify(c); } catch (e) { return e.name; }
            }).join()
            """).AsString().Should().Be("TypeError,TypeError,TypeError,TypeError");
    }

    [Fact]
    public void AReusedSerializerForgetsAContainerWhoseReadThrew()
    {
        using var engine = new Engine();
        var serializer = new JsonSerializer(engine);
        engine.Execute("""
            var fail = true;
            var list = new Proxy([1], { get(t, k) { if (fail && k === 'length') throw new RangeError('length'); return t[k]; } });
            var keyed = new Proxy({ a: 1 }, { ownKeys(t) { if (fail) throw new RangeError('keys'); return Reflect.ownKeys(t); } });
            """);

        foreach (var name in new[] { "list", "keyed" })
        {
            var value = engine.GetValue(name);
            engine.Execute("fail = true");
            Invoking(() => serializer.Serialize(value)).Should().ThrowExactly<JavaScriptException>();
            engine.Execute("fail = false");
            serializer.Serialize(value, JsValue.Undefined, new JsNumber(1)).AsString()
                .Should().Be(name == "list" ? "[\n 1\n]" : "{\n \"a\": 1\n}");
        }
    }

    /// <summary>
    /// <c>space</c> is unwrapped only when it has a [[NumberData]] or [[StringData]] internal slot
    /// (https://tc39.es/ecma262/#sec-json.stringify step 6). The expected values are what Node prints.
    /// </summary>
    [Theory]
    [InlineData("[new Number(2), new Proxy(new Number(2), {}), new Proxy(new String('--'), {})].map(space)",
        """["[\n  1\n]","[1]","[1]"]""")] // proxy
    [InlineData("var log = []; [space(traced(new Number(2), log)), space(traced(new String('--'), log)), log.join()]",
        """["[1]","[1]",""]""")] // no trap runs
    [InlineData("var r = Proxy.revocable(new Number(2), {}); r.revoke(); [space(r.proxy)]",
        """["[1]"]""")] // revoked proxy
    [InlineData("[new Proxy(Number.prototype, {}), new Proxy(new Proxy(new Number(2), {}), {})].map(space)",
        """["[1]","[1]"]""")] // proxy of a prototype or a proxy
    [InlineData("[Number.prototype, String.prototype].map(space)",
        """["[1]","[1]"]""")] // prototypes
    [InlineData("Number.prototype.valueOf = function () { return 3; }; String.prototype.toString = function () { return '#'; }; [Number.prototype, String.prototype].map(space)",
        """["[\n   1\n]","[\n#1\n]"]""")] // prototypes, overridden
    [InlineData("[Object.create(Number.prototype), Object.create(String.prototype), Object.create(new Number(2)), Object.create(new String('--'))].map(space)",
        """["[1]","[1]","[1]","[1]"]""")] // inherited
    [InlineData("class N extends Number {} class S extends String {} [new N(2), new S('--'), new Proxy(new N(2), {}), new Proxy(new S('--'), {})].map(space)",
        """["[\n  1\n]","[\n--1\n]","[1]","[1]"]""")] // subclasses
    [InlineData("[new Boolean(true), Object(2n), Object(Symbol()), { valueOf() { return 2; } }, [2]].map(space)",
        """["[1]","[1]","[1]","[1]","[1]"]""")] // other objects
    [InlineData("""
        var log = [];
        function overridden(b) {
            b.valueOf = function () { log.push('valueOf'); return 1; };
            b.toString = function () { log.push('toString'); return '-'; };
            return b;
        }
        [space(overridden(new Number(2))), space(overridden(new String('--'))), log.join()]
        """,
        """["[\n 1\n]","[\n-1\n]","valueOf,toString"]""")] // overridden conversion
    [InlineData("""
        var log = [];
        function overridden(b) {
            b.valueOf = function () { log.push('valueOf'); return {}; };
            b.toString = function () { log.push('toString'); return {}; };
            return b;
        }
        [new Number(2), new String('--')].map(function (b) { try { return space(overridden(b)); } catch (e) { return e.name; } }).concat(log.join())
        """,
        """["TypeError","TypeError","valueOf,toString,toString,valueOf"]""")] // failing conversion
    [InlineData("""
        var log = [];
        var number = new Number(2); number.valueOf = function () { log.push('space'); return 0; };
        var item = new String('a'); item.toString = function () { log.push('replacer'); return 'a'; };
        [JSON.stringify({ a: 1 }, [item], number), log.join()]
        """,
        """["{\"a\":1}","replacer,space"]""")] // after the replacer
    public void SpaceIsUnwrappedByItsSlot(string script, string expected)
    {
        using var engine = new Engine();
        engine.SetValue("evaluated", engine.Evaluate(TracedPrelude + script));
        engine.Evaluate("JSON.stringify(evaluated)").AsString().Should().Be(expected);
    }

    [Fact]
    public void SpaceOfAnotherRealmIsUnwrappedByItsSlot()
    {
        using var engine = new Engine();
        engine.SetValue("other", engine._host.CreateRealm().GlobalObject);

        engine.Evaluate("""
            [new other.Number(2), new other.String('--'), other.Number.prototype, other.String.prototype,
                new other.Proxy(new other.Number(2), {}), new Proxy(new other.String('--'), {})]
                .map(function (s) { return JSON.stringify([1], null, s); }).join('|')
            """).AsString().Should().Be("[\n  1\n]|[\n--1\n]|[1]|[1]|[1]|[1]");
    }

    // LengthOfArrayLike (https://tc39.es/ecma262/#sec-lengthofarraylike): a negative length is an empty array, and a fraction is
    // cut off. A real array has no such length, but a Proxy of one can answer anything.
    [Theory]
    [InlineData("-1", "[]")]
    [InlineData("-4294967290", "[]")]
    [InlineData("-Infinity", "[]")]
    [InlineData("-0.5", "[]")]
    [InlineData("NaN", "[]")]
    [InlineData("undefined", "[]")]
    [InlineData("1.9", "[\"a\"]")]
    [InlineData("'2'", "[\"a\",\"b\"]")]
    [InlineData("{ valueOf() { return 4; } }", "[\"a\",\"b\",\"c\",null]")]
    public void LengthOfAnArrayIsReadAsLengthOfArrayLike(string length, string expected)
    {
        using var engine = new Engine();

        engine.Evaluate(ArrayOfLength(length) + "JSON.stringify(array)").AsString().Should().Be(expected);
    }

    // Such a length does not wrap to a small one. The text cannot be that long, so it is refused before an element is read.
    [Theory]
    [InlineData("2 ** 32")]
    [InlineData("2 ** 32 + 2")]
    [InlineData("Infinity")]
    public void LengthOfAnArrayAbove32BitsIsNotWrapped(string length)
    {
        using var engine = new Engine();
        engine.Execute(ArrayOfLength(length));

        engine.Evaluate("try { JSON.stringify(array) } catch (e) { e.name + ': ' + e.message + ', read: ' + elementReads }")
            .AsString().Should().Be("RangeError: Invalid string length, read: 0");
    }

    private static string ArrayOfLength(string length) => $$"""
        var elementReads = 0;
        var array = new Proxy(['a', 'b', 'c'], {
            get(target, key) {
                if (key === 'length') return {{length}};
                if (key !== 'toJSON') elementReads++;
                return target[key];
            }
        });
        """;

    private sealed class CountingList : ArrayLikeObject
    {
        public CountingList(Engine engine) : base(engine)
        {
        }

        public JsValue Item { get; set; } = JsValue.Undefined;

        public int LengthReads { get; private set; }

        public override uint Length
        {
            get
            {
                LengthReads++;
                return 1;
            }
        }

        public override bool TryGetIndex(uint index, out JsValue value)
        {
            value = Item;
            return index == 0;
        }
    }

    private sealed class CountingKeys : ObjectInstance
    {
        public CountingKeys(Engine engine) : base(engine)
        {
        }

        public int KeyReads { get; private set; }

        public override List<JsValue> GetOwnPropertyKeys(Types types = Types.String | Types.Symbol)
        {
            KeyReads++;
            return base.GetOwnPropertyKeys(types);
        }
    }
}