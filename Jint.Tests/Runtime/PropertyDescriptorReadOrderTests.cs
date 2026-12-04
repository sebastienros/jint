#nullable enable

namespace Jint.Tests.Runtime;

/// <summary>
/// ToPropertyDescriptor checks a getter or setter as soon as it is read, before it looks at the next field
/// (https://tc39.es/ecma262/#sec-topropertydescriptor, steps 11-14), and rejects the accessor/data mix only afterwards
/// (step 15). Expected values are Node's.
/// </summary>
public class PropertyDescriptorReadOrderTests
{
    private const string Setup = """
        var log = [];
        function trace(target) {
          return new Proxy(target, {
            has(t, k) { log.push("has " + String(k)); return Reflect.has(t, k); },
            get(t, k, r) { log.push("get " + String(k)); return Reflect.get(t, k, r); }
          });
        }
        function attempt(f) { try { f(); log.push("ok"); } catch (e) { log.push(e.name); } }
        """;

    private static string Run(string body)
    {
        var engine = new Engine();
        engine.Execute(Setup);
        engine.Execute(body);
        return engine.Evaluate("log.join(', ')").AsString();
    }

    [Fact]
    public void ANonCallableGetterIsRejectedBeforeSetIsRead()
    {
        Run("attempt(function () { Object.defineProperty({}, 'x', trace({ get: 1, set: undefined })); });")
            .Should().Be("has enumerable, has configurable, has value, has writable, has get, get get, TypeError");
    }

    [Fact]
    public void ANonCallableSetterIsRejectedAfterItIsRead()
    {
        Run("attempt(function () { Object.defineProperty({}, 'x', trace({ get: undefined, set: 1 })); });")
            .Should().Be("has enumerable, has configurable, has value, has writable, has get, get get, has set, get set, TypeError");
    }

    [Fact]
    public void ANonCallableGetterWinsOverTheAccessorDataConflict()
    {
        // step 12 throws before the step 15 conflict check, so the conflict never gets the chance to
        Run("attempt(function () { Object.defineProperty({}, 'x', trace({ value: 1, get: 1 })); });")
            .Should().Be("has enumerable, has configurable, has value, get value, has writable, has get, get get, TypeError");
    }

    [Fact]
    public void TheConflictIsStillRejectedAfterBothAreRead()
    {
        Run("attempt(function () { Object.defineProperty({}, 'x', trace({ value: 1, get: undefined, set: undefined })); });")
            .Should().Be("has enumerable, has configurable, has value, get value, has writable, has get, get get, has set, get set, TypeError");
    }

    [Theory]
    [InlineData("Object.defineProperty({}, 'x', d)")]
    [InlineData("Object.defineProperties({}, { x: d })")]
    [InlineData("Object.create({}, { x: d })")]
    [InlineData("Reflect.defineProperty({}, 'x', d)")]
    public void EveryEntryPointReadsTheDescriptorInTheSpecOrder(string call)
    {
        Run($$"""
            var d = trace({ get: 1, set: undefined });
            attempt(function () { {{call}}; });
            """).Should().EndWith("has get, get get, TypeError");
    }

    [Fact]
    public void AProxyGetOwnPropertyDescriptorTrapResultIsReadInTheSameOrder()
    {
        // a getOwnPropertyDescriptor trap result goes through ToPropertyDescriptor too
        Run("""
            var p = new Proxy({}, { getOwnPropertyDescriptor() { return trace({ get: 1, set: undefined }); } });
            attempt(function () { Object.getOwnPropertyDescriptor(p, 'x'); });
            """).Should().EndWith("has get, get get, TypeError");
    }

    [Fact]
    public void AValidAccessorDescriptorIsStillReadInFull()
    {
        Run("""
            var o = {};
            Object.defineProperty(o, 'x', trace({ get() { return 7; }, set(v) {}, enumerable: true }));
            log.push(String(o.x));
            """).Should().Be("has enumerable, get enumerable, has configurable, has value, has writable, has get, get get, has set, get set, 7");
    }
}
