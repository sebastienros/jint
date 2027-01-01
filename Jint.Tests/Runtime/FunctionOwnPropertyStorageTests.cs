#nullable enable

using Jint.Native;
using Jint.Native.Function;

namespace Jint.Tests.Runtime;

/// <summary>
/// A function keeps its <c>name</c> as a plain value until somebody asks for the descriptor, its <c>arguments</c> and
/// <c>caller</c> as a flag each, and what only constructors and classes need in an object of its own. Script sees ordinary
/// properties.
/// </summary>
[NonParallelizable] // counts allocated bytes
public class FunctionOwnPropertyStorageTests
{
    private const string Setup = """
        const keys = f => Reflect.ownKeys(f).join();
        const show = (o, k) => {
            const d = Object.getOwnPropertyDescriptor(o, k);
            return d === undefined ? 'none' : ('value' in d ? String(d.value) : 'accessor') + (d.writable ? 'w' : '') + (d.enumerable ? 'e' : '') + (d.configurable ? 'c' : '');
        };
        const named = function () { };
        function declared(a, b) { }
        """;

    [TestCase("show(named, 'name') + ',' + show(declared, 'name') + ',' + show(() => 1, 'name')", "namedc,declaredc,c")]
    [TestCase("keys(named)", "length,name,prototype,arguments,caller")]
    [TestCase("keys(declared) + ' ' + show(declared, 'name') + ' ' + keys(declared)", "length,name,prototype,arguments,caller declaredc length,name,prototype,arguments,caller")]
    [TestCase("keys(() => 1) + ' ' + keys(async function () { }) + ' ' + keys(function () { 'use strict'; }) + ' ' + keys({ m() { } }.m)", "length,name length,name length,name,prototype length,name")]
    [TestCase("show(named, 'arguments') + ',' + show(named, 'caller')", "nullc,undefinedc")]
    [TestCase("delete named.name + ' ' + keys(named) + ' ' + named.name + '|' + show(named, 'name')", "true length,prototype,arguments,caller |none")]
    [TestCase("delete named.arguments + ' ' + keys(named) + ' ' + show(named, 'arguments') + ' ' + show(named, 'caller')", "true length,name,prototype,caller none undefinedc")]
    [TestCase("show(named, 'caller'); delete named.caller; keys(named) + ' ' + show(named, 'caller')", "length,name,prototype,arguments none")]
    [TestCase("delete named.arguments; Object.defineProperty(named, 'arguments', { value: 5 }); named.x = 1; keys(named) + ' ' + show(named, 'arguments')", "length,name,prototype,caller,arguments,x 5")]
    [TestCase("Object.defineProperty(named, 'arguments', { value: 5 }); named.x = 1; keys(named) + ' ' + show(named, 'arguments')", "length,name,prototype,arguments,caller,x 5c")]
    [TestCase("Object.defineProperty(named, 'name', { value: 'other' }); show(named, 'name') + ' ' + keys(named)", "otherc length,name,prototype,arguments,caller")]
    [TestCase("Object.defineProperty(named, 'name', { writable: true }); named.name = 'set'; show(named, 'name')", "setwc")]
    [TestCase("(function () { 'use strict'; try { named.name = 'set'; } catch (e) { return e.name + ' ' + named.name; } })()", "TypeError named")]
    [TestCase("named.name = 'set'; named.name", "named")]
    [TestCase("Object.defineProperty(named, 'name', { get() { return 'got'; } }); named.name + ' ' + show(named, 'name') + ' ' + named.bind().name", "got accessorc bound got")]
    [TestCase("Object.defineProperty(named, 'name', { value: 7 }); named.name + ' ' + named.bind().name + '|'", "7 bound |")]
    [TestCase("Object.freeze(named); show(named, 'name') + ' ' + show(named, 'arguments') + ' ' + Object.isFrozen(named)", "named null true")]
    [TestCase("const s = Symbol('s'), o = { [s]() { }, get g() { return 1; }, 1: function () { }, ['a' + 'b']: () => 1, [Symbol()]: () => 1 }; [o[s].name, Object.getOwnPropertyDescriptor(o, 'g').get.name, o[1].name, o.ab.name, typeof o[1].name].join()", "[s],get g,1,ab,string")]
    [TestCase("class A { static name = 'field'; } class B { static name() { return 1; } } class C { } [A.name, typeof B.name, C.name, (class { }).name, keys(C)].join()", "field,function,C,,length,name,prototype")]
    [TestCase("let a; a = function () { }; const b = a; var { c = function () { } } = {}; [a.name, b.name, c.name].join()", "a,a,c")]
    [TestCase("new Function('return 1').name + ' ' + show(Math.max, 'name') + ' ' + show(Array, 'name') + ' ' + declared.bind().bind().name", "anonymous maxc Arrayc bound bound declared")]
    [TestCase("Object.getOwnPropertyDescriptor(declared, 'name') === Object.getOwnPropertyDescriptor(declared, 'name')", "false")]
    [TestCase("const t = Object.getOwnPropertyDescriptor(Function.prototype, 'caller').get; show(t, 'name') + ' ' + keys(t)", " length,name")]
    [TestCase("const f = function () { }; const before = f.hasOwnProperty('name'); delete f.name; Object.setPrototypeOf(f, { name: 'inherited' }); before + ' ' + f.name", "true inherited")]
    [TestCase("function P(v) { this.v = v; } let sum = 0; for (let i = 0; i < 40; i++) { sum += new P(i).v; if (i === 20) { P.prototype = { twice: 1 }; } } sum + ' ' + new P(1).twice + ' ' + keys(new P(1))", "780 1 v")]
    [TestCase("class F { a = 1; #b = 2; static c = eval('1 + 1'); get b() { return this.#b; } #m() { return 3; } m() { return this.#m(); } } const o = new F(); [o.a, o.b, F.c, o.m()].join()", "1,2,2,3")]
    [TestCase("class F { a = eval('arguments'); } try { new F(); } catch (e) { e.name }", "SyntaxError")]
    public void TheOwnPropertiesOfAFunctionAreOrdinary(string script, string expected)
        => new Engine().Evaluate(Setup + script).ToString().Should().Be(expected);

    [Test]
    public void TheHostReadsTheSameName()
    {
        var engine = new Engine();
        engine.Execute("const named = function () { }; function declared() { }");
        foreach (var name in new[] { "named", "declared" })
        {
            var function = (Function) engine.Evaluate(name);
            function.GetOwnFunctionNameForDisplay().Should().Be(name);
            function.PlainOwnName!.ToString().Should().Be(name);
            function.GetOwnProperty("name").Value.AsString().Should().Be(name);
            function.GetOwnFunctionNameForDisplay().Should().Be(name);
            function.PlainOwnName!.ToString().Should().Be(name);
        }
    }

#if NET
    [TestCase("f = () => 1;")]
    [TestCase("f = function () { };")]
    [TestCase("f = function (a) { 'use strict'; };")]
    [TestCase("(() => 1);")]
    [TestCase("(function () { });")]
    public void AClosureIsOneSmallObject(string statement)
    {
        var engine = new Engine();
        engine.Execute($"function run(n) {{ var f, i = 0; while (i < n) {{ {statement} i++; }} return i; }}");
        var run = engine.GetValue("run");
        JsValue few = 10, many = 1010;
        Measure(many);

        var bytes = (Measure(many) - Measure(few)) / 1000;
        bytes.Should().BeLessThanOrEqualTo(168);

        long Measure(JsValue n)
        {
            var before = GC.GetAllocatedBytesForCurrentThread();
            engine.Call(run, n).AsNumber().Should().Be(n.AsNumber());
            return GC.GetAllocatedBytesForCurrentThread() - before;
        }
    }
#endif
}
