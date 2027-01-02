#nullable enable

using Jint.Native;
using Jint.Runtime;

namespace Jint.Tests.Runtime;

/// <summary>
/// <c>t[i]</c>, <c>t[i] = v</c>, <c>t[i] op= v</c> and <c>t[i]++</c> on a typed array may take a lane that skips the
/// Reference and the boxes. These pin what must not depend on the lane
/// (https://tc39.es/ecma262/#sec-typedarraygetelement, https://tc39.es/ecma262/#sec-typedarraysetelement).
/// Each body runs three times, so that every site is also met after it has seen a typed array.
/// </summary>
public class TypedArrayElementAccessTests
{
    private static string Run(string body, bool strict = false)
    {
        using var engine = new Engine(options => options.Strict = strict);
        engine.Execute("function run() {" + body + "}");
        var first = engine.Evaluate("String(run())").AsString();
        engine.Evaluate("String(run())").AsString().Should().Be(first);
        engine.Evaluate("String(run())").AsString().Should().Be(first);
        return first;
    }

    [TestCase("Int8Array", "-56,-1,0,3,0")]
    [TestCase("Uint8Array", "200,255,0,3,0")]
    [TestCase("Uint8ClampedArray", "200,0,0,4,255")]
    [TestCase("Int16Array", "200,-1,0,3,0")]
    [TestCase("Uint16Array", "200,65535,0,3,0")]
    [TestCase("Int32Array", "200,-1,0,3,0")]
    [TestCase("Uint32Array", "200,4294967295,0,3,0")]
    [TestCase("Float32Array", "200,-1,NaN,3.5,Infinity")]
    [TestCase("Float64Array", "200,-1,NaN,3.5,Infinity")]
    public void AStoreConvertsToTheElementType(string type, string expected)
    {
        Run($$"""
            var t = new {{type}}(5), v = [200, -1, NaN, 3.5, Infinity], r = [];
            for (var i = 0; i < 5; i++) t[i] = v[i];
            for (var i = 0; i < 5; i++) r.push(t[i]);
            return r;
            """).Should().Be(expected);
    }

    [Test]
    public void AnAssignmentAndAnUpdateHaveTheValueBeforeTheConversion()
    {
        Run("""
            var t = new Uint8Array([255, 255, 255, 250]), i = 0, r = [];
            r.push(t[i] = 257, t[i]);
            i = 1; r.push(t[i]++, t[i]);
            i = 2; r.push(++t[i], t[i]);
            i = 3; r.push(t[i] += 10, t[i]);
            return r;
            """).Should().Be("257,1,255,0,256,0,260,4");
    }

    [TestCase("+=", "9.5")]
    [TestCase("-=", "5.5")]
    [TestCase("*=", "15")]
    [TestCase("/=", "3.75")]
    [TestCase("%=", "1.5")]
    [TestCase("**=", "56.25")]
    [TestCase("&=", "2")]
    [TestCase("|=", "7")]
    [TestCase("^=", "5")]
    [TestCase("<<=", "28")]
    [TestCase(">>=", "1")]
    [TestCase(">>>=", "1")]
    public void EveryCompoundOperator(string op, string expected)
    {
        Run($"var t = new Float64Array([7.5]), i = 0, two = 2; var v = t[i] {op} two; return v === t[0] ? v : 'differs';").Should().Be(expected);
        Run($"var t = new Float64Array([7.5]), i = 0, one = 1; t[i] {op} one + 1; return t[0];").Should().Be(expected);
    }

    [TestCase("t[i]", "undefined")]
    [TestCase("t[i] = 1", "1")]
    [TestCase("t[i] += 1", "NaN")]
    [TestCase("t[i]++", "NaN")]
    public void AKeyThatIsNoValidIndexReadsUndefinedAndWritesNothing(string expression, string expected)
    {
        // a property of the prototype must not be seen, nor its setter called; a push to r would call that of the key 2
        Run($$"""
            var r = [], hit = 0;
            for (var i of [-1, 2, 1.5, NaN, Infinity, 4294967296, 4294967295, 2147483648, '-0', '1.5']) {
                Object.defineProperty(Object.prototype, i, { configurable: true, get() { hit++; return 7; }, set(v) { hit++; } });
                try { var t = new Int32Array(2), v = String({{expression}}), all = t.join(''); } finally { delete Object.prototype[i]; }
                r.push(v, all);
            }
            return [...new Set(r)].join() + ';' + hit;
            """).Should().Be($"{expected},00;0");
    }

    [Test]
    public void NegativeZeroAndStringKeysNameTheElement()
    {
        Run("""
            var t = new Int32Array([5, 6]), r = [];
            for (var i of [-0, '1']) { r.push(t[i]); t[i] = t[i] + 1; t[i] += 1; t[i]++; r.push(t[i]); }
            return r;
            """).Should().Be("5,8,6,9");
    }

    [Test]
    public void OtherKeysReachThePrototype()
    {
        Run("var t = new Int32Array(3), r = []; for (var k of ['length', 0, 'BYTES_PER_ELEMENT', '01']) r.push(t[k]); return r;")
            .Should().Be("3,0,4,");
    }

    [Test]
    public void BigIntArraysKeepTheirConversions()
    {
        Run("""
            var t = new BigInt64Array(2), u = new BigUint64Array(1), i = 0, r = [];
            t[i] = 5n; t[i] += 2n; t[i]++; r.push(typeof t[i], t[i]);
            u[i] = -1n; r.push(u[i]);
            for (var f of [() => { t[i] = 1; }, () => { t[i] += 1; }]) { try { f(); r.push('none'); } catch (e) { r.push(e.name); } }
            return r;
            """).Should().Be("bigint,8,18446744073709551615,TypeError,TypeError");
    }

    [Test]
    public void TheValueIsConvertedBeforeTheIndexIsChecked()
    {
        // detached, shrunk out of the view, or out of range from the start: converted once, and nothing is written
        Run("""
            var r = [], n = 0;
            function store(t, i, change) { t[i] = { valueOf() { n++; change(); return 9; } }; r.push(t[i]); }
            var a = new Uint8Array(2); store(a, 1, () => a.buffer.transfer());
            var b = new ArrayBuffer(4, { maxByteLength: 8 }); store(new Uint8Array(b), 3, () => b.resize(2));
            store(new Uint8Array(2), 5, () => {});
            store(new Uint8Array(2), 1, () => {});
            return r.join() + ';' + n;
            """).Should().Be(",,,9;4");
    }

    [Test]
    public void TheRightHandSideCanTakeTheElementAway()
    {
        Run("""
            var r = [], i = 1;
            var a = new Float64Array([1, 2]);
            r.push(a[i] += (a.buffer.transfer(), 5), a[i]);
            var b = new ArrayBuffer(4, { maxByteLength: 8 }), c = new Uint8Array(b);
            c[i] = 3;
            r.push(c[i] += (b.resize(1), b.resize(4), 5), c[i]);
            r.push(c[i] = (b.resize(1), 5), c[i]);
            return r;
            """).Should().Be("7,,8,8,5,");
    }

    [Test]
    public void ViewsOfAResizableBufferFollowIt()
    {
        Run("""
            var b = new ArrayBuffer(4, { maxByteLength: 8 });
            var tracking = new Uint8Array(b, 1), fixed = new Uint8Array(b, 1, 3), r = [];
            function look() { var i = 2; r.push(tracking[i], fixed[i]); i = 4; r.push(tracking[i]); }
            var i = 2; tracking[i] = 7;
            look(); b.resize(3); look(); b.resize(8); look();
            return r;
            """).Should().Be("7,7,,,,,0,0,0");
    }

    [Test]
    public void AViewStartsAtItsOffset()
    {
        Run("""
            var b = new ArrayBuffer(16), t = new Int32Array(b, 4, 2), i = 1;
            t[i] = 5; t[i] += 1; t[i]++;
            return new Int32Array(b).join() + ';' + t[i] + ';' + t[2];
            """).Should().Be("0,0,7,0;7;undefined");
    }

    [Test]
    public void SharedBuffers()
    {
        Run("""
            var b = new SharedArrayBuffer(2, { maxByteLength: 4 }), t = new Uint8Array(b), f = new Uint8Array(new SharedArrayBuffer(2)), r = [];
            for (var i of [1, 3]) { t[i] = 5; f[i] = 5; t[i]++; r.push(t[i], f[i]); }
            b.grow(4); i = 3; r.push(t[i]); t[i] = 6; r.push(t[i]);
            return r;
            """).Should().Be("6,5,,,0,6");
    }

    [TestCase("t[i] = 5")]
    [TestCase("t[i] += 5")]
    [TestCase("t[i]++")]
    public void AnImmutableBufferIsNotWritten(string write)
    {
        var body = $$"""
            var t = new Uint8Array(new Uint8Array([1, 2]).buffer.transferToImmutable()), i = 1, r = 'none';
            try { {{write}}; } catch (e) { r = e.name; }
            return r + t[i];
            """;

        Run(body).Should().Be("none2");
        Run(body, strict: true).Should().Be("TypeError2");
    }

    [Test]
    public void AStoreThroughSuperGoesToTheReceiver()
    {
        // https://tc39.es/ecma262/#sec-ordinarysetwithowndescriptor: the base only answers what the property is
        Run("""
            var r = [];
            for (var proto of [[1, 2], new Int32Array([1, 2])]) {
                var o = { __proto__: proto, store(i) { super[i] = 9; super[i + 1]++; } };
                o.store(0);
                r.push(proto.join('/'), o[0], o[1], Object.keys(o).join('/'));
            }
            return r;
            """).Should().Be("1/2,9,3,0/1/store,1/2,9,3,0/1/store");
    }

    [Test]
    public void ASubclassIsATypedArray()
    {
        Run("class T extends Float32Array { sum() { var s = 0; for (var i = 0; i < this.length; i++) s += this[i]; return s; } } var t = new T(3); for (var i = 0; i < 3; i++) t[i] = i + 0.5; return t.sum();")
            .Should().Be("4.5");
    }

    [Test]
    public void OneSiteMeetsEveryKindOfBase()
    {
        Run("""
            function add(o, i) { var s = 0; s += o[i]; return s; }
            var r = [];
            for (var o of [new Float64Array([0, 1.5]), [0, 2], new Float64Array([0, 2.5]), 'ab', { 1: 4 }, new Uint8Array(2), [0, 'x']]) r.push(add(o, 1));
            try { add(new Uint8Array(2), 0); add(null, 1); } catch (e) { r.push(e.name); }
            return r;
            """).Should().Be("1.5,2,2.5,0b,4,0,0x,TypeError");
    }

    [Test]
    public void BaseKeyAndValueAreEvaluatedOnceInOrder()
    {
        Run("""
            var log = '', t = new Int32Array(2);
            function f(name, v) { log += name; return v; }
            var s = 0; s += f('a', t)[f('b', 1)];
            f('c', t)[f('d', 1)] = f('e', 2);
            f('f', t)[f('g', 1)] += f('h', 2);
            f('i', t)[f('j', 1)]++;
            return log + t[1];
            """).Should().Be("abcdefghij5");
    }

    [Test]
    public void AFrameThatSuspends()
    {
        Run("""
            var t = new Float64Array(3);
            function* g() { for (var i = 0; i < 3; i++) { t[i] = yield i; t[i] += yield; t[yield i]++; } return t.join(); }
            var it = g(), x = it.next(), n = 0;
            while (!x.done) x = it.next(n++ % 3);
            return x.value;
            """).Should().Be("1,1,2");
    }

    [Test]
    public void ANotANumberIsAlwaysTheSameNumber()
    {
        // the payload of one array's NaN does not come out of another array; the specification leaves the bytes to the engine
        // (https://tc39.es/ecma262/#sec-numerictorawbytes)
        Run("""
            var a = new Uint32Array([1, 0x7FF80000]), b = new Float64Array(1), i = 0;
            b[i] = new Float64Array(a.buffer)[i];
            var c = new Float64Array(1); c[i] = NaN;
            return new Uint32Array(b.buffer).join() === new Uint32Array(c.buffer).join();
            """).Should().Be("true");
    }

    [Test]
    public void AConversionOfAWholeArrayKeepsThePayloadOfANotANumber()
    {
        Run("""
            var wide = new Float64Array(new Uint32Array([0, 0x7FFC0000]).buffer);
            return new Uint32Array(new Float32Array(wide).buffer)[0].toString(16);
            """).Should().Be("7fe00000");
    }

    [Test]
    public void AnElementAndADataViewWriteTheSameBytes()
    {
        Run("""
            var r = [];
            for (var type of ['Float32', 'Float64', 'Int8', 'Uint8', 'Int16', 'Uint16', 'Int32', 'Uint32']) {
                for (var v of [NaN, -0, 0.1, 1e300, -1e-50, 16777217, 2147483648.5, -4294967297]) {
                    var t = new globalThis[type + 'Array'](1), d = new DataView(new ArrayBuffer(t.byteLength)), i = 0;
                    t[i] = v; d['set' + type](0, v, true);
                    if (new Uint8Array(t.buffer).join() !== new Uint8Array(d.buffer).join()) r.push(type + v);
                }
            }
            return r.length + r.join();
            """).Should().Be("0");
    }

    [TestCase("t[i] += s;", "s")]
    [TestCase("t[i] += s * 1;", "s * 1")]
    [TestCase("t[i] = s;", "i]")]
    [TestCase("t[i] = s * 1;", "s * 1")]
    [TestCase("t[i] = s * s + s * s;", "s * s")]
    [TestCase("var x = 1 + t[s * 1];", "s * 1")]
    public void AnErrorIsReportedWhereItWas(string statement, string node)
    {
        using var engine = new Engine();
        engine.Execute("function run(s) { var t = new Float64Array(1), i = 0;\n" + statement + " }");
        engine.Execute("for (var n = 0; n < 3; n++) run(0);");

        var error = Invoking(() => engine.Execute("run(Symbol())")).Should().ThrowExactly<JavaScriptException>().Which;

        // The position of the innermost frame; the Location of a conversion that fails is that of its statement.
        error.JavaScriptStackTrace.Should().StartWith($"    at run (<anonymous>:2:{statement.IndexOf(node, StringComparison.Ordinal) + 1})");
    }

    [Test]
    public void ReadingAndStoringFloatsMakesNoObjectPerElement()
    {
        using var engine = new Engine();
        engine.Execute("""
            var t = new Float64Array(8), u = new Float32Array(8);
            for (var i = 0; i < 8; i++) { t[i] = i + 0.5; u[i] = i + 0.25; }
            function sum(n) { var s = 0; for (var k = 0; k < n; k++) for (var i = 0; i < 8; i++) s += t[i] * u[i]; return s; }
            """);
        var sum = engine.GetValue("sum");
        engine.Call(sum, JsNumber.Create(100));

        var before = GC.GetAllocatedBytesForCurrentThread();
        engine.Call(sum, JsNumber.Create(1000));

        // 8,000 products; one box each would be over 180,000 bytes
        (GC.GetAllocatedBytesForCurrentThread() - before).Should().BeLessThan(20_000);
    }

    [TestCase("t[i & 7] = i + 100000.5;")]
    [TestCase("t[i & 7] = i * 0.5 + i * 2;")]
    [TestCase("x = i + 0.5; t[i & 7] = x;")]
    [TestCase("t[0] = i / 3;")]
    public void AStoreWhoseResultIsNotReadMakesNoObject(string statement)
    {
        using var engine = new Engine();
        engine.Execute("var t = new Float64Array(8); function fill(n) { var x = 0; for (var i = 0; i < n; i++) { " + statement + " } }");
        var fill = engine.GetValue("fill");
        engine.Call(fill, JsNumber.Create(100));

        var before = GC.GetAllocatedBytesForCurrentThread();
        engine.Call(fill, JsNumber.Create(8000));

        // one box for each of the 8,000 values would be over 180,000 bytes
        (GC.GetAllocatedBytesForCurrentThread() - before).Should().BeLessThan(20_000);
    }
}
