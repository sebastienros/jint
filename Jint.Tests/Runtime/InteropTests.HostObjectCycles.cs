using Jint.Native;
using Jint.Native.Object;
using Jint.Runtime;
using Jint.Runtime.Descriptors;

namespace Jint.Tests.Runtime;

// A cycle is an object inside itself. The Equals of a host class says something else, so it does not decide.
public partial class InteropTests
{
    [Fact]
    public void AHostObjectInsideAnEqualOneIsSerialized()
    {
        using var engine = new Engine();
        engine.SetValue("entity", new CycleEntity { Id = 1, Child = new CycleEntity { Id = 1 } });
        engine.SetValue("list", new CycleList { "a", new CycleList { "b", "c" } });

        engine.Evaluate("JSON.stringify(entity)").AsString().Should().Be("""{"Id":1,"Child":{"Id":1,"Child":null}}""");
        engine.Evaluate("JSON.stringify([entity, entity])").AsString()
            .Should().Be("""[{"Id":1,"Child":{"Id":1,"Child":null}},{"Id":1,"Child":{"Id":1,"Child":null}}]""");
        engine.Evaluate("JSON.stringify(list)").AsString().Should().Be("""["a",["b","c"]]""");
    }

    [Fact]
    public void AHostListInsideAnEqualOneIsJoined()
    {
        using var engine = new Engine();
        var inner = new CycleList { "b", "c" };
        engine.SetValue("inner", inner);
        engine.SetValue("outer", new CycleList { "a", inner });
        // The toString of a host list is that of its class, so join gets to the inner list through an object of the script.
        engine.SetValue("joining", new CycleList { "a", engine.Evaluate("({ toString: () => Array.prototype.join.call(inner) })") });

        engine.Evaluate("Array.prototype.toLocaleString.call(outer)").AsString().Should().Be("a,b,c");
        engine.Evaluate("Array.prototype.join.call(joining, '-')").AsString().Should().Be("a-b,c");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ACycleOfHostObjectsIsFoundWhicheverWrapperHoldsThem(bool trackIdentity)
    {
        using var engine = new Engine(options => options.Interop.TrackObjectWrapperIdentity = trackIdentity);
        var self = new CycleEntity { Id = 1 };
        self.Child = self;
        var first = new CycleEntity { Id = 0 };
        var last = first;
        for (var i = 1; i < 40; i++)
        {
            last = last.Child = new CycleEntity { Id = i };
        }
        last.Child = first;
        var list = new CycleList { "a" };
        list.Add(list);
        engine.SetValue("self", self);
        engine.SetValue("first", first);
        engine.SetValue("list", list);

        foreach (var name in new[] { "self", "first", "list" })
        {
            Invoking(() => engine.Evaluate($"JSON.stringify({name})")).Should().ThrowExactly<JavaScriptException>()
                .WithMessage("Cyclic reference detected.");
        }

        engine.Evaluate("Array.prototype.toLocaleString.call(list)").AsString().Should().Be("a,");
    }

    // Each read of a value type gives another copy, so only its value tells that it is inside itself.
    [Fact]
    public void ACycleThroughAValueTypeIsFoundByItsValue()
    {
        using var engine = new Engine();
        var children = new List<CycleNode>();
        var node = new CycleNode { Name = "n", Children = children };
        children.Add(node);
        engine.SetValue("node", node);
        engine.SetValue("vector", new CycleVector { X = 2 });

        foreach (var name in new[] { "node", "vector" })
        {
            Invoking(() => engine.Evaluate($"JSON.stringify({name})")).Should().ThrowExactly<JavaScriptException>()
                .WithMessage("Cyclic reference detected.");
        }
    }

    [Fact]
    public void ToObjectGivesEqualHostObjectsAndACycleOfThemAsTheyAre()
    {
        using var engine = new Engine();
        var outer = new CycleEntity { Id = 1, Child = new CycleEntity { Id = 1 } };
        var self = new CycleEntity { Id = 1 };
        self.Child = self;
        engine.SetValue("outer", outer);
        engine.SetValue("self", self);

        var result = (object[]) engine.Evaluate("[outer, [outer.Child, [self]]]").ToObject();

        result[0].Should().BeSameAs(outer);
        var nested = (object[]) result[1];
        nested[0].Should().BeSameAs(outer.Child);
        ((object[]) nested[1])[0].Should().BeSameAs(self);
    }

    // A host class of objects that overrides Equals says when two of them are one object, as === asks it too. Here each
    // one makes another one for its property, so without that answer there would be no end.
    [Fact]
    public void AHostObjectClassStillDecidesWhichOfItsObjectsAreTheSame()
    {
        using var engine = new Engine();
        engine.SetValue("host", new CycleHostObject(engine, 1));

        engine.Evaluate("host === host.self").AsBoolean().Should().BeTrue();
        Invoking(() => engine.Evaluate("JSON.stringify(host)")).Should().ThrowExactly<JavaScriptException>()
            .WithMessage("Cyclic reference detected.");
        Invoking(() => engine.Evaluate("host").ToObject()).Should().ThrowExactly<JavaScriptException>()
            .WithMessage("Cyclic reference detected.");
    }

    public sealed class CycleEntity
    {
        public int Id { get; set; }

        public CycleEntity Child { get; set; }

        public override bool Equals(object obj) => obj is CycleEntity other && other.Id == Id;

        public override int GetHashCode() => Id;
    }

    public sealed class CycleList : List<object>
    {
        public override bool Equals(object obj) => obj is CycleList;

        public override int GetHashCode() => 1;
    }

    public struct CycleNode
    {
        public string Name { get; set; }

        public List<CycleNode> Children { get; set; }
    }

    public struct CycleVector
    {
        public double X { get; set; }

        public CycleVector Normalized => new() { X = 1 };
    }

    public sealed class CycleHostObject : ObjectInstance
    {
        private readonly int _id;
        private CycleHostObject _self;

        public CycleHostObject(Engine engine, int id) : base(engine)
        {
            _id = id;
        }

        public override List<JsValue> GetOwnPropertyKeys(Types types = Types.String | Types.Symbol) => [new JsString("self")];

        // ToObject reads the properties through this one on 4.x.
        public override IEnumerable<KeyValuePair<JsValue, PropertyDescriptor>> GetOwnProperties()
        {
            var self = new JsString("self");
            yield return new KeyValuePair<JsValue, PropertyDescriptor>(self, GetOwnProperty(self));
        }

        public override PropertyDescriptor GetOwnProperty(JsValue property)
            => property == "self"
                ? new PropertyDescriptor(_self ??= new CycleHostObject(Engine, _id), writable: true, enumerable: true, configurable: true)
                : PropertyDescriptor.Undefined;

        public override bool Equals(object obj) => obj is CycleHostObject other && other._id == _id;

        public override bool Equals(JsValue other) => other is CycleHostObject host && host._id == _id;

        public override int GetHashCode() => _id;
    }
}
