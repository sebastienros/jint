#nullable enable

namespace Jint.Tests.Runtime;

/// <summary>
/// Every Reflect method with a property key throws TypeError for a non-object target before it converts the key
/// (https://tc39.es/ecma262/#sec-reflect.set and its siblings). Reflect.set converted first. Expected values are Node's.
/// </summary>
public class ReflectSetTargetCheckTests
{
    [Theory]
    [InlineData("set")]
    [InlineData("get")]
    [InlineData("has")]
    [InlineData("deleteProperty")]
    [InlineData("getOwnPropertyDescriptor")]
    [InlineData("defineProperty")]
    public void ANonObjectTargetThrowsBeforeTheKeyIsConverted(string method)
    {
        var engine = new Engine();
        engine.Execute("var log = []; var key = { toString() { log.push('ToPropertyKey'); return 'x'; } };");
        engine.Execute($"try {{ Reflect.{method}(1, key, {(method == "defineProperty" ? "{}" : "1")}); log.push('no error'); }} catch (e) {{ log.push(e.name); }}");

        engine.Evaluate("log.join(', ')").AsString().Should().Be("TypeError");
    }

    [Fact]
    public void TheIssueTraceMatchesNode()
    {
        new Engine().Evaluate("""
            var log = [];
            var key = { toString() { log.push("ToPropertyKey"); return "x"; } };
            ["set", "get", "has", "deleteProperty", "getOwnPropertyDescriptor", "defineProperty"].forEach(function (m) {
              try { Reflect[m](1, key, m === "defineProperty" ? {} : 1); log.push(m + ": no error"); } catch (e) { log.push(m + ": " + e.name); }
            });
            log.join("\n");
            """).AsString().Should().Be("set: TypeError\nget: TypeError\nhas: TypeError\ndeleteProperty: TypeError\ngetOwnPropertyDescriptor: TypeError\ndefineProperty: TypeError");
    }

    [Fact]
    public void AnObjectTargetStillConvertsTheKeyOnceAndSetsIt()
    {
        new Engine().Evaluate("""
            var log = [];
            var key = { toString() { log.push("ToPropertyKey"); return "x"; } };
            var o = {};
            var r = Reflect.set(o, key, 5);
            r + " " + o.x + " " + log.join(", ");
            """).AsString().Should().Be("true 5 ToPropertyKey");
    }

    [Fact]
    public void AReceiverIsStillHonouredWhenSettingOnAnObject()
    {
        new Engine().Evaluate("""
            var target = { set x(v) { this.seen = v; } };
            var receiver = {};
            Reflect.set(target, "x", 3, receiver);
            receiver.seen + " " + ("seen" in target);
            """).AsString().Should().Be("3 false");
    }
}
