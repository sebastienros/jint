#nullable enable

using Jint.Runtime;

namespace Jint.Tests.PublicInterface;

/// <summary>
/// Covers converting JavaScript numbers to <see cref="IntPtr"/> (<c>nint</c>) and <see cref="UIntPtr"/>
/// (<c>nuint</c>), including their nullable forms, across parameters, property writes, element writes,
/// composites, overload selection, constructors, and callback return values.
/// </summary>
public class HostNativeIntegerInteropTests
{
    public sealed class Host
    {
        public nint N { get; set; }
        public nuint U { get; set; }
        public nint? NullableN { get; set; }
        public nuint? NullableU { get; set; }
        public List<nint> Ns { get; } = [0, 0];
        public List<nuint> Us { get; } = [0, 0];
        public nint[] NativeArray { get; } = [0, 0];
        public nuint[] UnsignedArray { get; } = [0, 0];

        public string TakeNint(nint value) => value.ToString();
        public string TakeNuint(nuint value) => value.ToString();
        public string TakeNullableNint(nint? value) => value?.ToString() ?? "<null>";
        public string TakeNullableNuint(nuint? value) => value?.ToString() ?? "<null>";

        public string OverloadNint(nint value) => "nint:" + value;
        public string OverloadNint(object value) => "object";

        public string OverloadNuint(nuint value) => "nuint:" + value;
        public string OverloadNuint(object value) => "object";

        public string Widen(int value) => "int:" + value;
        public string Widen(nint value) => "nint:" + value;

        public string SumArray(nint[] values)
        {
            long sum = 0;
            foreach (var v in values)
            {
                sum += (long) v;
            }

            return sum.ToString();
        }

        public string SumUnsignedList(List<nuint> values)
        {
            ulong sum = 0;
            foreach (var v in values)
            {
                sum += (ulong) v;
            }

            return sum.ToString();
        }

        public string TakePoco(NativeHolder holder) => $"{holder.Signed}:{holder.Unsigned}";

        public string InvokeSignedCallback(Func<nint> callback) => callback().ToString();
        public string InvokeUnsignedCallback(Func<nuint> callback) => callback().ToString();
        public string InvokeNullableSignedCallback(Func<nint?> callback) => callback()?.ToString() ?? "<null>";
    }

    public sealed class NativeHolder
    {
        public nint Signed { get; set; }
        public nuint Unsigned { get; set; }
    }

    public sealed class NativeBox
    {
        public NativeBox(nint value) => Description = "nint:" + value;
        public NativeBox(object value) => Description = "object";

        public string Description { get; }
    }

    private static Engine CreateEngine(out Host host)
    {
        host = new Host();
        var engine = new Engine(options =>
        {
            options.Interop.AllowWrite = true;
            options.Interop.ArrayConversion = ArrayConversionMode.LiveView;
        });
        engine.SetValue("h", host);
        engine.SetValue("NativeBox", typeof(NativeBox));
        return engine;
    }

    [TestCase("h.TakeNint(0)", "0")]
    [TestCase("h.TakeNint(3)", "3")]
    [TestCase("h.TakeNint(-7)", "-7")]
    [TestCase("h.TakeNint(1.5)", "2")]
    [TestCase("h.TakeNint(2.5)", "2")]
    [TestCase("h.TakeNint(-1.5)", "-2")]
    [TestCase("h.TakeNuint(0)", "0")]
    [TestCase("h.TakeNuint(3)", "3")]
    [TestCase("h.TakeNuint(1.5)", "2")]
    [TestCase("h.TakeNuint(2.5)", "2")]
    [TestCase("h.TakeNuint(-0.4)", "0")]
    [TestCase("h.TakeNullableNint(9)", "9")]
    [TestCase("h.TakeNullableNint(1.5)", "2")]
    [TestCase("h.TakeNullableNint(null)", "<null>")]
    [TestCase("h.TakeNullableNuint(9)", "9")]
    [TestCase("h.TakeNullableNuint(1.5)", "2")]
    [TestCase("h.TakeNullableNuint(null)", "<null>")]
    public void NumberConvertsToNativeIntegerParameters(string script, string expected)
    {
        var engine = CreateEngine(out _);

        engine.Evaluate(script).AsString().Should().Be(expected);
    }

    [TestCase("h.TakeNint(NaN)")]
    [TestCase("h.TakeNint(Infinity)")]
    [TestCase("h.TakeNint(-Infinity)")]
    [TestCase("h.TakeNint(1e30)")]
    [TestCase("h.TakeNint(-1e30)")]
    [TestCase("h.TakeNuint(NaN)")]
    [TestCase("h.TakeNuint(Infinity)")]
    [TestCase("h.TakeNuint(-1)")]
    [TestCase("h.TakeNuint(-0.6)")]
    [TestCase("h.TakeNuint(1e30)")]
    [TestCase("h.TakeNullableNint(NaN)")]
    [TestCase("h.TakeNullableNuint(-1)")]
    public void OutOfRangeOrNonFiniteNumberDoesNotMatchNativeIntegerParameter(string script)
    {
        var engine = CreateEngine(out _);

        Invoking(() => engine.Evaluate(script))
            .Should().Throw<JavaScriptException>()
            .WithMessage("No public methods with the specified arguments were found.");
    }

    [Test]
    public void PropertyAndArrayElementWritesAcceptNumbersAndRefuseOutOfRange()
    {
        var engine = CreateEngine(out var host);

        engine.Execute("h.N = 9; h.U = 11; h.NullableN = 1.5; h.NullableU = 3; h.Ns[0] = -4; h.Us[1] = 2.5; h.NativeArray[0] = -6; h.UnsignedArray[1] = 4.5;");

        ((long) host.N).Should().Be(9L);
        ((ulong) host.U).Should().Be(11UL);
        ((long?) host.NullableN).Should().Be(2L);
        ((ulong?) host.NullableU).Should().Be(3UL);
        ((long) host.Ns[0]).Should().Be(-4L);
        ((ulong) host.Us[1]).Should().Be(2UL);
        ((long) host.NativeArray[0]).Should().Be(-6L);
        ((ulong) host.UnsignedArray[1]).Should().Be(4UL);

        engine.Execute("h.NullableN = null; h.NullableU = null;");
        host.NullableN.Should().BeNull();
        host.NullableU.Should().BeNull();

        Invoking(() => engine.Execute("h.N = NaN")).Should().Throw<JavaScriptException>();
        Invoking(() => engine.Execute("h.N = 1e30")).Should().Throw<JavaScriptException>();
        Invoking(() => engine.Execute("h.U = -1")).Should().Throw<JavaScriptException>();
        Invoking(() => engine.Execute("h.Ns[0] = 1e30")).Should().Throw<JavaScriptException>();
        Invoking(() => engine.Execute("h.Us[0] = -1")).Should().Throw<JavaScriptException>();
        Invoking(() => engine.Execute("h.NativeArray[0] = 1e30")).Should().Throw<JavaScriptException>();
        Invoking(() => engine.Execute("h.UnsignedArray[0] = -1")).Should().Throw<JavaScriptException>();
    }

    [Test]
    public void CompositeAndCallbackConversionsAcceptNumbers()
    {
        var engine = CreateEngine(out _);

        engine.Evaluate("h.SumArray([1, 2.5, -3])").AsString().Should().Be("0");
        engine.Evaluate("h.SumUnsignedList([1, 1.5, 4])").AsString().Should().Be("7");
        engine.Evaluate("h.TakePoco({ Signed: -5, Unsigned: 6.5 })").AsString().Should().Be("-5:6");
        engine.Evaluate("h.InvokeSignedCallback(() => 7)").AsString().Should().Be("7");
        engine.Evaluate("h.InvokeUnsignedCallback(() => 8.5)").AsString().Should().Be("8");
        engine.Evaluate("h.InvokeNullableSignedCallback(() => 9)").AsString().Should().Be("9");
    }

    [Test]
    public void OverloadAndConstructorSelectionMatchLongRangeRules()
    {
        var engine = CreateEngine(out _);

        engine.Evaluate("h.OverloadNint(5)").AsString().Should().Be("nint:5");
        engine.Evaluate("h.OverloadNint(1.5)").AsString().Should().Be("nint:2");
        engine.Evaluate("h.OverloadNint(NaN)").AsString().Should().Be("object");
        engine.Evaluate("h.OverloadNint(1e30)").AsString().Should().Be("object");

        engine.Evaluate("h.OverloadNuint(5)").AsString().Should().Be("nuint:5");
        engine.Evaluate("h.OverloadNuint(1.5)").AsString().Should().Be("nuint:2");
        engine.Evaluate("h.OverloadNuint(-1)").AsString().Should().Be("object");
        engine.Evaluate("h.OverloadNuint(1e30)").AsString().Should().Be("object");

        engine.Evaluate("h.Widen(5)").AsString().Should().Be("int:5");
        if (IntPtr.Size == 8)
        {
            engine.Evaluate("h.Widen(3000000000)").AsString().Should().Be("nint:3000000000");
            engine.Evaluate("h.OverloadNint(9223372036854775807)").AsString().Should().Be("object");
            engine.Evaluate("h.OverloadNint(-9223372036854775808)").AsString().Should().Be("nint:-9223372036854775808");
            engine.Evaluate("h.OverloadNuint(18446744073709551616)").AsString().Should().Be("object");
        }

        engine.Evaluate("new NativeBox(5).Description").AsString().Should().Be("nint:5");
        engine.Evaluate("new NativeBox(1e30).Description").AsString().Should().Be("object");
    }

#if NET8_0_OR_GREATER
    [Test]
    public void BigIntStillConvertsToNativeIntegerParameters()
    {
        var engine = CreateEngine(out _);

        engine.Evaluate("h.TakeNint(3n)").AsString().Should().Be("3");
        engine.Evaluate("h.TakeNint(-7n)").AsString().Should().Be("-7");
        engine.Evaluate("h.TakeNuint(9n)").AsString().Should().Be("9");
    }
#endif
}
