#nullable enable

using Jint.Native;

namespace Jint.Tests.Runtime;

/// <summary>
/// What <c>Intl.NumberFormat.prototype.format</c> allocates on a formatter that is in use: the text and the number's digits, and
/// not the parts <c>formatToParts</c> returns. The ceiling is between the bytes of a call that builds the parts (from 590 to
/// 1,830 for these cases) and of one that does not (at most 330).
/// </summary>
public class IntlNumberFormatAllocationTests
{
    private const int Warmup = 500;
    private const int Iterations = 2000;

    [Theory]
    [InlineData("'en'")]
    [InlineData("'en', { style: 'currency', currency: 'USD' }")]
    [InlineData("'en', { style: 'percent' }")]
    [InlineData("'en', { style: 'unit', unit: 'meter' }")]
    [InlineData("'en', { notation: 'compact' }")]
    [InlineData("'en', { numberingSystem: 'arab' }")]
    public void FormatBuildsNoParts(string arguments)
    {
        using var engine = new Engine();
        var format = engine.Evaluate($"new Intl.NumberFormat({arguments}).format");
        JsValue[] number = [1234567.891];

        for (var i = 0; i < Warmup; i++)
        {
            engine.Call(format, JsValue.Undefined, number);
        }

        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < Iterations; i++)
        {
            engine.Call(format, JsValue.Undefined, number);
        }

        var bytes = (GC.GetAllocatedBytesForCurrentThread() - before) / Iterations;
        bytes.Should().BeLessThan(400);
    }
}
