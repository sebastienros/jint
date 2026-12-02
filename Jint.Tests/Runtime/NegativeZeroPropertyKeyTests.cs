#nullable enable

namespace Jint.Tests.Runtime;

/// <summary>
/// A property key is a String or a Symbol: <see href="https://tc39.es/ecma262/#sec-topropertykey">ToPropertyKey</see>
/// turns the Number -0 into <c>"0"</c>, and the <c>in</c> operator applies it before HasProperty
/// (<see href="https://tc39.es/ecma262/#sec-relational-operators-runtime-semantics-evaluation">RelationalExpression evaluation</see>).
/// Jint hands a numeric key to the exotic objects as the Number itself, so a typed array's
/// <see href="https://tc39.es/ecma262/#sec-canonicalnumericindexstring">CanonicalNumericIndexString</see> must read it
/// as the string it stands for. It read the Number -0 as the string <c>"-0"</c>, which is a canonical numeric string
/// but never a valid integer index, so <c>-0 in new Uint8Array([7])</c> was <c>false</c> (issue #4764). Every expected
/// value here is what Node prints.
/// </summary>
public class NegativeZeroPropertyKeyTests
{
    private static string Evaluate(string script) => new Engine().Evaluate(script).ToString();

    [Fact]
    public void IssueReproduction()
    {
        Evaluate("""
            const a = new Uint8Array([7]);
            [-0 in a, "0" in a, "-0" in a, Reflect.has(a, -0)].join(',');
            """).Should().Be("true,true,false,true");
    }

    [Theory]
    [InlineData("-0 in a", "true")]
    [InlineData("a[-0]", "7")]
    [InlineData("Object.hasOwn(a, -0)", "true")]
    [InlineData("JSON.stringify(Object.getOwnPropertyDescriptor(a, -0))", """{"value":7,"writable":true,"enumerable":true,"configurable":true}""")]
    [InlineData("delete a[-0]", "false")]
    [InlineData("a[-0] = 9; a[0]", "9")]
    [InlineData("Object.defineProperty(a, -0, { value: 5 }); a[0]", "5")]
    [InlineData("Reflect.set(a, -0, 6) + ',' + a[0]", "true,6")]
    [InlineData("Reflect.get(a, -0)", "7")]
    [InlineData("Reflect.deleteProperty(a, -0)", "false")]
    [InlineData("Reflect.defineProperty(a, -0, { value: 4 }) + ',' + a[0]", "true,4")]
    [InlineData("const k = -0; (k in a) + ',' + a[k] + ',' + Object.hasOwn(a, k)", "true,7,true")]
    [InlineData("const o = { k: -0 }; (o.k in a) + ',' + a[o.k]", "true,7")]
    [InlineData("[-0].map(k => k in a).join()", "true")]
    [InlineData("Object.prototype.propertyIsEnumerable.call(a, -0)", "true")]
    [InlineData("'-0' in a", "false")]
    [InlineData("a['-0'] === undefined", "true")]
    [InlineData("Reflect.defineProperty(a, '-0', { value: 1 })", "false")]
    public void TypedArrayReadsTheNumberMinusZeroAsIndexZero(string expression, string expected)
    {
        Evaluate($"const a = new Uint8Array([7, 8]); {expression}").Should().Be(expected);
    }

    [Theory]
    [InlineData("Int8Array")]
    [InlineData("Uint8ClampedArray")]
    [InlineData("Int16Array")]
    [InlineData("Uint16Array")]
    [InlineData("Int32Array")]
    [InlineData("Uint32Array")]
    [InlineData("Float32Array")]
    [InlineData("Float64Array")]
    [InlineData("BigInt64Array")]
    [InlineData("BigUint64Array")]
    public void EveryTypedArrayTypeHasIndexZeroUnderMinusZero(string constructor)
    {
        Evaluate($"const a = new {constructor}(1); (-0 in a) + ',' + Object.hasOwn(a, -0)").Should().Be("true,true");
    }

    [Fact]
    public void EmptyTypedArrayStillHasNoIndexZero()
    {
        Evaluate("const a = new Uint8Array(0); (-0 in a) + ',' + (a[-0] === undefined)").Should().Be("false,true");
    }

    [Theory]
    [InlineData("const s = new String('ab'); (-0 in s) + ',' + s[-0] + ',' + Object.hasOwn(s, -0) + ',' + (delete s[-0])", "true,a,true,false")]
    [InlineData("(function () { return (-0 in arguments) + ',' + arguments[-0] + ',' + Object.hasOwn(arguments, -0); })(3)", "true,3,true")]
    [InlineData("const arr = [3]; (-0 in arr) + ',' + arr[-0] + ',' + Object.hasOwn(arr, -0)", "true,3,true")]
    [InlineData("const arr = [3]; arr[-0] = 4; arr.length + ',' + arr[0] + ',' + Object.keys(arr).join()", "1,4,0")]
    [InlineData("const o = { 0: 1 }; (-0 in o) + ',' + o[-0]", "true,1")]
    [InlineData("const a = new Uint8Array([7]); ({ toString() { return '0'; } }) in a", "true")]
    [InlineData("let seen; const p = new Proxy({}, { has(t, k) { seen = typeof k + ':' + k; return true; } }); -0 in p; seen", "string:0")]
    public void OtherExoticObjectsReadTheNumberMinusZeroAsIndexZero(string script, string expected)
    {
        Evaluate(script).Should().Be(expected);
    }
}
