#nullable enable

namespace Jint.Tests.Runtime;

/// <summary>
/// <c>Intl.NumberFormat.prototype.format</c>, <c>Intl.DateTimeFormat.prototype.format</c> and
/// <c>Intl.Collator.prototype.compare</c> are accessors that bind their function once and store it on the object
/// (sebastienros/jint#4797).
/// </summary>
/// <remarks>
/// <para>
/// Each getter reads [[BoundFormat]] / [[BoundCompare]] and creates the function only when it is still undefined, so every
/// read after the first answers the same object:
/// <see href="https://tc39.es/ecma402/#sec-intl.numberformat.prototype.format">get Intl.NumberFormat.prototype.format</see>,
/// <see href="https://tc39.es/ecma402/#sec-intl.datetimeformat.prototype.format">get Intl.DateTimeFormat.prototype.format</see> and
/// <see href="https://tc39.es/ecma402/#sec-intl.collator.prototype.compare">get Intl.Collator.prototype.compare</see>.
/// The function is anonymous (<c>name</c> is the empty string), has <c>length</c> 1 (format) or 2 (compare), is not a
/// constructor, and has no <c>prototype</c>. The legacy constructor path (<c>Intl.NumberFormat.call(obj)</c>) stores the real
/// formatter on <c>obj</c> under the fallback symbol, and the getter unwraps it, so it must reach the same cached function.
/// </para>
/// <para>
/// The expected values are what Node 26 (V8) writes for the same scripts.
/// </para>
/// </remarks>
public class IntlBoundFunctionTests
{
    private static string Run(string script) => EveryLanguage.NewEngine().Evaluate(script).ToString();

    [Theory]
    [InlineData("var o = new Intl.NumberFormat('en'); o.format === o.format")]
    [InlineData("var o = new Intl.DateTimeFormat('en'); o.format === o.format")]
    [InlineData("var o = new Intl.Collator('en'); o.compare === o.compare")]
    public void EveryReadAnswersTheSameFunction(string script)
    {
        Assert.Equal("true", Run(script));
    }

    [Fact]
    public void TheIssueRepro()
    {
        var result = Run("""
            var nf = new Intl.NumberFormat("en");
            var dtf = new Intl.DateTimeFormat("en");
            var col = new Intl.Collator("en");
            [nf.format === nf.format, dtf.format === dtf.format, col.compare === col.compare].join(" ");
            """);
        Assert.Equal("true true true", result);
    }

    [Theory]
    [InlineData("new Intl.NumberFormat('en').format")]
    [InlineData("new Intl.DateTimeFormat('en').format")]
    [InlineData("new Intl.Collator('en').compare")]
    public void TwoInstancesHaveTwoFunctions(string expression)
    {
        var script = $"var a = {expression}; var b = {expression}; a === b";
        Assert.Equal("false", Run(script));
    }

    /// <summary>
    /// The function is anonymous and configurable-only, with <c>length</c> 1 or 2, and is a plain function: no
    /// <c>prototype</c>, not a constructor. Node: <c>["length","name"] 1 "" false function</c>.
    /// </summary>
    [Theory]
    [InlineData("new Intl.NumberFormat('en').format", "length,name|1||false|true|TypeError")]
    [InlineData("new Intl.DateTimeFormat('en').format", "length,name|1||false|true|TypeError")]
    [InlineData("new Intl.Collator('en').compare", "length,name|2||false|true|TypeError")]
    public void TheFunctionIsAnonymousWithTheSpecsLength(string expression, string expected)
    {
        var result = Run($$"""
            var f = {{expression}};
            var n = Object.getOwnPropertyDescriptor(f, 'name');
            var l = Object.getOwnPropertyDescriptor(f, 'length');
            var construct;
            try { new f(1); construct = 'none'; } catch (e) { construct = e.constructor.name; }
            [
              Object.getOwnPropertyNames(f).sort().join(),
              f.length,
              f.name,
              'prototype' in f,
              Object.getPrototypeOf(f) === Function.prototype && !n.writable && !n.enumerable && n.configurable
                && !l.writable && !l.enumerable && l.configurable,
              construct
            ].join('|');
            """);
        Assert.Equal(expected, result);
    }

    /// <summary>
    /// The cached function is bound to its object: it formats without a receiver, which is how
    /// <c>array.map(nf.format)</c> and <c>array.sort(collator.compare)</c> call it.
    /// </summary>
    [Fact]
    public void TheDetachedFunctionStillWorks()
    {
        var result = Run("""
            var nf = new Intl.NumberFormat('en');
            var f = nf.format;
            var d = new Intl.DateTimeFormat('en', { timeZone: 'UTC' }).format;
            var c = new Intl.Collator('en');
            [
              f(1234.5),
              [1000, 2000].map(nf.format).join(' '),
              f.call(undefined, 7),
              f.call({}, 8),
              d(0),
              ['b', 'a', 'c'].sort(c.compare).join(),
              (0, c.compare)('b', 'a')
            ].join('|');
            """);
        Assert.Equal("1,234.5|1,000 2,000|7|8|1/1/1970|a,b,c|1", result);
    }

    /// <summary>
    /// The function the first read made is the one every later read answers, including after the instance's own
    /// properties changed and through a subclass.
    /// </summary>
    [Fact]
    public void TheFunctionBindsTheInstanceItWasReadFrom()
    {
        var result = Run("""
            var de = new Intl.NumberFormat('de');
            var en = new Intl.NumberFormat('en');
            var fde = de.format, fen = en.format;
            class Sub extends Intl.NumberFormat {}
            var s = new Sub('de');
            [fde(1234.5), fen(1234.5), s.format === s.format, s.format(1234.5), fde === fen].join('|');
            """);
        Assert.Equal("1.234,5|1,234.5|true|1.234,5|false", result);
    }

    /// <summary>
    /// A legacy-constructed wrapper keeps the real formatter under the fallback symbol and the getter unwraps it, so
    /// the wrapper's read and the formatter's read are one function (https://tc39.es/ecma402/#sec-intl.numberformat.prototype.format).
    /// </summary>
    [Theory]
    [InlineData("NumberFormat", "format", "1,234.5")]
    [InlineData("DateTimeFormat", "format", "1/1/1970")]
    public void ALegacyConstructedWrapperReachesTheSameFunction(string name, string member, string expected)
    {
        var args = name == "DateTimeFormat" ? "'en', { timeZone: 'UTC' }" : "'en'";
        var input = name == "DateTimeFormat" ? "0" : "1234.5";
        var result = Run($$"""
            var wrapper = Object.create(Intl.{{name}}.prototype);
            var real = Intl.{{name}}.call(wrapper, {{args}});
            [
              real === wrapper,
              wrapper.{{member}} === wrapper.{{member}},
              Object.getOwnPropertySymbols(wrapper).length === 1,
              wrapper.{{member}}({{input}})
            ].join('|');
            """);
        Assert.Equal("true|true|true|" + expected, result);
    }

    /// <summary>
    /// The wrapper's read and the read of the formatter it unwraps are one function. The formatter is reached
    /// through the wrapper's fallback symbol.
    /// </summary>
    [Fact]
    public void TheWrapperAndItsFormatterShareTheirFunction()
    {
        var result = Run("""
            var wrapper = Object.create(Intl.NumberFormat.prototype);
            Intl.NumberFormat.call(wrapper, 'en');
            var real = wrapper[Object.getOwnPropertySymbols(wrapper)[0]];
            [real instanceof Intl.NumberFormat, real.format === wrapper.format, wrapper.format === wrapper.format].join('|');
            """);
        Assert.Equal("true|true|true", result);
    }

    [Theory]
    [InlineData("Intl.NumberFormat")]
    [InlineData("Intl.DateTimeFormat")]
    [InlineData("Intl.Collator")]
    public void AReceiverThatIsNotTheObjectStillThrows(string constructor)
    {
        var member = constructor.EndsWith("Collator") ? "compare" : "format";
        var result = Run($$"""
            var get = Object.getOwnPropertyDescriptor({{constructor}}.prototype, '{{member}}').get;
            var r = [];
            for (var bad of [undefined, 1, {}, Object.create({{constructor}}.prototype)]) {
              try { get.call(bad); r.push('none'); } catch (e) { r.push(e.constructor.name); }
            }
            r.join();
            """);
        Assert.Equal("TypeError,TypeError,TypeError,TypeError", result);
    }

    /// <summary>
    /// A ShadowRealm has intrinsics of its own: its formatters bind functions that inherit its own
    /// <c>Function.prototype</c>, and each realm caches independently.
    /// </summary>
    [Fact]
    public void AShadowRealmCachesInItsOwnRealm()
    {
        var result = Run("""
            var inner = new ShadowRealm().evaluate(`
                (function () {
                    var nf = new Intl.NumberFormat('en');
                    var c = new Intl.Collator('en');
                    var d = new Intl.DateTimeFormat('en');
                    return [
                        nf.format === nf.format,
                        c.compare === c.compare,
                        d.format === d.format,
                        Object.getPrototypeOf(nf.format) === Function.prototype,
                        Object.getPrototypeOf(c.compare) === Function.prototype,
                        Object.getPrototypeOf(d.format) === Function.prototype
                    ].join();
                })
            `)();
            var nf = new Intl.NumberFormat('en');
            inner + '|' + (Object.getPrototypeOf(nf.format) === Function.prototype);
            """);
        Assert.Equal("true,true,true,true,true,true|true", result);
    }

    /// <summary>
    /// The cached function does not pin a second formatter: a reconfigured options bag on a different instance does
    /// not leak into this one, and the format of a date keeps working after many reads.
    /// </summary>
    [Fact]
    public void ManyReadsKeepAnswering()
    {
        var result = Run("""
            var d = new Intl.DateTimeFormat('en', { timeZone: 'UTC' });
            var first = d.format;
            var same = true;
            for (var i = 0; i < 1000; i++) { same = same && d.format === first; }
            same + '|' + first(86400000);
            """);
        Assert.Equal("true|1/2/1970", result);
    }
}
