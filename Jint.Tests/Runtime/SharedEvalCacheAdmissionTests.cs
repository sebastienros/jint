#nullable enable

using System.Globalization;
using System.Reflection;
using Jint.Native.Function;

namespace Jint.Tests.Runtime;

/// <summary>
/// Pins when the cache of parsed eval sources that all engines share admits a source: on its second sighting by any
/// engine, unless four others of its set in the table of sightings came between.
/// </summary>
/// <remarks>
/// Each engine here sees a source once, so that its own eight sightings admit nothing. The table is process state and
/// small, and these tests fill a set of it: a fixture beside this one that evaluates sources of its own would push
/// sightings out and fail them. Only <c>[NonParallelizable]</c> prevents that.
/// </remarks>
[NonParallelizable]
public class SharedEvalCacheAdmissionTests
{
    private static int SightingSet(string source, bool strict = false)
        => EvalFunction.SharedSightingSet(source, strict, retainsSourceText: false);

    /// <summary>Sources whose sightings share one set. The table has fewer sets than there are candidates per source.</summary>
    private static List<string> SourcesOfOneSet(int count)
    {
        var tag = Guid.NewGuid().ToString("N");
        return Enumerable.Range(0, count * 64)
            .Select(i => $"/* {tag} */ {i} + 1")
            .GroupBy(source => SightingSet(source))
            .First(set => set.Count() >= count)
            .Take(count)
            .ToList();
    }

    private static void EvaluateInAFreshEngine(string evalCall, params IEnumerable<string> sources)
    {
        using var engine = new Engine();
        foreach (var source in sources)
        {
            engine.SetValue("source", source);
            engine.Evaluate(evalCall).AsNumber().Should().Be(int.Parse(source.Split(' ')[3], CultureInfo.InvariantCulture) + 1);
        }
    }

    [TestCase("eval(source)", 1)]
    [TestCase("eval(source)", 2)]
    [TestCase("eval(source)", 3)]
    [TestCase("eval(source)", 4)]
    [TestCase("(0, eval)(source)", 2)]
    [TestCase("(0, eval)(source)", 4)]
    [TestCase("new Function('source', 'return eval(source)')(source)", 2)]
    public void SourcesEvaluatedInTurnAreSharedFromTheirSecondEngine(string evalCall, int count)
    {
        var sources = SourcesOfOneSet(count);

        EvaluateInAFreshEngine(evalCall, sources);
        sources.Should().AllSatisfy(source => SharedEvalCacheContents.Holds(source).Should().BeFalse("it was seen once"));

        EvaluateInAFreshEngine(evalCall, sources);
        sources.Should().AllSatisfy(source => SharedEvalCacheContents.Holds(source).Should().BeTrue());

        // Served from the cache, the sources still give their own results.
        EvaluateInAFreshEngine(evalCall, sources);
    }

    [Test]
    public void ASourceSeenByOneEngineIsAdmittedByAnotherWhateverCameBetween()
    {
        var sources = SourcesOfOneSet(4);

        EvaluateInAFreshEngine("eval(source)", sources[0]);
        EvaluateInAFreshEngine("eval(source)", sources.Skip(1));
        EvaluateInAFreshEngine("eval(source)", sources[0]);

        SharedEvalCacheContents.Holds(sources[0]).Should().BeTrue();
        SharedEvalCacheContents.Holds(sources[1]).Should().BeFalse("it was seen once");
    }

    [TestCase(true)]
    [TestCase(false)]
    public void OneSourceInBothModesIsSharedForEachWithoutMixingThem(bool strictFirst)
    {
        // The two modes parse differently, so they are two entries, here with sightings in one set.
        var tag = Guid.NewGuid().ToString("N");
        var source = Enumerable.Range(0, 10_000)
            .Select(i => $"var leak_{tag} = {i}; typeof this")
            .First(source => SightingSet(source, strict: true) == SightingSet(source, strict: false));

        string Evaluate(bool strict)
        {
            using var engine = new Engine();
            engine.SetValue("source", source);
            var directive = strict ? "'use strict'; " : "";
            return engine.Evaluate($"(function () {{ {directive}return eval(source) + ' ' + typeof leak_{tag}; }})()").AsString();
        }

        for (var round = 0; round < 3; round++)
        {
            foreach (var strict in new[] { strictFirst, !strictFirst })
            {
                Evaluate(strict).Should().Be(strict ? "undefined undefined" : "object number");
            }
        }

        SharedEvalCacheContents.Holds(source, strict: true).Should().BeTrue();
        SharedEvalCacheContents.Holds(source, strict: false).Should().BeTrue();
    }

    [Test]
    public void OneEngineAdmitsMoreSourcesInTurnThanASharedSetHolds()
    {
        // The engine's own sightings are one set of eight, so the four of the shared set do not limit it.
        var sources = SourcesOfOneSet(8);

        EvaluateInAFreshEngine("eval(source)", sources.Concat(sources));

        sources.Should().AllSatisfy(source => SharedEvalCacheContents.Holds(source).Should().BeTrue());
    }
}

/// <summary>Looks into the cache of parsed eval sources that all engines share.</summary>
internal static class SharedEvalCacheContents
{
    private static readonly System.Collections.IDictionary _entries = (System.Collections.IDictionary) typeof(EvalFunction)
        .GetNestedType("SharedEvalCache", BindingFlags.NonPublic)!
        .GetField("_entries", BindingFlags.Static | BindingFlags.NonPublic)!
        .GetValue(null)!;

    private static readonly Type _keyType = typeof(EvalFunction).GetNestedType("SharedKey", BindingFlags.NonPublic)!;
    private static readonly FieldInfo _source = _keyType.GetField("Source")!;
    private static readonly FieldInfo _strictParse = _keyType.GetField("StrictParse")!;

    public static bool Holds(string source, bool? strict = null) => _entries.Keys
        .Cast<object>()
        .Any(key => string.Equals((string) _source.GetValue(key)!, source, StringComparison.Ordinal)
                    && (strict is null || (bool) _strictParse.GetValue(key)! == strict));
}
