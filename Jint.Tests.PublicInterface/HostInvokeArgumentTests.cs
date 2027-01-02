#nullable enable

using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Jint.Native;
using Jint.Runtime.Interop;

namespace Jint.Tests.PublicInterface;

/// <summary>
/// What <see cref="Engine.Invoke(JsValue, object, object[])"/> does with the CLR values it is given: each becomes what
/// <see cref="JsValue.FromObject"/> makes of it, and a registered <see cref="ObjectConverter"/> is asked first, also for the
/// types that the engine converts without a lookup.
/// </summary>
public class HostInvokeArgumentTests
{
    private enum Level
    {
        High = 3
    }

    private static readonly object?[] _values =
    [
        null, true, false, 0, -1, int.MaxValue, 1.5, -0d, double.NaN, double.PositiveInfinity, 3e9, "", "a", "text", 'c', 7L, 2.5f, 1.25m,
        (byte) 4, (short) -5, uint.MaxValue, Level.High, JsValue.Undefined
    ];

    [Test]
    public void AnArgumentAndThisBecomeWhatFromObjectMakes()
    {
        var engine = new Engine(o => o.Strict = true);
        var describe = engine.Evaluate("(function (a) { return [typeof a, Object.is(a, -0) ? '-0' : String(a), typeof this, Object.is(this, -0) ? '-0' : String(this)].join('|'); })");

        foreach (var value in _values)
        {
            var converted = JsValue.FromObject(engine, value);

            engine.Invoke(describe, value, [value]).AsString().Should().Be(engine.Call(describe, converted, [converted]).AsString());
        }

        engine.Invoke(describe, 15, [1.5]).AsString().Should().Be("number|1.5|number|15");
        engine.Invoke(describe, true, ["FI"]).AsString().Should().Be("string|FI|boolean|true");
    }

    [Test]
    public void AConverterIsAskedFirstForEveryType()
    {
        var seen = new List<string>();
        var engine = new Engine(o => o.Interop.ObjectConverters.Add(new Tagging(seen)));
        var join = engine.Evaluate("(function () { return [this].concat([].slice.call(arguments)).join(); })");

        engine.Invoke(join, "self", [1, 1.5, "a", true, null, JsNumber.Create(4)]).AsString()
            .Should().Be("<self>,<1>,<1.5>,<a>,<True>,,4");

        // The arguments are converted from left to right, and the this value after them.
        seen.Should().Equal("1", "1.5", "a", "True", "self");
    }

    [Test]
    public void AConverterThatDeclinesChangesNothing()
    {
        var engine = new Engine(o => o.Interop.ObjectConverters.Add(new Declining()));
        var types = engine.Evaluate("(function () { return [].map.call(arguments, a => typeof a + a).join(); })");

        engine.Invoke(types, 1, 1.5, "a", true).AsString().Should().Be("number1,number1.5,stringa,booleantrue");
    }

    private sealed class Tagging(List<string> seen) : ObjectConverter
    {
        public override bool TryConvert(Engine engine, object value, [NotNullWhen(true)] out JsValue? result)
        {
            var text = Convert.ToString(value, CultureInfo.InvariantCulture)!;
            seen.Add(text);
            result = "<" + text + ">";
            return true;
        }
    }

    private sealed class Declining : ObjectConverter
    {
        public override bool TryConvert(Engine engine, object value, [NotNullWhen(true)] out JsValue? result)
        {
            result = null;
            return false;
        }
    }
}
