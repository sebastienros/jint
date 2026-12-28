#nullable enable

using System.Collections;
using System.Dynamic;
using System.Globalization;
using System.Runtime.InteropServices;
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

    public struct FailingStruct
    {
        public FailingStruct() => throw new InvalidOperationException("constructor");

        public int Value { get; set; }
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

        public string TakeFailingStruct(FailingStruct failing) => "called";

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
    [TestCase("host.TakeFailingStruct({})", "constructor")]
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

    public readonly struct Token
    {
        private Token(string text) => Text = text;

        public string? Text { get; }

        public static string? Shared { get; set; }

        public static Token Create(string text) => new(text);
    }

    public struct Empty;

    public struct Extent
    {
        public int Width { get; set; }

        public int Height;
    }

    public struct PrivatelySet
    {
        public int Value { get; private set; }
    }

    public readonly struct ReadOnlyField
    {
        public readonly int Value;
    }

    public readonly struct Converted
    {
        private Converted(int count) => Count = count;

        public int Count { get; }

        public static implicit operator Converted(ExpandoObject value) => new(value.Count());
    }

    /// <summary>
    /// A struct with no member to set that takes the entries themselves, as a dictionary.
    /// </summary>
    public struct Entries : IDictionary<string, object?>, IDictionary
    {
        private Dictionary<string, object?>? _entries;

        private Dictionary<string, object?> All => _entries ??= [];

        public override string ToString() => string.Join(", ", All.Select(x => x.Key + " " + x.Value));

        object? IDictionary<string, object?>.this[string key] { get => All[key]; set => All[key] = value; }

        object? IDictionary.this[object key] { get => All[(string) key]; set => All[(string) key] = value; }

        ICollection<string> IDictionary<string, object?>.Keys => All.Keys;

        ICollection IDictionary.Keys => All.Keys;

        ICollection<object?> IDictionary<string, object?>.Values => All.Values;

        ICollection IDictionary.Values => All.Values;

        int ICollection<KeyValuePair<string, object?>>.Count => All.Count;

        int ICollection.Count => All.Count;

        bool ICollection<KeyValuePair<string, object?>>.IsReadOnly => false;

        bool IDictionary.IsReadOnly => false;

        bool IDictionary.IsFixedSize => false;

        bool ICollection.IsSynchronized => false;

        object ICollection.SyncRoot => All;

        void IDictionary<string, object?>.Add(string key, object? value) => All.Add(key, value);

        void ICollection<KeyValuePair<string, object?>>.Add(KeyValuePair<string, object?> item) => All.Add(item.Key, item.Value);

        void IDictionary.Add(object key, object? value) => All.Add((string) key, value);

        void ICollection<KeyValuePair<string, object?>>.Clear() => All.Clear();

        void IDictionary.Clear() => All.Clear();

        bool ICollection<KeyValuePair<string, object?>>.Contains(KeyValuePair<string, object?> item) => All.ContainsKey(item.Key);

        bool IDictionary.Contains(object key) => All.ContainsKey((string) key);

        bool IDictionary<string, object?>.ContainsKey(string key) => All.ContainsKey(key);

        void ICollection<KeyValuePair<string, object?>>.CopyTo(KeyValuePair<string, object?>[] array, int arrayIndex) => throw new NotSupportedException();

        void ICollection.CopyTo(Array array, int index) => throw new NotSupportedException();

        bool IDictionary<string, object?>.Remove(string key) => All.Remove(key);

        bool ICollection<KeyValuePair<string, object?>>.Remove(KeyValuePair<string, object?> item) => All.Remove(item.Key);

        void IDictionary.Remove(object key) => All.Remove((string) key);

        bool IDictionary<string, object?>.TryGetValue(string key, out object? value) => All.TryGetValue(key, out value);

        IEnumerator<KeyValuePair<string, object?>> IEnumerable<KeyValuePair<string, object?>>.GetEnumerator() => All.GetEnumerator();

        IEnumerator IEnumerable.GetEnumerator() => All.GetEnumerator();

        IDictionaryEnumerator IDictionary.GetEnumerator() => All.GetEnumerator();
    }

    public struct Point
    {
        public int X;

        public int Y;

        public Point(int x, int y)
        {
            X = x;
            Y = y;
        }
    }

    public record struct Area(int Width, int Height);

    public readonly record struct Money(decimal Amount, string? Currency);

    public record struct Shift(int X, int Y)
    {
        public static Shift operator +(Shift left, Shift right) => new(left.X + right.X, left.Y + right.Y);
    }

    public struct Started
    {
        public Started()
        {
            From = 7;
            To = 8;
        }

        public int From { get; set; }

        public int To { get; set; }
    }

    public struct Labelled
    {
        public Labelled(int id) => Id = id;

        public int Id { get; }

        public string? Label { get; set; }
    }

    public readonly struct Moment
    {
        public Moment(int hour) => Hour = hour;

        public int Hour { get; }
    }

    public ref struct Window
    {
        public int Start;

        public Window(int start) => Start = start;
    }

    public sealed class TokenHolder
    {
        public TokenHolder(Token token) => Text = token.Text;

        public string? Text { get; }
    }

    public sealed class StructHost
    {
        public Token Current { get; set; } = Token.Create("current");

        public List<Token> Tokens { get; } = [Token.Create("first")];

        public DateTime Time { get; set; }

        public int Number { get; set; }

        public DayOfWeek Day { get; set; }

        public string Take(Token token) => "token " + token.Text;

        public string TakeAll(Token[] tokens) => "tokens " + tokens.Length;

        public string TakeRest(params Token[] tokens) => "tokens " + tokens.Length;

        public string TakeOptional(Token? token) => token is null ? "none" : "token " + token.Value.Text;

        public string TakeEmpty(Empty empty) => "empty";

        public string TakeExtent(Extent extent) => $"{extent.Width} x {extent.Height}";

        public string TakePrivatelySet(PrivatelySet value) => "value " + value.Value;

        public string TakeReadOnlyField(ReadOnlyField value) => "value " + value.Value;

        public string TakeConverted(Converted value) => "count " + value.Count;

        public string TakeEntries(Entries entries) => entries.ToString();

        public string Choose(Token token) => "token";

        public string Choose(Entity entity) => "entity " + entity.Id;

        public (int Width, int Height) Size { get; set; } = (4, 5);

        public string Resize((int Width, int Height) size) => $"{size.Width} x {size.Height}";

        public string ResizeOptional((int Width, int Height)? size) => size is null ? "none" : Resize(size.Value);

        public string Pick((int Id, string? Name) pair) => $"pair {pair.Id} {pair.Name}";

        public string Pick(Entity entity) => "entity " + entity.Id;

        public Point Position { get; set; }

        public string Move(Point point) => $"{point.X}, {point.Y}";

        public string MoveAll(Point[] points) => string.Join("; ", points.Select(Move));

        public string MoveOptional(Point? point) => point is null ? "none" : Move(point.Value);

        public string TakeArea(Area area) => $"{area.Width} x {area.Height}";

        public string TakeMoney(Money money) => $"{money.Amount} {money.Currency}";

        public string TakeStarted(Started started) => $"{started.From} to {started.To}";

        public string TakeLabelled(Labelled labelled) => $"{labelled.Id} {labelled.Label}";

        public string TakeMoment(Moment moment) => "hour " + moment.Hour;

        public string TakeWindow(Window window) => "window " + window.Start;

        public string Place(Point point) => "point " + Move(point);

        public string Place(object value) => "object";

        public string Put(Point point) => "point " + Move(point);

        public string Put(string text) => "text " + text;

        public string Fit(Point point) => "point " + Move(point);

        public string Fit(DateTime time) => "time";

        public string Mark(Moment moment) => "moment";

        public string Mark(Entity entity) => "entity " + entity.Id;

        public string Name(Labelled labelled) => "labelled " + labelled.Label;

        public string Name(Entity entity) => "entity " + entity.Id;
    }

    private static Engine NewStructEngine(bool catchClrExceptions = false)
    {
        var engine = NewEngine(catchClrExceptions);
        engine.SetValue("host", new StructHost());
        engine.SetValue("token", Token.Create("own"));
        engine.SetValue("TokenHolder", typeof(TokenHolder));
        engine.SetValue("takeToken", new Func<Token, string>(static token => "token " + token.Text));
        engine.SetValue("RuntimeInformation", typeof(RuntimeInformation));
        engine.SetValue("OSPlatform", typeof(OSPlatform));
#if NET
        engine.SetValue("takeJson", new Func<System.Text.Json.JsonElement, string>(static element => element.ValueKind.ToString()));
#endif
        return engine;
    }

    /// <summary>
    /// The method was called with the default of the struct, which the script never passed.
    /// </summary>
    [Test]
    public void AnObjectForAStructWithNothingToSetIsATypeError(
        [Values(
            "host.Take({})",
            "host.Take({ a: 1 })",
            "host.Take({ text: 'x' })",
            "host.Take({ shared: 'x' })",
            "host.TakeAll([token, {}])",
            "host.TakeRest(token, {})",
            "host.TakeOptional({})",
            "host.TakeEmpty({})",
            "host.TakeMoment({ hour: 5 })",
            "host.TakeWindow({ start: 5 })",
            "host.Current = {}",
            "host.Tokens[0] = {}",
            "host.Tokens.push({})",
            "new TokenHolder({})",
            "takeToken({})",
#if NET
            "takeJson({ a: 1 })",
#endif
            "RuntimeInformation.IsOSPlatform({ a: 1 })")] string script)
    {
        var engine = NewStructEngine();

        engine.Evaluate($"try {{ {script}; 'done' }} catch (e) {{ e.name }}").AsString().Should().Be("TypeError");
        engine.Evaluate("host.Current.Text + host.Tokens.length + host.Tokens[0].Text").AsString().Should().Be("current1first");
        Token.Shared.Should().BeNull();
    }

    /// <summary>
    /// The names of the elements exist only for the C# compiler, so the entries would be ignored and the host would get
    /// (0, 0).
    /// </summary>
    [Test]
    public void AnObjectForATupleIsATypeError(
        [Values(
            "host.Resize({ width: 2, height: 3 })",
            "host.Resize({ item1: 2, item2: 3 })",
            "host.Resize({})",
            "host.ResizeOptional({ width: 2, height: 3 })",
            "host.Size = { width: 2, height: 3 }")] string script)
    {
        var engine = NewStructEngine();

        engine.Evaluate($"try {{ {script}; 'done' }} catch (e) {{ e.name }}").AsString().Should().Be("TypeError");
        engine.Evaluate("host.Resize(host.Size)").AsString().Should().Be("4 x 5");
    }

    [Test]
    public void AnotherOverloadTakesTheObjectInsteadOfTheTuple()
    {
        NewStructEngine().Evaluate("host.Pick({ id: 5 })").AsString().Should().Be("entity 5");
    }

    [TestCase(typeof(Token), "which has no member to set")]
    [TestCase(typeof(int), "which has no member to set")]
    [TestCase(typeof((int Width, int Height)), "a tuple, whose elements have no names at run time")]
    [TestCase(typeof(Window), "which is a ref struct and cannot be boxed")]
    public void TheReasonSaysWhyTheTypeTakesNoObject(Type type, string reason)
    {
        var converter = NewStructEngine().TypeConverter;

        Invoking(() => converter.Convert(new ExpandoObject(), type, CultureInfo.InvariantCulture))
            .Should().ThrowExactly<InvalidCastException>().WithMessage($"An object cannot be converted to {type}, {reason}");
    }

    [TestCase("host.Current = {}", nameof(Token))]
    [TestCase("host.Time = {}", nameof(DateTime))]
    [TestCase("host.Number = {}", nameof(Int32))]
    [TestCase("host.Day = {}", nameof(DayOfWeek))]
    public void TheHostReadsWhichTypeRefusedTheObject(string script, string type)
    {
        var exception = Invoking(() => NewStructEngine().Execute(script)).Should().ThrowExactly<JavaScriptException>().Which;

        JintException.TryGetClrException(exception, out var reason).Should().BeTrue();
        reason.Should().BeOfType<InvalidCastException>().Which.Message.Should().StartWith("An object cannot be converted to ").And.Contain(type);
        exception.Message.Should().NotContain(type);
    }

    [TestCase("host.Take(token)", "token own")]
    [TestCase("host.TakeAll([token, token])", "tokens 2")]
    [TestCase("host.TakeRest(token, token)", "tokens 2")]
    [TestCase("host.TakeOptional(token)", "token own")]
    [TestCase("host.TakeOptional(null)", "none")]
    [TestCase("new TokenHolder(token).Text", "own")]
    [TestCase("host.Current = token; host.Current.Text", "own")]
    [TestCase("String(RuntimeInformation.IsOSPlatform(OSPlatform.Create('NoSuchPlatform')))", "false")]
    public void AValueOfSuchAStructIsStillPassed(string script, string expected)
    {
        NewStructEngine().Evaluate(script).AsString().Should().Be(expected);
    }

    [TestCase("host.TakeExtent({ width: 2, height: 3 })", "2 x 3")]
    [TestCase("host.TakeExtent({ width: 2 })", "2 x 0")]
    [TestCase("host.TakeExtent({ other: 2 })", "0 x 0")]
    [TestCase("host.TakeExtent({})", "0 x 0")]
    [TestCase("host.TakePrivatelySet({ value: 4 })", "value 4")]
    [TestCase("host.TakeReadOnlyField({ value: 4 })", "value 4")]
    [TestCase("host.TakeEntries({ a: 1, b: 'x' })", "a 1, b x")]
    [TestCase("host.TakeEntries({})", "")]
    public void AnObjectStillFillsAStructThatTakesItsEntries(string script, string expected)
    {
        NewStructEngine().Evaluate(script).AsString().Should().Be(expected);
    }

    /// <summary>
    /// A struct has its default also beside the constructors that it declares, so they do not keep an object from
    /// filling it.
    /// </summary>
    [TestCase("host.Move({ x: 1, y: 2 })", "1, 2")]
    [TestCase("host.Move({ X: 1 })", "1, 0")]
    [TestCase("host.Move({})", "0, 0")]
    [TestCase("host.MoveAll([{ x: 1 }, { y: 2 }])", "1, 0; 0, 2")]
    [TestCase("host.MoveOptional({ x: 1, y: 2 })", "1, 2")]
    [TestCase("host.Position = { x: 1, y: 2 }; host.Position.X + ', ' + host.Position.Y", "1, 2")]
    [TestCase("host.TakeArea({ width: 2, height: 3 })", "2 x 3")]
    [TestCase("host.TakeMoney({ amount: 4, currency: 'EUR' })", "4 EUR")]
    [TestCase("host.TakeLabelled({ label: 'x' })", "0 x")]
    [TestCase("host.Place({ x: 1 })", "object")]
    [TestCase("host.Put({ x: 1 })", "text [object Object]")]
    [TestCase("host.Fit({ x: 1 })", "point 1, 0")]
    [TestCase("host.Mark({ id: 5 })", "entity 5")]
    public void AnObjectFillsAStructThatDeclaresAConstructor(string script, string expected)
    {
        NewStructEngine().Evaluate(script).AsString().Should().Be(expected);
    }

    [Test]
    public void TheConstructorWithoutParametersGivesTheOtherMembersTheirValues()
    {
        NewStructEngine().Evaluate("host.TakeStarted({ from: 1 })").AsString().Should().Be("1 to 8");
    }

    [TestCase("host.Move({ x: 'one' })")]
    [TestCase("host.Move({ x: {} })")]
    [TestCase("host.TakeLabelled({ id: 5 })")]
    [TestCase("host.Position = { x: 'one' }")]
    public void AnEntryThatDoesNotFitRefusesTheObjectForAStructWithAConstructor(string script)
    {
        NewStructEngine().Evaluate($"try {{ {script}; 'done' }} catch (e) {{ e.name }}").AsString().Should().Be("TypeError");
    }

    [Test]
    public void AnEntryThatDoesNotFitLeavesTheObjectToAnotherOverload()
    {
        NewStructEngine().Evaluate("host.Name({ id: 5 })").AsString().Should().Be("entity 5");
    }

    [Test]
    public void AnotherOverloadTakesTheObjectInsteadOfTheStruct()
    {
        NewStructEngine().Evaluate("host.Choose({ id: 5 })").AsString().Should().Be("entity 5");
        NewStructEngine().Evaluate("host.Choose({})").AsString().Should().Be("entity 0");
        NewStructEngine().Evaluate("host.Choose(token)").AsString().Should().Be("token");
    }

    /// <summary>
    /// With operator overloading an object can be the other operand of a struct, by the rule that decides an argument.
    /// </summary>
    [TestCase("String((shift + { x: 1 }).X)", "3")]
    [TestCase("String(noShift == {})", "true")]
    [TestCase("String(noShift == { x: 1 })", "false")]
    [TestCase("String(noPlatform == {})", "false")]
    public void AnOperatorTakesTheObjectByTheSameRule(string script, string expected)
    {
        var engine = new Engine(options => options.Interop.AllowOperatorOverloading = true);
        engine.SetValue("shift", new Shift(2, 3));
        engine.SetValue("noShift", new Shift());
        engine.SetValue("noPlatform", new OSPlatform());

        engine.Evaluate(script).AsString().Should().Be(expected);
    }

    [Test]
    public void AnOperatorOfTheStructConvertsTheObject()
    {
        NewStructEngine().Evaluate("host.TakeConverted({ a: 1, b: 2 })").AsString().Should().Be("count 2");
    }
}
