#if NET8_0_OR_GREATER
#nullable enable

using System.Runtime.CompilerServices;
using Jint.Native;
using Jint.Native.Object;

namespace Jint.Tests.PublicInterface;

/// <summary>
/// The source of a stream can be another stream, as deep as script likes, and each level is native recursion without any
/// script in between. No depth may end the process: the promise is rejected instead.
/// </summary>
/// <remarks>
/// A stack overflow would take the test run with it. So each test goes deeper in small steps and fails once the engine works
/// with less stack than the runtime's reserve, which is larger than a step.
/// </remarks>
public class HostNestedStreamTests
{
    /// <summary>Twice the reserve: the tests take time with the square of the depth that fits.</summary>
    private const int StackSize = 256 * 1024;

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
        DedicatedThread.Run(() =>
        {
            var engine = new Engine(static options => options.UseWebApis().UseFetch(static fetch => fetch.HttpClient = new System.Net.Http.HttpClient()));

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
        }, maxStackSize: StackSize);
    }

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
