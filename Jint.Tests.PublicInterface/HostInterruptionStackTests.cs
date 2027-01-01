#nullable enable

using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Jint.Native;
using Jint.Native.Object;
using Jint.Runtime;
using Jint.Runtime.Interop;

namespace Jint.Tests.PublicInterface;

/// <summary>
/// An exception that script cannot catch, on its way out of a recursion that settles a promise, closes an iterator or goes
/// through a call into the host at every level. Each level lets the exception go on. Done from inside its <c>catch</c>, that keeps every frame below on the
/// stack, and the exception ends the process at a depth the script itself is far away from. Done by throwing it again after
/// the handler, it copies the stack trace, and one exception takes a gigabyte at 1,000 levels.
/// </summary>
/// <remarks>
/// A stack overflow cannot fail a test, it ends the test run. So the threads here have far more stack than even that needs,
/// and the tests compare how much of it is used.
/// </remarks>
[CollectionDefinition(nameof(HostInterruptionStackTests), DisableParallelization = true)]
[Collection(nameof(HostInterruptionStackTests))]
public class HostInterruptionStackTests
{
    /// <summary>
    /// Fewer levels ended the process on a stack of 1 MB: 130 for the <c>then</c> getter, 140 for the async generator.
    /// </summary>
    private const int Depth = 200;

    /// <summary>
    /// A script with a function <c>descend(n)</c>, which calls itself through the engine and runs <c>stop()</c> when
    /// <c>n</c> is 0.
    /// </summary>
    public sealed record Shape(string Name, string Script, string Run = "descend(depth);")
    {
        /// <summary>
        /// <paramref name="step"/> calls <c>descend(n - 1)</c>, or takes <c>steps(n)</c> or <c>iterator(n)</c>, whose
        /// <c>next</c> does.
        /// </summary>
        internal static Shape Of(string name, string step, string before = "", Action<Options>? configure = null)
            => new(name, $"{before} function descend(n) {{ if (n === 0) return stop(); {step} }}") { Configure = configure };

        /// <summary>
        /// Iterators around one whose <c>next</c> stops, so with no script between them. <paramref name="link"/> puts one
        /// around <c>inner</c>. <see cref="HostNestedIteratorHelperTests"/> has the iterator helpers.
        /// </summary>
        internal static Shape Chain(string name, string link) => new(name, $$"""
            function descend(n) {
                let i = { __proto__: Iterator.prototype, next() { stop(); return { done: true }; } };
                for (; n > 0; n--) { const inner = i; i = {{link}}; }
                i.next();
            }
            """);

        internal Action<Options>? Configure { get; private init; }

        public override string ToString() => Name;
    }

    private static readonly Shape[] _shapes =
    [
        new("then getter", """
            function descend(n) {
                if (n === 0) return stop();
                new Promise(resolve => { resolve({ get then() { descend(n - 1); } }); });
            }
            """),
        new("next of an async generator", """
            function descend(n) {
                if (n === 0) return stop();
                (async function* () { descend(n - 1); })().next();
            }
            """),
        new("next of an async generator that delegates", """
            function descend(n) {
                if (n === 0) return stop();
                const inner = { [Symbol.asyncIterator]() { return this; }, next() { descend(n - 1); return { done: true }; } };
                (async function* () { yield* inner; })().next();
            }
            """),
        new("next of an async generator that has ended", """
            var left = 0;
            var ended = (async function* () { })();
            ended.return();
            Object.defineProperty(Object.prototype, 'then', {
                get() {
                    const n = left;
                    left = 0;
                    if (n > 0 && this.done) descend(n - 1);
                },
            });
            function descend(n) {
                if (n === 0) return stop();
                left = n;
                ended.next();
            }
            """),
        new("return of an async generator that has not started", """
            function descend(n) {
                if (n === 0) return stop();
                (async function* () { })().return(descendsWhenAwaited(n));
            }
            """),
        new("return of an async generator at a yield", """
            var waiting = [];
            for (let i = 0; i <= depth; i++) {
                waiting[i] = (async function* () { yield 1; })();
                waiting[i].next();
            }
            function descend(n) {
                if (n === 0) return stop();
                waiting[n].return(descendsWhenAwaited(n));
            }
            """),
        new("throw of an async generator that delegates", """
            var waiting = [];
            for (let i = 0; i <= depth; i++) {
                const inner = {
                    [Symbol.asyncIterator]() { return this; },
                    next() { return { value: 1, done: false }; },
                    throw() { descend(i - 1); return { done: true }; },
                };
                waiting[i] = (async function* () { yield* inner; })();
                waiting[i].next();
            }
            function descend(n) {
                if (n === 0) return stop();
                waiting[n].throw(1);
            }
            """),
        new("throw of an async generator whose delegate has no throw", """
            var waiting = [];
            for (let i = 0; i <= depth; i++) {
                const inner = {
                    [Symbol.asyncIterator]() { return this; },
                    next() { return { value: 1, done: false }; },
                    return() { descend(i - 1); return { }; },
                };
                waiting[i] = (async function* () { yield* inner; })();
                waiting[i].next();
            }
            function descend(n) {
                if (n === 0) return stop();
                waiting[n].throw(1);
            }
            """),
        new("disposal of an async function", """
            async function disposes(n) { await using r = { [Symbol.asyncDispose]() { descend(n - 1); } }; }
            function descend(n) { if (n === 0) return stop(); disposes(n); }
            """),
        new("disposal of an async function after a throw", """
            async function disposes(n) { await using r = { [Symbol.asyncDispose]() { descend(n - 1); } }; throw 1; }
            function descend(n) { if (n === 0) return stop(); disposes(n); }
            """),
        new("disposal of an async generator", """
            async function* disposes(n) { await using r = { [Symbol.asyncDispose]() { descend(n - 1); } }; }
            function descend(n) { if (n === 0) return stop(); disposes(n).next(); }
            """),
        new("module that a deferred import evaluates", "", Run: ""),

        Shape.Of("Array.from, step", "Array.from(steps(n));"),
        Shape.Of("Array.from, mapper", "Array.from([1], () => descend(n - 1));"),
        Shape.Of("Array.from of a subclass, mapper", "A.from([1], () => descend(n - 1));", "class A extends Array { }"),
        Shape.Of("typed array, step", "new Uint8Array(steps(n));"),
        Shape.Of("Map, step", "new Map(steps(n));"),
        Shape.Of("Map, getter of an entry", "new Map([{ 0: 1, get 1() { descend(n - 1); } }]);"),
        Shape.Of("Map, set", "new M([[1, () => descend(n - 1)]]);", "class M extends Map { set(key, value) { value(); } }"),
        Shape.Of("WeakMap, step", "new WeakMap(steps(n));"),
        Shape.Of("Set, step", "new Set(steps(n));"),
        Shape.Of("Set, add", "new S([() => descend(n - 1)]);", "class S extends Set { add(value) { value(); } }"),
        Shape.Of("WeakSet, step", "new WeakSet(steps(n));"),
        Shape.Of("WeakSet, add", "new S([() => descend(n - 1)]);", "class S extends WeakSet { add(value) { value(); } }"),
        Shape.Of("Object.fromEntries, step", "Object.fromEntries(steps(n));"),
        Shape.Of("Object.groupBy, callback", "Object.groupBy([1], () => descend(n - 1));"),
        Shape.Of("Map.groupBy, callback", "Map.groupBy([1], () => descend(n - 1));"),
        Shape.Of("Math.sumPrecise, step", "Math.sumPrecise(steps(n));"),
        Shape.Of("Intl.ListFormat, step", "new Intl.ListFormat('en').format(steps(n));"),
        Shape.Of("Promise.all, step", "Promise.all(steps(n));"),
        Shape.Of("spread, step", "[...steps(n)];"),
        Shape.Of("call with a spread, step", "Math.max(...steps(n));"),

        Shape.Of("for-of, closed", "for (const f of closes(() => descend(n - 1))) f();"),
        Shape.Of("for-of in a generator, closed", "(function* () { for (const f of closes(() => descend(n - 1))) f(); })().next();"),
        Shape.Of("Array.from, closed", "Array.from(closes(1), () => descend(n - 1));"),
        Shape.Of("Set, closed", "new S(closes(() => descend(n - 1)));", "class S extends Set { add(value) { value(); } }"),
        Shape.Of("array pattern, closed", "const [x = descend(n - 1)] = closes(undefined);"),
        Shape.Of("array pattern in a generator, closed", "(function* () { let x; [x = descend(n - 1)] = closes(undefined); })().next();"),
        Shape.Of("array pattern of a parameter, closed", "(([x = descend(n - 1)]) => { })(closes(undefined));"),
        Shape.Of("map, closed", "Iterator.from(closes(1)).map(() => descend(n - 1)).next();"),
        Shape.Of("forEach of an iterator, closed", "Iterator.from(closes(1)).forEach(() => descend(n - 1));"),
        Shape.Of("take, limit, closed", "Iterator.prototype.take.call(closes(1), { valueOf() { descend(n - 1); return 1; } });"),
        Shape.Of("Iterator.zip, closed", "Iterator.zip([closes(1), steps(n)]).next();"),
        Shape.Of("Iterator.zip, opening an iterable, closed", "Iterator.zip([closes(1), { [Symbol.iterator]() { descend(n - 1); return [].values(); } }]);"),

        Shape.Of("array pattern, step", "const [x] = steps(n);"),
        Shape.Of("array pattern, step of an elision", "const [,] = steps(n);"),
        Shape.Of("array pattern, step of a rest", "const [...x] = steps(n);"),
        Shape.Of("array pattern, step of an assignment", "let x; [x] = steps(n);"),
        Shape.Of("array pattern, initializer for an array", "const [x = descend(n - 1)] = [];"),
        Shape.Of("array pattern, initializer for an iterator", "const [x = descend(n - 1)] = new Set();"),
        Shape.Of("array pattern, setter", "[{ set x(value) { descend(n - 1); } }.x] = [1];"),
        Shape.Of("array pattern in a generator, step of a rest", "const g = (function* () { let x, y; [x = yield, ...y] = steps(n); })(); g.next(); g.next();"),
        Shape.Of("array pattern of a parameter, step", "(([x]) => { })(steps(n));"),
        Shape.Of("array pattern of a parameter, initializer", "(([x = descend(n - 1)]) => { })(new Set());"),

        Shape.Of("yield*, next", "(function* () { yield* steps(n); })().next();"),
        Shape.Of("yield*, throw", "const g = delegates({ throw() { descend(n - 1); return { done: true }; } }); g.next(); g.throw(1);"),
        Shape.Of("yield*, return", "const g = delegates({ return() { descend(n - 1); return { done: true }; } }); g.next(); g.return(1);"),

        Shape.Of("map, callback", "[1].values().map(() => descend(n - 1)).next();"),
        Shape.Of("filter, callback", "[1].values().filter(() => descend(n - 1)).next();"),
        Shape.Of("flatMap, callback", "[1].values().flatMap(() => { descend(n - 1); return []; }).next();"),
        Shape.Of("flatMap, step of the inner iterator", "[1].values().flatMap(() => steps(n)).next();"),
        Shape.Of("flatMap, return of the inner iterator", "const h = [1].values().flatMap(() => endless({ return() { descend(n - 1); return { }; } })); h.next(); h.return();"),
        Shape.Of("forEach of an iterator, callback", "[1].values().forEach(() => descend(n - 1));"),
        Shape.Of("some of an iterator, callback", "[1].values().some(() => descend(n - 1));"),
        Shape.Of("every of an iterator, callback", "[1].values().every(() => descend(n - 1));"),
        Shape.Of("find of an iterator, callback", "[1].values().find(() => descend(n - 1));"),
        Shape.Of("reduce of an iterator, callback", "[1].values().reduce(() => descend(n - 1), 0);"),
        Shape.Of("join of an iterator, separator", "[1].values().join({ toString() { descend(n - 1); return ''; } });"),
        Shape.Of("join of an iterator, value", "[{ toString() { descend(n - 1); return ''; } }].values().join();"),
        Shape.Of("map, step", "iterator(n).map(x => x).next();"),
        Shape.Of("take, step", "iterator(n).take(1).next();"),
        Shape.Of("take, limit", "[1].values().take({ valueOf() { descend(n - 1); return 1; } });"),
        Shape.Of("drop, step", "iterator(n).drop(1).next();"),
        Shape.Of("drop, limit", "[1].values().drop({ valueOf() { descend(n - 1); return 1; } });"),
        Shape.Of("chunks, step", "iterator(n).chunks(1).next();"),
        Shape.Of("windows, step", "iterator(n).windows(1).next();"),

        Shape.Of("Iterator.concat, step", "Iterator.concat(steps(n)).next();"),
        Shape.Of("Iterator.zip, step of the iterables", "Iterator.zip(steps(n));"),
        Shape.Of("Iterator.zip, opening an iterable", "Iterator.zip([{ [Symbol.iterator]() { descend(n - 1); return [].values(); } }]);"),
        Shape.Of("Iterator.zip, step of the padding", "Iterator.zip([[1]], { mode: 'longest', padding: steps(n) });"),
        Shape.Of("Iterator.zip, step", "Iterator.zip([steps(n)]).next();"),
        Shape.Of("Iterator.zip in strict mode, step", "Iterator.zip([[], steps(n)], { mode: 'strict' }).next();"),
        Shape.Of("Iterator.zipKeyed, getter", "Iterator.zipKeyed({ get a() { descend(n - 1); return [1]; } });"),
        Shape.Of("Iterator.zipKeyed, getter of the padding", "Iterator.zipKeyed({ a: [1] }, { mode: 'longest', padding: { get a() { descend(n - 1); } } });"),

        Shape.Chain("chain of yield*", "(function* () { yield* inner; })()"),
        Shape.Chain("chain of for-of in generators", "(function* () { for (const x of inner) yield x; })()"),
        Shape.Chain("chain of yield* in async generators", "(async function* () { yield* inner; })()"),

        Shape.Of("sort, comparer", "[2, 1].sort(() => descend(n - 1));"),
        Shape.Of("sort, conversion", "[{ toString() { descend(n - 1); return ''; } }, 1].sort();"),
        Shape.Of("sort of a typed array, comparer", "new Uint8Array([2, 1]).sort(() => descend(n - 1));"),
        Shape.Of("host sequence, step", "for (const x of numbers(() => descend(n - 1))) { }"),
#if NET8_0_OR_GREATER

        // On the .NET Framework all of these go through reflection, which wraps the exception at every level by itself.
        Shape.Of("delegate", "run(() => descend(n - 1));"),
        Shape.Of("delegate with two parameters", "run2(1, () => descend(n - 1));"),
        Shape.Of("delegate with three parameters", "run3(1, 2, () => descend(n - 1));"),
        Shape.Of("delegate by reflection", "runHidden(null, () => descend(n - 1));"),
        Shape.Of("method", "host.Run(() => descend(n - 1));"),
        Shape.Of("method with overloads", "host.Overloaded(() => descend(n - 1));"),
        Shape.Of("method with an optional parameter", "host.Optional(() => descend(n - 1));"),
        Shape.Of("generic method", "host.Generic(1, () => descend(n - 1));"),
        Shape.Of("static method", "Host.RunStatic(() => descend(n - 1));"),
        Shape.Of("constructor", "new Host(() => descend(n - 1));"),
        Shape.Of("operator", "new Host(null, () => descend(n - 1)) + host;", configure: static options => options.Interop.AllowOperatorOverloading = true),
        Shape.Of("getter", "host.Callback = () => descend(n - 1); host.Value;"),
        Shape.Of("setter", "host.Setter = () => descend(n - 1);"),
        Shape.Of("indexer", "host.Callback = () => descend(n - 1); bag.x;"),
        Shape.Of("setter of a converted object", "host.Take({ Run: once(() => descend(n - 1)) });"),
        Shape.Of("constructor of a converted object", "whenCreated(once(() => descend(n - 1))); host.Take({ });"),
        Shape.Of("constructor of a struct", "whenCreated(once(() => descend(n - 1))); new Value();"),
        Shape.Of("length of a collection", "counted(once(() => descend(n - 1))).length;"),
        Shape.Of("dictionary, get", "entries('TryGetValue', once(() => descend(n - 1))).x;"),
        Shape.Of("dictionary, has", "'x' in entries('ContainsKey', once(() => descend(n - 1)));"),
        Shape.Of("dictionary, set", "entries('Item', once(() => descend(n - 1))).x = null;"),
        Shape.Of("dictionary, set with a number as the key", "numberedEntries('Item', once(() => descend(n - 1)))[1] = null;"),
        Shape.Of("dictionary, delete", "delete entries('Remove', once(() => descend(n - 1))).x;"),
        Shape.Of("dictionary, keys", "Object.keys(entries('Keys', once(() => descend(n - 1))));"),
        Shape.Of("for-of, closed by an enumerator", "for (const x of enumerable(() => stop())) descend(n - 1);"),
        Shape.Of("Array.from, closed by an enumerator", "Array.from(enumerable(() => stop()), () => descend(n - 1));"),
        Shape.Of("array pattern, closed by an enumerator", "const [{ x = descend(n - 1) }] = enumerable(() => stop());"),
        Shape.Of("proxy handler", "host.Callback = () => descend(n - 1); trapped.x;"),
        Shape.Of("function of the host", "hostFunction(() => descend(n - 1));"),
        Shape.Of("script that the host runs", "globalThis.next = () => descend(n - 1); evaluate('next();');"),
        Shape.Of("script that the host runs, with a memory limit", "globalThis.next = () => descend(n - 1); evaluate('next();');", configure: LimitMemory),
        Shape.Of("delegate, with an exception handler", "run(() => descend(n - 1));", configure: HandleOtherExceptions),
        Shape.Of("method, with an exception handler", "host.Run(() => descend(n - 1));", configure: HandleOtherExceptions),
        Shape.Of("proxy handler, with an exception handler", "host.Callback = () => descend(n - 1); trapped.x;", configure: HandleOtherExceptions),
        Shape.Of("function of the host, with an exception handler", "hostFunction(() => descend(n - 1));", configure: HandleOtherExceptions),
#endif
    ];

    private static void LimitMemory(Options options) => options.LimitMemory(2_000_000_000);

    /// <summary>The handler refuses the exception of these tests, as it is not one of those that it takes.</summary>
    private static void HandleOtherExceptions(Options options)
        => options.Interop.ExceptionHandler = static exception => exception is FormatException;

    public static MatrixTheoryData<Interruption, Shape> TheExceptionNeedsNoMoreStackThanTheScriptCases => new(InterruptibleEngine.Interruptions, _shapes);

    [Theory]
    [MemberData(nameof(TheExceptionNeedsNoMoreStackThanTheScriptCases))]
    public void TheExceptionNeedsNoMoreStackThanTheScript(Interruption interruption, Shape shape)
        => CompareTheStack(interruption, shape);

    private static void CompareTheStack(Interruption interruption, Shape shape, Exception? thrown = null)
    {
        DedicatedThread.Run(
            () =>
            {
                // The first round compiles methods, which needs stack of its own.
                Descend(interruption, shape, passes: true);
                Descend(interruption, shape, passes: false, thrown);

                var script = Descend(interruption, shape, passes: true);
                var exception = Descend(interruption, shape, passes: false, thrown);

                TestContext.Current.TestOutputHelper!.WriteLine($"STACK {shape} | {interruption} {thrown?.GetType().Name} | {script} | {exception}");
                exception.Should().BeLessThan(2 * script);
            },
            maxStackSize: DedicatedThread.LargeStackSize);
    }

#if NET8_0_OR_GREATER
    /// <summary>Those that call the host. A dictionary takes an <see cref="ArgumentException"/> for an answer.</summary>
    public static TheoryData<Shape> AnArgumentExceptionNeedsNoMoreStackThanTheScriptCases =>
        [.. _shapes.SkipWhile(static x => x.Name != "delegate").Where(static x => !x.Name.StartsWith("dictionary", StringComparison.Ordinal))];

    /// <summary>
    /// Reflection reports arguments that do not fit with an <see cref="ArgumentException"/>, so the engine looks closer at one.
    /// </summary>
    [Theory]
    [MemberData(nameof(AnArgumentExceptionNeedsNoMoreStackThanTheScriptCases))]
    public void AnArgumentExceptionNeedsNoMoreStackThanTheScript(Shape shape)
        => CompareTheStack(Interruption.HostException, shape, new ArgumentException("of the host"));

    /// <summary>Only a limit of Jint passes these. Any other exception means that the member has no value to give.</summary>
    public static TheoryData<Shape> ALimitInAMemberThatMayFailNeedsNoMoreStackThanTheScriptCases =>
    [
        Shape.Of("indexer in front of a property", IndexerInFront),
        Shape.Of("indexer in front of a property, with an exception handler", IndexerInFront, configure: HandleOtherExceptions),
        Shape.Of("conversion operator", ConversionOperator),
        Shape.Of("conversion operator, with an exception handler", ConversionOperator, configure: HandleOtherExceptions),
    ];

    private const string IndexerInFront = "host.Callback = once(() => descend(n - 1)); hiddenBag.Name;";
    private const string ConversionOperator = "whenCreated(once(() => descend(n - 1))); host.Take(source);";

    [Theory]
    [MemberData(nameof(ALimitInAMemberThatMayFailNeedsNoMoreStackThanTheScriptCases))]
    public void ALimitInAMemberThatMayFailNeedsNoMoreStackThanTheScript(Shape shape)
        => CompareTheStack(Interruption.StatementLimit, shape);

    public static MatrixTheoryData<string, int> TheExceptionNeedsLittleMemoryHoweverDeepItComesFromCases => new(["then getter", "next of an async generator", "disposal of an async function"], [1_000, 4_000]);

    /// <summary>
    /// With <c>MaxExecutionStackCount</c>, a recursion goes on over many threads and can be far deeper. An error for each
    /// level, or a copy of the stack trace, then takes memory that grows with the square of the depth.
    /// </summary>
    [Theory]
    [MemberData(nameof(TheExceptionNeedsLittleMemoryHoweverDeepItComesFromCases))]
    public void TheExceptionNeedsLittleMemoryHoweverDeepItComesFrom(string name, int depth)
    {
        var engine = InterruptibleEngine.Create(
            Interruption.HostException,
            static options => options.Constraints.MaxExecutionStackCount = 100_000);
        engine.Execute(_shapes.Single(x => x.Name == name).Script);
        engine.Execute("state.passes = true; descend(10); state.passes = false;");

        var before = GC.GetTotalAllocatedBytes(precise: true);
        Record.Exception(() => engine.Execute($"descend({depth});")).ShouldBeTheInterruption(Interruption.HostException);
        var allocated = (GC.GetTotalAllocatedBytes(precise: true) - before) / (1024 * 1024);

        TestContext.Current.TestOutputHelper!.WriteLine($"MEMORY {name} | {depth} | {allocated} MB");

        // How many threads the recursion takes varies, and the memory with it: up to 45 and 280 MB. An exception that is
        // thrown again after each handler takes 1,010 MB for 1,000 levels, and an error for each level 1,100 MB for 4,000.
        allocated.Should().BeLessThan(500);
    }
#endif

    /// <summary>
    /// The bytes of stack that the recursion needs, with or without an interruption at its end. That is
    /// <paramref name="thrown"/> if there is one.
    /// </summary>
    private static long Descend(Interruption interruption, Shape shape, bool passes, Exception? thrown = null)
    {
        Converted.Created = null;
        var engine = InterruptibleEngine.Create(interruption, options =>
        {
            if (interruption == Interruption.StatementLimit)
            {
                options.MaxStatements(20_000);
            }

            shape.Configure?.Invoke(options);
        });
        engine.Execute($$"""
            const depth = {{Depth}};
            state.passes = {{(passes ? "true" : "false")}};
            function descendsWhenAwaited(n) {
                return Object.defineProperty(Promise.resolve(1), 'constructor', { get() { descend(n - 1); return Promise; } });
            }
            function steps(n) { return { [Symbol.iterator]() { return this; }, next() { descend(n - 1); return { done: true }; } }; }
            function iterator(n) { return { __proto__: Iterator.prototype, next() { descend(n - 1); return { done: true }; } }; }
            function endless(methods) { return { [Symbol.iterator]() { return this; }, next() { return { done: false }; }, ...methods }; }
            function* delegates(methods) { yield* endless(methods); }
            function closes(value) {
                let left = 1;
                return { [Symbol.iterator]() { return this; }, next() { return { value, done: left-- === 0 }; }, return() { stop(); return { }; } };
            }

            // The engine can call a member of the host more than once for one operation.
            function once(f) { return () => { const g = f; f = () => { }; g(); }; }
            """);
        if (thrown is not null)
        {
            engine.SetValue("interrupt", new Action(() => throw thrown));
        }

        engine.SetValue("numbers", new Func<Action, IEnumerable<int>>(Numbers));
        engine.SetValue("enumerable", new Func<Action, IEnumerable<object>>(OneValue));
        engine.SetValue("evaluate", new Action<string>(script => engine.Execute(script)));
        engine.SetValue("run", new Action<Action>(static x => x()));
        engine.SetValue("run2", new Action<int, Action>(static (_, x) => x()));
        engine.SetValue("runHidden", new Action<Hidden?, Action>(static (_, x) => x()));
        engine.SetValue("run3", new Action<int, int, Action>(static (_, _, x) => x()));
        var host = new Host();
        engine.SetValue("host", host);
        engine.SetValue("bag", new Bag(host));
        engine.SetValue("hiddenBag", new HiddenBag(host));
        engine.SetValue("source", new Source());
        engine.SetValue("Host", typeof(Host));
        engine.SetValue("Value", typeof(Value));
        engine.SetValue("whenCreated", new Action<Action>(static x => Converted.Created = x));
        engine.SetValue("counted", new Func<Action, object>(static x => new Counted(x)));
        engine.SetValue("entries", new Func<string, Action, object>(static (member, x) => new Entries<string>("x", member, x)));
        engine.SetValue("numberedEntries", new Func<string, Action, object>(static (member, x) => new Entries<int>(1, member, x)));
        engine.SetValue("trapped", engine.Advanced.CreateProxy(new JsObject(engine), new Trap(host)));
        engine.SetValue("hostFunction", new ClrFunction(engine, "callback", static (_, arguments) => arguments[0].Call()));
        engine.Execute(shape.Script);

        engine.Modules.Add("m0", "stop(); export const v = 1;");
        for (var i = 1; i <= Depth; i++)
        {
            engine.Modules.Add($"m{i}", $"import defer * as next from 'm{i - 1}'; next.v; export const v = 1;");
        }

        Exception? failure = null;
        var used = StackUse.Of(() => failure = Record.Exception(() =>
        {
            if (shape.Run.Length > 0)
            {
                engine.Execute(shape.Run);
            }
            else
            {
                engine.Modules.Import($"m{Depth}");
            }
        }));

        // What a dictionary of the host throws reaches the host in this.
        failure = failure is TargetInvocationException ? failure.InnerException : failure;

        if (passes)
        {
            failure.Should().BeNull();
        }
        else if (thrown is not null)
        {
            failure.Should().BeSameAs(thrown);
        }
        else
        {
            failure.ShouldBeTheInterruption(interruption);
        }

        return used;
    }

    private static IEnumerable<int> Numbers(Action before)
    {
        before();
        yield return 1;
    }

    /// <summary>One value, from an enumerator that calls <paramref name="disposed"/> when it is disposed.</summary>
    private static IEnumerable<object> OneValue(Action disposed)
    {
        try
        {
            yield return new Counted(static () => { });
        }
        finally
        {
            disposed();
        }
    }

    /// <summary>The engine cannot compile a call with a type that only this class sees.</summary>
    private sealed class Hidden;

    public sealed class Host
    {
        public Host() { }
        public Host(Action x) => x();
        public Host(object? _, Action x) => Callback = x;

        public Action Callback { get; set; } = static () => { };
        public int Value { get { Callback(); return 1; } }
        public Action Setter { set => value(); }

        public void Run(Action x) => x();
        public void Overloaded(int _) { }
        public void Overloaded(Action x) => x();
        public void Optional(Action x, int _ = 1) => x();
        public void Generic<T>(T _, Action x) => x();
        public static void RunStatic(Action x) => x();
        public void Take(Converted _) { }

        public static int operator +(Host left, Host _) => left.Value;
    }

    public sealed class Bag(Host host)
    {
        public int this[string _] => host.Value;
    }

    /// <summary>The engine calls it by reflection, as it does a type that only this class sees.</summary>
    private sealed class HiddenBag(Host host)
    {
        public object? this[string _] { get { host.Callback(); return null; } }
        public int Name => 1;
    }

    public sealed class Source
    {
        public static implicit operator Converted(Source _) => new();
    }

    /// <summary>The engine makes one from an object of the script.</summary>
    public sealed class Converted
    {
        [ThreadStatic]
        internal static Action? Created;

        public Converted() => Created?.Invoke();

        public Action Run { set => value(); }
    }

    public readonly struct Value
    {
        public Value() => Converted.Created?.Invoke();
    }

    /// <summary>The engine asks an <see cref="ICollection"/> itself, and one that is only generic through reflection.</summary>
    private sealed class Counted(Action x) : IReadOnlyCollection<int>
    {
        public int Count { get { x(); return 1; } }
        public IEnumerator<int> GetEnumerator() => throw new NotSupportedException();
        IEnumerator IEnumerable.GetEnumerator() => throw new NotSupportedException();
    }

    /// <summary>A dictionary with one entry, which calls <paramref name="x"/> in the member named <paramref name="calls"/>.</summary>
    private sealed class Entries<T>(T key, string calls, Action x) : IDictionary<T, Hidden?> where T : notnull
    {
        public Hidden? this[T _] { get => null; set => Answer(); }
        public ICollection<T> Keys => Answer() ? [key] : [];
        public ICollection<Hidden?> Values => [null];
        public int Count => 1;
        public bool IsReadOnly => false;
        public bool ContainsKey(T _) => Answer();
        public bool Remove(T _) => Answer();

        public bool TryGetValue(T _, out Hidden? value)
        {
            value = null;
            return Answer();
        }

        private bool Answer([CallerMemberName] string member = "")
        {
            if (member == calls)
            {
                x();
            }

            return true;
        }

        public void Add(T _, Hidden? value) => throw new NotSupportedException();
        public void Add(KeyValuePair<T, Hidden?> item) => throw new NotSupportedException();
        public void Clear() => throw new NotSupportedException();
        public bool Contains(KeyValuePair<T, Hidden?> item) => throw new NotSupportedException();
        public void CopyTo(KeyValuePair<T, Hidden?>[] array, int arrayIndex) => throw new NotSupportedException();
        public bool Remove(KeyValuePair<T, Hidden?> item) => throw new NotSupportedException();
        public IEnumerator<KeyValuePair<T, Hidden?>> GetEnumerator() => throw new NotSupportedException();
        IEnumerator IEnumerable.GetEnumerator() => throw new NotSupportedException();
    }

    private sealed class Trap(Host host) : ProxyHandler
    {
        public override JsValue? Get(ObjectInstance target, JsValue property, JsValue receiver) => host.Value;
    }

    private static class StackUse
    {
        /// <summary>Less than <see cref="DedicatedThread.LargeStackSize"/>, and far more than any run here needs.</summary>
        private const int Size = 12 * 1024 * 1024;

        /// <summary>The bytes of stack below this call that <paramref name="action"/> has written to.</summary>
        internal static long Of(Action action)
        {
            var area = Clear();
            action();

            var untouched = 0;
            while (untouched < Size && Marshal.ReadInt64(area, untouched) == 0)
            {
                untouched += sizeof(long);
            }

            return Size - untouched;
        }

        /// <summary>Fills the stack below the caller with zeros, and returns the lowest address.</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static IntPtr Clear()
        {
            Span<byte> area = stackalloc byte[Size];
            area.Clear();
            return Unsafe.ByteOffset(ref Unsafe.NullRef<byte>(), ref MemoryMarshal.GetReference(area));
        }
    }
}
