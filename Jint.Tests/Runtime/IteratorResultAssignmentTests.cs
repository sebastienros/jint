#nullable enable

namespace Jint.Tests.Runtime;

/// <summary>
/// The result object of a built-in iterator is an ordinary object (https://tc39.es/ecma262/#sec-createiterresultobject), so an
/// assignment to its <c>value</c> or <c>done</c> does what it does to an object literal
/// (https://tc39.es/ecma262/#sec-ordinarysetwithowndescriptor), although the engine keeps the two in fields.
/// </summary>
public class IteratorResultAssignmentTests
{
    private const string Setup = """
        function attempt(f) { try { f(); return 'ok'; } catch (e) { return e.name; } }
        function strictSet(o, k, v) { 'use strict'; o[k] = v; }
        """;

    [TestCase("r[k] = 5; r[k]", "5")]
    [TestCase("Object.preventExtensions(r); r[k] = 5; r[k]", "5")]
    [TestCase("Object.getOwnPropertyDescriptor(r, k); r[k] = 5; r[k] + ' ' + Object.getOwnPropertyDescriptor(r, k).value", "5 5")]
    [TestCase("Object.seal(r); r[k] = 5; r[k]", "5")]
    [TestCase("delete r[k]; r[k] = 5; r[k] + ' ' + Object.keys(r).length", "5 2")]
    // a setter
    [TestCase("var s; Object.defineProperty(r, k, { get() { return 7; }, set(v) { s = [this === r, v].join(); } }); r[k] = 5; s + ' ' + r[k]", "true,5 7")]
    [TestCase("var s; Object.defineProperty(r, k, { set(v) { s = this === o; } }); var o = Object.create(r); o[k] = 5; s + ' ' + Object.keys(o).length", "true 0")]
    [TestCase("Object.defineProperty(r, k, { get() { return 7; } }); attempt(() => strictSet(r, k, 5)) + ' ' + r[k]", "TypeError 7")]
    // read-only
    [TestCase("Object.defineProperty(r, k, { value: 7, writable: false }); r[k] = 5; r[k]", "7")]
    [TestCase("Object.defineProperty(r, k, { value: 7, writable: false }); attempt(() => strictSet(r, k, 5)) + ' ' + r[k]", "TypeError 7")]
    [TestCase("Object.defineProperty(r, k, { value: 7 }); Object.freeze(r); Reflect.set(r, k, 5) + ' ' + r[k]", "false 7")]
    // another receiver
    [TestCase("r[k] = 1; var o = Object.create(r); o[k] = 5; r[k] + ' ' + o[k] + ' ' + Object.keys(o)", "1 5 KEY")]
    [TestCase("r[k] = 1; Object.getOwnPropertyDescriptor(r, k); var o = Object.create(r); o[k] = 5; r[k] + ' ' + o[k]", "1 5")]
    [TestCase("r[k] = 1; var o = {}; Reflect.set(r, k, 5, o) + ' ' + r[k] + ' ' + o[k]", "true 1 5")]
    [TestCase("r[k] = 1; Reflect.set(r, k, 5, 'primitive') + ' ' + r[k]", "false 1")]
    [TestCase("r[k] = 1; var o = Object.freeze(Object.create(r)); attempt(() => strictSet(o, k, 5)) + ' ' + r[k]", "TypeError 1")]
    public void AnAssignmentDoesWhatItDoesToAnObjectLiteral(string script, string expected)
    {
        foreach (var key in new[] { "value", "done" })
        {
            foreach (var result in new[] { "{ value: 1, done: false }", "[1][Symbol.iterator]().next()", "(function* () { yield 1; })().next()" })
            {
                var engine = new Engine();
                engine.Execute(Setup);
                engine.Execute($"var k = '{key}'; var r = {result};");

                engine.Evaluate($"{script.Replace("r[k]", "r." + key)}").ToString().Should().Be(expected.Replace("KEY", key), result + " " + key);
            }
        }
    }
}
