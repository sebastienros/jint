using Jint.Native;
using Jint.Native.Object;
using Jint.Runtime.Interop;

namespace Jint.Tests.PublicInterface;

/// <summary>
/// A host function gets its arguments as an exact <see cref="JsValue"/> array, however the script writes them
/// (sebastienros/jint#5116).
/// </summary>
/// <remarks>
/// A call whose arguments are all literals passes the array that its call site keeps. An array of another
/// type breaks a host that takes a span of it, and ends a Native AOT process that enumerates it.
/// </remarks>
public class HostArgumentArrayTests
{
    [Theory]
    [InlineData("inspect()", 0)]
    [InlineData("inspect(1)", 1)]
    [InlineData("inspect(1, 'x', null, true)", 4)]
    [InlineData("inspect(1, 1 + 1)", 2)]
    [InlineData("inspect(...[1, 2, 3])", 3)]
    [InlineData("new Inspect().count", 0)]
    [InlineData("new Inspect(1, 2).count", 2)]
    [InlineData("new (class extends Inspect { constructor() { super(1, 2, 3); } })().count", 3)]
    public void TheArgumentsAreAlwaysAnArrayOfJsValue(string code, int count)
    {
        var engine = new Engine();
        engine.SetValue("inspect", new ClrFunction(engine, "inspect", static (_, arguments) => Count(arguments)));
        engine.SetValue("Inspect", new InspectConstructor(engine));

        engine.Evaluate(code).AsNumber().Should().Be(count);
    }

    private static JsNumber Count(JsValue[] arguments)
    {
        arguments.GetType().Should().Be(typeof(JsValue[]));
        return new JsNumber(arguments.AsSpan().Length);
    }

    private sealed class InspectConstructor : Constructor
    {
        public InspectConstructor(Engine engine) : base(engine, "Inspect")
        {
            Set("prototype", new JsObject(engine));
        }

        public override ObjectInstance Construct(JsValue[] arguments, JsValue newTarget)
        {
            var result = new JsObject(_engine);
            result.Set("count", Count(arguments));
            return result;
        }
    }
}
