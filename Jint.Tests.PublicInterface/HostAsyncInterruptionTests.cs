#nullable enable

using System.Collections;
using Jint.Native;
using Jint.Native.Promise;
using Jint.Runtime;

namespace Jint.Tests.PublicInterface;

/// <summary>
/// What waits for a promise after an exception that script cannot catch, a limit or one of a host function, has ended the
/// job that had to settle it. The host gets the exception, and the promise is rejected with an error that
/// <see cref="JintException.TryGetClrException"/> maps to it, as after a <c>throw</c>.
/// </summary>
/// <remarks>
/// Such a promise used to stay pending for ever, so whoever waited for it waited for <c>PromiseTimeout</c>. Nothing here
/// waits for anything but jobs.
/// </remarks>
public class HostAsyncInterruptionTests
{
    private const string AsyncFunction = "The async function was interrupted.";
    private const string AsyncGenerator = "The async generator was interrupted.";
    private const string PromiseJob = "The promise job was interrupted.";
    private const string Disposal = "The disposal was interrupted.";

    private const string Numbers = "async function* numbers() { yield 1; yield 2; }";

    private const string StopsInDone = """
        var source = {
            __proto__: AsyncIterator.prototype,
            next() { return { get done() { stop(); return true; } }; },
        };
        """;

    private const string StopsInTheSecondStep = """
        var source = {
            __proto__: AsyncIterator.prototype,
            steps: 0,
            next() { if (++this.steps === 2) stop(); return { value: 1, done: this.steps >= 2 }; },
        };
        """;

    /// <summary>
    /// <c>derived</c> calls <c>then</c> so that the promise it returns has functions of script to settle it. A promise that is
    /// derived from that one has none.
    /// </summary>
    private const string SubclassWithFunctionsOfItsOwn = """
        class Mine extends Promise {
            static [Symbol.species] = Promise;
            constructor(executor) {
                super((resolve, reject) => executor(
                    value => { stop(); resolve(value); },
                    reason => { if (reason === 'of script') stop(); reject(reason); }));
            }
        }
        function derived(promise, handler) {
            Object.defineProperty(promise, 'constructor', { value: { [Symbol.species]: Mine } });
            return promise.then(handler);
        }

        """;

    /// <summary>
    /// A script with a function <c>work</c>. It returns a promise, and a job that has to settle this promise, or one that it
    /// waits for, runs <c>stop()</c>.
    /// </summary>
    public sealed record Shape(string Name, string Message, string Script)
    {
        public override string ToString() => Name;
    }

    private static readonly Shape[] _shapes =
    [
        new("async function", AsyncFunction, "async function work() { await null; stop(); }"),
        new("async arrow function", AsyncFunction, "var work = async () => (await null, stop());"),
        new("async method that awaits another", AsyncFunction, """
            var o = { async inner() { await null; stop(); }, async outer() { await this.inner(); } };
            var work = () => o.outer();
            """),
        new("await of a promise whose constructor stops", AsyncFunction, "async function work() { await null; await stopsWhenAwaited(); }"),
        new("for await", AsyncFunction, "async function work() { for await (const x of [Promise.resolve(1)]) stop(); }"),
        new("for await over a generator", AsyncGenerator, """
            async function* numbers() { yield 1; await null; stop(); }
            async function work() { for await (const x of numbers()) { } }
            """),
        new("using", AsyncFunction, "async function work() { await null; using r = { [Symbol.dispose]() { stop(); } }; }"),
        new("using after a throw", AsyncFunction, """
            async function work() {
                await null;
                using r = { [Symbol.dispose]() { stop(); } };
                if (!state.passes) throw new Error('of script');
            }
            """),
        new("await using without another await", AsyncFunction, """
            async function work() {
                await using r = { [Symbol.asyncDispose]() { return stopsWhenAwaited(); } }, first = { async [Symbol.asyncDispose]() { } };
            }
            """),
        new("await using without another await after a throw", AsyncFunction, """
            async function work() {
                await using r = { [Symbol.asyncDispose]() { return stopsWhenAwaited(); } }, first = { async [Symbol.asyncDispose]() { } };
                if (!state.passes) throw new Error('of script');
            }
            """),
        new("await using after an await", AsyncFunction, """
            async function work() {
                await null;
                await using r = { [Symbol.asyncDispose]() { return stopsWhenAwaited(); } }, first = { async [Symbol.asyncDispose]() { } };
            }
            """),
        new("next of a generator", AsyncGenerator, "var work = () => (async function* () { await null; stop(); })().next();"),
        new("next of a generator that disposes", AsyncGenerator, """
            var work = () => (async function* () {
                await using r = { [Symbol.asyncDispose]() { return stopsWhenAwaited(); } }, first = { async [Symbol.asyncDispose]() { } };
            })().next();
            """),
        new("next of a generator that disposes after a throw", AsyncGenerator, """
            var work = () => (async function* () {
                await using r = { [Symbol.asyncDispose]() { return stopsWhenAwaited(); } }, first = { async [Symbol.asyncDispose]() { } };
                if (!state.passes) throw new Error('of script');
            })().next();
            """),
        new("next of a generator that delegates", AsyncGenerator, """
            var inner = { [Symbol.asyncIterator]() { return this; }, async next() { return { get done() { stop(); return true; } }; } };
            var work = () => (async function* () { yield* inner; })().next();
            """),
        new("return of a generator at a yield", AsyncGenerator, """
            function work() { const g = (async function* () { yield 1; })(); g.next(); return g.return(stopsWhenAwaited()); }
            """),
        new("return of a generator that has ended", AsyncGenerator, """
            function work() { const g = (async function* () { await null; })(); g.next(); return g.return(stopsWhenAwaited()); }
            """),
        new("return of a generator that delegates", AsyncGenerator, """
            var inner = {
                [Symbol.asyncIterator]() { return this; },
                async next() { return { value: 1, done: false }; },
                async return() { return { get done() { stop(); return true; } }; },
            };
            function work() { const g = (async function* () { yield* inner; })(); g.next(); return g.return(7); }
            """),
        new("then", PromiseJob, "var work = () => Promise.resolve().then(stop);"),
        new("catch", PromiseJob, "var work = () => Promise.reject(1).catch(stop);"),
        new("finally", PromiseJob, "var work = () => Promise.resolve().finally(stop);"),
        new("then of a subclass", PromiseJob, "class Mine extends Promise { } var work = () => Mine.resolve().then(stop);"),
        new("resolve function of a subclass", PromiseJob, SubclassWithFunctionsOfItsOwn + "var work = () => derived(Promise.resolve(1), x => x);"),
        new("resolve function of a subclass without a handler", PromiseJob, SubclassWithFunctionsOfItsOwn + "var work = () => derived(Promise.resolve(1));"),
        new("reject function of a subclass", PromiseJob, SubclassWithFunctionsOfItsOwn + "var work = () => derived(state.passes ? Promise.resolve(1) : Promise.reject('of script'));"),
        new("reject function of a subclass after a throw", PromiseJob, SubclassWithFunctionsOfItsOwn + """
            var work = () => derived(Promise.resolve(1), x => { if (!state.passes) throw 'of script'; });
            """),
        new("thenable", PromiseJob, "var work = () => Promise.resolve({ then(resolve) { stop(); resolve(1); } });"),
        new("then getter of a result", PromiseJob, "var work = () => Promise.resolve().then(() => ({ get then() { stop(); } }));"),
        new("then getter of the result of an async function", PromiseJob, "async function work() { await null; return { get then() { stop(); } }; }"),
        new("Promise.all", PromiseJob, "var work = () => Promise.all([1, Promise.resolve().then(stop)]);"),
        new("AsyncDisposableStack", Disposal, """
            function work() {
                const stack = new AsyncDisposableStack();
                stack.defer(stopsWhenAwaited);
                stack.defer(async () => { });
                return stack.disposeAsync();
            }
            """),
        new("Array.fromAsync", PromiseJob, "var work = () => Array.fromAsync([1], stop);"),
        new("Array.fromAsync that awaits what the mapper answered", PromiseJob, "var work = () => Array.fromAsync([1], stopsWhenAwaited);"),
        new("Array.fromAsync of an async iterator", PromiseJob, $"{StopsInDone} var work = () => Array.fromAsync(source);"),
        new("Array.fromAsync of an async iterator that stops later", PromiseJob, $"{StopsInTheSecondStep} var work = () => Array.fromAsync(source);"),
        new("Array.fromAsync of an array-like", PromiseJob, "var work = () => Array.fromAsync({ length: 1, 0: 1 }, stop);"),
        new("Array.fromAsync of an array-like that stops later", PromiseJob, "var work = () => Array.fromAsync({ length: 2, 0: 1, get 1() { stop(); } });"),
        new("next of a map helper", PromiseJob, $"{Numbers} var work = () => numbers().map(stop).next();"),
        new("next of a map helper that awaits what the mapper answered", PromiseJob, $"{Numbers} var work = () => numbers().map(stopsWhenAwaited).next();"),
        new("next of a filter helper", PromiseJob, $"{Numbers} var work = () => numbers().filter(stop).next();"),
        new("next of a filter helper that takes another step", PromiseJob, $"{StopsInTheSecondStep} var work = () => source.filter(() => false).next();"),
        new("next of a take helper", PromiseJob, $"{StopsInDone} var work = () => source.take(1).next();"),
        new("next of a drop helper", PromiseJob, $"{StopsInTheSecondStep} var work = () => source.drop(1).next();"),
        new("next of a flatMap helper", PromiseJob, $"{Numbers} var work = () => numbers().flatMap(x => {{ stop(); return [x]; }}).next();"),
        new("next of a flatMap helper with an inner iterator", PromiseJob, $"{Numbers} {StopsInTheSecondStep} var work = () => numbers().flatMap(() => source.drop(1)).next();"),
        new("return of a flatMap helper", PromiseJob, """
            var source = {
                __proto__: AsyncIterator.prototype,
                next() { return { value: 1, done: false }; },
                return() { stop(); return { }; },
            };
            function work() { const helper = source.flatMap(() => [1, 2]); return helper.next().then(() => helper.return()); }
            """),
        new("reduce", PromiseJob, $"{Numbers} var work = () => numbers().reduce(stop);"),
        new("toArray", PromiseJob, $"{StopsInTheSecondStep} var work = () => source.toArray();"),
        new("forEach", PromiseJob, $"{Numbers} var work = () => numbers().forEach(stop);"),
        new("forEach that awaits what the callback answered", PromiseJob, $"{Numbers} var work = () => numbers().forEach(stopsWhenAwaited);"),
        new("some", PromiseJob, $"{Numbers} var work = () => numbers().some(stop);"),
        new("every", PromiseJob, $"{Numbers} var work = () => numbers().every(stop);"),
        new("find", PromiseJob, $"{Numbers} var work = () => numbers().find(stop);"),
        new(FindThatClosesItsSource, PromiseJob, """
            var source = {
                __proto__: AsyncIterator.prototype,
                next() { return { value: 1, done: false }; },
                return() { stop(); return { }; },
            };
            var work = () => source.find(() => true);
            """),
    ];

    private const string FindThatClosesItsSource = "find that closes its source";

    /// <summary>
    /// Without the close of <c>find</c>: 4.x discards an exception of the host there, and one that a constraint of the host
    /// makes itself, and answers with the value. Only a limit of the engine ends it.
    /// </summary>
    private static readonly Shape[] _shapesThatAHostExceptionEnds = _shapes.Where(x => x.Name != FindThatClosesItsSource).ToArray();

    private static TheoryData<Interruption, Shape> InterruptionsOfTheShapes()
    {
        var data = new TheoryData<Interruption, Shape>();
        foreach (var interruption in InterruptibleEngine.Interruptions)
        {
            foreach (var shape in interruption == Interruption.StatementLimit ? _shapes : _shapesThatAHostExceptionEnds)
            {
                data.Add(interruption, shape);
            }
        }

        return data;
    }

    private static Shape ShapeOf(string name) => _shapes.Single(x => x.Name == name);

    private static Engine CreateEngine(Shape shape, Interruption interruption = Interruption.HostException, Action<Options>? configure = null)
    {
        var engine = InterruptibleEngine.Create(interruption, configure);
        engine.Execute(shape.Script);
        return engine;
    }

    private static Exception? Run(Engine engine, string script) => Record.Exception(() => engine.Execute(script));

    /// <summary>Asks for the outcome of <c>state.promise</c> in a call of its own, and not in a way that could wait.</summary>
    private static Exception? FailureOfThePromise(Engine engine)
    {
        engine.Execute("state.outcome = 'pending'; state.promise.then(() => { state.outcome = 'fulfilled'; }, e => { state.outcome = 'rejected'; state.error = e; });");
        engine.Evaluate("state.outcome").AsString().Should().Be("rejected");
        return Run(engine, "throw state.error;");
    }

    /// <summary>An error with <paramref name="message"/> that stands for <paramref name="original"/>.</summary>
    private static void ShouldStandFor(Exception? failure, Exception? original, string message)
    {
        failure.Should().BeOfType<JavaScriptException>().Which.Message.Should().Be(message);
        JintException.TryGetClrException(failure, out var clrException).Should().BeTrue();
        clrException.Should().BeSameAs(original);
    }

    public static TheoryData<Interruption, Shape> ALaterCallGetsTheErrorCases => InterruptionsOfTheShapes();

    [Theory]
    [MemberData(nameof(ALaterCallGetsTheErrorCases))]
    public void ALaterCallGetsTheError(Interruption interruption, Shape shape)
    {
        var engine = CreateEngine(shape, interruption);

        var failure = Run(engine, "state.promise = work();");
        failure.ShouldBeTheInterruption(interruption);

        ShouldStandFor(FailureOfThePromise(engine), failure, shape.Message);
    }

    public static TheoryData<Shape> ThePromiseIsFulfilledWithoutAnInterruptionCases => new(_shapes);

    /// <summary>The scripts of this fixture have no other fault than the interruption.</summary>
    [Theory]
    [MemberData(nameof(ThePromiseIsFulfilledWithoutAnInterruptionCases))]
    public void ThePromiseIsFulfilledWithoutAnInterruption(Shape shape)
    {
        var engine = CreateEngine(shape);
        engine.Execute("state.passes = true;");

        Run(engine, "work().then(() => { state.outcome = 'fulfilled'; });").Should().BeNull();

        engine.Evaluate("state.outcome").AsString().Should().Be("fulfilled");
    }

    public static TheoryData<Interruption, Shape> AModuleThatWaitsForItFailsCases => InterruptionsOfTheShapes();

    /// <summary>
    /// The module waited when the exception came, so it is the next call in which it fails. It has failed because of the
    /// interruption, so a restore gives it a new start.
    /// </summary>
    [Theory]
    [MemberData(nameof(AModuleThatWaitsForItFailsCases))]
    public void AModuleThatWaitsForItFails(Interruption interruption, Shape shape)
    {
        var engine = CreateEngine(shape, interruption);
        engine.Modules.Add("waits", "await work(); export const v = 1;");
        engine.Modules.Add("needsIt", "import { v } from 'waits'; export const w = v + 1;");
        var snapshot = engine.Advanced.CaptureGlobalSnapshot();

        var failure = Record.Exception(() => engine.Modules.Import("needsIt"));
        failure.ShouldBeTheInterruption(interruption);

        ShouldStandFor(Record.Exception(() => engine.Modules.Import("waits")), failure, shape.Message);
        ShouldStandFor(Record.Exception(() => engine.Modules.Import("needsIt")), failure, shape.Message);

        engine.Advanced.RestoreGlobalSnapshot(snapshot);
        engine.Execute("state.passes = true;");
        engine.Modules.Import("needsIt").Get("w").AsNumber().Should().Be(2);
    }

    public static TheoryData<Shape> OnlyALaterPromiseIsReportedAsAnUnhandledRejectionCases => new(_shapesThatAHostExceptionEnds);

    /// <summary>
    /// The host gets the exception, so it does not hear of the same failure as a rejection that nothing handled, whichever
    /// promise it passes on to. For a promise that fails with the error later, no exception tells the host.
    /// </summary>
    [Theory]
    [MemberData(nameof(OnlyALaterPromiseIsReportedAsAnUnhandledRejectionCases))]
    public void OnlyALaterPromiseIsReportedAsAnUnhandledRejection(Shape shape)
    {
        var engine = CreateEngine(shape);
        var reports = new List<string>();
        engine.Advanced.PromiseRejectionTracker += (_, args) => reports.Add($"{args.Operation} {args.Value}");

        Run(engine, """
            state.promise = work();
            state.derived = state.promise.then(() => 1);
            (async () => { await state.promise; })();
            """).ShouldBeTheInterruption(Interruption.HostException);
        engine.Execute("0");
        reports.RemoveAll(static x => x is "Reject 1" or "Handle 1" or "Reject of script" or "Handle of script");
        reports.Should().BeEmpty("the host has got the exception");

        engine.Execute("state.promise.catch(e => { state.error = e; });");
        reports.Should().BeEmpty("nothing was reported that could be handled now");

        engine.Execute("state.promise.then(() => 1);");
        engine.Execute("Promise.reject(state.error);");
        reports.Should().Equal($"Reject Error: {shape.Message}", $"Reject Error: {shape.Message}");
    }

    /// <summary>
    /// What waited for the interrupted function when the exception came is not reported, however late it fails with the
    /// error, and through whatever of the engine it waited. Nothing of script may stand between the two.
    /// </summary>
    [Theory]
    [InlineData("(async () => { try { await work(); } catch (e) { await later; throw e; } })()")]
    [InlineData("(async () => work())()")]
    [InlineData("(async () => { await (async () => work())(); })()")]
    [InlineData("(async () => { for await (const x of [work()]) { } })()")]
    [InlineData("(async () => { for await (const x of (async function* () { yield work(); })()) { } })()")]
    [InlineData("(async () => { await using r = { async [Symbol.asyncDispose]() { await work(); } }; })()")]
    [InlineData("(async () => { const p = work(); await using r = { async [Symbol.asyncDispose]() { await p; } }; await p; })()")]
    [InlineData("(async function* () { try { await work(); } catch (e) { await later; throw e; } })().next()")]
    [InlineData("(async function* () { yield work(); })().next()")]
    [InlineData("(async function* () { yield* [work()]; })().next()")]
    [InlineData("(async function* () { yield* { [Symbol.asyncIterator]() { return this; }, next: work }; })().next()")]
    [InlineData("(async function* () { })().return(work())")]
    [InlineData("new Promise(resolve => { resolve(work()); })")]
    [InlineData("work().then(() => 1).finally(() => later)")]
    [InlineData("Promise.resolve().then(work)")]
    [InlineData("Promise.all([work(), work()])")]
    [InlineData("Promise.allKeyed({ a: work(), b: work() })")]
    [InlineData("Promise.any([work(), work()])")]
    [InlineData("Promise.race([later, work()])")]
    [InlineData("Promise.allSettled([work(), work()]).then(all => { throw all[0].reason; })")]
    [InlineData("Promise.allSettledKeyed({ a: work(), b: work() }).then(all => { throw all.b.reason; })")]
    [InlineData("Array.fromAsync([work()])")]
    [InlineData("Array.fromAsync({ length: 1, 0: work() })")]
    [InlineData("Array.fromAsync([1], work)")]
    [InlineData("(async function* () { await work(); })().map(x => x).next()")]
    [InlineData("(async function* () { yield 1; })().filter(work).next()")]
    [InlineData("(async function* () { yield 1; })().flatMap(() => ({ [Symbol.asyncIterator]() { return this; }, next: work })).next()")]
    [InlineData("(async function* () { yield 1; })().forEach(work)")]
    [InlineData("(() => { const s = new AsyncDisposableStack(); s.defer(work); return s.disposeAsync(); })()")]
    [InlineData("import('waits')")]
    [InlineData("import('needsIt')")]
    [InlineData("import.defer('needsIt').then(() => 1)")]
    [InlineData("import('stops')")]
    [InlineData("import('stopsAtOnce')")]
    public void WhatWaitedIsNotReportedHoweverLateItFails(string waits)
    {
        var engine = CreateEngine(ShapeOf("async function"));
        engine.Modules.Add("waits", "await work();");
        engine.Modules.Add("needsIt", "import 'waits';");
        engine.Modules.Add("stops", "await null; stop();");
        engine.Modules.Add("stopsAtOnce", "stop();");
        var reports = new List<string>();
        engine.Advanced.PromiseRejectionTracker += (_, args) => reports.Add($"{args.Operation} {args.Value}");

        Run(engine, $$"""
            var goOn, later = new Promise(resolve => { goOn = resolve; });
            state.promise = {{waits}};
            state.derived = state.promise.then(() => 1);
            """).ShouldBeTheInterruption(Interruption.HostException);

        // A script that calls work() twice is interrupted in the next call as well.
        Run(engine, "0");
        engine.Execute("goOn();");

        reports.Should().BeEmpty("the host has got the exception");
        engine.Execute("state.derived.catch(() => { state.outcome = 'rejected'; });");
        engine.Evaluate("state.outcome").AsString().Should().Be("rejected");
    }

    /// <summary>
    /// The host has got the exception, but not that this fails because of it. Each of these did not wait for the interrupted
    /// function when the exception came, also those that were there already, or the engine cannot see that it did.
    /// </summary>
    [Theory]
    [InlineData(
        "a service that is told of the error later",
        """
        class Service {
            wake = Promise.withResolvers();
            async run() {
                for (;;) {
                    await this.wake.promise;
                    this.wake = Promise.withResolvers();
                    if (this.error) throw this.error;
                }
            }
            request() { work().catch(e => { this.error = e; }); }
        }
        var service = new Service();
        service.run();
        service.request();
        """,
        "service.wake.resolve();")]
    [InlineData(
        "a function that waited for a later exception only",
        """
        var kept;
        async function run() {
            await later;
            try { await work(); } catch { }
            await later2;
            throw kept;
        }
        run();
        work().catch(e => { kept = e; });
        """,
        "goOn();",
        "goOn2();")]
    [InlineData(
        "a function that waits for something else first",
        "state.promise = work(); (async () => { await later; await state.promise; })();",
        "goOn();")]
    [InlineData(
        "a promise of a later import",
        "var w = Promise.withResolvers(); import('stops').catch(() => { });",
        "import('stops').then(w.resolve, w.reject);")]
    [InlineData(
        "a promise that a function of script settles",
        "new Promise((resolve, reject) => { work().catch(e => { reject(e); }); });")]
    public void WhatDidNotWaitIsReported(string name, params string[] calls)
    {
        var engine = CreateEngine(ShapeOf("async function"));
        engine.Modules.Add("stops", "await null; stop();");
        var reports = new List<string>();
        engine.Advanced.PromiseRejectionTracker += (_, args) => reports.Add($"{args.Operation} {args.Value}");
        engine.Execute("""
            var goOn, later = new Promise(resolve => { goOn = resolve; });
            var goOn2, later2 = new Promise(resolve => { goOn2 = resolve; });
            """);

        Run(engine, calls[0]).ShouldBeTheInterruption(Interruption.HostException);
        engine.Execute("0");
        foreach (var call in calls.Skip(1))
        {
            Run(engine, call);
            Run(engine, "0");
        }

        reports.Should().ContainSingle(name).Which.Should().MatchRegex("^Reject Error: .* was interrupted\\.$");
    }

    /// <summary>
    /// Script decides how many promises wait, and how often one is reached. So finding them takes no stack for each, and goes
    /// through each one once: in the last case, there are 2 to the power of 100 ways to the last promise.
    /// </summary>
    [Theory]
    [InlineData("for (let i = 0; i < 100_000; i++) p = p.then(() => 1);")]
    [InlineData("for (let i = 0; i < 100_000; i++) { const q = p; p = new Promise(resolve => { resolve(q); }); }")]
    [InlineData("for (let i = 0; i < 100_000; i++) { const q = p; p = (async () => { await q; })(); }")]
    [InlineData("for (let i = 0; i < 100; i++) p = Promise.all([p, p]);")]
    public void AnyNumberOfPromisesCanWait(string waits)
    {
        var engine = CreateEngine(ShapeOf("async function"));
        var reports = new List<string>();
        engine.Advanced.PromiseRejectionTracker += (_, args) => reports.Add($"{args.Operation} {args.Value}");

        Run(engine, $"let p = work(); {waits} state.promise = p;").ShouldBeTheInterruption(Interruption.HostException);
        engine.Execute("0");

        reports.Should().BeEmpty();
        FailureOfThePromise(engine).Should().NotBeNull();
    }

    /// <summary>
    /// The host does not always get the exception: a function of its own can catch it, and the engine drops it when it comes
    /// out of a <c>return</c> while an error of script closes the iterator. What waited is rejected and not reported then too.
    /// </summary>
    [Theory]
    [InlineData("attempt(() => { resolve({ get then() { stop(); } }); });")]
    [InlineData("""
        const iterator = {
            [Symbol.iterator]() { return this; },
            next() { return { value: 1, done: false }; },
            return() { resolve({ get then() { stop(); } }); return {}; },
        };
        try { for (const x of iterator) throw new Error('of script'); } catch { }
        """)]
    public void WhatWaitedIsNotReportedWhenTheHostDoesNotGetTheException(string interrupted)
    {
        var engine = CreateEngine(ShapeOf("async function"));
        engine.SetValue("attempt", new Action<JsValue>(function => Record.Exception(() => engine.Invoke(function))));
        var reports = new List<string>();
        engine.Advanced.PromiseRejectionTracker += (_, args) => reports.Add($"{args.Operation} {args.Value}");
        engine.Execute("""
            var resolve;
            state.promise = new Promise(r => { resolve = r; });
            state.derived = state.promise.then(() => 1);
            """);

        Run(engine, interrupted);
        engine.Execute("0");

        reports.Should().BeEmpty();
        FailureOfThePromise(engine).Should().NotBeNull();
    }

    public static TheoryData<Shape> AnAggregateErrorIsReportedWhenAnErrorOfScriptIsInItCases => new(_shapesThatAHostExceptionEnds);

    /// <summary>
    /// <c>Promise.any</c> makes an error of its own out of those it got (https://tc39.es/ecma262/#sec-performpromiseany). The
    /// host has heard of it when it has got an exception for each of them, and not when script failed as well.
    /// </summary>
    [Theory]
    [MemberData(nameof(AnAggregateErrorIsReportedWhenAnErrorOfScriptIsInItCases))]
    public void AnAggregateErrorIsReportedWhenAnErrorOfScriptIsInIt(Shape shape)
    {
        var engine = CreateEngine(shape);
        var reported = new List<JsValue>();
        engine.Advanced.PromiseRejectionTracker += (_, args) =>
        {
            if (args.Operation == PromiseRejectionOperation.Reject && $"{args.Value}".StartsWith("AggregateError", StringComparison.Ordinal))
            {
                reported.Add(args.Promise);
            }
        };

        Run(engine, """
            state.promise = work();
            state.any = Promise.any([Promise.any([state.promise]), state.promise]);
            state.mixed = Promise.any([state.promise, new Promise((_, reject) => { reject('of script'); })]);
            """).ShouldBeTheInterruption(Interruption.HostException);
        engine.Execute("0");

        reported.Should().ContainSingle().Which.Should().BeSameAs(engine.Evaluate("state.mixed"));
        engine.Execute("state.any.catch(e => { state.error = e; });");
        engine.Evaluate("state.error instanceof AggregateError && state.error.errors.length === 2").Should().Be(JsBoolean.True);
    }

    public static TheoryData<bool> ASuppressedErrorIsReportedWhenAnErrorOfScriptIsInItCases => new([false, true]);

    /// <summary>An error of the engine that stands for two exceptions, of which the host has got both.</summary>
    [Theory]
    [MemberData(nameof(ASuppressedErrorIsReportedWhenAnErrorOfScriptIsInItCases))]
    public void ASuppressedErrorIsReportedWhenAnErrorOfScriptIsInIt(bool ofScript)
    {
        var engine = CreateEngine(ShapeOf("async function"));
        var reports = new List<string>();
        engine.Advanced.PromiseRejectionTracker += (_, args) => reports.Add($"{args.Operation} {args.Value}");

        Run(engine, $$"""
            var p = work();
            state.promise = (async () => {
                await using r = { async [Symbol.asyncDispose]() { await p; } };
                if ({{(ofScript ? "true" : "false")}}) throw new Error('of script');
                await p;
            })();
            """).ShouldBeTheInterruption(Interruption.HostException);
        engine.Execute("0");

        reports.Should().Equal(ofScript ? ["Reject SuppressedError"] : []);
        engine.Execute("state.promise.catch(e => { state.error = e; });");
        engine.Evaluate("state.error instanceof SuppressedError").Should().Be(JsBoolean.True);
    }

    public static TheoryData<Interruption, Shape> NoScriptRunsWhileTheErrorIsMadeCases => InterruptionsOfTheShapes();

    /// <summary>
    /// The error is made while the exception is on its way to the host. Script that ran then could replace the exception, or
    /// run on after a limit. (A loop that the exception leaves closes its iterator, which can run script, but before that.)
    /// </summary>
    [Theory]
    [MemberData(nameof(NoScriptRunsWhileTheErrorIsMadeCases))]
    public void NoScriptRunsWhileTheErrorIsMade(Interruption interruption, Shape shape)
    {
        var engine = CreateEngine(shape, interruption);
        var calls = new List<string>();
        engine.SetValue("note", new Action<string>(calls.Add));
        engine.Execute("""
            var armed = false;
            function trap(name) { if (armed) { note(name); throw new TypeError(name); } }
            for (const target of [Error.prototype, Promise.prototype]) {
                for (const name of ['name', 'message', 'stack', 'cause', 'constructor', 'then', 'toString']) {
                    const value = target[name];
                    Object.defineProperty(target, name, { get() { trap(name); return value; }, set() { trap(name); } });
                }
            }

            var stopped = stop;
            stop = () => { armed = true; Error = Promise = function () { trap('constructor'); }; stopped(); };
            """);

        var failure = Run(engine, "state.promise = work();");

        failure.ShouldBeTheInterruption(interruption);
        calls.Should().BeEmpty();
        engine.Execute("armed = false;");
        ShouldStandFor(FailureOfThePromise(engine), failure, shape.Message);
    }

    /// <summary>The job is as deep in calls as the limit allows when the exception comes, and the error still can be made.</summary>
    [Fact]
    public void ARecursionLimitRejectsThePromiseToo()
    {
        var engine = new Engine(static options => options.Constraints.MaxRecursionDepth = 3);
        engine.Execute("var state = { }; function deeper() { deeper(); } async function work() { await null; deeper(); }");

        var failure = Run(engine, "state.promise = work();");
        failure.Should().BeOfType<RecursionDepthOverflowException>();

        ShouldStandFor(FailureOfThePromise(engine), failure, AsyncFunction);
    }

    public static TheoryData<Interruption> ScriptHearsOfItInTheNextCallCases => new(InterruptibleEngine.Interruptions);

    /// <summary>The exception ends the call. Script that waits can go on only in the next one, as any job that is left does.</summary>
    [Theory]
    [MemberData(nameof(ScriptHearsOfItInTheNextCallCases))]
    public void ScriptHearsOfItInTheNextCall(Interruption interruption)
    {
        var engine = InterruptibleEngine.Create(interruption);
        engine.Execute("""
            state.log = '';
            async function inner() {
                try { await null; stop(); } catch { state.log += 'inner caught;'; } finally { state.log += 'inner finally;'; }
            }
            async function outer() {
                try { await inner(); } catch (e) { state.log += `outer caught ${e.message};`; }
                await null;
                state.log += 'outer went on;';
            }
            """);

        Run(engine, "outer();").ShouldBeTheInterruption(interruption);

        engine.Evaluate("state.log").AsString().Should().BeEmpty();
        engine.Evaluate("state.log").AsString().Should().Be($"outer caught {AsyncFunction};outer went on;");
    }

    public static TheoryData<Shape> AHostThatUnwrapsThePromiseLaterGetsTheErrorCases => new(_shapesThatAHostExceptionEnds);

    /// <summary>A host that keeps the promise and unwraps it in a later call does not wait for <c>PromiseTimeout</c>.</summary>
    [Theory]
    [MemberData(nameof(AHostThatUnwrapsThePromiseLaterGetsTheErrorCases))]
    public async Task AHostThatUnwrapsThePromiseLaterGetsTheError(Shape shape)
    {
        var engine = CreateEngine(shape, configure: static options => options.Constraints.PromiseTimeout = TimeSpan.FromSeconds(2));
        var failure = Run(engine, "state.promise = work();");
        var promise = engine.Evaluate("state.promise");

        var later = Record.Exception(() => promise.UnwrapIfPromise());
        later.Should().BeOfType<PromiseRejectedException>();
        JintException.TryGetClrException(later, out var clrException).Should().BeTrue();
        clrException.Should().BeSameAs(failure);

        later = await Record.ExceptionAsync(() => engine.EvaluateAsync("state.promise"));
        later.Should().BeOfType<PromiseRejectedException>();
        JintException.TryGetClrException(later, out clrException).Should().BeTrue();
        clrException.Should().BeSameAs(failure);
    }

    public static TheoryData<Interruption, Shape> TheTaskOfTheInterruptedCallFailsWithTheExceptionCases => InterruptionsOfTheShapes();

    /// <summary>The task of the call that is interrupted fails with the exception itself, not with the error of the promise.</summary>
    [Theory]
    [MemberData(nameof(TheTaskOfTheInterruptedCallFailsWithTheExceptionCases))]
    public async Task TheTaskOfTheInterruptedCallFailsWithTheException(Interruption interruption, Shape shape)
    {
        var engine = CreateEngine(shape, interruption);

        var failure = await Record.ExceptionAsync(() => engine.EvaluateAsync("state.promise = work()"));

        failure.ShouldBeTheInterruption(interruption);
        ShouldStandFor(FailureOfThePromise(engine), failure, shape.Message);
    }

    /// <summary>This limit drops all jobs that are left, but the promise is settled by then.</summary>
    [Theory]
    [InlineData("(async () => { await null; fill(); })()", AsyncFunction)]
    [InlineData("Array.fromAsync([1], fill)", PromiseJob)]
    [InlineData("Array.fromAsync({ length: 1 }, fill)", PromiseJob)]
    [InlineData("numbers().map(fill).next()", PromiseJob)]
    [InlineData("numbers().flatMap(fill).next()", PromiseJob)]
    [InlineData("numbers().forEach(fill)", PromiseJob)]
    public void AMemoryLimitRejectsThePromiseToo(string work, string message)
    {
        var engine = new Engine(static options => options.LimitMemory(16_000_000));
        engine.Execute($$"""
            var state = { };
            {{Numbers}}
            function fill() { const kept = []; for (;;) { kept.push(new Array(1000).fill(kept.length)); } }
            """);

        var failure = Run(engine, $"state.promise = {work};");
        failure.Should().BeOfType<MemoryLimitExceededException>();

        ShouldStandFor(FailureOfThePromise(engine), failure, message);
    }

    /// <summary>The limit is met in a job of <c>toArray</c>, which closes its source before the exception goes on.</summary>
    [Fact]
    public void ALimitOfTheArraySizeRejectsThePromiseToo()
    {
        var engine = new Engine(static options => options.Constraints.MaxArraySize = 1);
        engine.Execute($"var state = {{ }}; {Numbers}");

        var failure = Run(engine, "state.promise = numbers().toArray();");
        failure.Should().BeOfType<MemoryLimitExceededException>();

        ShouldStandFor(FailureOfThePromise(engine), failure, PromiseJob);
    }

    public static MatrixTheoryData<Interruption, string> AnInterruptedHelperHasEndedCases => new(
        InterruptibleEngine.Interruptions,
        [
            "from(() => ({ value: 1 })).map(stop)",
            "from(() => ({ value: 1 })).filter(stop)",
            "from(() => ({ value: 1 })).flatMap(stop)",
            "from(() => ({ get done() { stop(); } })).take(1)",
            "from(() => ({ get done() { stop(); } })).drop(1)",
            "from(stop).map(x => x)",
        ]);

    /// <summary>
    /// A helper has ended, as after a <c>throw</c>, and does not say that it still runs. Its source is left open, because no
    /// script may run while the exception is on its way.
    /// </summary>
    [Theory]
    [MemberData(nameof(AnInterruptedHelperHasEndedCases))]
    public void AnInterruptedHelperHasEnded(Interruption interruption, string helper)
    {
        var engine = InterruptibleEngine.Create(interruption);
        engine.Execute($$"""
            state.log = [];
            var from = next => ({ __proto__: AsyncIterator.prototype, next, return() { state.log.push('closed'); return { }; } });
            var helper = {{helper}};
            """);

        Run(engine, "helper.next();").ShouldBeTheInterruption(interruption);
        engine.Execute("helper.next().then(r => { state.log.push(r.value, r.done); }, e => { state.log.push(e.message); });");
        engine.Execute("helper.return().then(r => { state.log.push(r.value, r.done); }, e => { state.log.push(e.message); });");

        engine.Evaluate("state.log.join()").AsString().Should().Be(",true,,true");
    }

    /// <summary>
    /// With <c>CatchClrExceptions</c> an exception of the host is one that script can catch, so it ends nothing but the
    /// promise.
    /// </summary>
    [Theory]
    [InlineData("Array.fromAsync(numbers)")]
    [InlineData("AsyncIterator.from(numbers).toArray()")]
    [InlineData("AsyncIterator.from(numbers).drop(1).next()")]
    public void AnExceptionThatScriptMayCatchOnlyRejectsThePromise(string work)
    {
        var engine = new Engine(static options => options.CatchClrExceptions());
        engine.SetValue("numbers", new FailsToGoOn());

        engine.Execute($"var state = {{ }}; state.promise = {work};");

        FailureOfThePromise(engine).Should().BeOfType<JavaScriptException>().Which.Message.Should().NotBe(PromiseJob);
    }

    private sealed class FailsToGoOn : IEnumerable<int>
    {
        public IEnumerator<int> GetEnumerator()
        {
            yield return 1;
            throw new InvalidOperationException("secret of the host");
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    public static MatrixTheoryData<Interruption, string> AnInterruptedGeneratorHasEndedCases => new(InterruptibleEngine.Interruptions, ["stop();", "await null; stop();", "yield* inner;", "{ using r = { [Symbol.dispose]() { stop(); } }; }"]);

    /// <summary>The generator has ended, as after a <c>throw</c>, and does not keep later requests waiting.</summary>
    [Theory]
    [MemberData(nameof(AnInterruptedGeneratorHasEndedCases))]
    public void AnInterruptedGeneratorHasEnded(Interruption interruption, string body)
    {
        var engine = InterruptibleEngine.Create(interruption);
        engine.Execute($$"""
            var inner = { [Symbol.asyncIterator]() { return this; }, async next() { return { get done() { stop(); return true; } }; } };
            var g = (async function* () { {{body}} yield 1; })();
            state.log = [];
            """);

        Run(engine, "g.next();").ShouldBeTheInterruption(interruption);
        engine.Execute("g.next().then(r => { state.log.push(r.value, r.done); });");
        engine.Execute("g.return(7).then(r => { state.log.push(r.value, r.done); });");
        engine.Execute("g.throw(8).catch(e => { state.log.push(e); });");

        engine.Evaluate("state.log.join()").AsString().Should().Be(",true,7,true,8");
    }

    public static MatrixTheoryData<Interruption, string> TheQueuedRequestsOfAnInterruptedGeneratorAreAnsweredCases => new(InterruptibleEngine.Interruptions, ["await null; stop();", "yield* inner;", "await null; using r = { [Symbol.dispose]() { stop(); } }; return;"]);

    /// <summary>Requests that were queued behind the interrupted one are answered by jobs of the next call.</summary>
    [Theory]
    [MemberData(nameof(TheQueuedRequestsOfAnInterruptedGeneratorAreAnsweredCases))]
    public void TheQueuedRequestsOfAnInterruptedGeneratorAreAnswered(Interruption interruption, string body)
    {
        var engine = InterruptibleEngine.Create(interruption);
        engine.Execute($$"""
            var inner = { [Symbol.asyncIterator]() { return this; }, async next() { return { get done() { stop(); return true; } }; } };
            var g = (async function* () { {{body}} yield 1; })();
            state.log = [];
            var note = p => { p.then(r => { state.log.push(r.value, r.done); }, e => { state.log.push(e.message ?? e); }); };
            """);

        Run(engine, "note(g.next()); note(g.next()); note(g.return(7)); note(g.throw(8)); note(g.next());").ShouldBeTheInterruption(interruption);
        engine.Execute("0");

        engine.Evaluate("state.log.join()").AsString().Should().Be($"{AsyncGenerator},,true,7,true,8,,true");
    }

    public static TheoryData<Interruption> AGeneratorGoesOnWhenOnlyTheAnswerWasInterruptedCases => new(InterruptibleEngine.Interruptions);

    /// <summary>
    /// The value of a request is an ordinary object, so a <c>then</c> on <c>Object.prototype</c> can interrupt its promise
    /// alone. The generator itself is not at fault and goes on.
    /// </summary>
    [Theory]
    [MemberData(nameof(AGeneratorGoesOnWhenOnlyTheAnswerWasInterruptedCases))]
    public void AGeneratorGoesOnWhenOnlyTheAnswerWasInterrupted(Interruption interruption)
    {
        var engine = InterruptibleEngine.Create(interruption);
        engine.Execute("""
            var g = (async function* () { yield 1; yield 2; yield 3; })();
            state.log = [];
            Object.defineProperty(Object.prototype, 'then', { configurable: true, get() { if (this.value === 1) stop(); } });
            """);

        Run(engine, "state.promise = g.next(); g.next().then(r => { state.log.push(r.value); });").ShouldBeTheInterruption(interruption);
        engine.Execute("g.next().then(r => { state.log.push(r.value); });");

        engine.Evaluate("state.log.join()").AsString().Should().Be("2,3");
        FailureOfThePromise(engine).Should().BeOfType<JavaScriptException>().Which.Message.Should().Be(PromiseJob);
    }

    public static MatrixTheoryData<Interruption, bool> AGeneratorWaitsAtAYieldAfterAnAnswerWasInterruptedCases => new(InterruptibleEngine.Interruptions, [false, true]);

    /// <summary>
    /// The request whose answer was interrupted is over, and a later call can start the next one before the job runs that
    /// answers the queue. The generator then waits at a <c>yield</c>, and the job leaves it there
    /// (https://tc39.es/ecma262/#sec-asyncgeneratoryield).
    /// </summary>
    [Theory]
    [MemberData(nameof(AGeneratorWaitsAtAYieldAfterAnAnswerWasInterruptedCases))]
    public void AGeneratorWaitsAtAYieldAfterAnAnswerWasInterrupted(Interruption interruption, bool rejects)
    {
        var engine = InterruptibleEngine.Create(interruption);
        engine.Execute("""
            state.log = [];
            var settle;
            var g = (async function* () {
                yield 1;
                state.log.push('A');
                try { yield new Promise((resolve, reject) => { settle = { resolve, reject }; }); } catch (e) { state.log.push(e); }
                state.log.push('B');
            })();
            Object.defineProperty(Object.prototype, 'then', { configurable: true, get() { if (this.value === 1) stop(); } });
            """);

        Run(engine, "g.next(); g.next().then(r => { state.log.push(r.value, r.done); }); g.next();").ShouldBeTheInterruption(interruption);
        engine.Execute("g.next();");
        engine.Execute("0");
        engine.Evaluate("state.log.join()").AsString().Should().Be("A");

        engine.Execute(rejects ? "settle.reject('caught');" : "settle.resolve(2);");
        engine.Execute("0");
        engine.Evaluate("state.log.join()").AsString().Should().Be(rejects ? "A,caught,B,,true" : "A,B,2,false");
    }

    public static TheoryData<string> AnEnumeratorOfTheHostThatFailsToDisposeInterruptsTheGeneratorCases => new(["return", "throw"]);

    /// <summary>
    /// A generator that delegates to an object of the host disposes of its enumerator when it is closed.
    /// </summary>
    [Theory]
    [MemberData(nameof(AnEnumeratorOfTheHostThatFailsToDisposeInterruptsTheGeneratorCases))]
    public void AnEnumeratorOfTheHostThatFailsToDisposeInterruptsTheGenerator(string request)
    {
        var engine = InterruptibleEngine.Create(Interruption.HostException);
        engine.SetValue("numbers", new FailsToDispose());
        engine.Execute("var g = (async function* () { yield* numbers; })(); g.next();");

        var failure = Run(engine, $"state.promise = g.{request}(7);");
        failure.ShouldBeTheInterruption(Interruption.HostException);

        // A `throw` closes the enumerator at once, so the exception leaves the call and nobody has its promise.
        if (request == "return")
        {
            ShouldStandFor(FailureOfThePromise(engine), failure, AsyncGenerator);
        }

        engine.Execute("g.next().then(r => { state.done = r.done; });");
        engine.Evaluate("state.done").Should().Be(JsBoolean.True);
    }

    private sealed class FailsToDispose : IEnumerable<int>
    {
        public IEnumerator<int> GetEnumerator()
        {
            try
            {
                yield return 1;
                yield return 2;
            }
            finally
            {
                throw new InvalidOperationException("secret of the host");
            }
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    public static TheoryData<Shape> TheHooksOfAJobAreLeftCases => new(_shapesThatAHostExceptionEnds);

    /// <summary>The hooks take another path through the job of a thenable, and each <c>Enter</c> still needs its <c>Exit</c>.</summary>
    [Theory]
    [MemberData(nameof(TheHooksOfAJobAreLeftCases))]
    public void TheHooksOfAJobAreLeft(Shape shape)
    {
        var hooks = new CountingHooks();
        var engine = CreateEngine(shape, configure: options => options.Host.JobCallbacks = hooks);

        var failure = Run(engine, "state.promise = work();");
        failure.ShouldBeTheInterruption(Interruption.HostException);
        hooks.Depth.Should().Be(0);

        ShouldStandFor(FailureOfThePromise(engine), failure, shape.Message);
        hooks.Depth.Should().Be(0);
    }

    private sealed class CountingHooks : JobCallbackHooks
    {
        private static readonly object _context = new();

        internal int Depth { get; private set; }

        protected override object? Capture(Engine engine) => _context;

        protected override object? Enter(Engine engine, object hostDefined)
        {
            Depth++;
            return null;
        }

        protected override void Exit(Engine engine, object? token) => Depth--;
    }
}
