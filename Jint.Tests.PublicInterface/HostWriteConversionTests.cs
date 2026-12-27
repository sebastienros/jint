#nullable enable

using System.Text.RegularExpressions;
using Jint.Native;
using Jint.Native.Object;
using Jint.Runtime;
using Jint.Runtime.Interop;

namespace Jint.Tests.PublicInterface;

/// <summary>
/// What a write to a member, an element or an entry of a host object answers to a value that does not convert to its
/// type: the <c>TypeError</c> an argument gets, which script can catch, with nothing written.
/// </summary>
public class HostWriteConversionTests
{
    public sealed class Target
    {
        public int Number { get; set; } = 1;

        public int Field = 1;

        public byte Small { get; set; } = 1;

        public decimal Price { get; set; }

        public bool Flag { get; set; }

        public DateTime Time { get; set; }

        public DayOfWeek Day { get; set; }

        public Regex? Pattern { get; set; }

        public int[]? Numbers { get; set; }

        public JsString? Word { get; set; }

        public ObjectInstance? Bag { get; set; }

        public int? Optional { get; set; }

        public Size Size { get; set; }
    }

    public struct Size
    {
        public int Width { get; set; }

        public int Height;
    }

    private sealed class Host
    {
        public Target Target { get; } = new();

        public List<int> List { get; } = [1, 2];

        public int[] Array { get; } = [1, 2];

        public Dictionary<string, int> Entries { get; } = new() { ["a"] = 1 };

        public void AssertUnchanged()
        {
            Target.Should().BeEquivalentTo(new Target());
            List.Should().Equal(1, 2);
            Array.Should().Equal(1, 2);
            Entries.Should().ContainSingle().Which.Value.Should().Be(1);
        }

        public Engine CreateEngine(Action<Options>? configure = null) => new Engine(options =>
            {
                options.Interop.AllowWrite = true;
                options.Interop.ArrayConversion = ArrayConversionMode.LiveView;
                configure?.Invoke(options);
            })
            .SetValue("target", Target)
            .SetValue("list", List)
            .SetValue("array", Array)
            .SetValue("entries", Entries);
    }

    private static string Outcome(Engine engine, string statement) => engine
        .Evaluate($"try {{ {statement}; 'written' }} catch (e) {{ (e instanceof TypeError) + ' ' + e }}")
        .AsString();

    private static string Refused(string member)
        => $"true TypeError: The value assigned to '{member}' does not convert to the type of the property.";

    [TestCase("target.Number = 'x'", "Number")]
    [TestCase("target.Number = 3000000000", "Number")]
    [TestCase("target.Number = () => 1", "Number")]
    [TestCase("target.Number = Symbol()", "Number")]
    [TestCase("target.Number += 'x'", "Number")]
    [TestCase("target.Number = {}", "Number")]
    [TestCase("target.Number = { valueOf() { return 5; } }", "Number")]
    [TestCase("target.Number = { MaxValue: 5 }", "Number")]
    [TestCase("target.Optional = {}", "Optional")]
    [TestCase("target.Price = {}", "Price")]
    [TestCase("target.Flag = {}", "Flag")]
    [TestCase("target.Day = {}", "Day")]
    [TestCase("target.Day = { Monday: 5 }", "Day")]
    [TestCase("target.Numbers = [{}]", "Numbers")]
    [TestCase("target.Size = { Width: {} }", "Size")]
    [TestCase("target['Number'] = 'x'", "Number")]
    [TestCase("Object.assign(target, { Number: 'x' })", "Number")]
    [TestCase("Reflect.set(target, 'Number', 'x')", "Number")]
    [TestCase("target.Field = 'x'", "Field")]
    [TestCase("target.Small = 300", "Small")]
    [TestCase("target.Time = 'x'", "Time")]
    [TestCase("target.Time = {}", "Time")]
    [TestCase("target.Day = 'Someday'", "Day")]
    [TestCase("target.Pattern = /a/", "Pattern")]
    [TestCase("target.Pattern = {}", "Pattern")]
    [TestCase("target.Numbers = ['x']", "Numbers")]
    [TestCase("target.Numbers = [null]", "Numbers")]
    [TestCase("target.Numbers = 5", "Numbers")]
    [TestCase("target.Word = 1", "Word")]
    [TestCase("target.Bag = 'x'", "Bag")]
    [TestCase("list[0] = 'x'", "0")]
    [TestCase("list['0'] = 'x'", "0")]
    [TestCase("list[2] = 'x'", "2")]
    [TestCase("list[5] = 'x'", "5")]
    [TestCase("list.push('x')", "2")]
    [TestCase("list.fill('x')", "0")]
    [TestCase("array[1] = 'x'", "1")]
    [TestCase("entries.a = 'x'", "a")]
    [TestCase("entries.b = 'x'", "b")]
    [TestCase("list[0] = {}", "0")]
    [TestCase("array[0] = {}", "0")]
    [TestCase("entries.a = {}", "a")]
    [TestCase("list[0] = null", "0")]
    [TestCase("list[2] = undefined", "2")]
    [TestCase("array[0] = null", "0")]
    public void AValueThatDoesNotConvertIsATypeErrorAndNothingIsWritten(string write, string member)
    {
        var host = new Host();

        Outcome(host.CreateEngine(), write).Should().Be(Refused(member));

        host.AssertUnchanged();
    }

#if NET8_0_OR_GREATER
    public sealed class Reading
    {
        public Half Value { get; set; }
    }

    [Test]
    public void AHalfTakesANumberAndNoObject()
    {
        // a number for .NET, though Type.IsPrimitive does not count it as one
        var reading = new Reading();
        var engine = new Host().CreateEngine().SetValue("reading", reading);

        Outcome(engine, "reading.Value = 1.5").Should().Be("written");
        Outcome(engine, "reading.Value = {}").Should().Be(Refused("Value"));

        reading.Value.Should().Be((Half) 1.5);
    }
#endif

    [Test]
    public void AHostThatHandlesClrExceptionsStillTellsTheScriptTheReason()
    {
        var host = new Host();
        var engine = host.CreateEngine(options => options.CatchClrExceptions());

        foreach (var write in new[] { "target.Number = 'x'", "list[5] = 'x'", "array[0] = 'x'", "entries.a = 'x'" })
        {
            Outcome(engine, write).Should().StartWith("false Error: ").And.ContainEquivalentOf("input string");
        }

        // no exception of .NET stands behind this one, only the converter's own words
        Outcome(engine, "target.Numbers = 5").Should().StartWith("false Error: ").And.Contain("object[]");

        host.AssertUnchanged();
    }

    [Test]
    public void AHostThatHandlesOneKindOfExceptionIsAskedOnceForEachRefusal()
    {
        var asked = new List<string>();
        var engine = new Host().CreateEngine(options => options.Interop.ExceptionHandler = exception =>
        {
            asked.Add(exception.GetType().Name);
            return exception is FormatException;
        });

        Outcome(engine, "target.Number = 'x'").Should().StartWith("false Error: ");
        Outcome(engine, "target.Numbers = ['x']").Should().StartWith("false Error: ");
        Outcome(engine, "target.Numbers = 5").Should().Be(Refused("Numbers"));

        asked.Should().Equal(nameof(FormatException), nameof(FormatException), nameof(InvalidCastException));
    }

    [Test]
    public void AValueThatConvertsIsWritten()
    {
        var host = new Host();
        var engine = host.CreateEngine();

        engine.Execute("""
            target.Number = '12'; target.Field = 3; target.Small = 200; target.Day = 'Monday'; target.Numbers = [1, '2'];
            target.Size = { width: 4, Height: '5' };
            list[0] = '7'; list[3] = 9; list.push(10); array[1] = '8'; entries.b = '3';
            """);

        host.Target.Number.Should().Be(12);
        host.Target.Field.Should().Be(3);
        host.Target.Small.Should().Be(200);
        host.Target.Day.Should().Be(DayOfWeek.Monday);
        host.Target.Numbers.Should().Equal(1, 2);
        host.Target.Size.Should().Be(new Size { Width = 4, Height = 5 });
        host.List.Should().Equal(7, 2, 0, 9, 10);
        host.Array.Should().Equal(1, 8);
        host.Entries["b"].Should().Be(3);
    }

    [Test]
    public void AMemberTypedAsOneKindOfJsValueTakesThatKindAsAParameterDoes()
    {
        var host = new Host();
        var engine = host.CreateEngine();

        engine.Execute("var bag = { a: 1, get b() { throw new Error('read'); } }; target.Word = 'a'; target.Bag = bag;");

        host.Target.Word.Should().Be(new JsString("a"));
        host.Target.Bag.Should().BeSameAs(engine.GetValue("bag").AsObject());

        engine.Execute("target.Word = null; target.Bag = undefined;");

        host.Target.Word.Should().BeNull();
        host.Target.Bag.Should().BeNull();
    }

    [Test]
    public void AWarmedSiteRefusesAsAColdOneDoes()
    {
        var host = new Host();
        var engine = host.CreateEngine();
        engine.Execute("""
            function member(v) { try { target.Number = v; return 'written'; } catch (e) { return e.name; } }
            function element(v) { try { list[0] = v; return 'written'; } catch (e) { return e.name; } }
            for (var i = 0; i < 5; i++) { member(i); element(i); }
            """);

        engine.Evaluate("[member(7), member('x'), element(7), element('x')].join()").AsString()
            .Should().Be("written,TypeError,written,TypeError");
        host.Target.Number.Should().Be(7);
        host.List[0].Should().Be(7);
    }

    [Test]
    public void TheHostCanTellWhichMemberRefusedTheValue()
    {
        var engine = new Host().CreateEngine();

        var exception = Invoking(() => engine.Execute("target.Number = 'x'")).Should().ThrowExactly<JavaScriptException>().Which;

        JintException.TryGetClrType(exception, out var type).Should().BeTrue();
        type.Should().Be(typeof(Target));
        JintException.TryGetClrMemberName(exception, out var member).Should().BeTrue();
        member.Should().Be(nameof(Target.Number));
        JintException.TryGetClrException(exception, out var reason).Should().BeTrue();
        reason.Should().BeOfType<FormatException>();

        exception = Invoking(() => engine.Execute("target.Time = {}")).Should().ThrowExactly<JavaScriptException>().Which;
        JintException.TryGetClrException(exception, out reason).Should().BeTrue();
        reason.Should().BeOfType<InvalidCastException>().Which.Message.Should().Contain(nameof(DateTime));

        // the script is not told the .NET type, unless the host asks for it
        exception.Message.Should().NotContain(nameof(DateTime));
        engine = new Host().CreateEngine(options => options.Interop.ExposeDetailedResolutionErrors = true);
        Invoking(() => engine.Execute("target.Number = 'x'")).Should().ThrowExactly<JavaScriptException>()
            .Which.Message.Should().Contain("Int32").And.Contain(typeof(Target).ToString());
    }

    [Test]
    public void AnErrorOfTheScriptRaisedWhileTheValueConvertsIsTheScriptsOwn()
    {
        var engine = new Host().CreateEngine();

        Outcome(engine, "target.Number = { get a() { throw new RangeError('mine'); } }").Should().Be("false RangeError: mine");
    }

    private sealed class HostConverter(Engine engine) : DefaultTypeConverter(engine)
    {
        public override object? Convert(object? value, Type type, IFormatProvider formatProvider)
        {
            if (type == typeof(int) && value is string text)
            {
                return text.Length > 0 ? text.Length : throw new InvalidOperationException("nothing to count");
            }

            return base.Convert(value, type, formatProvider);
        }
    }

    [Test]
    public void AHostConverterDecidesWhatAMemberTakes()
    {
        var host = new Host();
        var engine = host.CreateEngine(options => options.SetTypeConverter(static e => new HostConverter(e)));

        engine.Execute("target.Number = 'four'; list[0] = 'three';");
        host.Target.Number.Should().Be(4);
        host.List[0].Should().Be(5);

        Outcome(engine, "target.Number = ''").Should().Be(Refused("Number"));
    }

    [Test]
    public void AStaticMemberRefusesAValueToo()
    {
        var engine = new Host().CreateEngine();
        engine.SetValue("Settings", TypeReference.CreateTypeReference<Settings>(engine));

        Outcome(engine, "Settings.Limit = 'x'").Should().Be(Refused("Limit"));

        var exception = Invoking(() => engine.Execute("Settings.Limit = 'x'")).Should().ThrowExactly<JavaScriptException>().Which;
        JintException.TryGetClrType(exception, out var type).Should().BeTrue();
        type.Should().Be(typeof(Settings));
    }

    public sealed class Settings
    {
        public static int Limit { get; set; } = 1;
    }
}
