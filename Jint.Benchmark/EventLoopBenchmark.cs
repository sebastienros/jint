using BenchmarkDotNet.Attributes;

namespace Jint.Benchmark;

/// <summary>
/// What the event loop adds to a job, on its three ways to take one from its queue.
///
/// <para><b>The drain</b> takes every job in order. <see cref="ReactionChain"/> keeps one reaction in the queue at a time,
/// and <see cref="ReactionBacklog"/> queues all of them before the first one runs.</para>
///
/// <para><b>The checkpoint</b> runs when a callback returns to an empty stack, and takes only the microtasks at the head of
/// the queue. A message is a task that calls such a callback, so each row delivers 500 of them.
/// <see cref="CheckpointWithReactions"/> finds two reactions there and then an empty queue. <see cref="CheckpointBehindATask"/>
/// stops each time at the message of another channel. <see cref="CheckpointWithNothingToRun"/> finds nothing.</para>
///
/// <para><b>The task queue.</b> IndexedDB gives tasks a queue of their own, and <see cref="SeparateTaskQueue"/> repeats
/// <see cref="CheckpointWithReactions"/> with it.</para>
///
/// <para><see cref="PlainCalls"/> is the control: it queues no job, so a change to the event loop cannot reach it.</para>
///
/// <para><b>Engine isolation.</b> Every row gets its own engine, warmed with its own script and nothing else (see
/// <see cref="IsolatedScript"/>). The channels are made once with the engine, so a row does not measure them.</para>
/// </summary>
[BenchmarkCategory(WebApiBenchmarkSupport.Category)]
[MemoryDiagnoser]
[HideColumns("Error", "Gen0", "Gen1", "Gen2")]
public class EventLoopBenchmark
{
    private const string Channels = """
        var count = 0;
        function add() { count++; }
        var settled = Promise.resolve();
        var first = new MessageChannel();
        var second = new MessageChannel();
        """;

    private const string QueueTwoReactions = "() => { settled.then(add); settled.then(add); }";

    private const string OneChannel = "for (let i = 0; i < 500; i++) { first.port1.postMessage(i); }";
    private const string BothChannels = "for (let i = 0; i < 250; i++) { first.port1.postMessage(i); second.port1.postMessage(i); }";

    private IsolatedScript _reactionChain;
    private IsolatedScript _reactionBacklog;
    private IsolatedScript _checkpointWithReactions;
    private IsolatedScript _checkpointBehindATask;
    private IsolatedScript _checkpointWithNothingToRun;
    private IsolatedScript _separateTaskQueue;
    private IsolatedScript _plainCalls;

    [GlobalSetup]
    public void Setup()
    {
        _reactionChain = IsolatedScript.Warm("""
            (function () {
                var p = Promise.resolve(0);
                for (var i = 0; i < 10000; i++) { p = p.then(function (x) { return x + 1; }); }
            })();
            """);
        _reactionBacklog = IsolatedScript.Warm("""
            (function () {
                var p = Promise.resolve(0), n = 0;
                for (var i = 0; i < 10000; i++) { p.then(function (x) { n++; }); }
            })();
            """);

        _checkpointWithReactions = Deliver(OneChannel, WebApiFeatures.Messaging, QueueTwoReactions, "1000");
        _checkpointBehindATask = Deliver(BothChannels, WebApiFeatures.Messaging, QueueTwoReactions, "1000");
        _checkpointWithNothingToRun = Deliver(OneChannel, WebApiFeatures.Messaging, "add", "500");
        _separateTaskQueue = Deliver(OneChannel, WebApiFeatures.Messaging | WebApiFeatures.IndexedDb, QueueTwoReactions, "1000");

        _plainCalls = IsolatedScript.Warm("""
            (function () {
                var n = 0;
                function add(x) { n += x; }
                for (var i = 0; i < 10000; i++) { add(i); }
            })();
            """);
    }

    private static IsolatedScript Deliver(string messages, WebApiFeatures features, string listener, string expectedCount)
    {
        var fixture = Channels + $"first.port2.onmessage = second.port2.onmessage = {listener};";
        var script = IsolatedScript.Warm(messages, WebApiBenchmarkSupport.WithFixture(features, fixture));
        WebApiBenchmarkSupport.Expect(script.Engine, "count", expectedCount);
        return script;
    }

    [Benchmark]
    public void ReactionChain() => _reactionChain.Execute();

    [Benchmark]
    public void ReactionBacklog() => _reactionBacklog.Execute();

    [Benchmark]
    public void CheckpointWithReactions() => _checkpointWithReactions.Execute();

    [Benchmark]
    public void CheckpointBehindATask() => _checkpointBehindATask.Execute();

    [Benchmark]
    public void CheckpointWithNothingToRun() => _checkpointWithNothingToRun.Execute();

    [Benchmark]
    public void SeparateTaskQueue() => _separateTaskQueue.Execute();

    /// <summary>Control: no job.</summary>
    [Benchmark]
    public void PlainCalls() => _plainCalls.Execute();
}
