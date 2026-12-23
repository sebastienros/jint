#nullable enable

namespace Jint.Tests.Runtime;

/// <summary>
/// https://tc39.es/ecma262/#sec-value-properties-of-the-math-object: each constant is the double nearest to its value.
/// </summary>
public class MathConstantsTests
{
    private readonly Engine _engine = new();

    [TestCase("E", 2.718281828459045)]
    [TestCase("LN10", 2.302585092994046)]
    [TestCase("LN2", 0.6931471805599453)]
    [TestCase("LOG10E", 0.4342944819032518)]
    [TestCase("LOG2E", 1.4426950408889634)]
    [TestCase("PI", 3.141592653589793)]
    [TestCase("SQRT1_2", 0.7071067811865476)]
    [TestCase("SQRT2", 1.4142135623730951)]
    public void AConstantIsTheNearestDouble(string name, double expected)
    {
        _engine.Evaluate($"Math.{name}").AsNumber().Should().Be(expected);
    }

    [TestCase(1000, 3)]
    [TestCase(1e5, 5)]
    [TestCase(1e6, 6)]
    public void ANaturalLogarithmTimesLog10EIsTheBaseTenLogarithmOfAPowerOfTen(double value, double expected)
    {
        _engine.SetValue("x", value);
        _engine.Evaluate("Math.log(x) * Math.LOG10E").AsNumber().Should().Be(expected);
    }
}
