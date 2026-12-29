#if NET8_0_OR_GREATER
#nullable enable

using System.Runtime.CompilerServices;
using Jint.Native;
using Jint.Native.Object;
using Jint.Runtime.Interop;

namespace Jint.Tests.PublicInterface;

/// <summary>
/// The source of a stream can be another stream, as deep as script likes, and each level is native recursion without any
/// script in between. No depth may end the process: the promise is rejected instead, and a close goes on in a job.
/// </summary>
/// <remarks>
/// A stack overflow would take the test run with it. So each test goes deeper in small steps and fails once the engine works
/// with less stack than the runtime's reserve, which is larger than a step.
/// </remarks>
public class HostNestedStreamTests
{
    /// <summary>
    /// What the streams can use. Little, and the same on every thread, because the tests take time with the square of the depth
    /// that fits.
    /// </summary>
    private const int StackLeft = 96 * 1024;

    private const string Tee = "const [x, y] = inner.tee(); outer = x;";
    private const string TeeCancelled = "const [x, y] = inner.tee(); y.cancel().catch(() => { }); outer = x;";
    private const string From = "outer = ReadableStream.from(inner);";
    private const string Clone = "const r = new Response(inner); r.clone().body.cancel().catch(() => { }); outer = r.body;";

    private const string Cancel = "return outer.cancel();";

    /// <summary>The first read takes a chunk that waits, which pulls. The second one gets what becomes of that.</summary>
    private const string Read = "const r = outer.getReader(); r.read().catch(() => { }); return r.read();";

    /// <param name="Name">Shown as the name of the test.</param>
    /// <param name="Wrap">Makes the next level, <c>outer</c>, around the one in <c>inner</c>.</param>
    /// <param name="Run">What to do with the outermost one.</param>
    /// <param name="Bytes">Whether the innermost source is one of bytes.</param>
    public sealed record Chain(string Name, string Wrap, string Run, bool Bytes = false)
    {
        public override string ToString() => Name;
    }

    private static readonly Chain[] _chains =
    [
        new("cancel of a tee", TeeCancelled, Cancel),
        new("cancel of a tee of bytes", TeeCancelled, Cancel, Bytes: true),
        new("cancel of a clone", Clone, Cancel),
        new("cancel of a stream from a stream", From, Cancel),
        new("read of a tee", Tee, Read),
        new("read of a tee of bytes", Tee, Read, Bytes: true),
        new("read of a stream from a stream", From, Read),
    ];

    [Test]
    public void NestedStreamsEndInARangeError([ValueSource(nameof(_chains))] Chain chain)
    {
        DedicatedThread.RunWithStackLeft(StackLeft, () =>
        {
            var engine = CreateEngine();

            var source = new WatchingSource(engine);
            engine.SetValue("source", source);
            engine.Execute($$"""
                Object.assign(source, {
                    {{(chain.Bytes ? "type: 'bytes'," : "")}}
                    start(c) { for (let i = 0; i < chunks; i++) c.enqueue({{(chain.Bytes ? "new Uint8Array(1)" : "1")}}); },
                    pull: Object.prototype.toString,
                    cancel: Object.prototype.toString,
                });
                var chunks, outer, error, thrown;
                function build(depth) {
                    // Each level keeps one, and only a level that has one goes on to the next.
                    chunks = depth + 4;
                    outer = new ReadableStream(source, { highWaterMark: Infinity });
                    for (let i = 0; i < depth; i++) { const inner = outer; {{chain.Wrap}} }
                }
                function use() { {{chain.Run}} }
                function run() {
                    try { use().then(() => { }, e => { error = e; }); } catch (e) { thrown = e; }
                }
                """);

            // The source is below the last stream that asked for stack, so it can see a little less than the reserve. The
            // next depth must then end in the error.
            var hadHeadroom = true;
            var depth = 0;
            while (engine.Evaluate("error === undefined && thrown === undefined").AsBoolean())
            {
                (hadHeadroom || source.HadHeadroom).Should().BeTrue("the streams must not go to {0} levels when the stack does not hold them", depth);
                hadHeadroom = source.HadHeadroom;
                source.HadHeadroom = true;

                depth += 8;
                depth.Should().BeLessThan(1_500);
                engine.Invoke("build", depth);
                engine.Tasks.ProcessTasks();
                engine.Invoke("run");
                engine.Tasks.ProcessTasks();
            }

            depth.Should().BeGreaterThan(16, "the test needs levels that fit");
            TestContext.Out.WriteLine($"DEPTH {chain} | {depth}");
            engine.Evaluate("String(thrown)").AsString().Should().Be("undefined", "a method that answers a promise rejects it");
            engine.Evaluate("String(error)").AsString().Should().Be("RangeError: Maximum call stack size exceeded");
            engine.Evaluate("6 * 7").AsNumber().Should().Be(42);
        });
    }

    /// <summary>
    /// The end of a source has no promise to reject. So where the stack runs low, the branches close one job later than their
    /// original, which is all that script can see of it.
    /// </summary>
    [Test]
    public void ACloseReachesTheOutermostOfNestedStreams([Values(Tee, Clone)] string wrap)
    {
        DedicatedThread.RunWithStackLeft(StackLeft, () =>
        {
            var engine = CreateEngine();

            // Read for the result of the outermost read(), so below all closes. A function of the host asks for stack too:
            // without room it is not called, and the read is rejected.
            var hasHeadroom = false;
            engine.SetValue("look", new ClrFunction(engine, "look", (_, _) =>
            {
                hasHeadroom = RuntimeHelpers.TryEnsureSufficientExecutionStack();
                return JsValue.Undefined;
            }));
            engine.Execute($$"""
                var controller, outer, outcome;
                function build(depth) {
                    outer = new ReadableStream({ start(c) { controller = c; } }, { highWaterMark: 0 });
                    for (let i = 0; i < depth; i++) { const inner = outer; {{wrap}} }
                }
                function read() {
                    outcome = 'pending';
                    outer.getReader().read().then(x => { outcome = x.done; }, e => { outcome = String(e); });
                }
                function close() {
                    Object.defineProperty(Object.prototype, 'then', { get: look, configurable: true });
                    try { controller.close(); } finally { delete Object.prototype.then; }
                }
                """);

            // Two steps are less than the reserve.
            var hadHeadroom = true;
            for (var depth = 32; depth <= 1024; depth += 32)
            {
                engine.Invoke("build", depth);
                engine.Tasks.ProcessTasks();
                engine.Invoke("read");
                engine.Tasks.ProcessTasks();
                hasHeadroom = false;
                engine.Invoke("close");
                engine.Tasks.ProcessTasks();

                // It is called at the end of the chain, or not at all when a job does the rest, without the getter.
                var outcome = engine.Evaluate("String(outcome)").AsString();
                var good = hasHeadroom || outcome == "true";
                (hadHeadroom || good).Should().BeTrue("a close must not go through {0} levels when the stack does not hold them", depth);
                hadHeadroom = good;
            }

            engine.Evaluate("6 * 7").AsNumber().Should().Be(42);
        });
    }

    /// <summary>At a depth that the stack holds, the branches close with their original and not a job later.</summary>
    [Test]
    public void TheBranchesCloseWithTheirOriginal([Values(false, true)] bool bytes, [Values(false, true)] bool clone, [Values(1, 3)] int depth)
    {
        var engine = CreateEngine();
        engine.Execute($$"""
            var log = [], controller, branches = [];
            var inner = new ReadableStream({ {{(bytes ? "type: 'bytes'," : "")}} start(c) { controller = c; } }, { highWaterMark: 0 });
            for (let i = 0; i < {{depth}}; i++) {
                const [x, y] = {{(clone ? "(r => [r, r.clone()].map(z => z.body))(new Response(inner))" : "inner.tee()")}};
                branches.push(y);
                inner = x;
            }
            branches.push(inner);
            const readers = branches.map(x => x.getReader());
            readers.forEach((x, i) => { x.read().then(() => log.push('read ' + i)); x.closed.then(() => log.push('closed ' + i)); });
            """);
        engine.Tasks.ProcessTasks();
        engine.Evaluate("log.length").AsNumber().Should().Be(0);

        engine.Execute("""
            Promise.resolve().then(() => log.push('before'));
            controller.close();
            Promise.resolve().then(() => log.push('after'));
            """);
        engine.Tasks.ProcessTasks();

        engine.Evaluate("log.length").AsNumber().Should().Be(2 * (depth + 1) + 2);
        engine.Evaluate("log[0]").AsString().Should().Be("before");
        engine.Evaluate("log.at(-1)").AsString().Should().Be("after");
    }

    private static Engine CreateEngine()
        => new(static options => options.UseWebApis().UseFetch(static fetch => fetch.HttpClient = new System.Net.Http.HttpClient()));

    /// <summary>
    /// The innermost source. Its callbacks are <c>Object.prototype.toString</c>, which asks for no stack by itself, as a
    /// script or a function of the host does, and reads a property here.
    /// </summary>
    private sealed class WatchingSource(Engine engine) : ObjectInstance(engine)
    {
        internal bool HadHeadroom { get; set; } = true;

        public override JsValue Get(JsValue property, JsValue receiver)
        {
            if (property.IsSymbol())
            {
                HadHeadroom &= RuntimeHelpers.TryEnsureSufficientExecutionStack();
            }

            return base.Get(property, receiver);
        }
    }
}
#endif
