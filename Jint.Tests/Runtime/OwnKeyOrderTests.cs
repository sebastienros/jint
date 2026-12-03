#nullable enable

namespace Jint.Tests.Runtime;

/// <summary>
/// An ordinary object lists its integer-index keys ascending, then its string keys in creation order, then its symbols
/// (https://tc39.es/ecma262/#sec-ordinaryownpropertykeys), whatever slot a built-in keeps in a field. Expected values
/// are Node's.
/// </summary>
public class OwnKeyOrderTests
{
    private const string Setup = """
        var s = Symbol("s");
        function list(keys) { return keys.map(String).join(","); }
        """;

    [Theory]
    [InlineData("var re = /a/; re[0] = 1; re.x = 2; list(Reflect.ownKeys(re))", "0,lastIndex,x")]
    [InlineData("var re = /a/; re.x = 2; re[0] = 1; list(Object.getOwnPropertyNames(re))", "0,lastIndex,x")]
    [InlineData("var re = /a/g; re[2] = 1; re[1] = 1; list(Reflect.ownKeys(re))", "1,2,lastIndex")]
    [InlineData("var re = /a/; re[s] = 1; re[0] = 1; list(Reflect.ownKeys(re))", "0,lastIndex,Symbol(s)")]
    [InlineData("var re = /a/; list(Object.getOwnPropertyNames(re))", "lastIndex")]
    [InlineData("var re = /a/; re[s] = 1; list(Object.getOwnPropertyNames(re))", "lastIndex")]
    [InlineData("var re = /a/; re[s] = 1; list(Object.getOwnPropertySymbols(re))", "Symbol(s)")]
    [InlineData("list(Object.getOwnPropertySymbols(/a/))", "")]
    [InlineData("var re = /a/; re[0] = 1; list(Object.keys(re))", "0")]
    [InlineData("var re = /a/; re[0] = 1; var r = []; for (var k in re) r.push(k); list(r)", "0")]
    public void ARegExpListsItsIndexKeysBeforeLastIndex(string expression, string expected)
    {
        var engine = new Engine();
        engine.Execute(Setup);

        engine.Evaluate(expression).AsString().Should().Be(expected);
    }

    [Theory]
    [InlineData("var r = [1][Symbol.iterator]().next(); r[0] = 1; list(Reflect.ownKeys(r))", "0,value,done")]
    [InlineData("var r = [1][Symbol.iterator]().next(); r.x = 1; r[3] = 1; r[1] = 1; list(Reflect.ownKeys(r))", "1,3,value,done,x")]
    [InlineData("var r = [].values().next(); r[0] = 1; list(Object.getOwnPropertyNames(r))", "0,value,done")]
    [InlineData("var r = [1][Symbol.iterator]().next(); r[s] = 1; r[0] = 1; list(Reflect.ownKeys(r))", "0,value,done,Symbol(s)")]
    [InlineData("var r = [1][Symbol.iterator]().next(); r[s] = 1; list(Object.getOwnPropertyNames(r))", "value,done")]
    public void AnIteratorResultListsItsIndexKeysBeforeValueAndDone(string expression, string expected)
    {
        var engine = new Engine();
        engine.Execute(Setup);

        engine.Evaluate(expression).AsString().Should().Be(expected);
    }

    // Built-ins that keep a slot in a field and already put the index keys first; pinned so the audit stays true.
    [Theory]
    [InlineData("var f = function () {}; f[0] = 1; f[5] = 1; f.z = 1; list(Reflect.ownKeys(f).filter(k => k !== 'arguments' && k !== 'caller'))", "0,5,length,name,prototype,z")]
    [InlineData("var f = () => {}; f[3] = 1; list(Reflect.ownKeys(f))", "3,length,name")]
    [InlineData("class C { static m() {} } C[1] = 1; list(Reflect.ownKeys(C))", "1,length,name,prototype,m")]
    [InlineData("var o = new String('ab'); o[5] = 1; o.q = 1; list(Reflect.ownKeys(o))", "0,1,5,length,q")]
    [InlineData("var o = new String('ab'); o.q = 1; o[5] = 1; list(Reflect.ownKeys(o))", "0,1,5,length,q")]
    [InlineData("(function () { arguments[7] = 1; arguments.k = 1; return list(Reflect.ownKeys(arguments).map(String)); })(1, 2)", "0,1,7,length,callee,k,Symbol(Symbol.iterator)")]
    [InlineData("var e = new Error('m'); e[0] = 1; e.k = 1; list(Object.getOwnPropertyNames(e).filter(k => k !== 'stack'))", "0,message,k")]
    [InlineData("var e = new Error('m', { cause: 1 }); e[0] = 1; list(Object.getOwnPropertyNames(e).filter(k => k !== 'stack'))", "0,message,cause")]
    [InlineData("var a = [1]; a.x = 1; list(Reflect.ownKeys(a))", "0,length,x")]
    [InlineData("var t = new Uint8Array(2); t.k = 1; list(Reflect.ownKeys(t))", "0,1,k")]
    public void OtherSlotKeepingBuiltInsKeepIndicesFirst(string expression, string expected)
    {
        var engine = new Engine();
        engine.Execute(Setup);

        engine.Evaluate(expression).AsString().Should().Be(expected);
    }
}
