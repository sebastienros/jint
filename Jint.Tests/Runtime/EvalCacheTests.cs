using Jint.Native;
using Jint.Runtime;

namespace Jint.Tests.Runtime;

public sealed class EvalCacheTests
{
    [Test]
    public void InterleavedEvalSourcesPromoteAndEvaluateAccurately()
    {
        using var engine = new Engine();
        var sources = Enumerable.Range(0, 6)
            .Select(i => $"\"use strict\"; var acc = 0; for (let k = 0; k < {i + 2}; k++) acc += k + {i}; acc;")
            .ToArray();

        // Interleave more than 1 distinct source (exercising the 8-slot local probation ring)
        // across multiple rounds so every source promotes and reuses its cached entry/environment.
        for (var round = 0; round < 4; round++)
        {
            for (var i = 0; i < sources.Length; i++)
            {
                engine.SetValue("s", sources[i]);
                var expected = Enumerable.Range(0, i + 2).Sum(k => k + i);
                engine.Evaluate("eval(s)").AsNumber().Should().Be(expected);
            }
        }
    }

    [Test]
    public void SharedEvalCacheSeparatesStrictAndSloppyModes()
    {
        // Use a unique source so this test owns its SharedEvalCache entries.
        var tag = Guid.NewGuid().ToString("N");
        var source = $"var sharedModeVar_{tag} = 42; sharedModeVar_{tag};";

        // Run across multiple engines so both strict and sloppy variants promote into SharedEvalCache.
        for (var i = 0; i < 4; i++)
        {
            using var sloppyEngine = new Engine();
            sloppyEngine.SetValue("src", source);
            var sloppyResult = sloppyEngine.Evaluate($$"""
                (() => {
                    const v = eval(src);
                    return v + ':' + (typeof sharedModeVar_{{tag}});
                })()
                """).AsString();
            sloppyResult.Should().Be("42:number", "sloppy direct eval leaks var into enclosing scope");

            using var strictEngine = new Engine();
            strictEngine.SetValue("src", source);
            var strictResult = strictEngine.Evaluate($$"""
                (() => {
                    "use strict";
                    const v = eval(src);
                    return v + ':' + (typeof sharedModeVar_{{tag}});
                })()
                """).AsString();
            strictResult.Should().Be("42:undefined", "strict direct eval must not leak var into enclosing scope");
        }
    }

    [Test]
    public void SharedEvalCacheSeparatesDerivedConstructorSuperCallPermission()
    {
        var tag = Guid.NewGuid().ToString("N");
        var source = $"super(); /* {tag} */";

        for (var i = 0; i < 4; i++)
        {
            using var engine = new Engine();
            engine.SetValue("src", source);

            engine.Evaluate("""
                class Base { constructor() { this.ok = true; } }
                class Derived extends Base {
                    constructor() {
                        eval(src);
                    }
                }
                new Derived().ok
                """).AsBoolean().Should().BeTrue();

            Action outsideDerived = () => engine.Evaluate("eval(src)");
            outsideDerived.Should().Throw<JavaScriptException>()
                .Which.Error.Get("name").AsString().Should().Be("SyntaxError");
        }
    }

    [Test]
    public void SharedEvalCacheRespectsRetainsSourceTextAndCustomOnNode()
    {
        var tag = Guid.NewGuid().ToString("N");
        var source = $"function fn_{tag}(a, b) {{ return a + b; }} fn_{tag}.toString();";

        // Populate SharedEvalCache with RetainFunctionSourceText = false, then true — they must never collide.
        for (var i = 0; i < 3; i++)
        {
            using var strippedEngine = new Engine();
            strippedEngine.SetValue("src", source);
            strippedEngine.Evaluate("eval(src)", source: null, new ScriptParsingOptions { RetainFunctionSourceText = false })
                .AsString().Should().Contain("[native code]");

            using var retainedEngine = new Engine();
            retainedEngine.SetValue("src", source);
            retainedEngine.Evaluate("eval(src)", source: null, new ScriptParsingOptions { RetainFunctionSourceText = true })
                .AsString().Should().Contain($"function fn_{tag}(a, b)");
        }

        // An engine executing a script with a custom OnNode callback must NOT bypass its callback via SharedEvalCache.
        var visitedNodes = 0;
        var customParserOptions = Engine.BaseParserOptions with { OnNode = (Node _, in OnNodeContext _) => visitedNodes++ };
        var callerScript = new Prepared<Script>(new Parser(customParserOptions).ParseScript("eval(src)"), customParserOptions);
        using var customEngine = new Engine();
        customEngine.SetValue("src", source);
        visitedNodes = 0;
        customEngine.Evaluate(callerScript).AsString().Should().Contain($"fn_{tag}");
        visitedNodes.Should().BeGreaterThan(0, "custom OnNode handler must still observe parsed AST nodes");

        // ParserOptions differences (e.g. Tolerant = true vs false) must never share a mismatched parse.
        var tolerantSource = $"/* {tag} */ (1, 2,)";
        for (var i = 0; i < 3; i++)
        {
            using var tolerantEngine = new Engine();
            tolerantEngine.SetValue("src", tolerantSource);
            tolerantEngine.Evaluate("eval(src)", source: null, new ScriptParsingOptions { Tolerant = true })
                .AsNumber().Should().Be(2);

            using var strictParserEngine = new Engine();
            strictParserEngine.SetValue("src", tolerantSource);
            Action act = () => strictParserEngine.Evaluate("eval(src)", source: null, new ScriptParsingOptions { Tolerant = false });
            act.Should().Throw<JavaScriptException>();
        }
    }

    [Test]
    public void SharedEvalCacheRespectsMaxNodeCountConstraint()
    {
        var tag = Guid.NewGuid().ToString("N");
        var source = $"var a_{tag} = 1 + 2 + 3 + 4 + 5; a_{tag};";

        // Warm SharedEvalCache from unconstrained engines.
        for (var i = 0; i < 3; i++)
        {
            using var unconstrained = new Engine();
            unconstrained.SetValue("src", source);
            unconstrained.Evaluate("eval(src)").AsNumber().Should().Be(15);
        }

        // An engine with a tight MaxNodeCount must still reject the parse instead of hitting SharedEvalCache.
        using var constrained = new Engine(options => options.Parsing.MaxNodeCount = 3);
        constrained.SetValue("src", source);
        Action act = () => constrained.Evaluate("eval(src)");
        act.Should().Throw<Exception>();
    }

    [Test]
    public void SharedEvalCacheHandlesConcurrentAccessAndEviction()
    {
        var runTag = Guid.NewGuid().ToString("N");
        // >128 distinct rotating sources forces Clock eviction alongside shared hits and one-shot misses.
        var sharedSources = Enumerable.Range(0, 160)
            .Select(i => $"\"use strict\"; const v = {i} * 2 + 1; /* {runTag}_{i} */ v;")
            .ToArray();

        Parallel.For(0, 8, worker =>
        {
            for (var iter = 0; iter < 60; iter++)
            {
                using var engine = new Engine();
                var idx = (worker * 19 + iter) % sharedSources.Length;
                engine.SetValue("s", sharedSources[idx]);
                engine.Evaluate("eval(s)").AsNumber().Should().Be(idx * 2 + 1);
                engine.Evaluate("eval(s)").AsNumber().Should().Be(idx * 2 + 1);

                // Also mix in unique one-shot sources hitting lock-free probation.
                var unique = $"/* unique_{runTag}_{worker}_{iter} */ {worker + iter};";
                engine.SetValue("u", unique);
                engine.Evaluate("eval(u)").AsNumber().Should().Be(worker + iter);
            }
        });
    }

    [Test]
    public void LargeEvalSourcesAboveSharedThresholdStillEvaluateAndCacheLocally()
    {
        // >8 KiB (above SharedCacheMaxSourceLength) and <=32 KiB (within local CacheMaxSourceLength).
        var tag = Guid.NewGuid().ToString("N");
        var padding = new string(' ', 9 * 1024);
        var source = $"\"use strict\"; /* {tag} */{padding}var x = 40 + 2; x;";

        var evalCacheField = typeof(Jint.Native.Function.EvalFunction)
            .GetField("_evalCache", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        var sharedCacheType = typeof(Jint.Native.Function.EvalFunction)
            .GetNestedType("SharedEvalCache", System.Reflection.BindingFlags.NonPublic)!;
        var sharedEntriesField = sharedCacheType
            .GetField("_entries", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!;
        var sharedKeySourceField = typeof(Jint.Native.Function.EvalFunction)
            .GetNestedType("SharedKey", System.Reflection.BindingFlags.NonPublic)!
            .GetField("Source", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public)!;

        using var engine = new Engine();
        engine.SetValue("src", source);

        // First sighting enters local probation only.
        engine.Evaluate("eval(src)").AsNumber().Should().Be(42);
        evalCacheField.GetValue(engine.Realm.Intrinsics.Eval).Should().BeNull();

        // Second sighting promotes into the engine's local cache, and subsequent calls reuse it.
        engine.Evaluate("eval(src)").AsNumber().Should().Be(42);
        var localCache = (System.Collections.IDictionary) evalCacheField.GetValue(engine.Realm.Intrinsics.Eval)!;
        localCache.Count.Should().Be(1);

        engine.Evaluate("eval(src)").AsNumber().Should().Be(42);
        localCache.Count.Should().Be(1);

        // Even after repeated evaluations across engines, an >8 KiB source must not enter SharedEvalCache.
        using var second = new Engine();
        second.SetValue("src", source);
        second.Evaluate("eval(src)").AsNumber().Should().Be(42);
        second.Evaluate("eval(src)").AsNumber().Should().Be(42);

        var sharedEntries = (System.Collections.IEnumerable) sharedEntriesField.GetValue(null)!;
        var containsLargeSource = false;
        foreach (var kv in sharedEntries)
        {
            var key = kv.GetType().GetProperty("Key")!.GetValue(kv)!;
            if (string.Equals((string) sharedKeySourceField.GetValue(key)!, source, StringComparison.Ordinal))
            {
                containsLargeSource = true;
                break;
            }
        }
        containsLargeSource.Should().BeFalse("sources above SharedCacheMaxSourceLength should stay local-only");
    }
}
