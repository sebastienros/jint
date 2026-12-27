using BenchmarkDotNet.Attributes;
using Jint.Native;

namespace Jint.Benchmark;

/// <summary>
/// A number written for a language, per number. <see cref="Format"/>, <see cref="FormatCurrency"/> and
/// <see cref="FormatToParts"/> write with a formatter that the script keeps, and <see cref="ToLocaleString"/> makes one for every
/// number. <see cref="IntlColdStartBenchmark"/> has the first number of an engine.
/// </summary>
/// <remarks>
/// <see cref="ToFixed"/> is the control row: it runs the same loop and writes the same numbers, but reads nothing of a locale.
/// </remarks>
[MemoryDiagnoser]
public class IntlNumberFormatBenchmark
{
    private const int OperationsPerInvoke = 1_000;

    private IsolatedScript _format;
    private IsolatedScript _formatCurrency;
    private IsolatedScript _formatToParts;
    private IsolatedScript _toLocaleString;
    private IsolatedScript _toFixed;

    [GlobalSetup]
    public void GlobalSetup()
    {
        _format = Row("format.format(n)", "'en-US'");
        _formatCurrency = Row("format.format(n)", "'en-US', { style: 'currency', currency: 'USD' }");
        _formatToParts = Row("format.formatToParts(n)", "'en-US'");
        _toLocaleString = Row("n.toLocaleString('en-US')");
        _toFixed = Row("n.toFixed(3)");
    }

    /// <summary>
    /// A loop of <paramref name="call"/> over numbers of one to seven integer digits, with <c>format</c> the formatter that
    /// <paramref name="formatterArguments"/> make.
    /// </summary>
    private static IsolatedScript Row(string call, string formatterArguments = null) => IsolatedScript.Warm(
        $"var r; for (var i = 0; i < {OperationsPerInvoke}; i++) {{ var n = i * i * 1.237; r = {call}; }} r",
        () => formatterArguments is null
            ? new Engine()
            : new Engine().Execute($"var format = new Intl.NumberFormat({formatterArguments})"));

    [Benchmark(OperationsPerInvoke = OperationsPerInvoke)]
    public JsValue Format() => _format.Run();

    [Benchmark(OperationsPerInvoke = OperationsPerInvoke)]
    public JsValue FormatCurrency() => _formatCurrency.Run();

    [Benchmark(OperationsPerInvoke = OperationsPerInvoke)]
    public JsValue FormatToParts() => _formatToParts.Run();

    [Benchmark(OperationsPerInvoke = OperationsPerInvoke)]
    public JsValue ToLocaleString() => _toLocaleString.Run();

    [Benchmark(OperationsPerInvoke = OperationsPerInvoke)]
    public JsValue ToFixed() => _toFixed.Run();
}
