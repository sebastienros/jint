using System.Text;
using Acornima.Ast;
using Jint.Native;
using Jint.Runtime.Interop;

namespace Jint.Tests.Runtime;

// This needs to run without any parallelization because it uses
// garbage collector metrics which cannot be isolated.
[CollectionDefinition(nameof(GarbageCollectionTests), DisableParallelization = true)]
[Collection(nameof(GarbageCollectionTests))]
public class GarbageCollectionTests
{
    [Fact]
    public void InternalCachingDoesNotPreventGarbageCollection()
    {
        // This test ensures that memory allocated within functions
        // can be garbage collected by the .NET runtime. To test that,
        // the "allocate" functions allocates a big chunk of memory,
        // which is not used anywhere. So the GC should have no problem
        // releasing that memory after the "allocate" function leaves.

        // Arrange
        var engine = new Engine();
        const string script =
            """
            function allocate(runAllocation) {
                if (runAllocation) {
                    // Allocate ~200 MB of data (not 100 because .NET uses UTF-16 for strings)
                    var test = Array.from({ length: 100 })
                        .map(() => ' '.repeat(1 * 1024 * 1024));
                }
                return 2;
            }
            """;
        engine.Evaluate(script);

        // Create a baseline for memory usage.
        engine.Evaluate("allocate(false);");
        var usedMemoryBytesBaseline = CurrentlyUsedMemory();

        // Act
        engine.Evaluate("allocate(true);");

        // Assert
        var usedMemoryBytesAfterJsScript = CurrentlyUsedMemory();
        var epsilon = 10 * 1024 * 1024; // allowing up to 10 MB of other allocations should be enough to prevent false positives
        (usedMemoryBytesAfterJsScript - usedMemoryBytesBaseline).Should().BeLessThan(epsilon, $"""
                          The garbage collector did not free the allocated but unreachable 200 MB from the script.;
                          Before Call : {BytesToString(usedMemoryBytesBaseline)}
                          After Call  : {BytesToString(usedMemoryBytesAfterJsScript)}
                          ---
                          Acceptable  : {BytesToString(usedMemoryBytesBaseline + epsilon)}
                          """);
    }

    [Fact]
    public void PreparedScriptsDoNotRetainSourceTextByDefault()
    {
        // Regression test for #2560: by default a prepared script must not keep the full source text alive
        // (it was retained per function node to back Function.prototype.toString()). With many large cached
        // scripts this caused hundreds of MB of duplicated source strings. Holding N large scripts, the
        // retaining variant must keep ~N * sourceSize more bytes alive than the non-retaining default.
        //
        // Each script is a tiny function wrapped around a large, unique comment: the source string is big
        // (~commentChars * 2 bytes, UTF-16) while the AST is tiny, so the measured delta isolates the source.

        const int count = 25;
        const int commentChars = 400_000; // ~800 KB of source per script

        var retained = MeasurePreparedHeap(count, commentChars, retainSourceText: true);
        var notRetained = MeasurePreparedHeap(count, commentChars, retainSourceText: false);

        // Theoretical savings ≈ count * commentChars * 2 (UTF-16). Assert at least half to absorb noise.
        var minimumSavings = (long) count * commentChars; // bytes; conservative lower bound (< chars * 2)
        var actualSavings = retained - notRetained;
        actualSavings.Should().BeGreaterThan(minimumSavings, $"""
                          Disabling RetainFunctionSourceText did not free the expected source text.
                          Retained     : {BytesToString(retained)}
                          Not retained : {BytesToString(notRetained)}
                          Savings      : {BytesToString(actualSavings)}
                          Expected     : > {BytesToString(minimumSavings)}
                          """);

        static long MeasurePreparedHeap(int count, int commentChars, bool retainSourceText)
        {
            var options = new ScriptPreparationOptions
            {
                ParsingOptions = new ScriptParsingOptions { RetainFunctionSourceText = retainSourceText },
            };

            var prepared = new List<Prepared<Script>>(count);
            for (var i = 0; i < count; i++)
            {
                // The source string is built inline and never stored: only a retaining prepared script keeps
                // it reachable. With retention off it becomes collectable once parsing completes.
                prepared.Add(Engine.PrepareScript(BuildLargeScript(i, commentChars), options: options));
            }

            var used = CurrentlyUsedMemory();
            GC.KeepAlive(prepared);
            return used;
        }

        static string BuildLargeScript(int seed, int commentChars)
        {
            var sb = new StringBuilder(commentChars + 64);
            sb.Append("function big").Append(seed).Append("() {\n  /* ").Append(seed).Append(' ');
            sb.Append('x', commentChars); // unique-ish, large comment body kept only in the source text
            sb.Append(" */\n  return 0;\n}\n");
            return sb.ToString();
        }
    }

    /// <summary>
    /// The engine keeps the <c>Reference</c> of a finished property access and the arguments object of a finished call
    /// for the next one. Neither may keep what it named.
    /// </summary>
    [Theory]
    [InlineData("function use(o) { o.n += 1; }")]
    [InlineData("function use(o) { o['n' + 1] = 1; }")]
    [InlineData("function use(o) { delete o.n; }")]
    // the array of up to four arguments is a pooled one, which is cleared
    [InlineData("function use() { return typeof arguments; }", "o, 1, 2, 3, 4")]
    public void ACallDoesNotRetainItsLastArgument(string function, string arguments = "o")
    {
        var engine = new Engine();
        engine.Execute(function);

        var argument = CallAndForget(engine, arguments);

        Collect();

        argument.IsAlive.Should().BeFalse("only what the engine keeps of the finished call could still reach the argument");
        GC.KeepAlive(engine);

        // NoInlining so the object cannot stay rooted in this frame across the collection.
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        static WeakReference CallAndForget(Engine engine, string arguments)
        {
            WeakReference observed = null;
            engine.SetValue("observe", new Action<JsValue>(value => observed = new WeakReference(value)));
            engine.Execute($$"""
                for (var i = 0; i < 3; i++) {
                    var o = { n: i };
                    if (i === 2) {
                        observe(o);
                    }
                    use({{arguments}});
                }
                o = undefined;
                observe = undefined;
                """);
            return observed;
        }
    }

    /// <summary>
    /// The script the two shared-prepared-script retention tests run. It covers every cache shape: an ordinary
    /// function (single-slot env cache), a direct-recursive one (bounded RecursiveEnvPool), a let/const block
    /// (block env cache), a for-let loop (loop env cache), for-of/for-in with let head (per-iteration env cache on
    /// the JintForInForOfStatement handler) and a Function-constructor function (definition-level env parked on
    /// the realm-cached dynamic State, which must die with the realm).
    /// </summary>
    private const string RetentionScript = """
        function f(x) { var y = x + 1; return y; }
        function fib(n) { return n < 2 ? n : fib(n - 1) + fib(n - 2); }
        function b(x) { { let y = x + 1; const z = y * 2; f(y + z); } }
        function l(x) { var sum = 0; for (let i = 0; i < 3; i++) { sum += i; } return sum; }
        function fo(arr) { var sum = 0; for (let v of arr) { sum += v; } return sum; }
        function fi(obj) { var keys = ''; for (let k in obj) { keys += k; } return keys; }
        var dyn = new Function('a', 'return a + 1');
        f(1); f(2); fib(8); b(1); b(2); l(1); l(2);
        fo([1, 2, 3]); fo([4, 5]); fi({ a: 1, b: 2 }); fi({ c: 3 });
        dyn(1); dyn(2);
        """;

    [Fact]
    public void SharedPreparedScriptDoesNotRetainEngines()
    {
        // Regression test for #2560 (secondary cause, #2413): a prepared script shared across many engines
        // must not pin those engines via environment reuse caches. Function environments are cached on the
        // ScriptFunction instance and block environments on the JintBlockStatement handler instance (both
        // per engine) rather than on state shared through the AST, so once an engine is dropped its cached
        // environments — and the engine/realm they reference — become collectable even while the prepared
        // script stays cached.

        var prepared = Engine.PrepareScript(RetentionScript);

        AssertNoEngineRetained(prepared);
    }

    [Fact]
    public void SharedParseOnlyPreparedScriptDoesNotRetainEngines()
    {
        // Same claim, made where it is harder to keep: with StaticAnalysis off nothing is on the AST when the
        // first engine starts, so the function and block state the sibling test finds pre-published is instead
        // published onto the shared tree by the engines themselves, one node at a time, while they run. That is
        // exactly the shape #2560 was about — engine-owned state reaching cross-engine shared storage — so the
        // engine-neutrality of what gets published has to hold node for node, not merely by construction at
        // preparation time.

        var prepared = Engine.PrepareScript(RetentionScript, options: new ScriptPreparationOptions { StaticAnalysis = false });
        prepared.Program.ShouldCarryNothing();

        AssertNoEngineRetained(prepared);
    }

    [Fact]
    public void SharedParseOnlyPreparedModuleDoesNotRetainEngines()
    {
        // The module half of the same claim: a module's bindings live in a module environment rather than the
        // global one, and its evaluation runs through the module record, but the tree it publishes onto is the
        // same shared tree.
        var prepared = Engine.PrepareModule(
            RetentionScript.Replace("var dyn", "export const dyn"),
            options: new ModulePreparationOptions { StaticAnalysis = false });

        prepared.Program.ShouldCarryNothing();

        const int count = 20;
        var references = new List<WeakReference>(count);
        for (var i = 0; i < count; i++)
        {
            references.Add(ImportOnceAndForget(prepared));
        }

        GC.Collect(2, GCCollectionMode.Forced, blocking: true);
        GC.WaitForPendingFinalizers();
        GC.Collect(2, GCCollectionMode.Forced, blocking: true);

        var aliveCount = references.Count(static r => r.IsAlive);
        prepared.Program.ShouldCarryPublishedInterpreterState();

        aliveCount.Should().Be(0, $"{aliveCount} of {count} engines were not collected — the shared prepared module still pins engines.");

        // NoInlining so the engine reference cannot be stack-rooted in this frame across the GC.Collect calls.
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        static WeakReference ImportOnceAndForget(Prepared<Module> prepared)
        {
            var engine = new Engine();
            engine.Modules.Add("main", x => x.AddModule(prepared));
            engine.Modules.Import("main");
            return new WeakReference(engine);
        }
    }

    [Fact]
    public void SharedPreparedScriptConvertingFunctionsToDelegatesDoesNotRetainEngines()
    {
        // The delegate a JavaScript function converts to is memoized in two process-wide tables, the lower of
        // which is keyed on the function's AST node — shared, and outliving every engine that runs a prepared
        // script. Both are keyed by the target delegate type as well since #3434, so the AST node now holds one
        // compiled binder per delegate type rather than one in total; this is the pin that those binders stayed
        // engine-neutral, taking their target as a parameter rather than closing over the engine that built them.

        var prepared = Engine.PrepareScript("""
            host.a(function (x) { { let y = x; return String(y); } });
            host.b(function (x) { { let y = x; return String(y); } });
            """);

        const int count = 20;
        var references = new List<WeakReference>(count);
        for (var i = 0; i < count; i++)
        {
            references.Add(ConvertOnceAndForget(prepared));
        }

        GC.Collect(2, GCCollectionMode.Forced, blocking: true);
        GC.WaitForPendingFinalizers();
        GC.Collect(2, GCCollectionMode.Forced, blocking: true);

        var aliveCount = references.Count(static r => r.IsAlive);
        prepared.Program.ShouldCarryPublishedInterpreterState();

        aliveCount.Should().Be(0, $"{aliveCount} of {count} engines were not collected — the shared delegate binder cache still pins engines.");

        // NoInlining so the engine reference cannot be stack-rooted in this frame across the GC.Collect calls.
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        static WeakReference ConvertOnceAndForget(Prepared<Script> prepared)
        {
            var engine = new Engine();
            engine.SetValue("host", new DelegateConversionTargetTypeTests.BothHost());
            engine.Execute(prepared);
            return new WeakReference(engine);
        }
    }

    private static void AssertNoEngineRetained(Prepared<Script> prepared)
    {
        const int count = 20;
        var references = new List<WeakReference>(count);
        for (var i = 0; i < count; i++)
        {
            // Run inside a helper so no strong reference to the engine survives on this frame.
            references.Add(RunOnceAndForget(prepared));
        }

        GC.Collect(2, GCCollectionMode.Forced, blocking: true);
        GC.WaitForPendingFinalizers();
        GC.Collect(2, GCCollectionMode.Forced, blocking: true);

        var aliveCount = references.Count(static r => r.IsAlive);

        // Doubles as the keep-alive for the prepared script, and as the assertion that there was ever anything
        // shared to leak: a run that published nothing onto the tree would satisfy the collection check for the
        // wrong reason.
        prepared.Program.ShouldCarryPublishedInterpreterState();

        aliveCount.Should().Be(0, $"{aliveCount} of {count} engines were not collected — the shared prepared script still pins engines.");

        // NoInlining so the engine reference cannot be stack-rooted in this frame across the GC.Collect calls.
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        static WeakReference RunOnceAndForget(Prepared<Script> prepared)
        {
            var engine = new Engine();
            engine.Execute(prepared);
            return new WeakReference(engine);
        }
    }

    [Fact]
    public void NestedTypeAccessDoesNotRetainEngines()
    {
        // Regression test: the accessors backing static member access on a type reference live in a cache
        // shared by the whole process and keyed only by (declaring type, member name). A nested type
        // resolves to an accessor that holds a type reference — an object owned by the engine that created
        // it — so caching that accessor kept the engine, its realm and all of its intrinsics reachable for
        // the lifetime of the process. Only the engine that first resolved the member was pinned, so a
        // single engine is enough to observe it: with the leak in place this one is never collected.

        var reference = RunOnceAndForget();

        GC.Collect(2, GCCollectionMode.Forced, blocking: true);
        GC.WaitForPendingFinalizers();
        GC.Collect(2, GCCollectionMode.Forced, blocking: true);

        reference.IsAlive.Should().BeFalse("the engine is still pinned by the shared static member accessor cache.");

        // NoInlining so the engine reference cannot be stack-rooted in this frame across the GC.Collect calls.
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        static WeakReference RunOnceAndForget()
        {
            var engine = new Engine();
            engine.SetValue("Holder", TypeReference.CreateTypeReference<NestedTypeLeakHolder>(engine));
            engine.Evaluate("Holder.Inner");
            return new WeakReference(engine);
        }
    }

    [Fact]
    public void ALayoutWithLazySlotsDoesNotRetainEnginesOrPerObjectState()
    {
        // A JsObjectLayout is meant to live in a static readonly field for the whole process, and one with
        // lazy slots carries delegates and is referenced from every unmaterialized slot of every object built
        // from it. If a factory, the engine's per-prototype layout memo or the sentinel reached back to the
        // engine or to the per-object state, every item of every batch ever created would be immortal.

        var layout = Jint.Native.JsObjectLayout.CreateBuilder()
            .Add("id")
            .AddLazy("value", static (_, state) => Jint.Native.JsString.Create((string) state))
            .Build();

        var references = new List<WeakReference>();
        for (var i = 0; i < 10; i++)
        {
            references.AddRange(RunOnceAndForget(layout, i));
        }

        GC.Collect(2, GCCollectionMode.Forced, blocking: true);
        GC.WaitForPendingFinalizers();
        GC.Collect(2, GCCollectionMode.Forced, blocking: true);

        var aliveCount = references.Count(static r => r.IsAlive);
        GC.KeepAlive(layout);

        aliveCount.Should().Be(0, $"{aliveCount} of {references.Count} engines/objects/states were not collected — the shared layout still pins them.");

        // NoInlining so nothing stays stack-rooted in this frame across the GC.Collect calls.
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        static WeakReference[] RunOnceAndForget(Jint.Native.JsObjectLayout layout, int i)
        {
            var engine = new Engine();
            // A distinct state object per item, and only half of the items materialized, so both the resolved
            // and the still-unmaterialized shapes are covered.
            var state = new string('x', 16 + i);
            var obj = Jint.Native.JsObject.Create(engine, layout, [Jint.Native.JsNumber.Create(i), null], state);
            engine.SetValue("o", obj);
            if (i % 2 == 0)
            {
                engine.Evaluate("o.value");
            }

            return [new WeakReference(engine), new WeakReference(state), new WeakReference(obj)];
        }
    }

    /// <summary>
    /// A warmed call site keeping its last callee is a documented, bounded cost of the two monomorphic
    /// call caches — one live callee per site, and a <c>ScriptFunction</c> drags its closure environment
    /// along. It has to stay bounded to the sites those caches can actually serve. Five arguments is more
    /// than <c>CallFromRegisters</c> has registers for and more than the built-in lane's two, so neither
    /// can ever arm here, and remembering the callee would buy a pooled engine nothing but one retained
    /// closure graph per such site, for its whole life.
    /// </summary>
    [Fact]
    public void AFiveArgumentCallSiteRetainsNoCallee()
    {
        AssertCalleeRetention("f(1, 2, 3, 4, 5);", expectRetained: false);
    }

    /// <summary>
    /// The same for a spread, which makes the argument count a runtime quantity neither lane can express,
    /// regardless of how few arguments the spread happens to produce.
    /// </summary>
    [Fact]
    public void ASpreadCallSiteRetainsNoCallee()
    {
        AssertCalleeRetention("f(...[1, 2]);", expectRetained: false);
    }

    /// <summary>
    /// The control, and the reason the two above can be trusted: a site the lanes <em>do</em> serve still
    /// retains its callee, which is the documented one-entry-per-site cost. Without it, a harness that
    /// simply failed to warm anything would satisfy those assertions for the wrong reason — as one written
    /// against <c>Execute(string)</c> does, since a re-parsed script gets a fresh handler tree every time
    /// and so never reaches the caches at all.
    /// </summary>
    [Fact]
    public void ATwoArgumentCallSiteStillRetainsItsCallee()
    {
        AssertCalleeRetention("f(1, 2);", expectRetained: true);
    }

    private static void AssertCalleeRetention(string callSite, bool expectRetained)
    {
        var engine = new Engine();

        // A factory, so each call produces a distinct closure rather than one hoisted declaration the
        // global binding would keep alive on its own. The body reads no identifier, because a warmed
        // identifier site inside the callee caches the environment it resolved in — a separate retention,
        // of the function's own call environment and so of the function, that would mask this one.
        engine.Execute("function make() { return function (a, b, c, d, e) { return 1; }; }");

        // Prepared once and run twice: the handler-tree caches are keyed on the AST node and engage only
        // on a second evaluation of the same program on the same engine.
        var prepared = Engine.PrepareScript(callSite);

        var reference = WarmTheSiteAndForget(engine, prepared);

        GC.Collect(2, GCCollectionMode.Forced, blocking: true);
        GC.WaitForPendingFinalizers();
        GC.Collect(2, GCCollectionMode.Forced, blocking: true);

        reference.IsAlive.Should().Be(expectRetained, expectRetained
            ? $"`{callSite}` arms a monomorphic call cache, whose one-entry-per-site retention is by design"
            : $"`{callSite}` can arm neither call lane, so it must not remember the callee it dispatched");

        // The engine owns the handler tree under test and the prepared script owns the node it is keyed
        // on, so both have to outlive the collection.
        GC.KeepAlive(engine);
        GC.KeepAlive(prepared);

        // NoInlining so the callee cannot stay stack-rooted in this frame across the GC.Collect calls.
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        static WeakReference WarmTheSiteAndForget(Engine engine, Prepared<Script> prepared)
        {
            engine.Execute("var f = make();");
            var reference = new WeakReference(engine.GetValue("f"));

            // Dispatching through the site is what runs the probe; the second run is what makes the
            // handler tree, and so anything it cached, outlive the evaluation.
            engine.Execute(prepared);
            engine.Execute(prepared);

            // Now nothing script-visible holds the callee, so only an interpreter cache can.
            engine.Execute("f = undefined;");
            return reference;
        }
    }

    /// <summary>
    /// The three places where script gives a value to a weakly held key. When each value is the next key, a
    /// <c>ConditionalWeakTable</c> makes the collector of .NET (not of .NET Framework) start over for each link:
    /// 6,000 links took it five to eleven seconds, in every full collection, and no constraint can interrupt one.
    /// </summary>
    [Theory]
    [InlineData("""
        var map = new WeakMap();
        function link(key, value) { map.set(key, value); }
        function make() { return {}; }
        """)]
    [InlineData("""
        class Node { #next; link(next) { this.#next = next; } }
        function link(key, value) { key.link(value); }
        function make() { return new Node(); }
        """)]
    [InlineData("""
        class ReturnsItsArgument { constructor(o) { return o; } }
        class Stamp extends ReturnsItsArgument { #value; constructor(o, value) { super(o); this.#value = value; } }
        function link(key, value) { new Stamp(key, value); }
        function make() { return []; }
        """)]
    [InlineData("""
        var registry = new FinalizationRegistry(() => {});
        function link(key, value) { registry.register(key, value); }
        function make() { return {}; }
        """)]
    public void AChainOfWeakKeysDoesNotSlowTheCollector(string script)
    {
        var engine = new Engine();
        engine.Execute(script);
        var before = TimeACollection();

        engine.Execute("""
            var root = make();
            for (var i = 0, key = root; i < 6000; i++) {
                var value = make();
                link(key, value);
                key = value;
            }
            """);

        TimeACollection().Should().BeLessThan(before + TimeSpan.FromSeconds(2));
        GC.KeepAlive(engine);

        static TimeSpan TimeACollection()
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            GC.Collect(2, GCCollectionMode.Forced, blocking: true);
            return watch.Elapsed;
        }
    }

    [Theory]
    [InlineData("map.set({}, value)", false)]
    [InlineData("map.set(Symbol(), value)", false)]
    [InlineData("map.set(value, value)", false)]
    [InlineData("var k = {}; Object.assign(value, { k }); map.set(k, value)", false)]
    [InlineData("map.set(key, value); map.delete(key)", false)]
    [InlineData("map.set(key, value); map.set(key, 1)", false)]
    [InlineData("for (var i = 0; i < 20; i++) new WeakMap().set(key, value)", false)]
    [InlineData("for (var i = 0; i < 20; i++) new WeakMap().set(symbol, value)", false)]
    [InlineData("new WeakMap().set(Symbol.iterator, value)", false)]
    [InlineData("map.set(key, value)", true)]
    [InlineData("map.set(symbol, value)", true)]
    [InlineData("map.set(Symbol.iterator, value)", true)]
    [InlineData("for (var i = 0; i < 20; i++) new WeakMap().set(key, 1); map.set(key, value)", true)]
    public void AWeakMapKeepsAValueWhileTheKeyAndTheMapLive(string script, bool alive)
    {
        var engine = new Engine();
        engine.Execute("var map = new WeakMap(), key = {}, symbol = Symbol();");

        var value = RunWithAValue(engine, script);

        // A call site keeps the last map it was called on.
        engine.Advanced.DiscardInterpreterCaches();

        // The finalizer of a dead map empties its entries, so their values go in the collection after that.
        Collect();
        Collect();

        value.IsAlive.Should().Be(alive);
        GC.KeepAlive(engine);
    }

    /// <summary>
    /// The held value of a FinalizationRegistry can be a key that nothing else reaches any more. The callback brings
    /// it back, and its entry has to follow the map as any other does.
    /// </summary>
    [Fact]
    public void AKeyThatAFinalizerBringsBackLosesItsValueWithTheMap()
    {
        var engine = new Engine();
        engine.Execute("""
            var map = new WeakMap(), key;
            var registry = new FinalizationRegistry(held => { key = held; });
            """);

        var value = RunWithAValue(engine, "var held = {}; map.set(held, value); registry.register({}, held);");
        for (var i = 0; i < 10 && engine.GetValue("key").IsUndefined(); i++)
        {
            Collect();
            engine.Advanced.ProcessTasks();
        }

        engine.Evaluate("map.has(key)").AsBoolean().Should().BeTrue();
        value.IsAlive.Should().BeTrue();

        engine.Execute("map = undefined;");
        Collect();
        Collect();

        value.IsAlive.Should().BeFalse();
        GC.KeepAlive(engine);
    }

    /// <summary>
    /// The held value can also be the map or the registry, or lead to it. The callback gets it as it was, and it goes on
    /// working: it takes more entries, and releases their values when it goes for good.
    /// </summary>
    [Fact]
    public void AMapThatAFinalizerBringsBackKeepsItsEntries()
    {
        var engine = new Engine();
        engine.Execute("""
            class Holder { #map; constructor(map) { this.#map = map; } get(key) { return this.#map.get(key); } }

            var key = {}, held = {};
            var registry = new FinalizationRegistry(value => { Object.assign(held, value); });
            """);

        RunWithAValue(engine, """
            var map = new WeakMap([[key, 1]]);
            var holder = new Holder(new WeakMap([[key, 2]]));
            var inner = new FinalizationRegistry(() => {});
            inner.register(key, 3, key);
            registry.register({}, { map, holder, inner });
            """);
        for (var i = 0; i < 10 && engine.Evaluate("held.map").IsUndefined(); i++)
        {
            Collect();
            engine.Advanced.ProcessTasks();
        }

        engine.Evaluate("[held.map.get(key), held.holder.get(key), held.inner.unregister(key)].join()").AsString().Should().Be("1,2,true");

        var value = RunWithAValue(engine, """
            for (var i = 0; i < 10; i++) held.map.set({}, i);
            held.map.set(key, value);
            """);
        Collect();
        value.IsAlive.Should().BeTrue();

        engine.Execute("held = undefined;");
        engine.Advanced.DiscardInterpreterCaches();
        Collect();
        Collect();

        value.IsAlive.Should().BeFalse();
        GC.KeepAlive(engine);
    }

    /// <summary>Runs <paramref name="script"/> in a function where <c>value</c> is a new object, and returns a weak
    /// reference to that object.</summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static WeakReference RunWithAValue(Engine engine, string script)
    {
        WeakReference observed = null;
        engine.SetValue("observe", new Action<JsValue>(value => observed ??= new WeakReference(value, trackResurrection: true)));
        engine.Execute($$"""(function () { var value = {}; observe(value); {{script}}; })(); observe({});""");
        return observed;
    }

    /// <summary>
    /// A host that hands the engine a fresh script per operation - <c>Evaluate(string)</c> and
    /// <c>Execute(string)</c> both parse a new one on every call - must not leave that engine holding
    /// every script it has ever run.
    /// </summary>
    /// <remarks>
    /// The set recording which scripts an engine has already evaluated is what decides whether the next
    /// run of one counts as a re-evaluation, and it keys on - and so holds - that script's whole AST. It
    /// was the one handler-tree cache without the ceiling its three siblings have, so a long-lived engine
    /// fed ad-hoc sources grew by roughly half a kilobyte per call forever and gave none of it back short
    /// of being dropped (issue #4094). Reachability, not residency: the first script's AST is named by a
    /// <see cref="WeakReference"/> and by nothing else, so this asks whether the engine still reaches it
    /// rather than whether the heap merely looks smaller.
    /// <see cref="AnEvaluatedScriptIsStillHeldBelowTheCeiling"/> is the control that stops it passing
    /// because the observation cannot see retention at all.
    /// </remarks>
    [Fact]
    public void AnEngineFedEndlessFreshScriptsDoesNotRetainThemAll()
    {
        var engine = new Engine();

        var first = EvaluateAFreshScript(engine, 0);

        // One script past the ceiling, so the set has had to reset since the one above went in.
        for (var i = 1; i <= Engine.HandlerTreeCacheCeiling; i++)
        {
            EvaluateAFreshScript(engine, i);
        }

        GC.Collect(2, GCCollectionMode.Forced, blocking: true);
        GC.WaitForPendingFinalizers();
        GC.Collect(2, GCCollectionMode.Forced, blocking: true);

        var firstScriptStillReachable = first.IsAlive;
        firstScriptStillReachable.Should().BeFalse("an engine must not go on holding the AST of every script it has ever run");

        // ...and not because the engine itself died.
        GC.KeepAlive(engine);
    }

    /// <summary>
    /// The control, and the reason the test above can be trusted: below the ceiling an evaluated script
    /// <em>is</em> still recorded - that is what the set is for, and it is the state the unbounded engine
    /// never left. Without it, an observation that could not see retention at all would satisfy the
    /// assertion above for the wrong reason.
    /// </summary>
    [Fact]
    public void AnEvaluatedScriptIsStillHeldBelowTheCeiling()
    {
        var engine = new Engine();

        var first = EvaluateAFreshScript(engine, 0);

        // A second script, so the first is no longer merely the most recent thing the engine touched.
        EvaluateAFreshScript(engine, 1);

        GC.Collect(2, GCCollectionMode.Forced, blocking: true);
        GC.WaitForPendingFinalizers();
        GC.Collect(2, GCCollectionMode.Forced, blocking: true);

        var firstScriptStillReachable = first.IsAlive;
        firstScriptStillReachable.Should().BeTrue("below the ceiling the engine still records the script it evaluated");

        GC.KeepAlive(engine);
    }

    /// <summary>
    /// A realm canonicalizes one template object per tagged-template Parse Node, and it used to do so in a
    /// dictionary strong on both ends - so an engine fed a fresh source per operation accumulated a frozen
    /// array and its raw array per call, ~1.35 KB a time, forever (issue #4117).
    /// </summary>
    /// <remarks>
    /// The ceiling that bounds the handler-tree caches is no remedy here, because evicting a <em>live</em>
    /// site is script-visible. What is not observable is losing an object no script holds any more, which is
    /// what this asserts - and then that the site rebuilds a proper frozen template object rather than a
    /// husk, since that rebuild path exists only because the value is weak.
    /// <see cref="ACollectionBetweenEvaluationsDoesNotBreakSiteIdentity"/> is the control.
    /// </remarks>
    [Fact]
    public void ATaggedTemplateObjectNoScriptHoldsIsNotRetainedByTheRealm()
    {
        var engine = new Engine();
        var prepared = Engine.PrepareScript(TaggedTemplateSite);

        var templateObject = RunAndForget(engine, prepared);

        // so that the engine's most recent result is not the template object itself
        engine.Evaluate("1 + 1");

        GC.Collect(2, GCCollectionMode.Forced, blocking: true);
        GC.WaitForPendingFinalizers();
        GC.Collect(2, GCCollectionMode.Forced, blocking: true);

        var stillReachable = templateObject.IsAlive;
        stillReachable.Should().BeFalse("no script holds the template object, so the realm must not either");

        engine.SetValue("rebuilt", engine.Evaluate(prepared));
        engine.Evaluate("rebuilt.length === 2 && rebuilt[0] === 'head' && rebuilt[1] === 'tail' && rebuilt.raw[0] === 'head' && Object.isFrozen(rebuilt)")
            .AsBoolean().Should().BeTrue("a site whose object was collected must rebuild a proper frozen template object");

        GC.KeepAlive(engine);

        // NoInlining so the result cannot stay rooted in the caller's frame across the GC.Collect calls.
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        static WeakReference RunAndForget(Engine engine, Prepared<Script> prepared)
            => new WeakReference(engine.Evaluate(prepared));
    }

    /// <summary>
    /// The control, and the one real hazard of a weak value: a collection between two runs of the same site
    /// must not hand the second run a different object while the first is still held. Without it the test
    /// above would be satisfied by a cache that had simply stopped caching.
    /// </summary>
    [Fact]
    public void ACollectionBetweenEvaluationsDoesNotBreakSiteIdentity()
    {
        var engine = new Engine();
        var prepared = Engine.PrepareScript(TaggedTemplateSite);

        var first = engine.Evaluate(prepared);

        GC.Collect(2, GCCollectionMode.Forced, blocking: true);
        GC.WaitForPendingFinalizers();
        GC.Collect(2, GCCollectionMode.Forced, blocking: true);

        var second = engine.Evaluate(prepared);

        ReferenceEquals(first, second).Should().BeTrue("the template object is still held, so the site must still name it");

        GC.KeepAlive(engine);
    }

    /// <summary>
    /// Why the realm's template map holds a <see cref="WeakReference{T}"/> rather than the
    /// <c>JsArray</c> itself.
    /// </summary>
    /// <remarks>
    /// A <see cref="System.Runtime.CompilerServices.ConditionalWeakTable{TKey, TValue}"/> keeps its value
    /// alive on <em>key</em> reachability, and the key here is a parse node inside a prepared script the host
    /// shares across engines. A table holding the template object directly would therefore have that shared
    /// AST pin the object - and through it the engine and realm that built it - for as long as the host kept
    /// the script. Measured while choosing the shape: holding the array directly leaves 20 of 20 engines
    /// alive here; the weak reference leaves none. Same hazard as
    /// <see cref="SharedPreparedScriptDoesNotRetainEngines"/>, reached through a different table.
    /// </remarks>
    [Fact]
    public void ASharedPreparedScriptWithATaggedTemplateDoesNotRetainEngines()
    {
        var prepared = Engine.PrepareScript("function t(s) { return s; } t`head${1}tail`;");

        const int count = 20;
        var references = new List<WeakReference>(count);
        for (var i = 0; i < count; i++)
        {
            references.Add(EvaluateOnceAndForget(prepared));
        }

        GC.Collect(2, GCCollectionMode.Forced, blocking: true);
        GC.WaitForPendingFinalizers();
        GC.Collect(2, GCCollectionMode.Forced, blocking: true);

        var aliveCount = references.Count(static r => r.IsAlive);
        aliveCount.Should().Be(0, $"{aliveCount} of {count} engines were not collected - the shared site's template object still pins the engine that built it.");

        // The shared script is the subject of the claim, so it has to outlive the collection.
        GC.KeepAlive(prepared);

        // NoInlining so the engine reference cannot be stack-rooted in this frame across the collection.
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        static WeakReference EvaluateOnceAndForget(Prepared<Script> prepared)
        {
            var engine = new Engine();
            engine.Execute(prepared);
            return new WeakReference(engine);
        }
    }

    /// <summary>
    /// One tagged-template site, reached through a function call rather than merely parsed, handing its
    /// template object back as the script's completion value.
    /// </summary>
    private const string TaggedTemplateSite = "function t(s) { return s; } function f() { return t`head${1}tail`; } f();";

    /// <summary>
    /// Parses and runs a script nothing else names, handing back a weak reference to its AST and keeping
    /// no strong one. <c>NoInlining</c> so the prepared script cannot stay rooted in the caller's frame
    /// across the GC.Collect calls.
    /// </summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static WeakReference EvaluateAFreshScript(Engine engine, int ordinal)
    {
        var prepared = Engine.PrepareScript("1 + " + ordinal);
        engine.Execute(prepared);
        return new WeakReference(prepared.Program);
    }

    /// <summary>
    /// Only ever used by <see cref="NestedTypeAccessDoesNotRetainEngines"/>: the accessor cache is
    /// process-wide, so a type another test also resolves would let that test's engine take the blame.
    /// </summary>
    private sealed class NestedTypeLeakHolder
    {
        public sealed class Inner
        {
        }
    }

    private static void Collect()
    {
        GC.Collect(2, GCCollectionMode.Forced, blocking: true);
        GC.WaitForPendingFinalizers();
        GC.Collect(2, GCCollectionMode.Forced, blocking: true);
    }

    private static long CurrentlyUsedMemory()
    {
        // Just try to ensure that everything possible gets collected.
        GC.Collect(2, GCCollectionMode.Forced, blocking: true);
        return GC.GetTotalMemory(forceFullCollection: true);
    }

    private static string BytesToString(long bytes)
        => $"{(bytes / 1024.0 / 1024.0),6:0.0} MB";
}
