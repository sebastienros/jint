#nullable enable

namespace Jint.Tests.Runtime;

/// <summary>
/// Script chooses how many elements a typed array is made from, so each loop that fills one checks the constraints every
/// <see cref="Engine.ConstraintCheckInterval"/> elements. Without that, a time limit or a cancellation is noticed only
/// when the built-in has ended.
/// </summary>
public class TypedArrayConstraintCheckTests
{
    private const int Checks = 3;

    // https://tc39.es/ecma262/#sec-initializetypedarrayfromtypedarray
    [TestCase("new Int8Array(new Uint8Array(LENGTH))", Checks)]
    [TestCase("new Float64Array(new Int16Array(LENGTH))", Checks)]
    [TestCase("new BigInt64Array(new BigUint64Array(LENGTH))", Checks)]
    // https://tc39.es/ecma262/#sec-settypedarrayfromtypedarray
    [TestCase("new Int8Array(LENGTH).set(new Uint8Array(LENGTH))", Checks)]
    // https://tc39.es/ecma262/#sec-initializetypedarrayfromarraylike
    [TestCase("new Int8Array({ length: LENGTH })", Checks)]
    // https://tc39.es/ecma262/#sec-initializetypedarrayfromlist: the steps of the iterator are checked as well, and
    // their count does not start at zero
    [TestCase("new Int8Array(new Set(Array(LENGTH).keys()).values())", 3 * Checks - 2)]
    // https://tc39.es/ecma262/#sec-%typedarray%.from
    [TestCase("Int8Array.from({ length: LENGTH })", Checks)]
    public void ALongSourceIsChecked(string expression, int expected)
    {
        var constraint = new CountingConstraint();
        var engine = new Engine(options => options.AddConstraint(constraint));

        engine.Evaluate(expression.Replace("LENGTH", "3"));
        var baseline = constraint.Count;

        constraint.Count = 0;
        engine.Evaluate(expression.Replace("LENGTH", (Checks * Engine.ConstraintCheckInterval + 1).ToString()));

        (constraint.Count - baseline).Should().BeGreaterThanOrEqualTo(expected);
    }

    [TestCase("new Int16Array(new Uint8Array([1, 2, 255]).subarray(1)).join()", "2,255")]
    [TestCase("new Int8Array(new Uint16Array([1, 255, 256])).join()", "1,-1,0")]
    [TestCase("var t = new Int16Array(4); t.set(new Uint8Array([7, 8, 9]).subarray(1), 2); t.join()", "0,0,8,9")]
    [TestCase("var b = new ArrayBuffer(8), t = new Uint16Array(b); new Uint8Array(b).set([1, 2, 3, 4]); t.set(new Uint8Array(b, 0, 4)); t.join()", "1,2,3,4")]
    [TestCase("new Int8Array(new Uint8Array(0)).length + ''", "0")]
    public void TheConversionStartsAtTheOffsetOfEachArray(string expression, string expected)
    {
        new Engine().Evaluate(expression).AsString().Should().Be(expected);
    }

    private sealed class CountingConstraint : Constraint
    {
        public int Count;

        public override void Check() => Count++;

        public override void Reset()
        {
        }
    }
}
