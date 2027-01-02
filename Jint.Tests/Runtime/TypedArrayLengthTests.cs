using Jint.Native;
using Jint.Runtime;
using Jint.Runtime.Interop;

namespace Jint.Tests.Runtime;

/// <summary>
/// A read of <c>length</c> of a typed array calls no getter while that getter is the original one. Every script here
/// reads it as the bound of a loop, as an ordinary member and by a computed key, and all three have to agree.
/// </summary>
public class TypedArrayLengthTests
{
    private const string Read = """
        function read(a) {
            var n = 0;
            for (var i = 0; i < a.length && i < 50; i++) { n++; }
            var key = 'length';
            return n + ',' + a.length + ',' + a[key];
        }

        """;

    [TestCase("Int8Array")]
    [TestCase("Uint8Array")]
    [TestCase("Uint8ClampedArray")]
    [TestCase("Int16Array")]
    [TestCase("Uint16Array")]
    [TestCase("Int32Array")]
    [TestCase("Uint32Array")]
    [TestCase("Float32Array")]
    [TestCase("Float64Array")]
    [TestCase("BigInt64Array")]
    [TestCase("BigUint64Array")]
    public void EveryKindAnswersWithoutTheGetter(string kind)
    {
        var engine = new Engine();
        engine.Evaluate(Read + $"read(new {kind}(7))").AsString().Should().Be("7,7,7");

        var array = (JsTypedArray) engine.Evaluate($"new {kind}(7)");
        array.TryReadLength(out var length).Should().BeTrue();
        length.Should().Be(7);
    }

    // Each change is made after a first read, which has remembered the original getter.
    [TestCase("Object.defineProperty(a, 'length', { value: 2 })", "2,2,2")]
    [TestCase("Object.defineProperty(a, 'length', { get() { return 3; } })", "3,3,3")]
    [TestCase("Object.defineProperty(Float64Array.prototype, 'length', { value: 4 })", "4,4,4")]
    [TestCase("Object.defineProperty(TypedArray.prototype, 'length', { get() { return 5; } })", "5,5,5")]
    [TestCase("Object.defineProperty(TypedArray.prototype, 'length', { value: 6 })", "6,6,6")]
    [TestCase("delete TypedArray.prototype.length", "0,undefined,undefined")]
    [TestCase("delete TypedArray.prototype.length; Object.prototype.length = 1", "1,1,1")]
    [TestCase("Object.setPrototypeOf(a, { length: 2 })", "2,2,2")]
    [TestCase("Object.setPrototypeOf(a, null)", "0,undefined,undefined")]
    [TestCase("Object.setPrototypeOf(Float64Array.prototype, { length: 3 })", "3,3,3")]
    [TestCase("Object.setPrototypeOf(Float64Array.prototype, new Proxy(TypedArray.prototype, { get: (t, k) => k === 'length' ? 4 : t[k] }))", "4,4,4")]
    public void AnotherLengthIsSeen(string change, string expected)
    {
        var engine = new Engine();
        engine.Execute(Read + """
            var TypedArray = Object.getPrototypeOf(Float64Array);
            var a = new Float64Array(8);
            """);
        engine.Evaluate("read(a)").AsString().Should().Be("8,8,8");

        engine.Execute(change);

        engine.Evaluate("read(a)").AsString().Should().Be(expected);
        ((JsTypedArray) engine.GetValue("a")).TryReadLength(out _).Should().BeFalse();
    }

    [Test]
    public void AChangeBeforeTheFirstReadIsSeen()
    {
        new Engine().Evaluate(Read + """
            Object.defineProperty(Object.getPrototypeOf(Float64Array.prototype), 'length', { get() { return 2; } });
            read(new Float64Array(8));
            """).AsString().Should().Be("2,2,2");
    }

    [Test]
    public void OtherPropertiesKeepTheDirectRead()
    {
        var engine = new Engine();
        engine.Evaluate(Read + """
            var a = new Uint8Array(8);
            read(a);
            a.name = 'x';
            Uint8Array.prototype.first = function () { return this[0]; };
            Object.getPrototypeOf(Uint8Array.prototype).last = function () { return this[this.length - 1]; };
            read(a);
            """).AsString().Should().Be("8,8,8");

        ((JsTypedArray) engine.GetValue("a")).TryReadLength(out _).Should().BeTrue();
    }

    [Test]
    public void TheOriginalGetterPutBackIsRecognized()
    {
        var engine = new Engine();
        engine.Evaluate(Read + """
            var holder = Object.getPrototypeOf(Float64Array.prototype);
            var original = Object.getOwnPropertyDescriptor(holder, 'length');
            var a = new Float64Array(8);
            Object.defineProperty(holder, 'length', { get() { return 2; } });
            var changed = read(a);
            Object.defineProperty(holder, 'length', original);
            changed + ' ' + read(a);
            """).AsString().Should().Be("2,2,2 8,8,8");

        ((JsTypedArray) engine.GetValue("a")).TryReadLength(out _).Should().BeTrue();
    }

    [Test]
    public void ASubclassAnswersByItsOwnPrototype()
    {
        new Engine().Evaluate(Read + """
            class Plain extends Float64Array { }
            class Halved extends Float64Array { get length() { return super.length / 2; } }
            read(new Plain(8)) + ' ' + read(new Halved(8));
            """).AsString().Should().Be("8,8,8 4,4,4");
    }

    [Test]
    public void ALengthThatFollowsItsBufferIsReadEachTime()
    {
        new Engine().Evaluate(Read + """
            var buffer = new ArrayBuffer(8, { maxByteLength: 32 });
            var tracking = new Int16Array(buffer);
            var fixed = new Int16Array(buffer, 4, 2);
            var results = [read(tracking), read(fixed)];
            buffer.resize(6);
            results.push(read(tracking), read(fixed));
            buffer.resize(32);
            results.push(read(tracking), read(fixed));
            buffer.transfer();
            results.push(read(tracking), read(fixed));
            results.join(' ');
            """).AsString().Should().Be("4,4,4 2,2,2 3,3,3 0,0,0 16,16,16 2,2,2 0,0,0 0,0,0");
    }

    [Test]
    public void ALoopSeesItsBufferShrink()
    {
        new Engine().Evaluate("""
            (function () {
                var buffer = new ArrayBuffer(8, { maxByteLength: 8 });
                var a = new Uint8Array(buffer), n = 0;
                for (var i = 0; i < a.length; i++) { n++; if (i === 1) buffer.resize(4); }
                return n;
            })()
            """).AsNumber().Should().Be(4);
    }

    [Test]
    public void AResolverStillSeesTheReads()
    {
        var resolver = new LengthResolver();
        var engine = new Engine(options => options.SetReferenceResolver(resolver));

        engine.Evaluate("""
            (function (a) {
                var n = 0;
                for (var i = 0; i < a.length; i++) { n++; }
                return n + ',' + a.length;
            })(new Float64Array(8))
            """).AsString().Should().Be("3,3");
    }

    private sealed class LengthResolver : IReferenceResolver
    {
        public bool TryUnresolvableReference(Engine engine, Reference reference, out JsValue value)
        {
            value = JsValue.Undefined;
            return false;
        }

        public bool TryPropertyReference(Engine engine, Reference reference, ref JsValue value)
        {
            if (value is JsTypedArray && reference.ReferencedName.ToString() == "length")
            {
                value = JsNumber.Create(3);
                return true;
            }

            return false;
        }

        public bool TryGetCallable(Engine engine, object callee, out JsValue value)
        {
            value = JsValue.Undefined;
            return false;
        }

        public bool CheckCoercible(JsValue value) => false;
    }
}
