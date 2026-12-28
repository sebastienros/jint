#if NET8_0_OR_GREATER
#nullable enable

using System.Runtime.CompilerServices;
using System.Threading;
using Jint;
using Jint.WebApi;

namespace Jint.Tests.PublicInterface;

/// <summary>
/// A <c>ReadableStream</c>, a <c>WritableStream</c> or a <c>TransformStream</c> handed from one
/// <see cref="Engine"/> to another over a <c>MessagePort</c> —
/// https://streams.spec.whatwg.org/#transferrable-streams, seen from outside the assembly.
/// </summary>
/// <remarks>
/// <para>
/// This project has no <c>InternalsVisibleTo</c>, so everything here is reachable by a third party: two
/// engines connected with <c>Engine.WebApi.CreateMessagePortPair</c>, a stream named in a
/// <c>postMessage</c> transfer list, and <c>Tasks.ProcessTasks()</c> on each in turn.
/// </para>
/// <para>
/// <b>Both engines have to be pumped, and neither ever runs on the other's thread.</b> A transferred stream
/// is a pipe on the sender feeding a channel, so a chunk costs a round trip: the receiver's read posts a
/// <c>pull</c>, the sender's next pump answers it with a <c>chunk</c>, and the receiver's pump after that
/// delivers it. Pumping alternately is what a host with its own loop does, and it is what makes the ordering
/// assertions here mean something — two threads would test the operating system's scheduler instead.
/// </para>
/// </remarks>
public class WebApiTransferableStreamTests
{
    private static Engine TransferEngine(Action<Options>? configure = null) => new(options =>
    {
        options.UseWebApis(WebApiFeatures.Streams | WebApiFeatures.Messaging | WebApiFeatures.StructuredClone);
        configure?.Invoke(options);
    });

    /// <summary>Two engines with an entangled port each, and a <c>log</c> array on both.</summary>
    private static (Engine Host, Engine Worker) ConnectedPair(Action<Options>? configureHost = null)
    {
        var host = TransferEngine(configureHost);
        var worker = TransferEngine();

        var pair = host.WebApi.CreateMessagePortPair(worker);
        host.SetValue("port", pair.Local);
        worker.SetValue("port", pair.Remote);

        foreach (var engine in new[] { host, worker })
        {
            engine.Execute("var log = [];");
            engine.Execute("""
                function drain(stream, tag) {
                  return (async function () {
                    var reader = stream.getReader();
                    try {
                      for (;;) {
                        var r = await reader.read();
                        if (r.done) { log.push(tag + ':done'); return; }
                        log.push(tag + ':' + r.value);
                      }
                    } catch (e) {
                      log.push(tag + '!' + (e && e.name));
                    }
                  })();
                }
                """);
        }

        return (host, worker);
    }

    private static string Log(Engine engine) => engine.Evaluate("log.join(',')").AsString();

    /// <summary>
    /// Reads the log without running any script, which is the only honest way to ask an engine whether it has
    /// received something: <c>Evaluate</c> drains the event loop once the script it ran has finished, so
    /// asking in script is itself enough to make the answer yes.
    /// </summary>
    private static int LogLength(Engine engine) => (int) engine.GetValue("log").Get("length").AsNumber();

    /// <summary>Pumps each engine <paramref name="rounds"/> times in turn, without running any script.</summary>
    private static void PumpBoth(Engine host, Engine worker, int rounds)
    {
        for (var i = 0; i < rounds; i++)
        {
            host.Tasks.ProcessTasks();
            worker.Tasks.ProcessTasks();
        }
    }

    // ---------------------------------------------------------------- a ReadableStream across engines

    [Test]
    public void AReadableStreamTransferredToAnotherEngineDeliversItsChunksThere()
    {
        var (host, worker) = ConnectedPair();

        worker.Execute("port.onmessage = function (e) { drain(e.data, 'got'); };");

        host.Execute("""
            var rs = new ReadableStream({ start(c) { c.enqueue('a'); c.enqueue('b'); c.close(); } });
            port.postMessage(rs, [rs]);
            """);

        // The transfer happened on the sender the moment postMessage returned; nothing has been delivered.
        host.Evaluate("rs.locked").AsBoolean().Should().BeTrue();
        Log(worker).Should().Be("");

        PumpBoth(host, worker, 8);

        worker.Evaluate("log.join(',')").AsString().Should().Be("got:a,got:b,got:done");
    }

    [Test]
    public void TheStreamArrivesAsAReadableStreamOfTheReceivingRealm()
    {
        var (host, worker) = ConnectedPair();

        worker.Execute("var arrived = null; var portCount = -1; port.onmessage = function (e) { arrived = e.data; portCount = e.ports.length; };");
        host.Execute("var rs = new ReadableStream(); port.postMessage(rs, [rs]);");

        worker.Tasks.ProcessTasks();

        worker.Evaluate("arrived instanceof ReadableStream").AsBoolean().Should().BeTrue();
        worker.Evaluate("Object.getPrototypeOf(arrived) === ReadableStream.prototype").AsBoolean().Should().BeTrue();
        worker.Evaluate("arrived.locked").AsBoolean().Should().BeFalse();

        // event.ports carries the caller's ports and not the channel the stream created for itself, which no
        // script on either engine can ever name.
        worker.Evaluate("portCount").AsNumber().Should().Be(0);
    }

    [Test]
    public void NothingCrossesToAnEngineThatIsNeverPumped()
    {
        var (host, worker) = ConnectedPair();

        worker.Execute("port.onmessage = function (e) { drain(e.data, 'got'); };");
        host.Execute("""
            var rs = new ReadableStream({ start(c) { c.enqueue('a'); c.close(); } });
            port.postMessage(rs, [rs]);
            """);

        // Jint starts no threads, so the same contract a MessagePort carries applies to what rides one. The
        // observation has to be a non-pumping one, which is what LogLength is for.
        for (var i = 0; i < 5; i++)
        {
            host.Tasks.ProcessTasks();
        }

        LogLength(worker).Should().Be(0);
        Thread.Sleep(50);
        LogLength(worker).Should().Be(0);

        PumpBoth(host, worker, 8);
        Log(worker).Should().Be("got:a,got:done");
    }

    [Test]
    public void ChunksAreClonesOfTheReceivingRealmRatherThanSharedObjects()
    {
        var (host, worker) = ConnectedPair();

        worker.Execute("var seen = []; port.onmessage = function (e) { drainInto(e.data); };");
        worker.Execute("""
            function drainInto(stream) {
              (async function () {
                var reader = stream.getReader();
                for (;;) {
                  var r = await reader.read();
                  if (r.done) { return; }
                  seen.push(r.value);
                }
              })();
            }
            """);

        host.Execute("""
            var rs = new ReadableStream({ start(c) { c.enqueue(new Map([['k', { n: 1 }]])); c.close(); } });
            port.postMessage(rs, [rs]);
            """);

        PumpBoth(host, worker, 8);

        worker.Evaluate("seen.length").AsNumber().Should().Be(1);
        worker.Evaluate("seen[0] instanceof Map").AsBoolean().Should().BeTrue();
        worker.Evaluate("seen[0].get('k').n").AsNumber().Should().Be(1);
        worker.Evaluate("Object.getPrototypeOf(seen[0]) === Map.prototype").AsBoolean().Should().BeTrue();
    }

    // ---------------------------------------------------------------- backpressure across the boundary

    [Test]
    public void TheSendingEngineDoesNotRunAheadOfTheReceivingOne()
    {
        var (host, worker) = ConnectedPair();

        // A source with a large supply. Without backpressure it would be drained into the channel as fast as
        // the sender is pumped, whatever the receiver did. Capped rather than endless so that a loss of
        // backpressure fails an assertion instead of hanging the suite.
        host.Execute("""
            var produced = 0;
            var rs = new ReadableStream({
              pull(c) { if (produced >= 200) { c.close(); return; } c.enqueue('c' + produced++); }
            });
            port.postMessage(rs, [rs]);
            """);

        worker.Execute("var arrived = null; port.onmessage = function (e) { arrived = e.data; };");
        worker.Tasks.ProcessTasks();

        // Nobody has read yet, so the receiving side's high water mark of 0 has never asked for anything: the
        // sender is parked with at most a couple of chunks in hand.
        for (var i = 0; i < 20; i++)
        {
            host.Tasks.ProcessTasks();
        }

        var parked = host.Evaluate("produced").AsNumber();
        parked.Should().BeLessThanOrEqualTo(3);

        // One read releases a bounded amount of further production rather than the whole source.
        worker.Execute("var reader = arrived.getReader(); reader.read().then(function (r) { log.push(r.value); });");
        PumpBoth(host, worker, 6);

        Log(worker).Should().Be("c0");
        host.Evaluate("produced").AsNumber().Should().BeLessThanOrEqualTo(parked + 2);

        worker.Execute("reader.read().then(function (r) { log.push(r.value); });");
        PumpBoth(host, worker, 6);

        Log(worker).Should().Be("c0,c1");
    }

    // ---------------------------------------------------------------- errors and closing, both directions

    [Test]
    public void AnErrorOnTheSendingSideReachesTheReceivingStream()
    {
        var (host, worker) = ConnectedPair();

        worker.Execute("""
            port.onmessage = function (e) {
              e.data.getReader().read().then(
                function () { log.push('resolved'); },
                function (err) { log.push('rejected:' + err.name + ':' + err.message); });
            };
            """);

        host.Execute("""
            var controller;
            var rs = new ReadableStream({ start(c) { controller = c; } });
            port.postMessage(rs, [rs]);
            """);

        PumpBoth(host, worker, 4);
        Log(worker).Should().Be("");

        host.Execute("controller.error(new RangeError('the source failed'));");
        PumpBoth(host, worker, 4);

        // The reason is structured-cloned, so the receiver gets an error of its own realm carrying the same
        // name and message.
        Log(worker).Should().Be("rejected:RangeError:the source failed");
    }

    [Test]
    public void CancellingOnTheReceivingSideCancelsTheSourceOnTheSendingSide()
    {
        var (host, worker) = ConnectedPair();

        worker.Execute("var arrived = null; port.onmessage = function (e) { arrived = e.data; };");

        host.Execute("""
            var rs = new ReadableStream({
              start(c) { c.enqueue('a'); },
              cancel(reason) { log.push('source cancelled: ' + reason.message); }
            });
            port.postMessage(rs, [rs]);
            """);

        PumpBoth(host, worker, 4);
        Log(host).Should().Be("");

        worker.Execute("arrived.cancel(new Error('not interested'));");
        PumpBoth(host, worker, 4);

        Log(host).Should().Be("source cancelled: not interested");
    }

    [Test]
    public void ClosingTheSourcePropagatesForwardAcrossEngines()
    {
        var (host, worker) = ConnectedPair();

        worker.Execute("port.onmessage = function (e) { drain(e.data, 'got'); };");

        host.Execute("""
            var controller;
            var rs = new ReadableStream({ start(c) { controller = c; } });
            port.postMessage(rs, [rs]);
            """);

        PumpBoth(host, worker, 4);
        Log(worker).Should().Be("");

        host.Execute("controller.enqueue('only');");
        PumpBoth(host, worker, 4);
        Log(worker).Should().Be("got:only");

        host.Execute("controller.close();");
        PumpBoth(host, worker, 4);
        Log(worker).Should().Be("got:only,got:done");
    }

    [Test]
    public void ACloseAlreadyQueuedIsNotMistakenForALostChannel()
    {
        var (host, worker) = ConnectedPair();

        worker.Execute("var arrived = null; port.onmessage = function (e) { arrived = e.data; };");

        host.Execute("""
            var rs = new ReadableStream({ start(c) { c.enqueue('only'); c.close(); } });
            port.postMessage(rs, [rs]);
            """);

        worker.Tasks.ProcessTasks();

        // Two reads outstanding at once, so that the *chunk*'s own dispatch leaves a read request waiting and
        // ReadableStreamDefaultControllerEnqueue therefore pulls again on that very stack.
        worker.Execute("""
            var reader = arrived.getReader();
            reader.read().then(function (r) { log.push('1:' + r.value); }, function (e) { log.push('1!' + e.name); });
            reader.read().then(function (r) { log.push('2:' + r.value + ':' + r.done); }, function (e) { log.push('2!' + e.name); });
            """);

        // The host answers the pull, finishes the pipe and closes its end — all in one pump — so `chunk` and
        // `close` are both on the worker's queue *and* the far side reads as gone before the worker runs
        // again. That is the interleaving a cross-engine transfer makes reachable and a same-engine one does
        // not, and it is what JsMessagePort.IsChannelExhausted's queue test exists for: asking only "has the
        // far side gone" here would throw the `close` away and error a stream that is about to finish.
        host.Tasks.ProcessTasks();
        worker.Tasks.ProcessTasks();

        Log(worker).Should().Be("1:only,2:undefined:true");
    }

    // ---------------------------------------------------------------- a WritableStream across engines

    [Test]
    public void AWritableStreamTransferredToAnotherEngineDeliversWritesBackToItsSink()
    {
        var (host, worker) = ConnectedPair();

        worker.Execute("""
            var writer = null;
            port.onmessage = function (e) { writer = e.data.getWriter(); writer.write('one'); writer.write('two'); };
            """);

        host.Execute("""
            var ws = new WritableStream({
              write(chunk) { log.push('wrote:' + chunk); },
              close() { log.push('closed'); }
            });
            port.postMessage(ws, [ws]);
            """);

        host.Evaluate("ws.locked").AsBoolean().Should().BeTrue();

        PumpBoth(host, worker, 8);
        Log(host).Should().Be("wrote:one,wrote:two");

        worker.Execute("writer.close();");
        PumpBoth(host, worker, 8);
        Log(host).Should().Be("wrote:one,wrote:two,closed");
    }

    // ---------------------------------------------------------------- a TransformStream across engines

    [Test]
    public void ATransformStreamRoundTripsAcrossEngines()
    {
        var (host, worker) = ConnectedPair();

        // The transformer stays on the host: what crosses is a writable that feeds it and a readable that
        // drains it, each with a channel of its own.
        worker.Execute("""
            var writer = null;
            port.onmessage = function (e) {
              drain(e.data.readable, 'got');
              writer = e.data.writable.getWriter();
              writer.write('a');
              writer.write('b');
            };
            """);

        host.Execute("""
            var ts = new TransformStream({ transform(chunk, c) { c.enqueue(chunk.toUpperCase()); } });
            port.postMessage(ts, [ts]);
            """);

        host.Evaluate("ts.readable.locked").AsBoolean().Should().BeTrue();
        host.Evaluate("ts.writable.locked").AsBoolean().Should().BeTrue();

        PumpBoth(host, worker, 12);
        Log(worker).Should().Be("got:A,got:B");

        worker.Execute("writer.close();");
        PumpBoth(host, worker, 12);
        Log(worker).Should().Be("got:A,got:B,got:done");
    }

    // ---------------------------------------------------------------- what a restore does to the pipe

    [Test]
    public void ARestoreOnTheSendingEngineEndsTheReceivingStream()
    {
        var (host, worker) = ConnectedPair();
        var snapshot = host.Advanced.CaptureGlobalSnapshot();

        worker.Execute("var arrived = null; port.onmessage = function (e) { arrived = e.data; };");

        host.Execute("""
            var controller;
            var rs = new ReadableStream({ start(c) { controller = c; } });
            port.postMessage(rs, [rs]);
            """);

        PumpBoth(host, worker, 4);
        worker.Evaluate("arrived instanceof ReadableStream").AsBoolean().Should().BeTrue();

        // The restore closes every port the host had, which is the cascade that ends the stream's channel too.
        host.Advanced.RestoreGlobalSnapshot(snapshot);

        worker.Execute("""
            arrived.getReader().read().then(
              function () { log.push('resolved'); },
              function (e) { log.push('rejected:' + e.name); });
            """);

        PumpBoth(host, worker, 4);

        // Errored rather than left readable forever: the channel can never carry another chunk.
        Log(worker).Should().Be("rejected:TypeError");
    }

    [Test]
    public void ARestoreOnTheReceivingEngineEndsTheSendersPipe()
    {
        var (host, worker) = ConnectedPair();
        var snapshot = worker.Advanced.CaptureGlobalSnapshot();

        worker.Execute("var arrived = null; port.onmessage = function (e) { arrived = e.data; arrived.getReader(); };");

        host.Execute("""
            var pulls = 0;
            var controller;
            var rs = new ReadableStream({
              start(c) { controller = c; },
              pull() { pulls++; },
              cancel(reason) { log.push('source cancelled: ' + reason.name); }
            });
            port.postMessage(rs, [rs]);
            """);

        PumpBoth(host, worker, 4);

        // The receiving engine's cycle ends, which closes its ports — including the one the stream travels on.
        worker.Advanced.RestoreGlobalSnapshot(snapshot);

        // The sender is told, although it has nothing to send.
        host.Tasks.ProcessTasks();
        Log(host).Should().Be("source cancelled: TypeError");

        // And nothing is left running against the side that has gone: the source is not pulled again however
        // long the host is pumped.
        var pullsAtTheEnd = host.Evaluate("pulls").AsNumber();
        for (var i = 0; i < 5; i++)
        {
            host.Tasks.ProcessTasks();
        }

        host.Evaluate("pulls").AsNumber().Should().Be(pullsAtTheEnd);
    }

    /// <summary>Nothing arrives at the sink of an engine that has moved on, so the close must not report success.</summary>
    [Test]
    public void ACloseIsRejectedAfterTheEngineOfTheSinkWasRestored()
    {
        var (host, worker) = ConnectedPair();
        var snapshot = host.Advanced.CaptureGlobalSnapshot();

        worker.Execute("var arrived = null; port.onmessage = function (e) { arrived = e.data; };");
        host.Execute("var ws = new WritableStream(); port.postMessage(ws, [ws]);");
        PumpBoth(host, worker, 4);

        host.Advanced.RestoreGlobalSnapshot(snapshot);

        worker.Execute("""
            var writer = arrived.getWriter();
            writer.close().then(
              function () { log.push('close resolved'); },
              function (e) { log.push('close rejected:' + e.name); });
            writer.closed.catch(function (e) { log.push('closed rejected:' + e.name); });
            """);
        PumpBoth(host, worker, 4);

        Log(worker).Should().Be("close rejected:TypeError,closed rejected:TypeError");
    }

    [Test]
    public void DisposingTheReceivingEngineEndsTheSendersPipeTheSameWay()
    {
        var host = TransferEngine();
        var worker = TransferEngine();
        var pair = host.WebApi.CreateMessagePortPair(worker);
        host.SetValue("port", pair.Local);
        worker.SetValue("port", pair.Remote);

        host.Execute("var log = [];");
        worker.Execute("var arrived = null; port.onmessage = function (e) { arrived = e.data; arrived.getReader(); };");

        host.Execute("""
            var controller;
            var rs = new ReadableStream({
              start(c) { controller = c; },
              cancel(reason) { log.push('source cancelled: ' + reason.name); }
            });
            port.postMessage(rs, [rs]);
            """);

        host.Tasks.ProcessTasks();
        worker.Tasks.ProcessTasks();
        host.Tasks.ProcessTasks();

        worker.Dispose();

        host.Tasks.ProcessTasks();
        host.Evaluate("log.join(',')").AsString().Should().Be("source cancelled: TypeError");
    }

    // ---------------------------------------------------------------- the end that was not restored is told at once

    /// <summary>What ends the evaluation cycle of one of the two engines, or the engine.</summary>
    public enum End
    {
        Restore,
        Dispose,
        Retire,
    }

    private static void EndCycle(Engine engine, End end)
    {
        switch (end)
        {
            case End.Restore:
                engine.Advanced.RestoreGlobalSnapshot(engine.Advanced.CaptureGlobalSnapshot());
                break;
            case End.Dispose:
                engine.Dispose();
                break;
            default:
                engine.Advanced.Retire();
                break;
        }
    }

    /// <summary>
    /// The script that transfers a stream from the host to the worker, what the worker does with it before the other end is
    /// lost, and what the engine that goes on writes down without running any more script.
    /// </summary>
    private static IEnumerable<TestCaseData> LostChannels()
    {
        const string Source = """
            var controller;
            var stream = new ReadableStream({
              start(c) { controller = c; },
              cancel(reason) { log.push('source cancelled: ' + reason.name); }
            });
            """;
        const string Sink = """
            var stream = new WritableStream({
              write() { return new Promise(() => {}); },
              abort(reason) { log.push('sink aborted: ' + reason.name); }
            });
            """;

        foreach (var end in new[] { End.Restore, End.Dispose, End.Retire })
        {
            yield return Case("AReadThatWaits", Source, "tell('read', stream.getReader().read());", true, "read: TypeError");
            yield return Case("AnIdleReader", Source, "tell('closed', stream.getReader().closed);", true, "closed: TypeError");
            yield return Case("TheSourceOfAReadable", Source, "stream.getReader().read();", false, "source cancelled: TypeError");
            yield return Case("TheSourceOfAnIdleReadable", Source, "", false, "source cancelled: TypeError");
            yield return Case(
                "AWriteThatWaits",
                Sink,
                "var writer = stream.getWriter(); writer.write('a').then(() => { tell('write', writer.write('b')); tell('closed', writer.closed); });",
                true,
                "write: TypeError,closed: TypeError");
            yield return Case("AnIdleWriter", Sink, "tell('closed', stream.getWriter().closed);", true, "closed: TypeError");
            yield return Case("TheSinkOfAnIdleWritable", Sink, "", false, "sink aborted: TypeError");

            TestCaseData Case(string name, string transfer, string use, bool hostEnds, string log)
                => new TestCaseData(transfer, use, hostEnds, end, log).SetArgDisplayNames(name, end.ToString());
        }
    }

    [TestCaseSource(nameof(LostChannels))]
    public void TheOtherEndIsToldAtOnce(string transfer, string use, bool hostEnds, End end, string log)
    {
        var (host, worker) = ConnectedPair();
        TellPromises(worker);
        worker.Execute($$"""port.onmessage = e => { const stream = e.data; {{use}} };""");
        host.Execute(transfer + "port.postMessage(stream, [stream]);");
        PumpBoth(host, worker, 6);

        EndCycle(hostEnds ? host : worker, end);

        var goesOn = hostEnds ? worker : host;
        LogLength(goesOn).Should().Be(0);
        goesOn.Tasks.ProcessTasks();
        Log(goesOn).Should().Be(log);
    }

    /// <summary>A chunk that was sent before the end is still delivered, and the read after it is told of the end.</summary>
    [Test]
    public void AChunkOnItsWayArrivesBeforeTheEnd()
    {
        var (host, worker) = ConnectedPair();
        TellPromises(worker);
        worker.Execute("port.onmessage = e => { var reader = e.data.getReader(); tell('first', reader.read()); tell('second', reader.read()); };");
        host.Execute("var controller; var stream = new ReadableStream({ start(c) { controller = c; } }); port.postMessage(stream, [stream]);");
        PumpBoth(host, worker, 6);
        host.Execute("controller.enqueue('a');");

        EndCycle(host, End.Restore);

        LogLength(worker).Should().Be(0);
        worker.Tasks.ProcessTasks();
        Log(worker).Should().Be("first: a,second: TypeError");
    }

    /// <summary>
    /// A chunk that has arrived and that nobody has read yet stays readable, as after a close. The stream fails when the last
    /// one is taken, and not only when somebody reads again.
    /// </summary>
    [Test]
    public void AChunkThatHasArrivedStaysReadable(
        [Values(ReadGivenUp, "tell('first', reader.read()); tell('second', reader.read());")] string use,
        [Values] End end,
        [Values] bool readsBeforeTheNotice)
    {
        var (host, worker) = PairWithAChunkAhead(use);
        var next = use == ReadGivenUp ? "c0" : "c2";

        EndCycle(host, end);

        // Nothing else may touch the worker here: whatever runs script there delivers the notice as well.
        if (!readsBeforeTheNotice)
        {
            worker.Tasks.ProcessTasks();
        }

        worker.Execute("log = []; reader.releaseLock(); reader = stream.getReader(); tell('next', reader.read()); tell('closed', reader.closed);");
        Log(worker).Should().Be($"next: {next},closed: TypeError");
    }

    /// <summary>The same for a pipe, which has to write that chunk before it aborts its destination.</summary>
    [Test]
    public void AChunkThatHasArrivedGoesThroughAPipe()
    {
        var (host, worker) = PairWithAChunkAhead(ReadGivenUp);

        EndCycle(host, End.Restore);

        worker.Tasks.ProcessTasks();
        worker.Execute("""
            reader.releaseLock();
            tell('pipe', stream.pipeTo(new WritableStream({
              write(chunk) { log.push('wrote ' + chunk); },
              abort(reason) { log.push('aborted: ' + reason.name); }
            })));
            """);
        Log(worker).Should().Be("wrote c0,aborted: TypeError,pipe: TypeError");
    }

    /// <summary>The same for a tee, which has to pass that chunk on to both of its branches.</summary>
    [Test]
    public void AChunkThatHasArrivedReachesBothBranchesOfATee([Values] End end)
    {
        var (host, worker) = PairWithAChunkAhead(ReadGivenUp);

        EndCycle(host, end);

        worker.Tasks.ProcessTasks();
        worker.Execute("""
            reader.releaseLock();
            const [a, b] = stream.tee().map(branch => branch.getReader());
            tell('a1', a.read());
            tell('b1', b.read());
            tell('a2', a.read());
            tell('b2', b.read());
            """);
        Log(worker).Should().Be("a1: c0,b1: c0,a2: TypeError,b2: TypeError");
    }

    private const string ReadGivenUp = "reader.read().catch(() => {}); reader.releaseLock();";

    /// <summary>
    /// Two engines, and in the worker a <c>stream</c> in which a chunk waits after <paramref name="use"/> of its <c>reader</c>.
    /// </summary>
    private static (Engine Host, Engine Worker) PairWithAChunkAhead(string use)
    {
        var (host, worker) = ConnectedPair();
        TellPromises(worker);
        worker.Execute("var stream, reader; port.onmessage = e => { stream = e.data; reader = stream.getReader(); };");
        host.Execute("var count = 0; var stream = new ReadableStream({ pull(c) { c.enqueue('c' + count++); } }); port.postMessage(stream, [stream]);");
        PumpBoth(host, worker, 6);
        worker.Execute(use);
        PumpBoth(host, worker, 6);
        return (host, worker);
    }

    /// <summary>
    /// The engine lists its ports weakly, and only what ends with the cycle holds the source here. A collection that comes
    /// while the cycle ends must not take the port, or the other end waits for ever.
    /// </summary>
    [TestCase("held.push(controller);", End.Restore)]
    [TestCase("setTimeout(() => controller.close(), 1e6);", End.Restore)]
    [TestCase("setTimeout(() => controller.close(), 1e6);", End.Retire)]
    public void ACollectionWhileTheCycleEndsLosesNoNotice(string hold, End end)
    {
        var collection = new CollectionAtCycleEnd();
        var (host, worker) = ConnectedPair(options =>
        {
            options.UseWebApis(WebApiFeatures.Timers);
            collection.Install(options);
        });
        var snapshot = host.Advanced.CaptureGlobalSnapshot();
        TellPromises(worker);
        worker.Execute("port.onmessage = e => { tell('read', e.data.getReader().read()); };");
        host.Execute($$"""
            var held = [];
            for (let i = 0; i < 10; i++) {
              let controller;
              const stream = new ReadableStream({ start(c) { controller = c; } });
              port.postMessage(stream, [stream]);
              {{hold}}
            }
            """);
        PumpBoth(host, worker, 60);
        host.Execute(CollectionAtCycleEnd.Begin);

        LetGo(host, worker);

        collection.ExpectNow();
        if (end == End.Restore)
        {
            host.Advanced.RestoreGlobalSnapshot(snapshot);
        }
        else
        {
            EndCycle(host, end);
        }

        collection.HasRun.Should().BeTrue();
        worker.Tasks.ProcessTasks();
        Log(worker).Should().Be(string.Join(',', Enumerable.Repeat("read: TypeError", 10)));
    }

    /// <summary>
    /// Nothing in either engine refers to the stream, and the promise that somebody waits for does not lead to it. A collection
    /// long before the end still takes nothing.
    /// </summary>
    [Test]
    public void AWaitIsToldAlsoAfterACollection(
        [Values(
            "e.data.getReader().read()",
            "(async () => { for await (const chunk of e.data) { log.push(chunk); } })()",
            "e.data.tee()[0].getReader().read()",
            "e.data.pipeTo(new WritableStream())",
            WriteThatWaits)] string wait,
        [Values] End end)
    {
        var (host, worker) = ConnectedPair();
        TellPromises(worker);
        worker.Execute($$"""port.onmessage = e => { tell('wait', {{wait}}); };""");
        TransferTen(host, wait == WriteThatWaits ? StuckSink : "new ReadableStream()");
        PumpBoth(host, worker, 60);

        Collect(host, worker);
        EndCycle(host, end);

        worker.Tasks.ProcessTasks();
        Log(worker).Should().Be(string.Join(',', Enumerable.Repeat("wait: TypeError", 10)));
    }

    /// <summary>
    /// The engine in the middle has given the stream away again. Nobody waits there, so it holds nothing, and the read at the far
    /// end has to keep both channels.
    /// </summary>
    [Test]
    public void AReadKeepsAStreamThatWasTransferredTwice()
    {
        var (host, middle, third) = ConnectedThree();
        TellPromises(third);
        middle.Execute("port.onmessage = e => { next.postMessage(e.data, [e.data]); };");
        third.Execute("port.onmessage = e => { tell('read', e.data.getReader().read()); };");
        TransferTen(host, "new ReadableStream()");
        PumpAll(host, middle, third);

        Collect(host, middle, third);
        EndCycle(host, End.Restore);

        PumpAll(host, middle, third);
        Log(third).Should().Be(string.Join(',', Enumerable.Repeat("read: TypeError", 10)));
    }

    /// <summary>
    /// The engine in the middle has written before it gives the stream away. The pipe of the transfer has the lock then, but
    /// script still waits for its own writes, and only for those. Of the two writes of the third engine, the pipe is what waits
    /// for the last one.
    /// </summary>
    [TestCase(StuckSink, "", 10)]
    [TestCase("new WritableStream()", "", 0)]
    [TestCase(SinkThatTakesThree, "const writer = e.data.getWriter(); writer.write('d'); writer.write('e');", 0)]
    public void AWriteFromBeforeATransferKeepsTheStream(string stream, string use, int kept)
    {
        var streams = new List<WeakReference>();
        var (host, middle, third) = ConnectedThree();
        middle.SetValue("watch", new Action<Jint.Native.JsValue>(value => streams.Add(new WeakReference(value))));
        TellPromises(middle);
        middle.Execute("""
            port.onmessage = e => {
              watch(e.data);
              const writer = e.data.getWriter();
              for (const chunk of ['a', 'b', 'c']) { tell(chunk, writer.write(chunk)); }
              writer.releaseLock();
              next.postMessage(e.data, [e.data]);
            };
            """);

        // A stream that is not received stays alive in the queue of the port.
        third.Execute($$"""port.onmessage = e => { {{use}} };""");

        // As in OnlyAWaitKeepsAStream, the ten in the middle count.
        for (var i = 0; i < 3; i++)
        {
            TransferTen(host, stream);
        }

        PumpAll(host, middle, third);
        streams.Should().HaveCount(30);
        streams = streams.GetRange(10, 10);

        Collect(host, middle, third);
        streams.Count(static reference => reference.IsAlive).Should().Be(kept);

        EndCycle(host, End.Restore);
        PumpAll(host, middle, third);
        Log(middle).Split(',').Count(static line => line == "c: TypeError").Should().Be(kept * 3);
        Collect(host, middle, third);
        streams.Count(static reference => reference.IsAlive).Should().Be(0);
        GC.KeepAlive(host);
        GC.KeepAlive(middle);
        GC.KeepAlive(third);
    }

    private static (Engine Host, Engine Middle, Engine Third) ConnectedThree()
    {
        var (host, middle) = ConnectedPair();
        var (third, _) = ConnectedPair();
        var pair = middle.WebApi.CreateMessagePortPair(third);
        middle.SetValue("next", pair.Local);
        third.SetValue("port", pair.Remote);
        return (host, middle, third);
    }

    private static void PumpAll(Engine host, Engine middle, Engine third)
    {
        for (var i = 0; i < 60; i++)
        {
            host.Tasks.ProcessTasks();
            PumpBoth(middle, third, 1);
        }
    }

    /// <summary>The second one waits, because the sink never takes the first.</summary>
    private const string WriteThatWaits =
        "(async () => { const writer = e.data.getWriter(); await writer.write('a'); await writer.write('b'); })()";

    private const string StuckSink = "new WritableStream({ write() { return new Promise(() => {}); } })";

    private const string SinkThatTakesThree =
        "(() => { let n = 0; return new WritableStream({ write() { return ++n > 3 ? new Promise(() => {}) : undefined; } }); })()";

    private const string Endless = "new ReadableStream({ pull(c) { c.enqueue('a'); } })";

    /// <summary>
    /// Only a read or a write that waits keeps a stream. The pipe of the transfer does not, although it always has a chunk that
    /// waits, or a read.
    /// </summary>
    [TestCase("new ReadableStream()", "e.data.getReader().read();", 10)]
    [TestCase("new ReadableStream()", "e.data.getReader();", 0)]
    [TestCase("new ReadableStream()", "const reader = e.data.getReader(); reader.read().catch(() => {}); reader.releaseLock();", 0)]
    [TestCase(Endless, "", 0)]
    [TestCase(Endless, "e.data.getReader().read();", 0)]
    [TestCase("new ReadableStream()", "e.data.getReader().closed.catch(() => {});", 0)]
    [TestCase(StuckSink, WriteThatWaits, 10)]
    [TestCase(StuckSink, "", 0)]
    [TestCase("new WritableStream()", "e.data.getWriter().write('a');", 0)]
    public void OnlyAWaitKeepsAStream(string stream, string use, int kept)
    {
        var streams = new List<WeakReference>();
        var (host, worker) = ConnectedPair();
        worker.SetValue("watch", new Action<Jint.Native.JsValue>(value => streams.Add(new WeakReference(value))));
        worker.Execute($$"""port.onmessage = e => { watch(e.data); {{use}} };""");

        // An expression remembers the last object it has read from, and the end is told in reverse order. So the ten that count
        // are in the middle.
        for (var i = 0; i < 3; i++)
        {
            TransferTen(host, stream);
        }

        PumpBoth(host, worker, 60);
        streams.Should().HaveCount(30);
        streams = streams.GetRange(10, 10);

        Collect(host, worker);
        streams.Count(static reference => reference.IsAlive).Should().Be(kept);

        // The end of either cycle ends the wait.
        EndCycle(kept == 0 ? worker : host, End.Restore);
        worker.Tasks.ProcessTasks();
        Collect(host, worker);
        streams.Count(static reference => reference.IsAlive).Should().Be(0);
        GC.KeepAlive(host);
        GC.KeepAlive(worker);
    }

    /// <summary>
    /// A stream that has not been received waits in the queue of an ordinary port. Only the globals hold that one, and a
    /// collection comes after the restore has let go of them.
    /// </summary>
    [Test]
    public void ACollectionWhileTheCycleEndsLosesNoStreamOnItsWay()
    {
        var collection = new CollectionAtCycleEnd();
        var (host, worker) = ConnectedPair(collection.Install);
        var snapshot = host.Advanced.CaptureGlobalSnapshot();
        ConnectOnce(host, worker);
        worker.Execute("""
            var stream = new ReadableStream({ cancel(reason) { log.push('source cancelled: ' + reason.name); } });
            other.postMessage(stream, [stream]);
            other = null;
            """);
        host.Execute(CollectionAtCycleEnd.Begin);
        LetGo(host, worker);

        collection.ExpectNow();
        host.Advanced.RestoreGlobalSnapshot(snapshot);

        collection.HasRun.Should().BeTrue();
        worker.Tasks.ProcessTasks();
        Log(worker).Should().Be("source cancelled: TypeError");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ConnectOnce(Engine host, Engine worker)
    {
        var pair = host.WebApi.CreateMessagePortPair(worker);
        host.SetValue("other", pair.Local);
        worker.SetValue("other", pair.Remote);
    }

    private static void TransferTen(Engine host, string stream) => host.Execute($$"""
        for (let i = 0; i < 10; i++) {
          const stream = {{stream}};
          port.postMessage(stream, [stream]);
        }
        """);

    private static void Collect(params Engine[] engines)
    {
        LetGo(engines);
        GC.Collect(2, GCCollectionMode.Forced, blocking: true);
        GC.WaitForPendingFinalizers();
        GC.Collect(2, GCCollectionMode.Forced, blocking: true);
    }

    /// <summary>
    /// The caches of the interpreter, and the last jobs that have run, can keep an end alive that nothing else holds.
    /// </summary>
    private static void LetGo(params Engine[] engines)
    {
        foreach (var engine in engines)
        {
            for (var i = 0; i < 200; i++)
            {
                engine.Tasks.Post(static () => { });
            }

            engine.Tasks.ProcessTasks();
            engine.Advanced.DiscardInterpreterCaches();
        }
    }

    /// <summary>The notice is a task, so script that already runs can write before it. That chunk goes nowhere.</summary>
    [Test]
    public void AWriteBeforeTheNoticeFails()
    {
        var (host, worker) = ConnectedPair();
        TellPromises(worker);
        worker.Execute("var writer; port.onmessage = e => { writer = e.data.getWriter(); };");
        host.Execute("var stream = new WritableStream(); port.postMessage(stream, [stream]);");
        PumpBoth(host, worker, 6);

        EndCycle(host, End.Restore);

        worker.Execute("tell('write', writer.write('a')); tell('next', writer.write('b')); tell('closed', writer.closed);");
        Log(worker).Should().Be("write: TypeError,next: TypeError,closed: TypeError");
    }

    /// <summary>An engine in the middle passed the stream on, so both of its ports close with its cycle.</summary>
    [Test]
    public void BothNeighboursOfAnEngineInTheMiddleAreTold()
    {
        var (host, worker) = ConnectedPair();
        var last = TransferEngine();
        var pair = worker.WebApi.CreateMessagePortPair(last);
        worker.SetValue("next", pair.Local);
        last.SetValue("port", pair.Remote);
        last.Execute("var log = [];");
        TellPromises(last);

        last.Execute("port.onmessage = e => { tell('read', e.data.getReader().read()); };");
        worker.Execute("port.onmessage = e => { next.postMessage(e.data, [e.data]); };");
        host.Execute("var stream = new ReadableStream({ cancel(reason) { log.push('source cancelled: ' + reason.name); } }); port.postMessage(stream, [stream]);");
        for (var i = 0; i < 6; i++)
        {
            PumpBoth(host, worker, 1);
            last.Tasks.ProcessTasks();
        }

        EndCycle(worker, End.Restore);

        host.Tasks.ProcessTasks();
        last.Tasks.ProcessTasks();
        Log(host).Should().Be("source cancelled: TypeError");
        Log(last).Should().Be("read: TypeError");
    }

    /// <summary>The stream itself is still on its way when one of the engines is restored.</summary>
    [Test]
    public void AStreamOnItsWayIsToldToo([Values] bool hostEnds)
    {
        var (host, worker) = ConnectedPair();
        TellPromises(worker);
        worker.Execute("port.onmessage = e => { tell('closed', e.data.getReader().closed); };");
        host.Execute("var stream = new ReadableStream({ cancel(reason) { log.push('source cancelled: ' + reason.name); } }); port.postMessage(stream, [stream]);");

        EndCycle(hostEnds ? host : worker, End.Restore);

        var goesOn = hostEnds ? worker : host;
        PumpBoth(host, worker, 4);
        Log(goesOn).Should().Be(hostEnds ? "closed: TypeError" : "source cancelled: TypeError");
    }

    /// <summary>
    /// The engine that goes on blocks its own thread in a wait, and nothing but the restore on the other thread can end that.
    /// </summary>
    [Test]
    public async Task AnEngineThatWaitsOnItsOwnThreadIsWoken()
    {
        var (host, worker) = ConnectedPair();
        worker.Execute("var arrived; port.onmessage = e => { arrived = e.data.getReader(); };");
        host.Execute("var stream = new ReadableStream(); port.postMessage(stream, [stream]);");
        PumpBoth(host, worker, 6);

        var read = worker.Evaluate("arrived.read().then(() => 'read', e => e.name)");
        var outcome = "";
        var wait = DedicatedThread.RunAsync(() => outcome = read.UnwrapIfPromise(TimeSpan.FromSeconds(10)).AsString());

        EndCycle(host, End.Restore);

        await wait;
        outcome.Should().Be("TypeError");
    }

    /// <summary><c>tell</c> writes down how a promise settles. A promise that stays pending leaves no line.</summary>
    private static void TellPromises(Engine engine) => engine.Execute("""
        function tell(name, promise) {
          promise.then(r => { log.push(name + ': ' + (r && 'done' in r ? (r.done ? 'done' : r.value) : 'ok')); }, e => { log.push(name + ': ' + e.name); });
        }
        """);
}
#endif
