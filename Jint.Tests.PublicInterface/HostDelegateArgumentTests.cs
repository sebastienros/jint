#nullable enable

using System.Diagnostics.CodeAnalysis;
using Jint.Constraints;
using Jint.Native;
using Jint.Runtime;
using Jint.Runtime.Interop;
using Expression = System.Linq.Expressions.Expression;

namespace Jint.Tests.PublicInterface;

/// <summary>
/// What a host delegate answers to an argument that does not convert to its parameter: the <c>TypeError</c> of a host
/// method with the same parameters, which script can catch, and not the CLR exception of the conversion.
/// </summary>
public class HostDelegateArgumentTests
{
    /// <summary>Every method is registered as a delegate too, so that one call can be made both ways.</summary>
    private sealed class Typed
    {
        public string Time(DateTime value) => "called";

        public string Byte(byte value) => "called";

        public string Day(DayOfWeek value) => "called";

        public string Numbers(int[] values) => "called";

        public string Dates(params DateTime[] values) => "called";

        public string Two(int first, DateTime second) => "called";

        public string Three(int first, int second, DateTime third) => "called";

        public Engine Register(Engine engine) => engine
            .SetValue("host", this)
            .SetValue("Time", new Func<DateTime, string>(Time))
            .SetValue("Byte", new Func<byte, string>(Byte))
            .SetValue("Day", new Func<DayOfWeek, string>(Day))
            .SetValue("Numbers", new Func<int[], string>(Numbers))
            .SetValue("Dates", new Func<DateTime[], string>(Dates))
            .SetValue("Two", new Func<int, DateTime, string>(Two))
            .SetValue("Three", new Func<int, int, DateTime, string>(Three));
    }

    [Theory]
    [InlineData("Time(/a/)")]
    [InlineData("Time('not a date')")]
    [InlineData("Time(Symbol())")]
    [InlineData("Byte(300)")]
    [InlineData("Day('Someday')")]
    [InlineData("Numbers(['x'])")]
    [InlineData("Dates(new Date(0), /a/)")]
    [InlineData("Two(/a/, new Date(0))")]
    [InlineData("Two(1, /a/)")]
    [InlineData("Three(1, 2, /a/)")]
    public void AnArgumentThatDoesNotConvertIsTheErrorAMethodGives(string call)
    {
        var engine = new Typed().Register(new Engine());

        string Outcome(string expression) => engine
            .Evaluate($"try {{ {expression} }} catch (e) {{ (e instanceof TypeError) + ' ' + e }}")
            .AsString();

        Outcome(call).Should().Be("true TypeError: No public methods with the specified arguments were found.");
        Outcome(call).Should().Be(Outcome("host." + call));
    }

    /// <summary>What script could catch before stays the <c>Error</c> of the converter, with its message.</summary>
    [Theory]
    [InlineData("Time(null)", false, "Error: Unable to convert null to 'System.DateTime'")]
    [InlineData("Time(undefined)", false, "Error: Unable to convert null to 'System.DateTime'")]
    [InlineData("Time(/a/)", true, "Error: Object must implement IConvertible.")]
    public void AnErrorOfTheConverterThatScriptCouldCatchIsUnchanged(string call, bool catchClrExceptions, string expected)
    {
        var engine = new Typed().Register(new Engine(options =>
        {
            if (catchClrExceptions)
            {
                options.CatchClrExceptions();
            }
        }));

        engine.Evaluate($"try {{ {call} }} catch (e) {{ '' + e }}").AsString().Should().Be(expected);
    }

    [Fact]
    public void AWarmedSiteRefusesAnArgumentAsAColdOneDoes()
    {
        var engine = new Typed().Register(new Engine());
        engine.SetValue("date", DateTime.UtcNow);
        engine.Execute("""
            function one(v) { try { return Day(v); } catch (e) { return e.name; } }
            function two(a, b) { try { return Two(a, b); } catch (e) { return e.name; } }
            for (var i = 0; i < 5; i++) { one('Monday'); two(1, date); }
            """);

        engine.Evaluate("one('Monday') + ' ' + one('Someday') + ' ' + one('Monday')").AsString()
            .Should().Be("called TypeError called");
        engine.Evaluate("two(1, date) + ' ' + two(/a/, date) + ' ' + two(1, /a/) + ' ' + two(1, date)").AsString()
            .Should().Be("called TypeError TypeError called");
    }

    [Fact]
    public void AnErrorOfTheScriptRaisedWhileAnArgumentConvertsIsTheScriptsOwn()
    {
        var engine = new Typed().Register(new Engine());

        engine.Evaluate("try { Day({ get a() { throw new RangeError('mine'); } }) } catch (e) { '' + e }").AsString()
            .Should().Be("RangeError: mine");
    }

    [Fact]
    public void TheHostCanTellWhichDelegateRefusedItsArguments()
    {
        ClrResolutionErrorInfo? info = null;
        var engine = new Typed().Register(new Engine(options =>
            options.Interop.ClrResolutionErrorDecorator = (_, _, resolution) => info = resolution));

        var exception = Invoking(() => engine.Execute("Two(1, /a/)")).Should().ThrowExactly<JavaScriptException>().Which;

        JintException.TryGetClrType(exception, out var type).Should().BeTrue();
        type.Should().Be(typeof(Typed));
        JintException.TryGetClrMemberName(exception, out var member).Should().BeTrue();
        member.Should().Be(nameof(Typed.Two));

        info!.Arguments.Should().HaveCount(2);
        info.CandidateSignatures.Should().Equal("Two(Int32 first, DateTime second)");

        // the script is told no more than for a method, unless the host asks for it
        exception.Message.Should().Be("No public methods with the specified arguments were found.");
        engine = new Typed().Register(new Engine(options => options.Interop.ExposeDetailedResolutionErrors = true));
        Invoking(() => engine.Execute("Two(1, /a/)")).Should().ThrowExactly<JavaScriptException>()
            .Which.Message.Should().Be(info.DetailedMessage);
    }

    [Fact]
    public void ADelegateCompiledAtRunTimeRefusesAnArgumentToo()
    {
        // its method has no declaring type, so the delegate's own type stands in
        var value = Expression.Parameter(typeof(DateTime), "value");
        var compiled = Expression.Lambda<Func<DateTime, string>>(Expression.Constant("called"), value).Compile();
        var engine = new Engine().SetValue("f", compiled);

        var exception = Invoking(() => engine.Execute("f(/a/)")).Should().ThrowExactly<JavaScriptException>().Which;

        exception.Error.Get("name").AsString().Should().Be("TypeError");
        JintException.TryGetClrType(exception, out var type).Should().BeTrue();
        type.Should().Be(compiled.Method.DeclaringType ?? typeof(Func<DateTime, string>));
    }

    /// <summary>
    /// Answers in one of the two members only: a delegate asks <see cref="ITypeConverter.Convert"/>, which the stock
    /// converter forwards to <see cref="ITypeConverter.TryConvert"/>.
    /// </summary>
    private sealed class SomedayConverter(Engine engine, bool inConvert) : DefaultTypeConverter(engine)
    {
        public override object? Convert(object? value, Type type, IFormatProvider formatProvider)
            => inConvert && IsSomeday(value, type)
                ? DayOfWeek.Sunday
                : base.Convert(value, type, formatProvider);

        public override bool TryConvert(object? value, Type type, IFormatProvider formatProvider, [NotNullWhen(true)] out object? converted)
        {
            if (!inConvert && IsSomeday(value, type))
            {
                converted = DayOfWeek.Sunday;
                return true;
            }

            return base.TryConvert(value, type, formatProvider, out converted);
        }

        private static bool IsSomeday(object? value, Type type) => type == typeof(DayOfWeek) && value is "Someday";
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AHostConverterDecidesWhatADelegateAccepts(bool inConvert)
    {
        var engine = new Typed().Register(new Engine(options => options.SetTypeConverter(e => new SomedayConverter(e, inConvert))));

        engine.Evaluate("Day('Someday')").AsString().Should().Be("called");
        engine.Evaluate("try { Day('Never') } catch (e) { e.name }").AsString().Should().Be("TypeError");
    }

    private sealed class InterruptedConverter(Engine engine, Action interrupt) : DefaultTypeConverter(engine)
    {
        public bool TryConvertAsked { get; private set; }

        public override object? Convert(object? value, Type type, IFormatProvider formatProvider)
        {
            interrupt();
            return base.Convert(value, type, formatProvider);
        }

        public override bool TryConvert(object? value, Type type, IFormatProvider formatProvider, [NotNullWhen(true)] out object? converted)
        {
            TryConvertAsked = true;
            return base.TryConvert(value, type, formatProvider, out converted);
        }
    }

    [Fact]
    public void ALimitThatElapsesWhileAnArgumentConvertsEndsTheRun()
    {
        var deadline = new OperationDeadlineConstraint();
        InterruptedConverter? converter = null;
        var engine = new Typed().Register(new Engine(options => options
            .Constraint(deadline)
            .SetTypeConverter(e => converter = new InterruptedConverter(e, () =>
            {
                deadline.Begin(TimeSpan.FromTicks(1));
                Thread.Sleep(1);
                try
                {
                    e.Constraints.Check();
                }
                finally
                {
                    // no later check may end the run in place of this exception
                    deadline.End();
                }
            }))));

        Invoking(() => engine.Evaluate("try { Day('Someday') } catch (e) { 'caught' }")).Should().ThrowExactly<TimeoutException>();
        converter!.TryConvertAsked.Should().BeFalse();
    }
}
