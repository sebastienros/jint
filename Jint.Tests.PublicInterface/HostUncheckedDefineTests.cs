#nullable enable

using Jint.Native;
using Jint.Native.Object;
using Jint.Runtime;
using Jint.Runtime.Descriptors;

namespace Jint.Tests.PublicInterface;

/// <summary>
/// Pins what <c>DefineOwnPropertyUnchecked</c> / <c>DefineOwnDataPropertyUnchecked</c> promise, which is what
/// their old names — <c>FastSetProperty</c> / <c>FastSetDataProperty</c> — did not: the write always creates
/// an <em>own</em> property, it shadows the prototype chain, it invokes no inherited setter, and it runs no
/// <c>[[DefineOwnProperty]]</c> validation, so it can never raise a <c>TypeError</c>.
///
/// <para>
/// Every assertion below is the difference from <c>Set</c> or <c>DefineOwnProperty</c>, which is the choice a
/// host is actually making when it reaches for one of these.
/// </para>
/// </summary>
public class HostUncheckedDefineTests
{
    [Test]
    public void AnUncheckedDefineShadowsThePrototypeAndInvokesNoInheritedSetter()
    {
        var engine = new Engine();
        engine.Execute("""
            var proto = {};
            var setterCalls = 0;
            Object.defineProperty(proto, 'member', {
                get: function () { return 'from-prototype'; },
                set: function (v) { setterCalls++; },
                configurable: true
            });
            var target = Object.create(proto);
            """);

        var target = engine.Evaluate("target").AsObject();
        target.Get("member").Should().Be("from-prototype");

        target.DefineOwnDataPropertyUnchecked("member", "own");

        engine.Evaluate("setterCalls").Should().Be(0);
        engine.Evaluate("target.member").Should().Be("own");
        engine.Evaluate("target.hasOwnProperty('member')").Should().Be(true);
        // the accessor is untouched and reappears once the shadow is deleted
        engine.Evaluate("delete target.member; target.member").Should().Be("from-prototype");
    }

    [Test]
    public void AnUncheckedDefineRedefinesANonConfigurableNonWritablePropertyWithoutThrowing()
    {
        var engine = new Engine();
        engine.Execute("var frozen = Object.freeze({ member: 'original' });");
        var frozen = engine.Evaluate("frozen").AsObject();

        // the checked route refuses, exactly as the specification says
        engine.Evaluate("""
            (function () {
                try { Object.defineProperty(frozen, 'member', { value: 'checked' }); return 'no throw'; }
                catch (e) { return e.constructor.name; }
            })()
            """).Should().Be("TypeError");

        frozen.DefineOwnPropertyUnchecked("member", new PropertyDescriptor("unchecked", writable: false, enumerable: true, configurable: false));

        engine.Evaluate("frozen.member").Should().Be("unchecked");
        engine.Evaluate("Object.isFrozen(frozen)").Should().Be(true);
    }

    [Test]
    public void AnUncheckedDefineAddsAPropertyToANonExtensibleObject()
    {
        var engine = new Engine();
        engine.Execute("var sealed_ = Object.preventExtensions({ existing: 1 });");
        var target = engine.Evaluate("sealed_").AsObject();

        engine.Evaluate("""
            (function () {
                'use strict';
                try { sealed_.added = 2; return 'no throw'; }
                catch (e) { return e.constructor.name; }
            })()
            """).Should().Be("TypeError");

        target.DefineOwnDataPropertyUnchecked("added", 2);

        engine.Evaluate("sealed_.added").Should().Be(2);
        engine.Evaluate("Object.isExtensible(sealed_)").Should().Be(false);
    }

    [Test]
    public void AnUncheckedDataDefineIsConfigurableEnumerableAndWritable()
    {
        var engine = new Engine();
        var target = new JsObject(engine);
        engine.SetValue("target", target);

        target.DefineOwnDataPropertyUnchecked("member", "value");

        engine.Evaluate("""JSON.stringify(Object.getOwnPropertyDescriptor(target, 'member'))""")
            .Should().Be("""{"value":"value","writable":true,"enumerable":true,"configurable":true}""");
    }

    [Test]
    public void TheKeyedOverloadTakesASymbol()
    {
        var engine = new Engine();
        var target = new JsObject(engine);
        engine.SetValue("target", target);

        var tag = engine.Evaluate("Symbol.toStringTag");
        target.DefineOwnPropertyUnchecked(tag, new PropertyDescriptor("Widget", writable: false, enumerable: false, configurable: true));

        engine.Evaluate("Object.prototype.toString.call(target)").Should().Be("[object Widget]");
        engine.Evaluate("Object.keys(target).length").Should().Be(0);
    }

    private const string ShowOwnProperty = """
        function show(o, k) {
            var d = Object.getOwnPropertyDescriptor(o, k);
            return o[k] + ' ' + d.value + ' ' + d.writable + d.enumerable + d.configurable + ' '
                + Reflect.ownKeys(o).filter(x => x === k).length;
        }
        """;

    /// <summary>
    /// An object can keep an own property outside its property storage. The define reaches it there, and a delete takes it away.
    /// </summary>
    [TestCase("(function f(a) { })", "name")]
    [TestCase("(function f(a) { })", "length")]
    [TestCase("(function f(a) { })", "prototype")]
    [TestCase("(function f(a) { })", "arguments")]
    [TestCase("(function f(a) { })", "caller")]
    [TestCase("(a => 1)", "name")]
    [TestCase("(class A { })", "prototype")]
    [TestCase("host", "name")]
    [TestCase("host", "length")]
    [TestCase("host", "prototype")]
    [TestCase("Math.max", "name")]
    [TestCase("Array", "prototype")]
    [TestCase("Math.max.bind()", "length")]
    [TestCase("(function () { }).prototype", "constructor")]
    [TestCase("new Error('old')", "message")]
    [TestCase("new Error('old', { cause: 1 })", "message")]
    [TestCase("/a/g", "lastIndex")]
    [TestCase("new String('abc')", "length")]
    [TestCase("[][Symbol.iterator]().next()", "value")]
    [TestCase("[][Symbol.iterator]().next()", "done")]
    [TestCase("[1, 2, 3]", "1")]
    [TestCase("[1, , 3]", "1")]
    [TestCase("Object.freeze([1, 2])", "1")]
    [TestCase("new Function('a', 'return arguments;')(1)", "0")]
    [TestCase("(function (a) { 'use strict'; return arguments; })(1)", "0")]
    public void AnUncheckedDefineReachesAPropertyTheObjectKeepsElsewhere(string expression, string name)
    {
        foreach (var deleteFirst in new[] { false, true })
        {
            foreach (var define in new Action<ObjectInstance, string>[]
            {
                static (o, n) => o.DefineOwnDataPropertyUnchecked(n, "new"),
                static (o, n) => o.DefineOwnPropertyUnchecked(n, new PropertyDescriptor("new", writable: true, enumerable: true, configurable: true)),
                static (o, n) => o.DefineOwnPropertyUnchecked((JsValue) n, new PropertyDescriptor("new", writable: true, enumerable: true, configurable: true)),
            })
            {
                var engine = new Engine();
                engine.Execute(ShowOwnProperty);
                engine.SetValue("host", new TestFunction(engine));
                var target = engine.Evaluate(expression).AsObject();
                engine.SetValue("target", target);
                if (deleteFirst)
                {
                    engine.Evaluate($"delete target['{name}']");
                }

                define(target, name);

                target.Get(name).Should().Be("new");
                engine.Evaluate($"show(target, '{name}')").Should().Be("new new truetruetrue 1");
                engine.Evaluate($"delete target['{name}'] && !target.hasOwnProperty('{name}')").Should().Be(true);
            }
        }
    }

    [Test]
    public void AnUncheckedDefinePastTheEndOfAnArrayGrowsIt()
    {
        var engine = new Engine();
        var array = engine.Evaluate("var a = [1]; Object.defineProperty(a, 'length', { writable: false }); a").AsObject();

        array.DefineOwnDataPropertyUnchecked("2", 3);

        engine.Evaluate("JSON.stringify(a) + a.length").Should().Be("[1,null,3]3");
        engine.Evaluate("a.map(x => x * 2).join()").Should().Be("2,,6");
    }

    [Test]
    public void AnUncheckedAccessorOnAnArrayElementIsCalled()
    {
        var engine = new Engine();
        var array = engine.Evaluate("var a = [1, 2]; a").AsObject();

        array.DefineOwnPropertyUnchecked("0", new GetSetPropertyDescriptor(engine.Evaluate("(() => 7)"), JsValue.Undefined, enumerable: true, configurable: true));

        engine.Evaluate("a[0] + a.join() + [...a]").Should().Be("77,27,2");
    }

    [TestCase(1, true, "[1] 1 truefalsefalse")]
    [TestCase(4, true, "[1,2,3,null] 4 truefalsefalse")]
    [TestCase(2, false, "[1,2] 2 falsefalsefalse")]
    public void AnUncheckedLengthOfAnArrayCutsOrGrowsIt(int length, bool writable, string expected)
    {
        foreach (var setup in new[] { "", "Object.defineProperty(a, 'length', { writable: false });" })
        {
            var engine = new Engine();
            var array = engine.Evaluate($"var a = [1, 2, 3]; {setup} a").AsObject();

            array.DefineOwnPropertyUnchecked("length", new PropertyDescriptor(length, writable, enumerable: true, configurable: true));

            engine.Evaluate("""
                var d = Object.getOwnPropertyDescriptor(a, 'length');
                JSON.stringify(a) + ' ' + a.length + ' ' + d.writable + d.enumerable + d.configurable
                """).Should().Be(expected);
        }
    }

    [Test]
    public void AnArrayRefusesAnUncheckedLengthThatIsNone()
    {
        var engine = new Engine();
        var array = engine.Evaluate("var a = [1, 2]; a").AsObject();

        foreach (var value in new JsValue[] { "1", -1, 1.5, JsValue.Undefined })
        {
            Invoking(() => array.DefineOwnDataPropertyUnchecked("length", value)).Should().Throw<JavaScriptException>();
        }

        engine.Evaluate("a.length + a.join()").Should().Be("21,2");
    }

    [Test]
    public void AnUncheckedIteratorOfAnArrayIsUsed()
    {
        var engine = new Engine();
        var array = engine.Evaluate("var a = [1, 2]; a").AsObject();

        array.DefineOwnPropertyUnchecked(
            engine.Evaluate("Symbol.iterator"),
            new PropertyDescriptor(engine.Evaluate("(function* () { yield 9; })"), writable: true, enumerable: false, configurable: true));

        engine.Evaluate("[...a].join()").Should().Be("9");
    }

    [Test]
    public void AnUncheckedDefineOnLiveArgumentsIsReadBack()
    {
        var engine = new Engine();
        engine.SetValue("define", new Action<JsValue>(static o => o.AsObject().DefineOwnDataPropertyUnchecked("0", "new")));

        engine.Evaluate("(function (a) { define(arguments); return arguments[0] + ' ' + a; })(1)").Should().Be("new 1");
    }

    [Test]
    public void AWarmReadSeesAnUncheckedDefineOfADeletedName()
    {
        var engine = new Engine();
        engine.Execute("function f() { } delete f.name; function read() { return f.name; } for (var i = 0; i < 10; i++) { read(); }");

        engine.GetValue("f").AsObject().DefineOwnDataPropertyUnchecked("name", "new");

        engine.Evaluate("read()").Should().Be("new");
    }

    [Test]
    public void AnUncheckedNameOfATypeReferenceIsReadBack()
    {
        var engine = new Engine();
        var type = Jint.Runtime.Interop.TypeReference.CreateTypeReference(engine, typeof(HasStaticName));

        type.DefineOwnDataPropertyUnchecked("name", "new");

        type.Get("name").Should().Be("new");
        type.Get("name").Should().Be("new");
        type.GetOwnPropertyKeys().Count(static k => k == "name").Should().Be(1);
    }

    [TestCase(typeof(HasStaticNames))]
    [TestCase(typeof(HasLowerCaseStaticNames))]
    [TestCase(typeof(HasEnumNames))]
    public void AStaticMemberDoesNotHideWhatATypeReferenceIsAsAFunction(Type type)
    {
        var engine = new Engine();
        var reference = Jint.Runtime.Interop.TypeReference.CreateTypeReference(engine, type);
        engine.SetValue("T", reference);

        for (var i = 0; i < 2; i++)
        {
            reference.Get("name").Should().Be("typereference");
            reference.Get("length").Should().Be(0);
            engine.Evaluate("T.name + T.length + typeof T.prototype + Object.getOwnPropertyDescriptor(T, 'name').value")
                .Should().Be("typereference0objecttypereference");
        }
    }

    [Test]
    public void AScriptClassExtendsATypeWithAStaticMemberCalledPrototype()
    {
        var engine = new Engine();
        engine.SetValue("T", Jint.Runtime.Interop.TypeReference.CreateTypeReference(engine, typeof(HasStaticNames)));

        engine.Evaluate("class X extends T { }; Object.getPrototypeOf(X.prototype) === T.prototype").Should().Be(true);
        engine.Evaluate("T.Name + T.Length + T.Prototype").Should().Be("static12");
    }

    [Test]
    public void AnAccessorOnAnIteratorResultIsCalledWithTheReceiver()
    {
        foreach (var name in new[] { "value", "done" })
        {
            foreach (var isUnchecked in new[] { false, true })
            {
                var engine = new Engine();
                var result = engine.Evaluate("var r = [1][Symbol.iterator]().next(); r").AsObject();
                var accessor = new GetSetPropertyDescriptor(engine.Evaluate("(function () { return this; })"), JsValue.Undefined, enumerable: true, configurable: true);

                if (isUnchecked)
                {
                    result.DefineOwnPropertyUnchecked(name, accessor);
                }
                else
                {
                    result.DefineOwnProperty(name, accessor).Should().BeTrue();
                }

                engine.Evaluate($"typeof r.{name} + (r.{name} === r)").Should().Be("objecttrue");
                engine.Evaluate($"var o = Object.create(r); o.{name} === o").Should().Be(true);
                engine.Evaluate($"Object.defineProperty(r, '{name}', {{ get: undefined }}); typeof r.{name}").Should().Be("undefined");
            }
        }
    }

    [Test]
    public void AnElementAfterAnUncheckedCutTakesNoAttributesOfTheOldOne()
    {
        var engine = new Engine();
        var array = engine.Evaluate("var a = [1, 2, 3]; a").AsObject();
        array.GetOwnProperty("2").Writable = false;

        array.DefineOwnDataPropertyUnchecked("length", 2);

        engine.Evaluate("a.push(4); Object.getOwnPropertyDescriptor(a, '2').writable").Should().Be(true);
        engine.Evaluate("a[2] = 5; a.join()").Should().Be("1,2,5");
    }

    [Test]
    public void AnUncheckedLengthOfTheArrayPrototypeKeepsCuttingOnAssignment()
    {
        var engine = new Engine();
        engine.Evaluate("Array.prototype").AsObject().DefineOwnDataPropertyUnchecked("length", 2);

        engine.Evaluate("""
            var p = Array.prototype;
            function cut() { p.length = 0; }
            for (var i = 0; i < 5; i++) { p[1] = 1; cut(); }
            p.length + ' ' + (1 in p)
            """).Should().Be("0 false");
    }

    [Test]
    public void AnUncheckedIndexOnThePrototypeOfObjectsIsInherited()
    {
        var engine = new Engine();
        engine.Evaluate("[,,][1]").Should().Be(JsValue.Undefined);

        engine.Evaluate("Object.prototype").AsObject().DefineOwnDataPropertyUnchecked("1", "new");

        engine.Evaluate("[,,][1]").Should().Be("new");
    }

    [Test]
    public void AnUncheckedNextOfArrayIteratorsIsUsed()
    {
        var engine = new Engine();
        var prototype = engine.Evaluate("var p = Object.getPrototypeOf([][Symbol.iterator]()); [...[1, 2]]; p").AsObject();

        prototype.DefineOwnDataPropertyUnchecked("next", engine.Evaluate("(function () { return { done: true }; })"));

        engine.Evaluate("[...[1, 2]].length").Should().Be(0);
    }

    [TestCase("Object.prototype")]
    [TestCase("Object.getPrototypeOf([][Symbol.iterator]())")]
    [TestCase("Object.getPrototypeOf(Object.getPrototypeOf([][Symbol.iterator]()))")]
    public void AnUncheckedReturnOfIteratorsIsCalledOnClose(string prototype)
    {
        var engine = new Engine();
        engine.Execute("var closed = 0; function loop() { for (var x of [1, 2]) { break; } var [y] = [1, 2]; } loop();");

        engine.Evaluate(prototype).AsObject().DefineOwnDataPropertyUnchecked("return", engine.Evaluate("(function () { closed++; return {}; })"));

        engine.Evaluate("loop(); closed").Should().Be(2);
    }

    [Test]
    public void AnUncheckedIteratorMethodOfIteratorsIsUsed()
    {
        var engine = new Engine();
        var prototype = engine.Evaluate("var s = new Set([1]); [...s.values()]; Object.getPrototypeOf(s.values())").AsObject();

        prototype.DefineOwnPropertyUnchecked(
            engine.Evaluate("Symbol.iterator"),
            new PropertyDescriptor(engine.Evaluate("(function () { return [7][Symbol.iterator](); })"), writable: true, enumerable: false, configurable: true));

        engine.Evaluate("[...s.values()].join()").Should().Be("7");
    }

    public static class HasStaticName
    {
        public static string name => "static";
    }

    public class HasStaticNames
    {
        public static string Name => "static";
        public static int Length => 1;
        public static int Prototype => 2;
    }

    public class HasLowerCaseStaticNames
    {
        public static string name => "static";
        public static int length => 1;
        public static int prototype => 2;
    }

    public enum HasEnumNames
    {
        name = 1,
        length = 2,
        prototype = 3,
    }

    private sealed class TestFunction(Engine engine) : HostFunction(engine, "old", 1)
    {
        protected override JsValue Invoke(JsValue thisObject, JsValue[] arguments) => JsValue.Undefined;
    }
}
