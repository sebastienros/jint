#if NET8_0_OR_GREATER
#nullable enable

using System.Runtime.CompilerServices;
using Jint.Native;
using Jint.Runtime.Interop;

namespace Jint.Tests.PublicInterface;

/// <summary>
/// A job that has run leaves nothing behind: what it captured can be collected, also when the engine goes back into a pool.
/// </summary>
[NonParallelizable]
public class HostFinishedJobTests
{
    private const int Messages = 10;

    /// <summary>
    /// Each message is a task that calls a listener, and the checkpoint after the listener runs its reaction. The second
    /// channel has a task waiting in front of that reaction.
    /// </summary>
    private const string Arrange = """
        function listen(channel) {
          channel.port2.onmessage = () => { Promise.resolve().then(reaction()); };
          return channel.port1;
        }
        var ports = [listen(new MessageChannel()), listen(new MessageChannel())];
        """;

    /// <param name="separateTasks">IndexedDB gives tasks a queue of their own.</param>
    /// <param name="restore">Whether the globals are restored after the jobs have run.</param>
    [Test]
    public void NothingThatAFinishedJobCapturedStaysReachable([Values] bool separateTasks, [Values] bool restore)
    {
        var captured = new List<WeakReference>();
        var engine = new Engine(options => options.UseWebApis(
            WebApiFeatures.Messaging | (separateTasks ? WebApiFeatures.IndexedDb : WebApiFeatures.None)));
        engine.SetValue("reaction", new Func<JsValue>(() =>
        {
            // From the host, because the interpreter remembers the variables that a function of the script used last.
            var reaction = new ClrFunction(engine, "reaction", static (_, _) => JsValue.Undefined);
            captured.Add(new WeakReference(reaction));
            return reaction;
        }));
        engine.Execute(Arrange);
        var snapshot = engine.Advanced.CaptureGlobalSnapshot();

        // One round proves little: what is kept depends on where in its queue a job was.
        for (var round = 0; round < 5; round++)
        {
            captured.Clear();
            engine.Execute($"for (let i = 0; i < {Messages}; i++) {{ ports[i % 2].postMessage(i); }}");
            for (var i = 0; i < Messages; i++)
            {
                captured.Add(PostTask(engine));
            }

            engine.Tasks.ProcessTasks();
            captured.Should().HaveCount(2 * Messages);

            if (restore)
            {
                engine.Advanced.RestoreGlobalSnapshot(snapshot);
                engine.Execute(Arrange);
            }

            // The arguments of the last call may stay in the pool of the engine.
            engine.Execute("Promise.resolve().then(() => {});");
            Collect();

            captured.Count(static reference => reference.IsAlive).Should().Be(0, "round {0}", round);
        }
    }

    /// <summary>The checkpoint after the listener stops at the task, which the engine then keeps outside of its queue.</summary>
    [Test]
    public void ATaskThatACheckpointStoppedAtLeavesNothingBehind()
    {
        WeakReference? captured = null;
        var engine = new Engine(static options => options.UseWebApis(WebApiFeatures.Events));
        engine.SetValue("defer", new Action(() => captured = PostTask(engine)));
        engine.Execute("var target = new EventTarget(); target.addEventListener('ping', () => { defer(); });");

        // From the host, because no checkpoint follows a listener that script calls.
        engine.Call(engine.Evaluate("target.dispatchEvent"), engine.GetValue("target"), [engine.Evaluate("new Event('ping')")]);
        Collect();
        captured!.IsAlive.Should().BeTrue("the task still waits");

        engine.Tasks.ProcessTasks();
        Collect();
        captured.IsAlive.Should().BeFalse();
    }

    private static void Collect()
    {
        GC.Collect(2, GCCollectionMode.Forced, blocking: true);
        GC.WaitForPendingFinalizers();
        GC.Collect(2, GCCollectionMode.Forced, blocking: true);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference PostTask(Engine engine)
    {
        var captured = new object();
        engine.Tasks.Post(() => GC.KeepAlive(captured));
        return new WeakReference(captured);
    }
}
#endif
