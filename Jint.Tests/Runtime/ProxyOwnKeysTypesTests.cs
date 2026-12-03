#nullable enable

namespace Jint.Tests.Runtime;

/// <summary>
/// GetOwnPropertyKeys(O, type) keeps only the keys of the requested type from O.[[OwnPropertyKeys]]()
/// (https://tc39.es/ecma262/#sec-getownpropertykeys), so <c>Object.getOwnPropertyNames</c> sees strings only and
/// <c>Object.getOwnPropertySymbols</c> symbols only, for every kind of object. Expected values are Node's.
/// </summary>
public class ProxyOwnKeysTypesTests
{
    private const string Setup = """
        var a = Symbol("a"), b = Symbol("b");
        var withTrap = new Proxy({ length: 0, [a]: 1, [b]: 2 }, { ownKeys(t) { return Reflect.ownKeys(t); } });
        var noTrap = new Proxy({ length: 0, [a]: 1, [b]: 2 }, {});
        function list(keys) { return keys.map(String).join(", "); }
        """;

    [Theory]
    [InlineData("list(Object.getOwnPropertyNames(withTrap))", "length")]
    [InlineData("list(Object.getOwnPropertySymbols(withTrap))", "Symbol(a), Symbol(b)")]
    [InlineData("list(Reflect.ownKeys(withTrap))", "length, Symbol(a), Symbol(b)")]
    [InlineData("list(Object.keys(withTrap))", "length")]
    [InlineData("list(Object.getOwnPropertyNames(noTrap))", "length")]
    [InlineData("list(Object.getOwnPropertySymbols(noTrap))", "Symbol(a), Symbol(b)")]
    [InlineData("var r = []; for (var k in withTrap) r.push(k); list(r)", "length")]
    [InlineData("list(Object.keys({ ...withTrap }))", "length")]
    [InlineData("list(Object.getOwnPropertySymbols(Object.getOwnPropertyDescriptors(withTrap)))", "Symbol(a), Symbol(b)")]
    [InlineData("list(Object.getOwnPropertyNames(Object.getOwnPropertyDescriptors(withTrap)))", "length")]
    public void ATrapResultIsFilteredByKeyType(string expression, string expected)
    {
        var engine = new Engine();
        engine.Execute(Setup);

        engine.Evaluate(expression).AsString().Should().Be(expected);
    }

    [Fact]
    public void TheInvariantsAreCheckedAgainstTheWholeTrapResultBeforeItIsFiltered()
    {
        // a non-configurable symbol key the trap leaves out is a TypeError even when only names are asked for
        var engine = new Engine();
        engine.Evaluate("""
            var s = Symbol("s");
            var target = Object.defineProperty({}, s, { value: 1, configurable: false });
            var p = new Proxy(target, { ownKeys() { return []; } });
            var name;
            try { Object.getOwnPropertyNames(p); name = "no error"; } catch (e) { name = e.constructor.name; }
            name
            """).AsString().Should().Be("TypeError");
    }

    [Theory]
    [InlineData("list(Object.getOwnPropertyNames(ta))", "0, 1, k")]
    [InlineData("list(Object.getOwnPropertySymbols(ta))", "Symbol(s)")]
    [InlineData("var r = []; for (var k in ta) r.push(k); list(r)", "0, 1, k")]
    [InlineData("list(Reflect.ownKeys(ta))", "0, 1, k, Symbol(s)")]
    public void ATypedArrayListsOnlyTheKeysOfTheRequestedType(string expression, string expected)
    {
        var engine = new Engine();
        engine.Execute("""
            var s = Symbol("s");
            var ta = new Uint8Array(2); ta.k = 1; ta[s] = 1;
            function list(keys) { return keys.map(String).join(", "); }
            """);

        engine.Evaluate(expression).AsString().Should().Be(expected);
    }
}
