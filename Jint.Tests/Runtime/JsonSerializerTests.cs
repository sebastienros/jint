using Jint.Native;
using Jint.Native.Json;
using Jint.Native.Object;
using Jint.Runtime;
using System.Buffers;

namespace Jint.Tests.Runtime;

public class JsonSerializerTests
{
    [Test]
    public void ResultLimitsAreInclusiveAndDefaultsRemainCompatible()
    {
        using var engine = new Engine();
        var value = engine.Evaluate("({ a: [1, 2], b: 'text' })");
        var expected = "{\"a\":[1,2],\"b\":\"text\"}";

        new JsonSerializer(engine).Serialize(value).AsString().Should().Be(expected);
        new JsonSerializer(
            engine,
            new ResultLimits { MaxDepth = 2, MaxPropertyCount = 4, MaxStringLength = 4, MaxOutputCharacters = expected.Length })
            .Serialize(value).AsString().Should().Be(expected);
    }

    [Test]
    public void ReentrantUseOfTheSameInstanceIsRejected()
    {
        var engine = new Engine();
        var serializer = new JsonSerializer(engine, new ResultLimits { MaxStringLength = 3 });
        var nestedWasRejected = false;
        engine.SetValue("reenter", new Func<string>(() =>
        {
            try
            {
                serializer.Serialize(new JsString("unbounded"));
            }
            catch (InvalidOperationException)
            {
                nestedWasRejected = true;
            }

            return "1234";
        }));
        var value = engine.Evaluate("({ toJSON() { return reenter(); } })");

        Invoking(() => serializer.Serialize(value))
            .Should().ThrowExactly<ResultLimitExceededException>();
        nestedWasRejected.Should().BeTrue();
        serializer.Serialize(new JsString("ok")).AsString().Should().Be("\"ok\"");
    }

    [Test]
    public void JsonLimitsDepthPropertiesStringsAndCharacters()
    {
        using var engine = new Engine();

        AssertLimit(
            () => new JsonSerializer(engine, new ResultLimits { MaxDepth = 1 }).Serialize(engine.Evaluate("({ a: { b: 1 } })")),
            ResultLimit.Depth);
        AssertLimit(
            () => new JsonSerializer(engine, new ResultLimits { MaxPropertyCount = 2 }).Serialize(engine.Evaluate("[1, 2, 3]")),
            ResultLimit.PropertyCount);
        AssertLimit(
            () => new JsonSerializer(engine, new ResultLimits { MaxStringLength = 3 }).Serialize(new JsString("1234")),
            ResultLimit.StringLength);
        AssertLimit(
            () => new JsonSerializer(engine, new ResultLimits { MaxOutputCharacters = 5 }).Serialize(new JsString("1234")),
            ResultLimit.OutputCharacters);
    }

    [Test]
    public void EscapingIsCountedBeforeTheQuotedStringIsAppended()
    {
        using var engine = new Engine();
        var value = new JsString(new string('\0', 20));

        AssertLimit(
            () => new JsonSerializer(engine, new ResultLimits { MaxOutputCharacters = 100 }).Serialize(value),
            ResultLimit.OutputCharacters);
    }

    [Test]
    public void StringLengthIsCheckedBeforeAConcatenatedStringIsFlattened()
    {
        using var engine = new Engine();
        var value = (JsString.ConcatenatedString) engine.Evaluate("""
            var values = ["a"];
            values[0] += "b";
            values[0] += "c";
            values[0];
            """);
        value._value.Should().BeNull("the appends are pending, so nothing has been flattened yet");

        AssertLimit(
            () => new JsonSerializer(engine, new ResultLimits { MaxStringLength = 2 }).Serialize(value),
            ResultLimit.StringLength);
        value._value.Should().BeNull("the limit must refuse the value from its length, before flattening it");
    }

    [Test]
    public void BoxedStringsUseObservableStringCoercion()
    {
        using var engine = new Engine();

        engine.Evaluate("""
            var value = new String("original");
            value.toString = function () { return "overridden"; };
            JSON.stringify(value);
            """).AsString().Should().Be("\"overridden\"");

        engine.Evaluate("""
            var key = new String("a");
            key.toString = function () { return "selected"; };
            JSON.stringify({ a: 1, selected: 2 }, [key]);
            """).AsString().Should().Be("{\"selected\":2}");
    }

    [Test]
    public void PropertyLimitFiresBeforeJsonGetter()
    {
        using var engine = new Engine();
        var value = engine.Evaluate("""
            globalThis.reads = 0;
            ({ get a() { reads++; return 1; }, get b() { reads++; return 2; } })
            """);

        AssertLimit(
            () => new JsonSerializer(engine, new ResultLimits { MaxPropertyCount = 1 }).Serialize(value),
            ResultLimit.PropertyCount);
        engine.GetValue("reads").AsNumber().Should().Be(0);
    }

    [Test]
    public void Utf8LimitIsExactAndWriterIsUntouchedOnFailure()
    {
        using var engine = new Engine();
        var value = new JsString("é");
        var writer = new CountingBufferWriter();

        new JsonSerializer(engine, new ResultLimits { MaxOutputBytes = 4 }).Serialize(value, writer).Should().BeTrue();
        writer.WrittenCount.Should().Be(4);

        var tighter = new JsonSerializer(engine, new ResultLimits { MaxOutputBytes = 3 });
        writer = new CountingBufferWriter();
        AssertLimit(
            () => tighter.Serialize(value, writer),
            ResultLimit.OutputBytes);
        writer.WrittenCount.Should().Be(0);
    }

    [Test]
    public void ConfiguredLimitsAlsoBoundScriptStringify()
    {
        using var engine = new Engine(options =>
            options.ResultLimits = new ResultLimits { MaxOutputCharacters = 5 });

        Invoking(() => engine.Evaluate("try { JSON.stringify([1, 2, 3]); } catch { 'caught'; }"))
            .Should().ThrowExactly<ResultLimitExceededException>();
    }

    [Test]
    public void ToJsonExecutionUsesEngineConstraints()
    {
        using var engine = new Engine(options => options.LimitStatements(100));
        var value = engine.Evaluate("({ toJSON() { while (true) {} } })");

        Invoking(() => new JsonSerializer(engine, ResultLimits.Conservative).Serialize(value))
            .Should().ThrowExactly<StatementsCountOverflowException>();
    }

    private static void AssertLimit(Action action, ResultLimit limit)
    {
        Invoking(action).Should().ThrowExactly<ResultLimitExceededException>()
            .Which.Limit.Should().Be(limit);
    }

    [Test]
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

    [Test]
    public void EmptyObjectHasNoLineBreakWithSpaceDefined()
    {
        using var engine = new Engine();
        var serializer = new JsonSerializer(engine);
        serializer.Serialize(new JsObject(engine), JsValue.Undefined, new JsString("  ")).ToString().Should().Be("{}");
    }

    [Test]
    public void EmptyArrayHasNoLineBreakWithSpaceDefined()
    {
        using var engine = new Engine();
        var serializer = new JsonSerializer(engine);
        serializer.Serialize(new JsArray(engine), JsValue.Undefined, new JsString("  ")).ToString().Should().Be("[]");
    }

    [Test]
    public void StringCharactersGetEscaped()
    {
        using var engine = new Engine();
        var serializer = new JsonSerializer(engine);

        string actual = serializer.Serialize(new JsString("\"\\\t\r\n\f\r\b\ud834")).ToString();
        actual.Should().Be("\"\\\"\\\\\\t\\r\\n\\f\\r\\b\\ud834\"");
    }

    [Test]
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

    [Test]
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

    [Test]
    public void ArrayWithUndefinedWillBeNull()
    {
        using var engine = new Engine();
        var serializer = new JsonSerializer(engine);

        JsArray array = new JsArray(engine, [JsValue.Undefined, new JsNumber(42)]);
        string actual = serializer.Serialize(array, JsValue.Undefined, JsValue.Undefined).ToString();
        actual.Should().Be("[null,42]");
    }

    [Test]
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

    [Test]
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

    [Test]
    public void InfinityAndNaNGetsSerializedAsNull()
    {
        using var engine = new Engine();
        var serializer = new JsonSerializer(engine);
        JsArray array = new JsArray(engine, [JsNumber.DoubleNegativeInfinity, JsNumber.DoublePositiveInfinity, JsNumber.DoubleNaN]);
        string actual = serializer.Serialize(array, JsValue.Undefined, JsValue.Undefined).ToString();
        actual.Should().Be("[null,null,null]");
    }

    [Test]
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

    [TestCase("test123\n456", "\"test123\\n456\"")]
    [TestCase("test123456\n", "\"test123456\\n\"")]
    [TestCase("\u0002test\u0002", "\"\\u0002test\\u0002\"")]
    [TestCase("\u0002tes\tt\u0002", "\"\\u0002tes\\tt\\u0002\"")]
    [TestCase("t\u0002est\u0002", "\"t\\u0002est\\u0002\"")]
    [TestCase("test😀123456\n", "\"test😀123456\\n\"")]
    public void JsonStringEncodingFormatsContentCorrectly(string inputString, string expectedOutput)
    {
        using var engine = new Engine();
        var serializer = new JsonSerializer(engine);

        string actual = serializer.Serialize(new JsString(inputString)).ToString();
        actual.Should().Be(expectedOutput);
    }

    [Test]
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

    [Test]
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

    [Test]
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

    [Test]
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

    [Test]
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

    [Test]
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

    [Test]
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

    [Test]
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
    [TestCase("var log = [], t = {}; t[0] = traced(t, log); run(t, log)",
        "TypeError: get toJSON,ownKeys,gopd 0,get 0,get toJSON", TestName = "CycleIsFoundBeforeItIsRead(object)")]
    [TestCase("var log = [], t = []; t[0] = traced(t, log); run(t, log)",
        "TypeError: get toJSON,get length,get 0,get toJSON", TestName = "CycleIsFoundBeforeItIsRead(array)")]
    [TestCase("var log = [], t = {}; t.a = traced(t, log); run(t.a, log, null, 2)",
        "TypeError: get toJSON,ownKeys,gopd a,get a,get toJSON", TestName = "CycleIsFoundBeforeItIsRead(indented)")]
    [TestCase("""
        var log = [], a = {}, b = [], c = {};
        var A = traced(a, log, 'A'), B = traced(b, log, 'B'), C = traced(c, log, 'C');
        a.b = B; b[0] = C; c.a = A;
        run(A, log)
        """,
        "TypeError: A get toJSON,A ownKeys,A gopd b,A get b,B get toJSON,B get length,B get 0,C get toJSON,C ownKeys,C gopd a,C get a,A get toJSON",
        TestName = "CycleIsFoundBeforeItIsRead(several objects)")]
    [TestCase("var log = [], t = { x: 1 }, p = traced(t, log); t.y = { toJSON(k) { log.push('toJSON ' + k); return p; } }; run(p, log)",
        "TypeError: get toJSON,ownKeys,gopd x,gopd y,get x,get y,toJSON y", TestName = "CycleIsFoundBeforeItIsRead(toJSON result, object)")]
    [TestCase("var log = [], t = [], p = traced(t, log); t[0] = { toJSON(k) { log.push('toJSON ' + k); return p; } }; run(p, log)",
        "TypeError: get toJSON,get length,get 0,toJSON 0", TestName = "CycleIsFoundBeforeItIsRead(toJSON result, array)")]
    [TestCase("var log = [], t = { a: 1 }, p = traced(t, log); run(p, log, function (k, v) { log.push('replacer ' + k); return k === 'a' ? p : v; })",
        "TypeError: get toJSON,replacer ,ownKeys,gopd a,get a,replacer a", TestName = "CycleIsFoundBeforeItIsRead(replacer result, object)")]
    [TestCase("var log = [], t = [1], p = traced(t, log); run(p, log, function (k, v) { log.push('replacer ' + k); return k === '0' ? p : v; })",
        "TypeError: get toJSON,replacer ,get length,get 0,replacer 0", TestName = "CycleIsFoundBeforeItIsRead(replacer result, array)")]
    [TestCase("var log = [], t = { b: 1 }, p = traced(t, log); t.a = p; run(p, log, ['a'])",
        "TypeError: get toJSON,get a,get toJSON", TestName = "CycleIsFoundBeforeItIsRead(replacer array)")]
    [TestCase("""
        var log = [];
        var p = new Proxy([], {
            get(t, k) {
                if (k === 'length') { log.push('length'); return { valueOf() { log.push('valueOf'); return 1; } }; }
                if (k === '0') return p;
            }
        });
        run(p, log)
        """,
        "TypeError: length,valueOf", TestName = "CycleIsFoundBeforeItIsRead(length coercion)")]
    public void CycleIsFoundBeforeItIsRead(string script, string expected)
    {
        using var engine = new Engine();
        engine.Evaluate(TracedPrelude + script).AsString().Should().Be(expected);
    }

    /// <summary>
    /// The length is read once, for the first visit. It comes from <c>Length</c> itself, which no verifier checks, so the
    /// count is the same with host-contract verification on.
    /// </summary>
    [Test]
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
    [Test]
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
    [Test]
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

        // Three levels are what the graph has; a container that is not left again would need a fourth.
        new JsonSerializer(engine, new ResultLimits { MaxDepth = 3 }).Serialize(engine.GetValue("all")).AsString()
            .Should().Be(Expected);

        // Each of them, once left, still counts as an ancestor of nothing but its own members.
        engine.Evaluate("""
            [s, e, n, d, u, g].map(function (c) {
                var inner = Array.isArray(c) ? c.slice() : Object.assign({}, c);
                inner[Array.isArray(c) ? 1 : 'z'] = [{}, [], { 1: 1 }, inner];
                try { return JSON.stringify(inner); } catch (e) { return e.name; }
            }).join()
            """).AsString().Should().Be("TypeError,TypeError,TypeError,TypeError,TypeError,TypeError");
    }

    [Test]
    public void AReusedSerializerForgetsAContainerWhoseReadThrew()
    {
        using var engine = new Engine();
        var serializer = new JsonSerializer(engine, new ResultLimits { MaxDepth = 1 });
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
    /// A container is entered before its members are counted, so the depth limit is reported first, then the cycle,
    /// then the property count: the order <see cref="Engine.ConvertResult(JsValue, ResultLimits)"/> has as well.
    /// </summary>
    [TestCase("[[1, 2, 3]]")]
    [TestCase("[{ a: 1, b: 2, c: 3 }]")]
    [TestCase("[{ a: 1, b: 2, 3: 3 }]")]
    public void DepthIsReportedBeforePropertyCount(string script)
    {
        using var engine = new Engine();
        var value = engine.Evaluate("(" + script + ")");
        var limits = new ResultLimits { MaxDepth = 1, MaxPropertyCount = 2 };

        AssertLimit(() => new JsonSerializer(engine, limits).Serialize(value), ResultLimit.Depth);
        AssertLimit(() => engine.ConvertResult(value, limits), ResultLimit.Depth);
        AssertLimit(
            () => new JsonSerializer(engine, limits with { MaxDepth = 2 }).Serialize(value),
            ResultLimit.PropertyCount);
    }

    [TestCase("var c = [1]; c[1] = c; c")]
    [TestCase("var c = { a: 1 }; c.b = c; c")]
    public void ACycleIsReportedBeforePropertyCount(string script)
    {
        using var engine = new Engine();
        var value = engine.Evaluate(script);
        var limits = new ResultLimits { MaxPropertyCount = 3 };

        Invoking(() => new JsonSerializer(engine, limits).Serialize(value)).Should().ThrowExactly<JavaScriptException>()
            .WithMessage("Cyclic reference detected.");
        Invoking(() => engine.ConvertResult(value, limits)).Should().ThrowExactly<JavaScriptException>()
            .WithMessage("Cyclic reference detected.");
    }

    /// <summary>
    /// <c>space</c> is unwrapped only when it has a [[NumberData]] or [[StringData]] internal slot
    /// (https://tc39.es/ecma262/#sec-json.stringify step 6). The expected values are what Node prints.
    /// </summary>
    [TestCase("[new Number(2), new Proxy(new Number(2), {}), new Proxy(new String('--'), {})].map(space)",
        """["[\n  1\n]","[1]","[1]"]""", TestName = "SpaceIsUnwrappedByItsSlot(proxy)")]
    [TestCase("var log = []; [space(traced(new Number(2), log)), space(traced(new String('--'), log)), log.join()]",
        """["[1]","[1]",""]""", TestName = "SpaceIsUnwrappedByItsSlot(no trap runs)")]
    [TestCase("var r = Proxy.revocable(new Number(2), {}); r.revoke(); [space(r.proxy)]",
        """["[1]"]""", TestName = "SpaceIsUnwrappedByItsSlot(revoked proxy)")]
    [TestCase("[new Proxy(Number.prototype, {}), new Proxy(new Proxy(new Number(2), {}), {})].map(space)",
        """["[1]","[1]"]""", TestName = "SpaceIsUnwrappedByItsSlot(proxy of a prototype or a proxy)")]
    [TestCase("[Number.prototype, String.prototype].map(space)",
        """["[1]","[1]"]""", TestName = "SpaceIsUnwrappedByItsSlot(prototypes)")]
    [TestCase("Number.prototype.valueOf = function () { return 3; }; String.prototype.toString = function () { return '#'; }; [Number.prototype, String.prototype].map(space)",
        """["[\n   1\n]","[\n#1\n]"]""", TestName = "SpaceIsUnwrappedByItsSlot(prototypes, overridden)")]
    [TestCase("[Object.create(Number.prototype), Object.create(String.prototype), Object.create(new Number(2)), Object.create(new String('--'))].map(space)",
        """["[1]","[1]","[1]","[1]"]""", TestName = "SpaceIsUnwrappedByItsSlot(inherited)")]
    [TestCase("class N extends Number {} class S extends String {} [new N(2), new S('--'), new Proxy(new N(2), {}), new Proxy(new S('--'), {})].map(space)",
        """["[\n  1\n]","[\n--1\n]","[1]","[1]"]""", TestName = "SpaceIsUnwrappedByItsSlot(subclasses)")]
    [TestCase("[new Boolean(true), Object(2n), Object(Symbol()), { valueOf() { return 2; } }, [2]].map(space)",
        """["[1]","[1]","[1]","[1]","[1]"]""", TestName = "SpaceIsUnwrappedByItsSlot(other objects)")]
    [TestCase("""
        var log = [];
        function overridden(b) {
            b.valueOf = function () { log.push('valueOf'); return 1; };
            b.toString = function () { log.push('toString'); return '-'; };
            return b;
        }
        [space(overridden(new Number(2))), space(overridden(new String('--'))), log.join()]
        """,
        """["[\n 1\n]","[\n-1\n]","valueOf,toString"]""", TestName = "SpaceIsUnwrappedByItsSlot(overridden conversion)")]
    [TestCase("""
        var log = [];
        function overridden(b) {
            b.valueOf = function () { log.push('valueOf'); return {}; };
            b.toString = function () { log.push('toString'); return {}; };
            return b;
        }
        [new Number(2), new String('--')].map(function (b) { try { return space(overridden(b)); } catch (e) { return e.name; } }).concat(log.join())
        """,
        """["TypeError","TypeError","valueOf,toString,toString,valueOf"]""", TestName = "SpaceIsUnwrappedByItsSlot(failing conversion)")]
    [TestCase("""
        var log = [];
        var number = new Number(2); number.valueOf = function () { log.push('space'); return 0; };
        var item = new String('a'); item.toString = function () { log.push('replacer'); return 'a'; };
        [JSON.stringify({ a: 1 }, [item], number), log.join()]
        """,
        """["{\"a\":1}","replacer,space"]""", TestName = "SpaceIsUnwrappedByItsSlot(after the replacer)")]
    public void SpaceIsUnwrappedByItsSlot(string script, string expected)
    {
        using var engine = new Engine();
        engine.SetValue("evaluated", engine.Evaluate(TracedPrelude + script));
        engine.Evaluate("JSON.stringify(evaluated)").AsString().Should().Be(expected);
    }

    [Test]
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
    [TestCase("-1", "[]")]
    [TestCase("-4294967290", "[]")]
    [TestCase("-Infinity", "[]")]
    [TestCase("-0.5", "[]")]
    [TestCase("NaN", "[]")]
    [TestCase("undefined", "[]")]
    [TestCase("1.9", "[\"a\"]")]
    [TestCase("'2'", "[\"a\",\"b\"]")]
    [TestCase("{ valueOf() { return 4; } }", "[\"a\",\"b\",\"c\",null]")]
    public void LengthOfAnArrayIsReadAsLengthOfArrayLike(string length, string expected)
    {
        using var engine = new Engine();

        engine.Evaluate(ArrayOfLength(length) + "JSON.stringify(array)").AsString().Should().Be(expected);
    }

    // Such a length does not wrap to a small one. The text cannot be that long, so it is refused before an element is read.
    [TestCase("2 ** 32", 4_294_967_296)]
    [TestCase("2 ** 32 + 2", 4_294_967_298)]
    [TestCase("Infinity", 9_007_199_254_740_991)]
    public void LengthOfAnArrayAbove32BitsIsNotWrapped(string length, long expected)
    {
        using var engine = new Engine();
        engine.Execute(ArrayOfLength(length));

        engine.Evaluate("try { JSON.stringify(array) } catch (e) { e.name + ': ' + e.message + ', read: ' + elementReads }")
            .AsString().Should().Be("RangeError: Invalid string length, read: 0");

        Invoking(() => new JsonSerializer(engine, new ResultLimits { MaxPropertyCount = 10 }).Serialize(engine.GetValue("array")))
            .Should().ThrowExactly<ResultLimitExceededException>()
            .Which.Observed.Should().Be(expected);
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

    /// <summary>
    /// A minimal <see cref="IBufferWriter{T}"/> for the byte-writing overloads. Hand-written rather than
    /// <c>ArrayBufferWriter&lt;byte&gt;</c> because that type is internal in the <c>System.Memory</c> package
    /// this project compiles against on .NET Framework, and the API under test takes the interface anyway.
    /// </summary>
    private sealed class CountingBufferWriter : IBufferWriter<byte>
    {
        private byte[] _buffer = new byte[256];

        public int WrittenCount { get; private set; }

        public void Advance(int count) => WrittenCount += count;

        public Memory<byte> GetMemory(int sizeHint = 0)
        {
            Grow(sizeHint);
            return _buffer.AsMemory(WrittenCount);
        }

        public Span<byte> GetSpan(int sizeHint = 0)
        {
            Grow(sizeHint);
            return _buffer.AsSpan(WrittenCount);
        }

        private void Grow(int sizeHint)
        {
            var needed = WrittenCount + Math.Max(sizeHint, 1);
            if (needed <= _buffer.Length)
            {
                return;
            }

            Array.Resize(ref _buffer, Math.Max(needed, _buffer.Length * 2));
        }
    }
}