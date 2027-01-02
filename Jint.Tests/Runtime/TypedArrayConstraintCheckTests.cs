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
    private const int LongLength = Checks * Engine.ConstraintCheckInterval + 1;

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
    // https://tc39.es/ecma262/#sec-%typedarray%.of: making the list of arguments is checked as well
    [TestCase("Int8Array.of.apply(Int8Array, { length: LENGTH })", 2 * Checks)]
    // https://tc39.es/ecma262/#sec-%typedarray%.prototype.sort: writing the result is checked as well
    [TestCase("new Int8Array(LENGTH).sort()", 2 * Checks)]
    [TestCase("new Float64Array(LENGTH).sort()", 2 * Checks)]
    [TestCase("new BigInt64Array(LENGTH).sort()", 2 * Checks)]
    // https://tc39.es/ecma262/#sec-%typedarray%.prototype.tosorted
    [TestCase("new Int8Array(LENGTH).toSorted()", 2 * Checks)]
    public void ALongSourceIsChecked(string expression, int expected)
    {
        var baseline = CountChecks(expression, 3);

        (CountChecks(expression, LongLength) - baseline).Should().BeGreaterThanOrEqualTo(expected);
    }

    // https://tc39.es/ecma262/#sec-%typedarray%.prototype.filter: each call of the function is checked as well, so a
    // filter that keeps nothing says how many of the checks are not for the elements it keeps.
    [Test]
    public void TheElementsThatAFilterKeepsAreChecked()
    {
        var baseline = CountChecks("new Int8Array(LENGTH).filter(() => false)", LongLength);

        (CountChecks("new Int8Array(LENGTH).filter(() => true)", LongLength) - baseline).Should().BeGreaterThanOrEqualTo(Checks);
    }

    private static int CountChecks(string expression, int length)
    {
        var constraint = new CountingConstraint();
        var engine = new Engine(options => options.AddConstraint(constraint));
        engine.Evaluate(expression.Replace("LENGTH", length.ToString()));
        return constraint.Count;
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
