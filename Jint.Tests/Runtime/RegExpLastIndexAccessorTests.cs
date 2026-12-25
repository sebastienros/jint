#nullable enable

using Jint.Native;
using Jint.Runtime;

namespace Jint.Tests.Runtime;

/// <summary>
/// <see cref="JsRegExp.GetLastIndex"/> and <see cref="JsRegExp.SetLastIndex"/>, which the built-in lanes use in place of
/// <c>Get(R, "lastIndex")</c> and <c>Set(R, "lastIndex", v, true)</c> on a regexp they hold as a <see cref="JsRegExp"/>.
/// The slot behind them is the property itself, so the accessors answer exactly what the generic operations would, and
/// the one case where they differ in cost - a regexp built through the public constructor, which has no slot until
/// something creates it - takes the generic operation. https://tc39.es/ecma262/#sec-ordinarysetwithowndescriptor
/// </summary>
public class RegExpLastIndexAccessorTests
{
    [Test]
    public void TheAccessorsReadAndWriteTheOwnProperty()
    {
        using var engine = new Engine();
        var regExp = (JsRegExp) engine.Evaluate("/a/g");
        engine.SetValue("r", regExp);

        regExp.GetLastIndex().Should().Be(0);

        engine.Execute("r.lastIndex = 3;");
        regExp.GetLastIndex().Should().Be(3);

        regExp.SetLastIndex(5);
        engine.Evaluate("r.lastIndex").Should().Be(5);
        engine.Evaluate("JSON.stringify(Object.getOwnPropertyDescriptor(r, 'lastIndex'))")
            .Should().Be("""{"value":5,"writable":true,"enumerable":false,"configurable":false}""");
    }

    [Test]
    public void TheAccessorsHandOverTheValueWithoutCoercingIt()
    {
        using var engine = new Engine();
        var regExp = (JsRegExp) engine.Evaluate("/a/g");
        engine.SetValue("r", regExp);

        engine.Execute("var o = { valueOf() { throw new Error('coerced'); } }; r.lastIndex = o;");
        ReferenceEquals(regExp.GetLastIndex(), engine.Evaluate("o")).Should().BeTrue();

        engine.Execute("r.lastIndex = '2';");
        regExp.GetLastIndex().Should().Be("2");

        regExp.SetLastIndex("7");
        engine.Evaluate("typeof r.lastIndex + r.lastIndex").Should().Be("string7");
    }

    [Test]
    public void ANonWritableSlotRaisesTheTypeErrorTheGenericSetRaises()
    {
        using var engine = new Engine();
        var regExp = (JsRegExp) engine.Evaluate("/a/g");
        engine.SetValue("r", regExp);
        engine.Execute("Object.defineProperty(r, 'lastIndex', { value: 4, writable: false });");

        var fast = Caught.Exception(() => regExp.SetLastIndex(1)).Should().BeOfType<JavaScriptException>().Subject;
        var generic = Caught.Exception(() => regExp.Set(JsRegExp.PropertyLastIndex, 1, true)).Should().BeOfType<JavaScriptException>().Subject;

        fast.Message.Should().Be("Cannot assign to read only property 'lastIndex' of object '#<Object>'");
        fast.Message.Should().Be(generic.Message);
        fast.Error.AsObject().Prototype.Should().BeSameAs(engine.Realm.Intrinsics.TypeError.PrototypeObject);
        regExp.GetLastIndex().Should().Be(4);
    }

    [Test]
    public void AFrozenRegExpRaisesToo()
    {
        using var engine = new Engine();
        var regExp = (JsRegExp) engine.Evaluate("Object.freeze(/a/g)");

        Caught.Exception(() => regExp.SetLastIndex(1)).Should().BeOfType<JavaScriptException>();
        regExp.GetLastIndex().Should().Be(0);
    }

    [Test]
    public void ARegExpWithoutTheSlotTakesTheGenericOperations()
    {
        using var engine = new Engine();
        // The public constructor allocates without initializing, so lastIndex does not exist yet.
        var regExp = new JsRegExp(engine);

        regExp.GetLastIndex().IsUndefined().Should().BeTrue();
        regExp.HasOwnProperty(JsRegExp.PropertyLastIndex).Should().BeFalse();

        regExp.SetLastIndex(2);

        regExp.HasOwnProperty(JsRegExp.PropertyLastIndex).Should().BeTrue();
        regExp.GetLastIndex().Should().Be(2);
        regExp.Get(JsRegExp.PropertyLastIndex).Should().Be(2);
    }
}
