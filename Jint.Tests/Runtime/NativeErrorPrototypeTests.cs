#nullable enable

namespace Jint.Tests.Runtime;

/// <summary>
/// The prototypes of the NativeErrors have <c>constructor</c>, <c>message</c> and <c>name</c>
/// (https://tc39.es/ecma262/#sec-properties-of-the-nativeerror-prototype-objects), and their constructors only
/// <c>prototype</c> beside <c>length</c> and <c>name</c>
/// (https://tc39.es/ecma262/#sec-properties-of-the-nativeerror-constructors). The rest is inherited from <c>Error</c>. Each
/// used to have a <c>toString</c> and an <c>isError</c> of its own, which hid the inherited ones (sebastienros/jint#5190).
/// </summary>
public class NativeErrorPrototypeTests
{
    private static readonly string[] Names =
    [
        "EvalError", "RangeError", "ReferenceError", "SyntaxError", "TypeError", "URIError", "AggregateError", "SuppressedError",
    ];

    private static string OwnKeys(Engine engine, string target)
        => engine.Evaluate($"Reflect.ownKeys({target}).map(String).sort().join()").AsString();

    [TestCaseSource(nameof(Names))]
    public void ThePrototypeAndTheConstructorHaveTheSpecifiedPropertiesOnly(string name)
    {
        var engine = new Engine();

        OwnKeys(engine, name + ".prototype").Should().Be("constructor,message,name");
        OwnKeys(engine, name).Should().Be("length,name,prototype");
        engine.Evaluate($"JSON.stringify([{name}.prototype.constructor === {name}, {name}.prototype.name, {name}.prototype.message])")
            .AsString().Should().Be($"""[true,"{name}",""]""");
        engine.Evaluate($"Object.getPrototypeOf({name}.prototype) === Error.prototype && Object.getPrototypeOf({name}) === Error")
            .AsBoolean().Should().BeTrue();
    }

    [TestCaseSource(nameof(Names))]
    public void TheMembersOfErrorAreInherited(string name)
    {
        new Engine().Evaluate($$"""
            JSON.stringify([
              {{name}}.isError === Error.isError,
              {{name}}.prototype.toString === Error.prototype.toString,
              Object.prototype.toString.call({{name}}.prototype),
              Error.isError({{name}}.prototype),
            ]);
            """).AsString().Should().Be("""[true,true,"[object Object]",false]""");
    }

    [Test]
    public void ErrorKeepsWhatTheOthersInherit()
    {
        var engine = new Engine();

        engine.Evaluate("['constructor', 'message', 'name', 'stack', 'toString'].every(key => Object.hasOwn(Error.prototype, key))").AsBoolean().Should().BeTrue();
        engine.Evaluate("Object.hasOwn(Error, 'isError')").AsBoolean().Should().BeTrue();
    }

    [TestCase("new Error('no connection')", "[app] Error: no connection")]
    [TestCase("new TypeError('not a user')", "[app] TypeError: not a user")]
    [TestCase("new AggregateError([], 'several')", "[app] AggregateError: several")]
    [TestCase("(() => { try { null.x; } catch (e) { return e.name = 'Mine', e.message = 'm', e; } })()", "[app] Mine: m")]
    public void AReplacedToStringAppliesToEveryError(string error, string expected)
    {
        var engine = new Engine();
        engine.Execute("""
            const original = Error.prototype.toString;
            Error.prototype.toString = function () { return '[app] ' + original.call(this); };
            """);

        engine.Evaluate($"String({error})").AsString().Should().Be(expected);
    }

    [Test]
    public void TheToStringOfAHostRunsNoReplacement()
    {
        var engine = new Engine();
        engine.Execute("Error.prototype.toString = () => 'replaced';");

        engine.Evaluate("new TypeError('not a user')").ToString().Should().Be("TypeError: not a user");
        engine.Evaluate("new TypeError()").ToString().Should().Be("TypeError");
    }
}
