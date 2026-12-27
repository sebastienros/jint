using System.Text.RegularExpressions;
using BenchmarkDotNet.Attributes;
using Jint.Native;

namespace Jint.Benchmark;

/// <summary>
/// Isolates <c>String.prototype.replaceAll</c> over a string with ~8k matches — the shape where the
/// replacement loop runs often enough for its per-match costs to matter. The interesting row is the
/// <em>functional</em> replacer: the loop invokes a user callback once per match, so the dispatch
/// decision (and the argument array behind it) is paid per match unless it is hoisted.
///
/// <para><b>Rows.</b> <c>ReplaceAllFunction</c> is the callback row. <c>ReplaceAllPattern</c> is the
/// control: a string replacement containing <c>$</c>, which defeats the <c>string.Replace</c>
/// short-circuit and therefore walks the <em>same</em> match loop, appends through the same
/// <c>ValueStringBuilder</c>, and never constructs or consults a callback invoker at all. A change to
/// how the callback is dispatched cannot move it — if it does, the delta is measurement noise or an
/// object-layout effect, not a win. (The single-match <c>String.prototype.replace</c> is deliberately
/// not covered: one call per invocation leaves nothing to amortise, and on a fixture this size the row
/// would measure the two substring copies rather than the call.)</para>
///
/// <para><c>ReplaceAllLiteral</c> and <c>ReplaceHostRegexLiteral</c> cover the two lanes that hand the whole
/// subject to .NET when no constraint can be reached: <c>string.Replace</c>, and <c>Regex.Replace</c> on a
/// regular expression the host built. <c>ReplaceAllLiteralWithTimeLimit</c> runs the script of the first on an
/// engine with a time limit and enough possible matches to need a check, so it walks the match loop.</para>
///
/// <para><b>Engine isolation.</b> Every row gets its own engine — built by <c>CreateEngine</c>, which
/// re-runs the fixture so each engine owns its own <c>haystack</c> — and warmed with its own script and
/// nothing else (see <see cref="IsolatedScript"/>). Engine construction and warm-up stay in
/// <c>[GlobalSetup]</c> and never enter the measurement; the rows measure warm replacement.</para>
/// </summary>
[MemoryDiagnoser]
[HideColumns("Error", "Gen0", "Gen1", "Gen2")]
public class StringReplaceBenchmark
{
    private IsolatedScript _replaceAllFunction;
    private IsolatedScript _replaceAllPattern;
    private IsolatedScript _replaceAllLiteral;
    private IsolatedScript _replaceAllLiteralWithTimeLimit;
    private IsolatedScript _replaceHostRegexLiteral;

    /// <summary>Builds a fresh engine carrying the fixture every row needs, and nothing else.</summary>
    private static Engine CreateEngine() => CreateEngine(static _ => { });

    private static Engine CreateEngine(Action<Options> configure)
    {
        var engine = new Engine(options =>
        {
            options.Strict = true;
            configure(options);
        });
        // 8192 repetitions of "abcdefgh" (~64K chars) => exactly 8192 non-overlapping "ab" matches.
        engine.Execute("""
            var haystack = "";
            for (var i = 0; i < 8192; i++) {
                haystack += "abcdefgh";
            }
            """);
        engine.SetValue("hostRegex", engine.Intrinsics.RegExp.Construct(new Regex("ab"), "ab", "g"));
        return engine;
    }

    [GlobalSetup]
    public void Setup()
    {
        _replaceAllFunction = IsolatedScript.Warm(Engine.PrepareScript("""
            (function() {
                return haystack.replaceAll("ab", function (match, offset, whole) { return match; }).length;
            })();
            """, strict: true), CreateEngine);

        _replaceAllPattern = IsolatedScript.Warm(Engine.PrepareScript("""
            (function() {
                return haystack.replaceAll("ab", "[$&]").length;
            })();
            """, strict: true), CreateEngine);

        _replaceAllLiteral = IsolatedScript.Warm(
            Engine.PrepareScript("""haystack.replaceAll("ab", "x").length;""", strict: true), CreateEngine);

        _replaceAllLiteralWithTimeLimit = IsolatedScript.Warm(
            Engine.PrepareScript("""haystack.replaceAll("ab", "x").length;""", strict: true),
            static () => CreateEngine(static options => options.LimitExecutionTime(TimeSpan.FromMinutes(5))));

        _replaceHostRegexLiteral = IsolatedScript.Warm(
            Engine.PrepareScript("""haystack.replace(hostRegex, "x").length;""", strict: true), CreateEngine);
    }

    /// <summary>~8k invocations of an interpreted callback, one per match.</summary>
    [Benchmark]
    public JsValue ReplaceAllFunction() => _replaceAllFunction.Run();

    /// <summary>Control: same match loop, same builder, no callback.</summary>
    [Benchmark]
    public JsValue ReplaceAllPattern() => _replaceAllPattern.Run();

    /// <summary>~8k matches through <c>string.Replace</c>.</summary>
    [Benchmark]
    public JsValue ReplaceAllLiteral() => _replaceAllLiteral.Run();

    /// <summary>The same ~8k matches through the match loop, which a time limit needs to be observed.</summary>
    [Benchmark]
    public JsValue ReplaceAllLiteralWithTimeLimit() => _replaceAllLiteralWithTimeLimit.Run();

    /// <summary>~8k matches through <c>Regex.Replace</c> on a host regular expression.</summary>
    [Benchmark]
    public JsValue ReplaceHostRegexLiteral() => _replaceHostRegexLiteral.Run();
}
