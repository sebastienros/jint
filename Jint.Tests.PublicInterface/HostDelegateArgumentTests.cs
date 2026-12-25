#nullable enable

using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;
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

        public string Pattern(Regex value) => "called";

        public string Numbers(int[] values) => "called";

        public string Dates(params DateTime[] values) => "called";

        public string Two(int first, DateTime second) => "called";

        public string Three(int first, int second, DateTime third) => "called";

        public Engine Register(Engine engine) => engine
            .SetValue("host", this)
            .SetValue("Time", new Func<DateTime, string>(Time))
            .SetValue("Byte", new Func<byte, string>(Byte))
            .SetValue("Day", new Func<DayOfWeek, string>(Day))
            .SetValue("Pattern", new Func<Regex, string>(Pattern))
            .SetValue("Numbers", new Func<int[], string>(Numbers))
            .SetValue("Dates", new Func<DateTime[], string>(Dates))
            .SetValue("Two", new Func<int, DateTime, string>(Two))
            .SetValue("Three", new Func<int, int, DateTime, string>(Three));
    }

    [TestCase("Time(/a/)")]
    [TestCase("Time('not a date')")]
    [TestCase("Time(Symbol())")]
    [TestCase("Time(null)")]
    [TestCase("Time(undefined)")]
    [TestCase("Byte(300)")]
    [TestCase("Day('Someday')")]
    [TestCase("Pattern(/a/)")]
    [TestCase("Numbers(['x'])")]
    [TestCase("Dates(new Date(0), /a/)")]
    [TestCase("Two(/a/, new Date(0))")]
    [TestCase("Two(1, /a/)")]
    [TestCase("Three(1, 2, /a/)")]
    public void AnArgumentThatDoesNotConvertIsTheErrorAMethodGives(string call)
    {
        foreach (var catchClrExceptions in new[] { false, true })
        {
            var engine = new Typed().Register(new Engine(options =>
            {
                if (catchClrExceptions)
                {
                    options.CatchClrExceptions();
                }
            }));

            string Outcome(string expression) => engine
                .Evaluate($"try {{ {expression} }} catch (e) {{ (e instanceof TypeError) + ' ' + e }}")
                .AsString();

            Outcome(call).Should().Be("true TypeError: No public methods with the specified arguments were found.");
            Outcome(call).Should().Be(Outcome("host." + call));
        }
    }

    [Test]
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

    [Test]
    public void AnErrorOfTheScriptRaisedWhileAnArgumentConvertsIsTheScriptsOwn()
    {
        var engine = new Typed().Register(new Engine());

        engine.Evaluate("try { Day({ get a() { throw new RangeError('mine'); } }) } catch (e) { '' + e }").AsString()
            .Should().Be("RangeError: mine");
    }

    [Test]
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

    [Test]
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

    private sealed class RegexConverter(Engine engine) : DefaultTypeConverter(engine)
    {
        public override bool TryConvert(object? value, Type type, IFormatProvider formatProvider, [NotNullWhen(true)] out object? converted)
        {
            if (type == typeof(Regex) && value is JsRegExp regExp)
            {
                converted = new Regex(regExp.Source);
                return true;
            }

            return base.TryConvert(value, type, formatProvider, out converted);
        }
    }

    [Test]
    public void AHostConverterDecidesWhatADelegateAccepts()
    {
        var engine = new Typed().Register(new Engine(options => options.SetTypeConverter(static e => new RegexConverter(e))));

        engine.Evaluate("Pattern(/a/)").AsString().Should().Be("called");
        engine.Evaluate("host.Pattern(/a/)").AsString().Should().Be("called");
        engine.Evaluate("try { Pattern(1) } catch (e) { e.name }").AsString().Should().Be("TypeError");
    }
}
