using Jint.Native;
using Jint.Runtime.Interop;

namespace Jint.Tests.PublicInterface;

/// <summary>
/// A projected CLR object must not hand script a <see cref="Type"/> or a <see cref="TypeReference"/> the host never
/// exported. Each test pins one of the two steps that, chained, let a default engine exposing only an empty
/// <c>Dictionary&lt;string, object&gt;</c> reach <c>System.Type</c>; each fails with only its own fix removed.
/// </summary>
public class ProjectedObjectTypeLeakTests
{
    [Fact]
    public void AProjectedInstanceDoesNotResolveTheNestedTypesOfItsClass()
    {
        var engine = new Engine();
        engine.SetValue("ctx", new Dictionary<string, object>());
        engine.SetValue("list", new List<string>());
        engine.SetValue("holder", new HostWithNestedType());

        engine.Evaluate("typeof ctx.Enumerator").AsString().Should().Be("undefined");
        engine.Evaluate("typeof list.Enumerator").AsString().Should().Be("undefined");
        engine.Evaluate("typeof holder.Nested").AsString().Should().Be("undefined");
    }

    [Fact]
    public void AnExportedTypeReferenceStillResolvesItsNestedTypes()
    {
        var engine = new Engine();
        engine.SetValue("Host", TypeReference.CreateTypeReference(engine, typeof(HostWithNestedType)));

        engine.Evaluate("Host.Nested").Should().BeOfType<TypeReference>();
        engine.Evaluate("new Host.Nested().Value").AsNumber().Should().Be(7);
    }

    [Fact]
    public void ATypeReferenceInsideAnArrayOrObjectCrossesAsAFunctionNotAsItsType()
    {
        var engine = new Engine();
        var sink = new ObjectSink();
        engine.SetValue("sink", sink);
        engine.SetValue("Host", TypeReference.CreateTypeReference(engine, typeof(HostWithNestedType)));

        engine.Execute("sink.Put(Host)");
        sink.Value.Should().BeOfType<Func<JsValue, JsValue[], JsValue>>();

        engine.Execute("sink.Put([Host])");
        var array = sink.Value.Should().BeOfType<object[]>().Subject;
        array[0].Should().BeOfType<Func<JsValue, JsValue[], JsValue>>();

        engine.Execute("sink.Put({ t: Host })");
        var record = sink.Value.Should().BeAssignableTo<IDictionary<string, object>>().Subject;
        record["t"].Should().BeOfType<Func<JsValue, JsValue[], JsValue>>();

        // Read back, the element is the function it went in as, never a wrapped System.Type.
        engine.Execute("sink.Put([Host])");
        engine.Evaluate("typeof sink.Value[0]").AsString().Should().Be("function");
        engine.Evaluate("typeof sink.Value[0].InvokeMember").AsString().Should().Be("undefined");
    }

    [Fact]
    public void AnEmptyDictionaryIsNoWayToReachSystemType()
    {
        foreach (var options in new[] { new Options(), new Options { Interop = { AllowGetType = false, AllowSystemReflection = false } } })
        {
            var engine = new Engine(options);
            engine.SetValue("ctx", new Dictionary<string, object>());

            var result = engine.Evaluate("""
                var reached = 'nothing';
                try {
                    ctx.Add('k', [ctx.Enumerator]);
                    var element = ctx.k[0];
                    if (element && typeof element.InvokeMember !== 'undefined') reached = 'System.Type';
                } catch (e) {
                }
                reached
                """);

            result.AsString().Should().Be("nothing");
        }
    }

    public sealed class HostWithNestedType
    {
        public sealed class Nested
        {
            public int Value => 7;
        }
    }

    public sealed class ObjectSink
    {
        public object Value { get; private set; }

        public void Put(object value) => Value = value;
    }
}
