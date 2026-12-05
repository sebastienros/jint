#nullable enable

namespace Jint.Tests.Runtime;

/// <summary>
/// SharedArrayBuffer.prototype.grow requires the [[ArrayBufferMaxByteLength]] slot, which only a growable buffer has,
/// before it converts the new length (https://tc39.es/ecma262/#sec-sharedarraybuffer.prototype.grow), the order
/// ArrayBuffer.prototype.resize already had (https://tc39.es/ecma262/#sec-arraybuffer.prototype.resize).
/// Expected values are Node's.
/// </summary>
public class SharedArrayBufferGrowOrderTests
{
    private const string Setup = "var log = []; var len = { valueOf() { log.push('ToIndex'); return 16; } };";

    [Test]
    public void AFixedLengthBufferThrowsBeforeTheLengthIsConverted()
    {
        var engine = new Engine();
        engine.Execute(Setup);
        engine.Execute("""
            try { new SharedArrayBuffer(8).grow(len); } catch (e) { log.push(e.name); }
            log.push("|");
            try { new ArrayBuffer(8).resize(len); } catch (e) { log.push(e.name); }
            """);

        engine.Evaluate("log.join(', ')").AsString().Should().Be("TypeError, |, TypeError");
    }

    [Test]
    public void AGrowableBufferConvertsTheLengthAndGrows()
    {
        var engine = new Engine();
        engine.Execute(Setup);
        engine.Execute("var sab = new SharedArrayBuffer(8, { maxByteLength: 32 }); sab.grow(len);");

        engine.Evaluate("log.join(', ') + ' ' + sab.byteLength").AsString().Should().Be("ToIndex 16");
    }

    [Test]
    public void ANonSharedReceiverStillThrowsBeforeTheLengthIsConverted()
    {
        var engine = new Engine();
        engine.Execute(Setup);
        engine.Execute("try { SharedArrayBuffer.prototype.grow.call(new ArrayBuffer(8, { maxByteLength: 16 }), len); } catch (e) { log.push(e.name); }");

        engine.Evaluate("log.join(', ')").AsString().Should().Be("TypeError");
    }

    [Test]
    public void AGrowableBufferStillRejectsAShrinkAndAnOverflowAfterConvertingTheLength()
    {
        var engine = new Engine();
        engine.Execute(Setup);
        engine.Execute("""
            var sab = new SharedArrayBuffer(8, { maxByteLength: 32 });
            try { sab.grow(4); } catch (e) { log.push("shrink " + e.name); }
            try { sab.grow(64); } catch (e) { log.push("over " + e.name); }
            """);

        engine.Evaluate("log.join(', ')").AsString().Should().Be("shrink RangeError, over RangeError");
    }
}
