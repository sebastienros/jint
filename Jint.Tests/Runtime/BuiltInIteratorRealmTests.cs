#nullable enable

namespace Jint.Tests.Runtime;

/// <summary>
/// A built-in iterator inherits from the prototype of the realm whose function created it
/// (<a href="https://tc39.es/ecma262/#sec-createmapiterator">CreateMapIterator</a>,
/// <a href="https://tc39.es/ecma262/#sec-createsetiterator">CreateSetIterator</a>), whichever realm the collection comes
/// from and whichever realm calls. The second realm comes from <c>$262.createRealm()</c>, whose identities a ShadowRealm
/// would hide.
/// </summary>
public class BuiltInIteratorRealmTests
{
    private const string Map = "[[1, 2]]";
    private const string Set = "[1]";

    [TestCase("Map", Map, "entries")]
    [TestCase("Map", Map, "keys")]
    [TestCase("Map", Map, "values")]
    [TestCase("Map", Map, "Symbol.iterator")]
    [TestCase("Set", Set, "entries")]
    [TestCase("Set", Set, "keys")]
    [TestCase("Set", Set, "values")]
    [TestCase("Set", Set, "Symbol.iterator")]
    [TestCase("Array", Set, "entries")]
    [TestCase("Array", Set, "keys")]
    [TestCase("Array", Set, "values")]
    [TestCase("Array", Set, "Symbol.iterator")]
    [TestCase("Uint8Array", Set, "entries")]
    [TestCase("Uint8Array", Set, "keys")]
    [TestCase("Uint8Array", Set, "values")]
    [TestCase("Uint8Array", Set, "Symbol.iterator")]
    [TestCase("String", "'a'", "Symbol.iterator")]
    [TestCase("RegExp", "'a', 'g'", "Symbol.matchAll")]
    public void TheIteratorHasThePrototypeOfTheRealmOfTheFunction(string type, string arguments, string method)
    {
        var key = method.StartsWith("Symbol.", StringComparison.Ordinal) ? method : $"'{method}'";
        var engine = new Engine();
        Test262Object.Install(engine);
        engine.Execute($$"""
            const other = $262.createRealm().global;
            const create = global => new global.{{type}}({{arguments}});
            const proto = Object.getPrototypeOf;
            const method = global => global.{{type}}.prototype[{{key}}];
            const mine = proto(method(globalThis).call(create(globalThis)));
            const others = proto(method(other).call(create(other)));

            // the same calls, made by code of the other realm
            const callThere = other.eval('(function (method, target) { return Object.getPrototypeOf(method.call(target)); })');
            """);

        engine.Evaluate("""
            [
                mine !== others,
                others === proto(method(other).call(create(globalThis))),
                mine === proto(method(globalThis).call(create(other))),
                others === callThere(method(other), create(globalThis)),
                mine === callThere(method(globalThis), create(other)),
                mine === callThere(method(globalThis), create(globalThis)),
            ].join()
            """).AsString().Should().Be("true,true,true,true,true,true");
    }

    [Test]
    public void AnIteratorOfTheOtherRealmStepsTheCollection()
    {
        var engine = new Engine();
        Test262Object.Install(engine);
        engine.Evaluate("""
            const other = $262.createRealm().global;
            const map = new Map([[1, 2], [3, 4]]);
            const set = new Set([5, 6]);
            const entries = other.Map.prototype.entries.call(map);
            const values = other.Set.prototype.values.call(set);
            [entries.next().value, ...entries, ...values, entries instanceof other.Iterator, values instanceof Iterator].join()
            """).AsString().Should().Be("1,2,3,4,5,6,true,false");
    }
}
