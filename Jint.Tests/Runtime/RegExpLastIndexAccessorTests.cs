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

    /// <summary>
    /// Such a regexp gets its lastIndex while a member read may already have found the name on a prototype. The slot is
    /// no part of the property bag, so creating it has to move the version that the read compares.
    /// </summary>
    [TestCase("r")]
    [TestCase("Object.create(r)")]
    public void AWarmedReadSeesTheSlotThatIsCreatedLater(string target)
    {
        using var engine = new Engine();
        engine.SetValue("r", new JsRegExp(engine));

        engine.Evaluate($$"""
            Object.prototype.lastIndex = 'inherited';
            var target = {{target}}, seen = [];
            for (var i = 0; i < 4; i++) {
                if (i === 2) { Object.defineProperty(r, 'lastIndex', { value: 7, writable: true }); }
                seen.push(target.lastIndex);
            }
            seen.join(',');
            """).Should().Be("inherited,inherited,7,7");
    }

    /// <summary>
    /// A slot that was created configurable can become an accessor, which replaces the descriptor that a read through an
    /// inheriting object remembers.
    /// </summary>
    [Test]
    public void AWarmedReadSeesTheSlotThatBecomesAnAccessor()
    {
        using var engine = new Engine();
        engine.SetValue("r", new JsRegExp(engine));

        engine.Evaluate("""
            Object.defineProperty(r, 'lastIndex', { value: 7, configurable: true });
            var target = Object.create(r), seen = [];
            for (var i = 0; i < 4; i++) {
                if (i === 2) { Object.defineProperty(r, 'lastIndex', { get: function () { return 'accessor'; } }); }
                seen.push(target.lastIndex);
            }
            seen.join(',');
            """).Should().Be("7,7,accessor,accessor");
    }

    /// <summary>
    /// A slot that an assignment created is configurable, so <c>delete</c> takes it away, also for a warmed read.
    /// https://tc39.es/ecma262/#sec-ordinarydelete
    /// </summary>
    [TestCase("r")]
    [TestCase("Object.create(r)")]
    public void ADeletedSlotIsGone(string target)
    {
        using var engine = new Engine();
        engine.SetValue("r", new JsRegExp(engine));

        engine.Evaluate($$"""
            r.lastIndex = 7;
            var target = {{target}}, seen = [];
            for (var i = 0; i < 4; i++) {
                if (i === 2) { seen.push(delete r.lastIndex, 'lastIndex' in r, Object.keys(r).length); }
                seen.push(String(target.lastIndex));
            }
            r.lastIndex = 8;
            seen.push(target.lastIndex);
            seen.join(',');
            """).Should().Be("7,7,true,false,0,undefined,undefined,8");
    }

    [Test]
    public void TheSlotOfAnOrdinaryRegExpCannotBeDeleted()
    {
        using var engine = new Engine();
        engine.Evaluate("var r = /a/g; r.lastIndex = 2; [delete r.lastIndex, r.lastIndex].join(',')").Should().Be("false,2");
    }

    /// <summary>
    /// Matching writes the value of the slot and never replaces the slot, so it does not reach the code that moves the
    /// version, and a read of a regexp in a matching loop stays cached.
    /// </summary>
    [TestCase("")]
    [TestCase("g")]
    [TestCase("y")]
    [TestCase("gy")]
    public void MatchingAndAssigningDoNotMoveTheVersion(string flags)
    {
        using var engine = new Engine();
        var regExp = (JsRegExp) engine.Evaluate($"var r = new RegExp('a', '{flags}'); r");
        var version = regExp._propertiesVersion;

        engine.Evaluate("""
            var s = 'aabaa', all = r.flags.indexOf('g') >= 0, writes = 0;
            for (var i = 0; i < 6; i++) { r.exec(s); writes += r.lastIndex; }
            for (var i = 0; i < 6; i++) { r.test(s); writes += r.lastIndex; }
            r.lastIndex = 1;
            s.match(r); s.search(r); s.split(r); s.replace(r, 'x'); s.replace(r, function () { return 'x'; });
            if (all) { s.replaceAll(r, 'x'); Array.from(s.matchAll(r)); }
            r.lastIndex = 0;
            r.compile('b', r.flags);
            writes > 0;
            """).Should().Be(flags.Length > 0);

        regExp._propertiesVersion.Should().Be(version);
    }
}
