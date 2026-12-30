#nullable enable

using System.Runtime.InteropServices;
using Jint.Native;

namespace Jint.Tests.PublicInterface;

/// <summary>
/// Covers calling a host method that declares optional parameters, with and without supplying them. Eliding
/// one used to force the call onto the raw reflection binder; the declared default is now filled in by the
/// engine instead, so every case below has to keep producing the value the binder produced.
/// <para>
/// Each behaviour is asserted twice where it can be: once with exact-typed arguments, which take the compiled
/// invoker, and once with arguments that decline it (a fractional number bound to an int, a boolean where a
/// string is expected) and therefore run the full binding path. The two must agree, and both must agree with
/// the same call made directly from C#.
/// </para>
/// </summary>
public class HostOptionalParameterTests
{
    private static Engine CreateEngine()
    {
        var engine = new Engine();
        engine.SetValue("host", new Host());
        return engine;
    }

    #region 1. the default is filled in

    [Test]
    public void ElidedStringDefaultIsSupplied()
    {
        var engine = CreateEngine();

        engine.Evaluate("host.Greet('world')").AsString().Should().Be("Hello, world");
        engine.Evaluate("host.Greet('world', 'Hi')").AsString().Should().Be("Hi, world");

        new Host().Greet("world").Should().Be("Hello, world");
    }

    /// <summary>Either constructor can make the object, and the call says nothing about them, so the first one does.</summary>
    [Test]
    public void AnObjectBecomesAClassWithTwoConstructorsOfOnlyOptionalParameters()
    {
        var engine = new Engine();
        engine.SetValue("size", new Func<Settings, int>(static x => x.Size));

        engine.Evaluate("size({ Size: 3 })").AsNumber().Should().Be(3);
    }

    /// <summary>For a constructor <c>undefined</c> is a missing argument, on every framework.</summary>
    [Test]
    public void UndefinedGivesAConstructorTheDefaultValue()
    {
        var engine = new Engine();
        engine.SetValue("Pair", typeof(Pair));

        engine.Evaluate("new Pair(undefined, undefined).Text").AsString().Should().Be("a 5");
        engine.Evaluate("new Pair(undefined, 3).Text").AsString().Should().Be("a 3");
    }

    public sealed class Pair(string name = "a", int number = 5)
    {
        public string Text => $"{name} {number}";
    }

    /// <summary>The script gives no argument for the constructor, so its parameters have the values that they declare.</summary>
    [Test]
    public void AnObjectBecomesAClassWithTheDefaultValuesOfItsConstructor()
    {
        var engine = new Engine();
        engine.SetValue("text", new Func<Defaults, string>(static x => x.Text));

        engine.Evaluate("text({})").AsString().Should().Be(new Defaults().Text).And.Be("0 5 a <null> 1.5 One One 7 0001 -5 6 7 8 9");
        engine.Evaluate("text({ Number: 3 })").AsString().Should().Be("0 3 a <null> 1.5 One One 7 0001 -5 6 7 8 9");
    }

    /// <summary>The same types for a constructor, whose arguments Jint completes itself on every framework.</summary>
    [Test]
    [TestCase("new Made(undefined, undefined).Text", "One -5")]
    [TestCase("new Made().Text", "One -5")]
    [TestCase("new Made(0).Text", "Zero -5")]
    [TestCase("new Native().Text", "6 7 8")]
    [TestCase("new Sized(1).Text", "int")]
    public void AConstructorGetsTheDefaultValueThatTheMetadataHasAsANumber(string call, string expected)
    {
        var engine = new Engine();
        engine.SetValue("Made", typeof(MadeWithDefaults));
        engine.SetValue("Native", typeof(NativeDefaults));
        engine.SetValue("Sized", typeof(Sized));

        engine.Evaluate(call).AsString().Should().Be(expected);
    }

    public sealed class MadeWithDefaults(Level? level = Level.One, nint size = -5)
    {
        public string Text => $"{level} {size}";
    }

    public sealed class NativeDefaults(nint? maybeSigned = 6, nuint unsigned = 7, nuint? maybeUnsigned = 8)
    {
        public string Text => $"{maybeSigned} {unsigned} {maybeUnsigned}";
    }

    /// <summary>
    /// The default value of the type, for an <c>object</c> too, where C# passes the marker
    /// <see cref="System.Reflection.Missing"/> instead.
    /// </summary>
    [Test]
    [TestCase("new Unset().Text", "0 <null>")]
    [TestCase("new Unset(undefined, undefined).Text", "0 <null>")]
    [TestCase("new Unset(3).Text", "3 <null>")]
    public void AConstructorGetsTheDefaultValueOfTheTypeWhenAnOptionalParameterDeclaresNone(string call, string expected)
    {
        var engine = new Engine();
        engine.SetValue("Unset", typeof(OptionalWithoutDefaults));

        engine.Evaluate(call).AsString().Should().Be(expected);
    }

    public sealed class OptionalWithoutDefaults([Optional] int number, [Optional] object? value)
    {
        public string Text => $"{number} {value ?? "<null>"}";
    }

    /// <summary>The constructor that needs no default value stays the one that a call with one argument means.</summary>
    public sealed class Sized
    {
        public Sized(int number, nint size = 5) => Text = $"{number} {size}";
        public Sized(int _) => Text = "int";

        public string Text { get; }
    }

#if NET8_0_OR_GREATER
    /// <summary>
    /// The metadata has only the number of such a default value. On the .NET Framework the binder of reflection fills it in,
    /// and refuses its own number.
    /// </summary>
    [Test]
    [TestCase("host.Name()", "One")]
    [TestCase("host.Signed()", "-5")]
    [TestCase("host.MaybeSigned()", "6")]
    [TestCase("host.Unsigned()", "7")]
    [TestCase("host.MaybeUnsigned()", "8")]
    public void ADefaultValueThatTheMetadataHasAsANumberIsConverted(string call, string expected)
    {
        var engine = new Engine();
        engine.SetValue("host", new WithDefaultsOfOtherTypes());

        engine.Evaluate(call).AsString().Should().Be(expected);
    }

    public sealed class WithDefaultsOfOtherTypes
    {
        public string Name(Level? level = Level.One) => $"{level}";

        public string Signed(nint size = -5) => $"{size}";

        public string MaybeSigned(nint? size = 6) => $"{size}";

        public string Unsigned(nuint size = 7) => $"{size}";

        public string MaybeUnsigned(nuint? size = 8) => $"{size}";
    }
#endif

    public sealed class Defaults(
        [Optional] int none,
        int number = 5,
        string name = "a",
        string? nothing = null,
        decimal price = 1.5m,
        Level level = Level.One,
        Level? maybeLevel = Level.One,
        int? maybeNumber = 7,
        DateTime date = default,
        nint native = -5,
        nint? maybeNative = 6,
        nuint unsigned = 7,
        nuint? maybeUnsigned = 8,
        in int byReference = 9)
    {
        private readonly int _byReference = byReference;

        public int Number { get; set; } = number;

        public string Text => FormattableString.Invariant(
            $"{none} {Number} {name} {nothing ?? "<null>"} {price} {level} {maybeLevel} {maybeNumber} {date:yyyy} {native} {maybeNative} {unsigned} {maybeUnsigned} {_byReference}");
    }

    public sealed class Settings
    {
        public Settings(string? _ = null) { }
        public Settings(Uri? _ = null) { }

        public int Size { get; set; }
    }

    [Test]
    public void ElidedNumericDefaultsAreSupplied()
    {
        var engine = CreateEngine();

        engine.Evaluate("host.Add(1)").AsNumber().Should().Be(6);
        engine.Evaluate("host.Add(1, 2)").AsNumber().Should().Be(3);

        engine.Evaluate("host.Scale(2)").AsNumber().Should().Be(1);
        engine.Evaluate("host.Scale(2, 3)").AsNumber().Should().Be(6);

        engine.Evaluate("host.Sum(1)").AsNumber().Should().Be(11);
    }

    [Test]
    public void ElidedBooleanDefaultIsSupplied()
    {
        var engine = CreateEngine();

        engine.Evaluate("host.Render('x')").AsString().Should().Be("X");
        engine.Evaluate("host.Render('x', false)").AsString().Should().Be("x");
    }

    [Test]
    public void ElidedNullDefaultIsSupplied()
    {
        var engine = CreateEngine();

        engine.Evaluate("host.Describe(1)").AsString().Should().Be("1/<null>");
        engine.Evaluate("host.Describe(1, 'tag')").AsString().Should().Be("1/tag");
    }

    [Test]
    public void SeveralElidedDefaultsAreSupplied()
    {
        var engine = CreateEngine();

        engine.Evaluate("host.Join('a')").AsString().Should().Be("a-b-c");
        engine.Evaluate("host.Join('a', 'x')").AsString().Should().Be("a-x-c");
        engine.Evaluate("host.Join('a', 'x', 'y')").AsString().Should().Be("a-x-y");
    }

    #endregion

    #region 2. the declining lane agrees

    [Test]
    public void NonExactArgumentsProduceTheSameResults()
    {
        var engine = CreateEngine();

        // a fractional number cannot bind exactly to an int, so this call runs the full binding path
        engine.Evaluate("host.Add(1.5)").AsNumber().Should().Be(7);
        engine.Evaluate("host.Add(1.5, 2)").AsNumber().Should().Be(4);

        // and so does a non-string where a string is expected
        engine.Evaluate("host.Greet(1)").AsString().Should().Be("Hello, 1");
    }

    [Test]
    public void AnExplicitUndefinedIsNotTheSameAsAnElidedArgument()
    {
        var engine = CreateEngine();

        // a supplied undefined is an argument, not an omission: it coerces (to null for a string) instead of
        // reviving the declared default. Filling defaults for elided arguments must not change that - and it
        // cannot, because a non-JsString argument declines the compiled lane and takes the same binding path
        // it always did.
        engine.Evaluate("host.Greet('world', undefined)").AsString().Should().Be(", world");
    }

    [Test]
    public void AnExplicitNullReachesTheParameter()
    {
        var engine = CreateEngine();

        engine.Evaluate("host.Describe(1, null)").AsString().Should().Be("1/<null>");
    }

    #endregion

    #region 3. shapes that keep the reflection path

    [Test]
    public void AJsValueParameterKeepsReceivingNullWhenElided()
    {
        // TryCall assigns a JsValue-typed parameter the raw argument, which is null when absent - the
        // declared default is never consulted for one, whichever lane runs
        var engine = CreateEngine();

        engine.Evaluate("host.Bridge()").AsString().Should().Be("<none>");
        engine.Evaluate("host.Bridge(1)").AsString().Should().Be("1");
        engine.Evaluate("host.Bridge(undefined)").AsString().Should().Be("undefined");
    }

    [Test]
    public void ADefaultOfATypeTheLaneDoesNotCoverStillWorks()
    {
        // decimal is outside the compiled invoker's parameter set, so the whole method keeps the
        // reflection path - including its default
        var engine = CreateEngine();

        engine.Evaluate("host.Price()").AsNumber().Should().Be(1.5);
        engine.Evaluate("host.Price(2)").AsNumber().Should().Be(2);
    }

    [Test]
    public void AnEnumDefaultStillWorks()
    {
        var engine = CreateEngine();

        engine.Evaluate("host.Pick()").AsString().Should().Be("One");
        engine.Evaluate("host.Pick(0)").AsString().Should().Be("Zero");
    }

    [Test]
    public void ParamsMethodsAreUnaffected()
    {
        var engine = CreateEngine();

        engine.Evaluate("host.Concat('a')").AsString().Should().Be("a");
        engine.Evaluate("host.Concat('a', 'b', 'c')").AsString().Should().Be("abc");
    }

    [Test]
    public void OverloadsStillResolveWhenOneHasOptionalParameters()
    {
        var engine = CreateEngine();

        engine.Evaluate("host.Pad('x')").AsString().Should().Be("x..");
        engine.Evaluate("host.Pad('x', 3)").AsString().Should().Be("x...");
        engine.Evaluate("host.Pad(1)").AsString().Should().Be("number:1");
    }

    #endregion

    #region hosts

    public enum Level
    {
        Zero = 0,
        One = 1,
    }

    public sealed class Host
    {
        public string Greet(string name, string greeting = "Hello") => greeting + ", " + name;

        public int Add(int a, int b = 5) => a + b;

        public double Scale(double a, double factor = 0.5) => a * factor;

        public long Sum(long a, long b = 10) => a + b;

        public string Render(string text, bool upper = true) => upper ? text.ToUpperInvariant() : text;

        public string Describe(int id, string? tag = null) => id + "/" + (tag ?? "<null>");

        public string Join(string a, string b = "b", string c = "c") => a + "-" + b + "-" + c;

        public string Bridge(JsValue? value = null) => value is null ? "<none>" : value.ToString();

        public decimal Price(decimal amount = 1.5m) => amount;

        public string Pick(Level level = Level.One) => level.ToString();

        public string Concat(params string[] parts) => string.Concat(parts);

        public string Pad(string text, int width = 2) => text.PadRight(text.Length + width, '.');

        public string Pad(int number) => "number:" + number;
    }

    #endregion
}
