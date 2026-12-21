using System.Text;
using BenchmarkDotNet.Attributes;
using Jint.DevTools;

namespace Jint.Benchmark;

/// <summary>
/// <c>PreparedScriptCache.GetOrPrepare</c> on a large script that differs from the last request only in one integer —
/// the shape Playwright's injected script has across navigations — against a script that never changes.
/// </summary>
/// <remarks>
/// <para>
/// <b>Subject, <see cref="Variant"/>.</b> The script is nine copies of <c>linq-js.js</c> inside an arrow function that
/// is called with an options object, about 310 KB against the 317 KB of Playwright 1.62's injected script, and each
/// call asks for the next of nine frame sequence numbers, so the length never changes. Nine texts that size do not
/// fit the cache's two-million-character bound together and the requests cycle, so no request is ever a hit: a build
/// without derivation parses every call, a build with it derives every call from the text requested just before.
/// Eviction and insertion are inside the measurement on both builds, as they are in the workload.
/// </para>
/// <para>
/// <b>Control, <see cref="Unchanged"/>.</b> <c>linq-js.js</c> on its own, requested again and again: a cache hit on
/// both builds, which a change to the miss path cannot reach. It costs a hash and a comparison of 34 KB of text.
/// </para>
/// <para>
/// <b>No engine.</b> Neither row runs script, so the one-engine-per-row rule has nothing to apply to; what rows could
/// share is the cache, which is process-wide, and BenchmarkDotNet runs every row in a process of its own. Each row's
/// setup empties it and fills it with that row's own requests, so the first measured call already finds what every
/// later one does. Engine construction is not part of either row.
/// </para>
/// </remarks>
[MemoryDiagnoser]
public class PreparedScriptVariantBenchmark
{
    private const int Copies = 9;
    private const int FrameSequences = 9;

    private string[] _variants = [];
    private int _next;
    private string _unchanged = "";

    [GlobalSetup(Target = nameof(Variant))]
    public void SetupVariant()
    {
        var library = File.ReadAllText("Scripts/linq-js.js");
        var body = new StringBuilder();
        for (var i = 0; i < Copies; i++)
        {
            body.Append(library).Append('\n');
        }

        _variants = new string[FrameSequences];
        for (var frameSeq = 1; frameSeq <= FrameSequences; frameSeq++)
        {
            _variants[frameSeq - 1] = "(() => {\n" + body
                + "return new (module.exports.InjectedScript())(globalThis, {\"isUnderTest\":false,\"sdkLanguage\":\"csharp\",\"frameSeq\":"
                + frameSeq + ",\"testIdAttributeName\":\"data-testid\",\"isUtilityWorld\":false,\"customEngines\":[]});\n})();";
        }

        // A cycle longer than the cache holds never hits; if the texts fit, the row would measure hits instead.
        if ((long) _variants[0].Length * FrameSequences <= PreparedScriptCache.MaxCachedCharacters)
        {
            throw new InvalidOperationException("The variants must be too large for the cache to hold all of them.");
        }

        PreparedScriptCache.Clear();
        foreach (var variant in _variants)
        {
            Prepare(variant);
        }

        _next = 0;
    }

    [GlobalSetup(Target = nameof(Unchanged))]
    public void SetupUnchanged()
    {
        _unchanged = File.ReadAllText("Scripts/linq-js.js");
        PreparedScriptCache.Clear();
        Prepare(_unchanged);
    }

    [Benchmark]
    public Prepared<Script> Variant()
    {
        var text = _variants[_next];
        _next = _next == _variants.Length - 1 ? 0 : _next + 1;
        return Prepare(text);
    }

    [Benchmark]
    public Prepared<Script> Unchanged() => Prepare(_unchanged);

    // As Runtime.evaluate asks for it: no source name, no line, sloppy, and source text retained.
    private static Prepared<Script> Prepare(string text)
        => PreparedScriptCache.GetOrPrepare(text, source: null, line: 0, strict: false, retainSourceText: true);
}
