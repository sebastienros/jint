#nullable enable

using Jint.Native.Json;
using JintUnicode = Jint.Runtime.RegExp.Unicode.UnicodeProperties;

namespace Jint.Tests.Runtime;

/// <summary>
/// The faults that the fuzzing of https://ucsbplse.github.io/ found: sebastienros/jint#5275 to #5279.
/// </summary>
public class FuzzedConformanceTests
{
    private readonly Engine _engine = new();

    [Theory]
    [InlineData("JSON.stringify(f)", "\"Y\"")]
    [InlineData("JSON.stringify(f, undefined, 2)", "\"Y\"")]
    [InlineData("JSON.stringify(f, null)", "\"Y\"")]
    [InlineData("JSON.stringify(new Proxy(f, {}))", "\"Y\"")]
    [InlineData("JSON.stringify([f, { f }])", "[\"Y\",{\"f\":\"Y\"}]")]
    [InlineData("String(JSON.stringify(function () { }))", "undefined")]
    [InlineData("String(JSON.stringify(class { }))", "undefined")]
    public void StringifyCallsToJsonOfAFunction(string source, string expected)
    {
        _engine.Execute("function f() { } f.toJSON = () => 'Y';");
        _engine.Evaluate(source).AsString().Should().Be(expected);
    }

    [Fact]
    public void TheSerializerCallsToJsonOfAFunction()
    {
        var function = _engine.Evaluate("(function () { function f() { } f.toJSON = k => 'key:' + k; return f; })()");
        new JsonSerializer(_engine).Serialize(function).AsString().Should().Be("\"key:\"");
        new JsonSerializer(_engine).Serialize(_engine.Evaluate("(function () { })")).IsUndefined().Should().BeTrue();
    }

    [Theory]
    [InlineData("\u00AA\u03A3", "\u00AA\u03C2")] // Other_Lowercase, category Lo
    [InlineData("\u00BA\u03A3", "\u00BA\u03C2")]
    [InlineData("\u24B6\u03A3", "\u24D0\u03C2")] // Other_Uppercase, category So
    [InlineData("\u2160\u03A3", "\u2170\u03C2")] // Other_Uppercase, category Nl
    [InlineData("\u02B0\u03A3", "\u02B0\u03C3")] // both Cased and Case_Ignorable: skipped, so nothing cased precedes
    [InlineData("A\u02B0\u03A3", "a\u02B0\u03C2")]
    [InlineData("A\u03A3\u02B0B", "a\u03C3\u02B0b")]
    [InlineData("A\u03A3\u00AA", "a\u03C3\u00AA")] // a cased character follows
    [InlineData("A\u03A3\u02B0", "a\u03C2\u02B0")]
    [InlineData("A.\u03A3", "a.\u03C2")]
    [InlineData("1\u03A3", "1\u03C3")]
    [InlineData("\u05D0\u03A3", "\u05D0\u03C3")] // category Lo without the property
    public void ASigmaIsFinalAfterEveryCasedCharacter(string source, string expected)
    {
        _engine.SetValue("s", source);
        _engine.Evaluate("s.toLowerCase()").AsString().Should().Be(expected);
        _engine.Evaluate("s.toLocaleLowerCase('en')").AsString().Should().Be(expected);
    }

    [Fact]
    public void TheCasePropertiesAreThoseOfTheRegularExpressions()
    {
        _engine.SetValue("isCased", new Func<int, bool>(JintUnicode.IsCased));
        _engine.SetValue("isCaseIgnorable", new Func<int, bool>(JintUnicode.IsCaseIgnorable));
        _engine.Evaluate("""
            const wrong = [];
            // The last plane with a cased character is the first, and tags and variation selectors are in the fourteenth.
            for (const [from, to] of [[0, 0x1FFFF], [0xE0000, 0xE01FF]]) {
                for (let c = from; c <= to; c++) {
                    const s = String.fromCodePoint(c);
                    if (isCased(c) !== /^\p{Cased}$/u.test(s) || isCaseIgnorable(c) !== /^\p{Case_Ignorable}$/u.test(s)) {
                        wrong.push(c.toString(16));
                    }
                }
            }
            wrong.join();
            """).AsString().Should().BeEmpty();
    }

    [Theory]
    [InlineData("read()")]
    [InlineData("call()")]
    public void AnElementOfArrayPrototypeThatBecomesAGetterIsReadThroughIt(string use)
    {
        _engine.Evaluate($$"""
            Array.prototype["1"] = () => "s";
            function read() { return Array.prototype["1"](); }
            function call() { const f = Array.prototype["1"]; return f(); }
            const before = {{use}} + {{use}};
            Reflect.defineProperty(Array.prototype, "1", { get() { return () => "G"; }, configurable: true });
            const getter = {{use}};
            delete Array.prototype["1"];
            before + getter + (Array.prototype["1"] === undefined);
            """).AsString().Should().Be("ssGtrue");
    }

    [Fact]
    public void AnInheritedElementOfArrayPrototypeThatBecomesAGetterIsReadThroughIt()
    {
        _engine.Evaluate("""
            Array.prototype["1"] = "s";
            const o = Object.create(Array.prototype);
            function read() { return o["1"]; }
            const out = [read(), read()];
            Reflect.defineProperty(Array.prototype, "1", { get() { return "G"; }, configurable: true });
            out.push(read());
            delete Array.prototype["1"];
            out.push(read());
            out.map(String).join();
            """).AsString().Should().Be("s,s,G,undefined");
    }

    [Fact]
    public void AnElementOfArrayPrototypeIsReadAfterItIsRemoved()
    {
        _engine.Evaluate("""
            Array.prototype["0"] = "s";
            function read() { return Array.prototype["0"]; }
            const out = [read(), read()];
            Array.prototype.length = 0;
            out.push(read());
            Array.prototype.push("p");
            out.push(read());
            out.map(String).join();
            """).AsString().Should().Be("s,s,undefined,p");
    }

    [Fact]
    public void AStoreToAnElementOfArrayPrototypeReachesTheElement()
    {
        _engine.Evaluate("""
            Array.prototype["1"] = 1;
            function store(v) { Array.prototype["1"] = v; }
            function add(v) { Array.prototype["1"] += v; }
            const out = [];
            for (let i = 2; i < 4; i++) { store(i); out.push(Array.prototype[1], [,,][1]); }
            for (let i = 0; i < 2; i++) { add(10); out.push(Array.prototype[1], [,,][1]); }
            let seen = 0;
            Reflect.defineProperty(Array.prototype, "1", { get() { return 5; }, set(v) { seen = v; }, configurable: true });
            store(7); out.push(seen);
            add(1); out.push(seen);
            delete Array.prototype["1"];
            out.join();
            """).AsString().Should().Be("2,2,3,3,13,13,23,23,7,6");
    }

    [Fact]
    public void AStringObjectShowsAPropertyNamedInfinity()
    {
        _engine.Evaluate("""
            const s = new String("abc");
            const before = "Infinity" in s;
            s["Infinity"] = "own";
            String.prototype["Infinity"] = "inherited";
            [
                before, s["Infinity"], s[Infinity], "abc"["Infinity"], "abc".Infinity, "abc"[1 / 0],
                "Infinity" in s, s.hasOwnProperty("Infinity"), Object.getOwnPropertyDescriptor(s, "Infinity").value,
                Object.keys(s), delete s.Infinity, s.Infinity,
            ].join();
            """).AsString().Should().Be("false,own,own,inherited,inherited,inherited,true,true,own,0,1,2,Infinity,true,inherited");
    }

    [Theory]
    [InlineData("1e308", 1e308)]
    [InlineData("-1.7976931348623157e308", double.MaxValue)]
    [InlineData("1e200, 1e200", 1.414213562373095e+200)]
    [InlineData("1e-200, 1e-200", 1.414213562373095e-200)]
    [InlineData("3e300, 4e300", 5e300)]
    [InlineData("5e-324", double.Epsilon)]
    [InlineData("5e-324, 0, -0", double.Epsilon)]
    [InlineData("1e-320, 1", 1)]
    [InlineData("1e308, 1e-308", 1e308)]
    [InlineData("1e160, 1e150", 1e160)]
    [InlineData("3, 4", 5)]
    [InlineData("-0", 0)]
    [InlineData("", 0)]
    [InlineData("1.7e308, 1.7e308", double.PositiveInfinity)]
    [InlineData("NaN, -Infinity", double.PositiveInfinity)]
    [InlineData("1e308, 1e308, NaN", double.NaN)]
    [InlineData("1e-300, NaN", double.NaN)]
    public void HypotNeitherOverflowsNorUnderflowsOnTheWay(string arguments, double expected)
    {
        var actual = _engine.Evaluate($"Math.hypot({arguments})").AsNumber();
        if (expected is 0 or double.Epsilon || double.IsNaN(expected) || double.IsInfinity(expected))
        {
            BitConverter.DoubleToInt64Bits(actual + 0.0).Should().Be(BitConverter.DoubleToInt64Bits(expected));
            return;
        }

        (Math.Abs(actual - expected) / expected).Should().BeLessThan(4e-16);
    }
}
