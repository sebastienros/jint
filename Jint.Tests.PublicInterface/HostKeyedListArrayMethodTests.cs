#nullable enable

using System.Text.Json.Nodes;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Jint.Tests.PublicInterface;

/// <summary>
/// What the array methods answer on a wrapped string-keyed dictionary that is also a list of its entries: Newtonsoft's
/// <c>JObject</c>, System.Text.Json's <c>JsonObject</c> from version 9 on, and <c>OrderedDictionary&lt;string, T&gt;</c>.
/// </summary>
/// <remarks>
/// Script reads, writes and deletes such an object by key (<see cref="HostDictionaryIndexKeyTests"/>), but its prototype
/// is <c>Array.prototype</c>, and an array method that reads the whole list sees the entries in their order. Iteration
/// gives <c>[key, value]</c> pairs, as it does for every wrapped dictionary.
/// </remarks>
public class HostKeyedListArrayMethodTests
{
    private static readonly string[] _shapes =
    [
        "JObject",
        "JsonObject",
#if NET9_0_OR_GREATER
        "OrderedDictionary",
#endif
    ];

    public static TheoryData<string, bool> ShapesAndSettings
    {
        get
        {
            var data = new TheoryData<string, bool>();
            foreach (var shape in _shapes)
            {
                data.Add(shape, false);
                data.Add(shape, true);
            }

            return data;
        }
    }

    /// <summary>Renders an entry (a <c>JProperty</c> or a <c>KeyValuePair</c>) as <c>key=value</c>.</summary>
    private const string Show = "const show = e => (e.Name ?? e.Key) + '=' + e.Value; const list = a => a.map(show).join(' ');";

    [Theory]
    [MemberData(nameof(ShapesAndSettings))]
    public void AMethodThatReadsTheListSeesTheEntries(string shape, bool allowWrite)
    {
        var (engine, read) = CreateEngine(shape, allowWrite);

        Answers(engine, Read(
            "(() => { const r = []; x.forEach((e, i) => r.push(i + ':' + show(e))); return r.join(' '); })()",
            "x.map((e, i) => i + ':' + show(e)).join(' ')",
            "Object.getPrototypeOf(x.map(show)) === Array.prototype",
            "list(x.filter((e, i) => i > 0))",
            "list(x.slice())",
            "list(x.slice(1))",
            "list(Array.prototype.slice.call(x))",
            "x.map(show).join('-')",
            "x.every(e => false)",
            "x.reduce((a, e) => a + show(e), '')",
            "x.reduceRight((a, e) => a + show(e), '')",
            "[].concat(x).length",
            "x.flat().length",
            "x.flatMap(e => [show(e)]).join(' ')",
            "[...x.entries()].map(([i, e]) => i + '|' + show(e)).join(' ')",
            "list(x.toReversed())",
            "list(x.toSorted((a, b) => 0))",
            "list(x.toSpliced(0, 1))")).Should().Be(string.Join("\n",
            "0:a=1 1:b=2 2:c=3",
            "0:a=1 1:b=2 2:c=3",
            "true",
            "b=2 c=3",
            "a=1 b=2 c=3",
            "b=2 c=3",
            "a=1 b=2 c=3",
            "a=1-b=2-c=3",
            "false",
            "a=1b=2c=3",
            "c=3b=2a=1",
            "1",
            "3",
            "a=1 b=2 c=3",
            "0|a=1 1|b=2 2|c=3",
            "c=3 b=2 a=1",
            "a=1 b=2 c=3",
            "b=2 c=3"));

        engine.Evaluate("x.join()").AsString()
            .Should().Be(shape == "JObject" ? "\"a\": 1,\"b\": 2,\"c\": 3" : "[a, 1],[b, 2],[c, 3]");
        read().Should().Be("a=1,b=2,c=3");
    }

    /// <summary>
    /// <c>Array.prototype.indexOf</c> compares entries. It is called through the prototype because each of these types has
    /// an <c>IndexOf</c> of its own, which a script's <c>x.indexOf</c> finds first.
    /// </summary>
    [Theory]
    [MemberData(nameof(ShapesAndSettings))]
    public void NoEntryIsAValue(string shape, bool allowWrite)
    {
        var (engine, _) = CreateEngine(shape, allowWrite);

        Answers(engine, Read(
            "Array.prototype.indexOf.call(x, 1)",
            "Array.prototype.lastIndexOf.call(x, 1)",
            "Array.prototype.includes.call(x, 1)")).Should().Be("-1\n-1\nfalse");
    }

    /// <summary>
    /// <c>length</c> is a key, and the methods that ask for it before they read an element find 0 without one.
    /// </summary>
    [Theory]
    [MemberData(nameof(ShapesAndSettings))]
    public void AMethodThatAsksForTheLengthFindsNone(string shape, bool allowWrite)
    {
        var (engine, _) = CreateEngine(shape, allowWrite);

        Answers(engine, Read(
            "x.length",
            "'length' in x",
            "x.at(0)",
            "x.at(-1)",
            "x.findIndex(e => true)",
            "x.findLast(e => true)",
            "x.some(e => true)")).Should().Be("0\ntrue\nundefined\nundefined\n-1\nundefined\nfalse");
    }

    [Theory]
    [MemberData(nameof(ShapesAndSettings))]
    public void IterationGivesPairs(string shape, bool allowWrite)
    {
        var (engine, _) = CreateEngine(shape, allowWrite);

        Answers(engine, Read(
            "(() => { const r = []; for (const [k, v] of x) r.push(k + '|' + v); return r.join(' '); })()",
            "[...x].map(p => p.join('|')).join(' ')",
            "Array.from(x).map(p => p.join('|')).join(' ')",
            "(() => { const [p, q] = x; return p.join('|') + ' ' + q.join('|'); })()",
            "new Set(x).size",
            "Object.keys(x).join()",
            "JSON.stringify(x)",
            "JSON.stringify({ ...x })",
            "Array.isArray(x)",
            "Object.getPrototypeOf(x) === Array.prototype")).Should().Be(string.Join("\n",
            "a|1 b|2 c|3",
            "a|1 b|2 c|3",
            "a|1 b|2 c|3",
            "a|1 b|2",
            "3",
            "a,b,c",
            """{"a":1,"b":2,"c":3}""",
            """{"a":1,"b":2,"c":3}""",
            "false",
            "true"));
    }

    /// <summary>
    /// Without <c>AllowWrite</c> a method that changes the list is refused with a <c>TypeError</c> that names the
    /// position, and never takes the position for a key.
    /// </summary>
    [Theory]
    [InlineData("x.push(4)", "Cannot assign to read only property '3' of object '#<Object>'")]
    [InlineData("x.pop()", "Cannot delete property '2' of #<Object>")]
    [InlineData("x.shift()", "Cannot assign to read only property '0' of object '#<Object>'")]
    [InlineData("x.unshift(4)", "Cannot assign to read only property '3' of object '#<Object>'")]
    [InlineData("x.splice(0, 1)", "Cannot assign to read only property '0' of object '#<Object>'")]
    [InlineData("x.reverse()", "Cannot assign to read only property '0' of object '#<Object>'")]
    [InlineData("x.fill(5)", "Cannot assign to read only property '0' of object '#<Object>'")]
    [InlineData("x.copyWithin(0, 1)", "Cannot assign to read only property '0' of object '#<Object>'")]
    public void AMethodThatChangesTheListIsRefusedWithoutAllowWrite(string script, string message)
    {
        foreach (var shape in _shapes)
        {
            var (engine, read) = CreateEngine(shape, allowWrite: false);

            engine.Evaluate("(() => { try { " + script + "; return 'no-throw'; } catch (e) { return e.name + ': ' + e.message; } })()").AsString()
                .Should().Be("TypeError: " + message, shape);
            read().Should().Be("a=1,b=2,c=3", shape);
        }
    }

    /// <summary>
    /// With <c>AllowWrite</c> such a method works on the list: it can fail on what the list refuses, and it adds no key
    /// that spells a position.
    /// </summary>
    [Theory]
    [InlineData("x.push(4)")]
    [InlineData("x.pop()")]
    [InlineData("x.reverse()")]
    [InlineData("x.fill(5)")]
    [InlineData("x.sort((a, b) => 0)")]
    public void AMethodThatChangesTheListAddsNoKey(string script)
    {
        var (engine, read) = CreateEngine("JObject", allowWrite: true);

        _ = Record.Exception(() => engine.Execute(script));

        read().Should().Be("a=1,b=2,c=3");
    }

    /// <summary>An array of the answers, one per line. The list of an array is rendered by the script.</summary>
    private static string Read(params string[] scripts)
        => "[" + string.Join(", ", scripts.Select(s => "String(" + s + ")")) + "].join('\\n')";

    private static string Answers(Engine engine, string script) => engine.Evaluate("{ " + Show + " " + script + " }").AsString();

    private static (Engine Engine, Func<string> Read) CreateEngine(string shape, bool allowWrite)
    {
        object target;
        Func<string> read;
        switch (shape)
        {
            case "JObject":
                var document = new JObject { ["a"] = 1, ["b"] = 2, ["c"] = 3 };
                target = document;
                read = () => string.Join(",", document.Properties().Select(p => p.Name + "=" + p.Value.ToString(Formatting.None)));
                break;
            case "JsonObject":
                var node = new JsonObject { ["a"] = 1, ["b"] = 2, ["c"] = 3 };
                target = node;
                read = () => string.Join(",", node.Select(p => p.Key + "=" + p.Value!.ToJsonString()));
                break;
#if NET9_0_OR_GREATER
            case "OrderedDictionary":
                var ordered = new OrderedDictionary<string, int> { ["a"] = 1, ["b"] = 2, ["c"] = 3 };
                target = ordered;
                read = () => string.Join(",", ordered.Select(p => p.Key + "=" + p.Value));
                break;
#endif
            default:
                throw new ArgumentOutOfRangeException(nameof(shape), shape, "unknown shape");
        }

        var engine = new Engine(options => options.Interop.AllowWrite = allowWrite);
        engine.SetValue("x", target);
        return (engine, read);
    }
}
