#nullable enable

using Jint.Runtime;

namespace Jint.Tests.PublicInterface;

/// <summary>
/// What an object of the script becomes where .NET expects a class of the host: its entries set the members of a new
/// instance, and one that cannot be set refuses the object.
/// </summary>
public class HostObjectArgumentTests
{
    public class Settings
    {
        public readonly int Fixed = 1;

        public const int Limit = 5;

        public static string? Shared { get; set; }

        public static int Count;

        public int Id { get; } = 1;

        public string? Note { get; }

        public string? Name { get; set; }

        public int Level { get; private set; }

        public int Rank { get; init; }

        public int Guarded
        {
            get => 0;
            set => throw new InvalidOperationException("guarded " + value);
        }

        public int this[int index]
        {
            get => 0;
            set => throw new InvalidOperationException("indexer");
        }

        public override string ToString() => $"id {Id}, name {Name}, level {Level}, rank {Rank}, fixed {Fixed}";
    }

    public sealed class Entity
    {
        public int Id { get; set; }
    }

    public sealed class Failing
    {
        public Failing() => throw new InvalidOperationException("constructor");
    }

    public sealed class Holder
    {
        public Holder(Settings settings) => Text = settings.ToString();

        public string Text { get; }
    }

    public sealed class Choice
    {
        public Choice(Settings settings) => Kind = "settings";

        public Choice(Entity entity) => Kind = "entity " + entity.Id;

        public string Kind { get; }
    }

    public sealed class Host
    {
        public Settings? Current { get; set; }

        public string Take(Settings settings) => settings.ToString();

        public string TakeAll(Settings[] settings) => string.Join("; ", settings.Select(x => x.ToString()));

        public string TakeFailing(Failing failing) => "called";

        public string Choose(Settings settings) => "settings";

        public string Choose(Entity entity) => "entity " + entity.Id;
    }

    private static Engine NewEngine(bool catchClrExceptions = false)
    {
        var engine = new Engine(options =>
        {
            options.Interop.AllowWrite = true;
            if (catchClrExceptions)
            {
                options.CatchClrExceptions();
            }
        });
        engine.SetValue("host", new Host());
        engine.SetValue("Holder", typeof(Holder));
        engine.SetValue("Choice", typeof(Choice));
        engine.SetValue("take", new Func<Settings, string>(static settings => settings.ToString()));
        return engine;
    }

    [Test]
    public void AnObjectWithAValueForAReadOnlyPropertyIsATypeError(
        [Values(
            "host.Take({ id: 5 })",
            "host.Take({ Id: 5 })",
            "host.Take({ name: 'n', note: 'text' })",
            "host.TakeAll([{ name: 'n' }, { id: 5 }])",
            "new Holder({ id: 5 })",
            "take({ id: 5 })",
            "host.Current = { id: 5 }")] string script,
        [Values] bool catchClrExceptions)
    {
        var engine = NewEngine(catchClrExceptions);

        // with CatchClrExceptions a write gives the script the reason, as every refused write does
        var expected = catchClrExceptions && script.Contains("Current") ? "Error" : "TypeError";
        engine.Evaluate($"try {{ {script}; 'done' }} catch (e) {{ e.name }}").AsString().Should().Be(expected);
        engine.Evaluate("host.Current").IsNull().Should().BeTrue();
    }

    [Test]
    public void AnOverloadThatCanSetTheMemberTakesTheObject()
    {
        // scoring asks the converter, so the overload that cannot set the member is no candidate
        NewEngine().Evaluate("host.Choose({ id: 5 })").AsString().Should().Be("entity 5");
        NewEngine().Evaluate("new Choice({ id: 5 }).Kind").AsString().Should().Be("entity 5");

        NewEngine().Evaluate("host.Choose({ name: 'n' })").AsString().Should().Be("settings");
    }

    [TestCase("host.Choose({ guarded: 7 })")]
    [TestCase("new Choice({ guarded: 7 })")]
    public void ASetterThatThrowsEndsTheCallBeforeAnotherOverloadIsTried(string script)
    {
        // Entity would take the object as well, without the value it has no member for
        Invoking(() => NewEngine().Evaluate(script)).Should().ThrowExactly<InvalidOperationException>().WithMessage("guarded 7");
    }

    [Test]
    public void EverythingReflectionCanSetIsSet()
    {
        NewEngine().Evaluate("host.Take({ name: 'n', level: 2, rank: 4, fixed: 3 })").AsString()
            .Should().Be("id 1, name n, level 2, rank 4, fixed 3");
    }

    [TestCase("host.Take({ name: 'n', id2: 5 })")]
    [TestCase("host.Take({ name: 'n', note: null })")]
    [TestCase("host.Take({ name: 'n', note: undefined })")]
    [TestCase("host.Take({ name: 'n', item: 5 })")]
    [TestCase("host.Take({ name: 'n', limit: 6 })")]
    public void AnEntryThatAsksForNothingIsIgnored(string script)
    {
        NewEngine().Evaluate(script).AsString().Should().Be("id 1, name n, level 0, rank 0, fixed 1");
    }

    [Test]
    public void AnObjectSetsNoStaticMember()
    {
        NewEngine().Evaluate("host.Take({ name: 'n', shared: 'x', Shared: 'x', count: 5 })").AsString()
            .Should().Be("id 1, name n, level 0, rank 0, fixed 1");

        Settings.Shared.Should().BeNull();
        Settings.Count.Should().Be(0);
    }

    [TestCase("host.Take({ guarded: 7 })", "guarded 7")]
    [TestCase("new Holder({ guarded: 7 })", "guarded 7")]
    [TestCase("take({ guarded: 7 })", "guarded 7")]
    [TestCase("host.TakeFailing({})", "constructor")]
    public void AnExceptionOfTheHostsOwnCodeIsTheHostsUnlessItHandsItToScript(string script, string message)
    {
        var caught = $"try {{ {script}; 'done' }} catch (e) {{ e.name }}";

        Invoking(() => NewEngine().Evaluate(caught)).Should().ThrowExactly<InvalidOperationException>().WithMessage(message);

        NewEngine(catchClrExceptions: true).Evaluate(caught).AsString().Should().Be("Error");
        var exception = Invoking(() => NewEngine(catchClrExceptions: true).Evaluate(script)).Should().ThrowExactly<JavaScriptException>().Which;
        JintException.TryGetClrException(exception, out var reason).Should().BeTrue();
        reason.Should().BeOfType<InvalidOperationException>().Which.Message.Should().Be(message);
    }

    [Test]
    public void AWriteTellsTheHostWhatTheSetterThrew()
    {
        var exception = Invoking(() => NewEngine().Evaluate("host.Current = { guarded: 7 }")).Should().ThrowExactly<JavaScriptException>().Which;

        exception.Error.Get("name").AsString().Should().Be("TypeError");
        JintException.TryGetClrException(exception, out var reason).Should().BeTrue();
        reason.Should().BeOfType<InvalidOperationException>().Which.Message.Should().Be("guarded 7");
    }
}
