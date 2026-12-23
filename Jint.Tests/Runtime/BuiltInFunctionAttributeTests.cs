#nullable enable

using Jint.Native;

namespace Jint.Tests.Runtime;

/// <summary>
/// The attributes of every built-in function's <c>length</c> and <c>name</c>, and of every built-in prototype's
/// <c>constructor</c>, found by walking everything script can reach. https://tc39.es/ecma262/#sec-ecmascript-standard-built-in-objects
/// gives one rule for each, so whatever differs from it is either a row of <see cref="Exceptions"/> or a defect.
/// </summary>
public class BuiltInFunctionAttributeTests
{
    /// <summary>
    /// The properties the specification gives other attributes, written as the walk writes them: <c>w</c>ritable,
    /// <c>e</c>numerable and <c>c</c>onfigurable, <c>-</c> for each one that is false, and "accessor" for a property without
    /// a value.
    /// </summary>
    private static readonly (string Property, string Attributes, string Specification)[] Exceptions =
    [
        ("%ThrowTypeError%.length", "---", "https://tc39.es/ecma262/#sec-%throwtypeerror%"),
        ("%ThrowTypeError%.name", "---", "https://tc39.es/ecma262/#sec-%throwtypeerror%"),
        ("%GeneratorFunction.prototype%.constructor", "--c", "https://tc39.es/ecma262/#sec-generatorfunction.prototype.constructor"),
        ("%GeneratorPrototype%.constructor", "--c", "https://tc39.es/ecma262/#sec-generator.prototype.constructor"),
        ("%AsyncFunction.prototype%.constructor", "--c", "https://tc39.es/ecma262/#sec-async-function-prototype-properties-constructor"),
        ("%AsyncGeneratorFunction.prototype%.constructor", "--c", "https://tc39.es/ecma262/#sec-asyncgeneratorfunction-prototype-constructor"),
        ("%AsyncGeneratorPrototype%.constructor", "--c", "https://tc39.es/ecma262/#sec-asyncgenerator-prototype-constructor"),
        ("%Iterator.prototype%.constructor", "accessor -c", "https://tc39.es/ecma262/#sec-iterator.prototype.constructor"),
        ("%AsyncIteratorPrototype%.constructor", "accessor -c", "https://tc39.es/proposal-async-iterator-helpers/#sec-asynciteratorprototype.constructor"),
    ];

    /// <summary>
    /// Walks property values, accessor functions and prototypes, breadth first, from the global object and from the intrinsics
    /// and the anonymous functions no property leads to. Leaves in <c>reached</c> every path it took and in <c>exceptions</c>
    /// every property that is not as the general rule has it.
    /// </summary>
    private const string Walk = """
        var walk = (function () {
          var paths = new Map(), queue = [], reached = [], exceptions = [];
          var prototypeOf = Object.getPrototypeOf, descriptorOf = Object.getOwnPropertyDescriptor;

          function visit(value, path) {
            if (value === null || (typeof value !== 'object' && typeof value !== 'function') || paths.has(value)) return;
            paths.set(value, path);
            queue.push(value);
          }

          function attributes(descriptor) {
            return ('value' in descriptor ? (descriptor.writable ? 'w' : '-') : 'accessor ')
              + (descriptor.enumerable ? 'e' : '-') + (descriptor.configurable ? 'c' : '-');
          }

          function check(owner, key, type, expected) {
            var descriptor = descriptorOf(owner, key);
            var actual = descriptor === undefined ? 'missing' : attributes(descriptor);
            if (actual !== expected) exceptions.push(paths.get(owner) + '.' + key + ' ' + actual);
            else if (typeof descriptor.value !== type) exceptions.push(paths.get(owner) + '.' + key + ' is a ' + typeof descriptor.value);
          }

          // Named first, so that a path does not depend on which property happens to lead to one of these.
          visit(Object.prototype, 'Object.prototype');
          visit(Function.prototype, 'Function.prototype');
          visit(descriptorOf((function () { 'use strict'; return arguments; })(), 'callee').get, '%ThrowTypeError%');
          visit(prototypeOf(function* () {}).constructor, '%GeneratorFunction%');
          visit(prototypeOf(function* () {}), '%GeneratorFunction.prototype%');
          visit(prototypeOf(function* () {}).prototype, '%GeneratorPrototype%');
          visit(prototypeOf(async function () {}).constructor, '%AsyncFunction%');
          visit(prototypeOf(async function () {}), '%AsyncFunction.prototype%');
          visit(prototypeOf(async function* () {}).constructor, '%AsyncGeneratorFunction%');
          visit(prototypeOf(async function* () {}), '%AsyncGeneratorFunction.prototype%');
          visit(prototypeOf(async function* () {}).prototype, '%AsyncGeneratorPrototype%');
          visit(prototypeOf(prototypeOf(async function* () {}).prototype), '%AsyncIteratorPrototype%');
          visit(Iterator.prototype, '%Iterator.prototype%');
          visit(prototypeOf(Int8Array), '%TypedArray%');
          visit(prototypeOf([].values()), '%ArrayIteratorPrototype%');
          visit(prototypeOf(''[Symbol.iterator]()), '%StringIteratorPrototype%');
          visit(prototypeOf(new Map().entries()), '%MapIteratorPrototype%');
          visit(prototypeOf(new Set().entries()), '%SetIteratorPrototype%');
          visit(prototypeOf(''.matchAll(/a/g)), '%RegExpStringIteratorPrototype%');
          visit(prototypeOf([].values().map(function () {})), '%IteratorHelperPrototype%');
          visit(prototypeOf(Iterator.from({ next() {} })), '%WrapForValidIteratorPrototype%');
          visit(prototypeOf(AsyncIterator.from({ next() {} })), '%WrapForValidAsyncIteratorPrototype%');
          visit(prototypeOf((async function* () {})().map(function () {})), '%AsyncIteratorHelperPrototype%');
          // 4.x has no %IntlSegmentsPrototype%: each Segments object has containing and @@iterator of its own.
          visit(new Intl.Segmenter().segment(''), 'Intl.Segmenter segments');

          // The anonymous functions a built-in hands to script.
          visit(new Intl.Collator().compare, 'bound Intl.Collator compare');
          visit(new Intl.NumberFormat().format, 'bound Intl.NumberFormat format');
          visit(new Intl.DateTimeFormat().format, 'bound Intl.DateTimeFormat format');
          visit(Proxy.revocable({}, {}).revoke, 'Proxy.revocable revoke');
          visit(Promise.withResolvers().resolve, 'promise resolve');
          visit(Promise.withResolvers().reject, 'promise reject');

          function thenArguments(name, run) {
            function Capability(executor) {
              visit(executor, name + ' executor');
              executor(function () {}, function () {});
            }
            Capability.resolve = function () {
              return { then(onFulfilled, onRejected) { visit(onFulfilled, name + ' onFulfilled'); visit(onRejected, name + ' onRejected'); } };
            };
            run(Capability);
          }

          ['all', 'allSettled', 'any'].forEach(function (name) {
            thenArguments('Promise.' + name, function (C) { Promise[name].call(C, [1]); });
          });
          ['allKeyed', 'allSettledKeyed'].forEach(function (name) {
            thenArguments('Promise.' + name, function (C) { Promise[name].call(C, { key: 1 }); });
          });

          // Promise.prototype.finally hands then two functions, and each of those hands one to the then of the promise it makes.
          function FinallyPromise(executor) {
            executor(function () {}, function () {});
            return { then(f) { visit(f, 'Promise.prototype.finally ' + FinallyPromise.handing); } };
          }
          Promise.prototype.finally.call({
            constructor: { [Symbol.species]: FinallyPromise },
            then(thenFinally, catchFinally) {
              visit(thenFinally, 'Promise.prototype.finally thenFinally');
              visit(catchFinally, 'Promise.prototype.finally catchFinally');
              FinallyPromise.handing = 'valueThunk';
              thenFinally(1);
              FinallyPromise.handing = 'thrower';
              catchFinally(1);
            }
          }, function () {});

          Object.getOwnPropertyNames(globalThis).forEach(function (name) { visit(descriptorOf(globalThis, name).value, name); });
          visit(globalThis, 'globalThis');

          while (queue.length > 0) {
            var current = queue.shift(), path = paths.get(current);
            reached.push(path);
            if (typeof current === 'function') {
              check(current, 'length', 'number', '--c');
              check(current, 'name', 'string', '--c');
            }
            if (Object.hasOwn(current, 'constructor')) {
              check(current, 'constructor', path === '%GeneratorPrototype%' || path === '%AsyncGeneratorPrototype%' ? 'object' : 'function', 'w-c');
            }
            visit(prototypeOf(current), '[[Prototype]] of ' + path);
            Reflect.ownKeys(current).forEach(function (key) {
              var name = typeof key === 'symbol' ? path + '[' + key.description + ']' : current === globalThis ? key : path + '.' + key;
              var descriptor = descriptorOf(current, key);
              visit(descriptor.value, name);
              visit(descriptor.get, 'get ' + name);
              visit(descriptor.set, 'set ' + name);
            });
          }

          return { reached, exceptions };
        })();
        """;

    // The second engine of the process reads what the first one left in the shapes built-ins share.
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void EveryBuiltInFunctionAndPrototypeHasTheAttributesOfTheSpecification(int engines)
    {
        for (var i = 0; i < engines; i++)
        {
            var engine = new Engine();
            engine.Execute(Walk);

            Lines(engine, "walk.exceptions").Should().BeEquivalentTo(
                Exceptions.Select(static x => x.Property + " " + x.Attributes),
                "those and no other properties are specified differently: {0}",
                string.Join(", ", Exceptions.Select(static x => x.Specification).Distinct()));
        }
    }

    [Fact]
    public void TheWalkReachesTheBuiltInsNoGlobalPropertyLeadsTo()
    {
        var engine = new Engine();
        engine.Execute(Walk);

        Lines(engine, "walk.reached").Should().Contain(
        [
            "Object",
            "Object.prototype.toString",
            "get Object.prototype.__proto__",
            "set Object.prototype.__proto__",
            "get RegExp.prototype.flags",
            "get RegExp.lastMatch",
            "get RegExp[Symbol.species]",
            "%TypedArray%.prototype.at",
            "get %TypedArray%.prototype[Symbol.toStringTag]",
            "%GeneratorPrototype%.next",
            "%AsyncGeneratorPrototype%.next",
            "%GeneratorFunction%",
            "%AsyncFunction%",
            "%AsyncGeneratorFunction%",
            "set %Iterator.prototype%.constructor",
            "%ArrayIteratorPrototype%.next",
            "%IteratorHelperPrototype%.return",
            "%AsyncIteratorHelperPrototype%.next",
            "%WrapForValidIteratorPrototype%.next",
            "%WrapForValidAsyncIteratorPrototype%.next",
            "%RegExpStringIteratorPrototype%.next",
            "Intl.Segmenter segments.containing",
            "Intl.Segmenter segments[Symbol.iterator]",
            "Intl.NumberFormat.prototype.formatRangeToParts",
            "get Intl.Locale.prototype.language",
            "Temporal.Now.instant",
            "Temporal.ZonedDateTime.prototype.getTimeZoneTransition",
            "get Temporal.Duration.prototype.sign",
            "Promise.all onFulfilled",
            "Promise.any onRejected",
            "Promise.allSettledKeyed onRejected",
            "Promise.prototype.finally thenFinally",
            "Promise.prototype.finally valueThunk",
            "Promise.prototype.finally thrower",
        ]);
    }

    [Fact]
    public void ObjectLengthIsConfigurable()
    {
        var engine = new Engine();

        engine.Evaluate("JSON.stringify(Object.getOwnPropertyDescriptor(Object, 'length'))").AsString()
            .Should().Be("""{"value":1,"writable":false,"enumerable":false,"configurable":true}""");

        // What it means: the property can be redefined and deleted, and Function.prototype's is seen through it then.
        engine.Evaluate("Object.defineProperty(Object, 'length', { value: 5 }).length").AsNumber().Should().Be(5);
        engine.Evaluate("delete Object.length").AsBoolean().Should().BeTrue();
        engine.Evaluate("Object.hasOwn(Object, 'length')").AsBoolean().Should().BeFalse();
        engine.Evaluate("Object.length").AsNumber().Should().Be(0);

        // Another engine keeps its own.
        new Engine().Evaluate("Object.length").AsNumber().Should().Be(1);
    }

    [Theory]
    [InlineData("async function () {}", "AsyncFunction")]
    [InlineData("function* () {}", "GeneratorFunction")]
    [InlineData("async function* () {}", "AsyncGeneratorFunction")]
    public void TheConstructorOfAFunctionKindsPrototypeIsReadOnly(string function, string expectedName)
    {
        var engine = new Engine();
        engine.Execute($"var prototype = Object.getPrototypeOf({function});");

        engine.Evaluate("Object.getOwnPropertyDescriptor(prototype, 'constructor').writable").AsBoolean().Should().BeFalse();
        engine.Evaluate("prototype.constructor = 1; prototype.constructor.name").AsString().Should().Be(expectedName);
        engine.Evaluate("(function () { 'use strict'; try { prototype.constructor = 1; } catch (e) { return e.name; } })()").AsString().Should().Be("TypeError");

        // The function inherits a read-only property, so an assignment to it is refused too.
        engine.Evaluate($"(function () {{ 'use strict'; try {{ ({function}).constructor = 1; }} catch (e) {{ return e.name; }} }})()").AsString().Should().Be("TypeError");
        engine.Evaluate("Object.defineProperty(prototype, 'constructor', { value: 1 }).constructor").AsNumber().Should().Be(1);
    }

    private static string[] Lines(Engine engine, string expression)
        => engine.Evaluate(expression + ".join('\\n')").AsString().Split('\n');
}
