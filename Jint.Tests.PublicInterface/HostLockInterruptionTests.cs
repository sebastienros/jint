#if NET8_0_OR_GREATER
#nullable enable

using Jint.Runtime;
using Jint.WebApi;

namespace Jint.Tests.PublicInterface;

/// <summary>
/// An exception that script cannot catch ends the callback of <c>navigator.locks.request</c>: a limit, or an exception of a
/// host function. The host gets the exception, and the lock is given back as after a <c>throw</c>.
/// </summary>
public class HostLockInterruptionTests
{
    private const string Request = "state.request = navigator.locks.request('a', () => { stop(); });";

    /// <param name="Name">What the callback does when it is interrupted.</param>
    /// <param name="Script">Requests the lock <c>a</c> and leaves the promise in <c>state.request</c>.</param>
    public sealed record Shape(string Name, string Script)
    {
        public override string ToString() => Name;
    }

    private static readonly Shape[] _shapes =
    [
        new("callback", Request),
        new("callback of a shared lock", "state.request = navigator.locks.request('a', { mode: 'shared' }, () => { stop(); });"),
        new("then getter of the answer", "state.request = navigator.locks.request('a', () => ({ get then() { stop(); } }));"),
        new("async callback", "state.request = navigator.locks.request('a', async () => { await null; stop(); });"),
        new("callback without the lock", """
            navigator.locks.request('a', () => { state.request = navigator.locks.request('a', { ifAvailable: true }, () => { stop(); }); });
            """),
    ];

    private static Engine CreateEngine(Interruption interruption, LockManager? manager = null)
        => InterruptibleEngine.Create(interruption, options =>
        {
            options.UseWebApis(WebApiFeatures.WebLocks);
            if (manager is not null)
            {
                options.UseWebLocks(manager);
            }
        });

    /// <summary>How the interrupted request ended, which locks are held, and what the next request for the lock gets.</summary>
    private static string Outcome(Engine engine)
    {
        engine.Execute("""
            state.log = [];
            state.request.then(() => { state.log.push('fulfilled'); }, e => { state.error = e; state.log.push(e.message); });
            """);
        engine.Tasks.ProcessTasks();
        engine.Execute("navigator.locks.query().then(x => { state.log.push(x.held.length + ' held'); });");
        engine.Tasks.ProcessTasks();
        engine.Execute("navigator.locks.request('a', () => { state.log.push('granted'); });");
        engine.Tasks.ProcessTasks();
        return engine.Evaluate("state.log.join()").AsString();
    }

    [Test]
    public void TheLockIsReleasedAndTheRequestRejected([Values] Interruption interruption, [ValueSource(nameof(_shapes))] Shape shape)
    {
        var engine = CreateEngine(interruption);

        var failure = Caught.Exception(() => engine.Execute(shape.Script));
        failure.ShouldBeTheInterruption(interruption);

        Outcome(engine).Should().Be(
            (shape.Name == "async callback" ? "The async function was interrupted." : "The promise job was interrupted.") + ",0 held,granted");
        var error = Caught.Exception(() => engine.Execute("throw state.error;"));
        JintException.TryGetClrException(error, out var original).Should().BeTrue();
        original.Should().BeSameAs(failure);
    }

    /// <summary>
    /// This limit ends the evaluation cycle too, which takes the locks from the engine. It also drops every reaction, so the
    /// request does not hear how the promise of an async callback has ended.
    /// </summary>
    [Test]
    public void AMemoryLimitDoesTheSame([ValueSource(nameof(_shapes))] Shape shape)
    {
        var engine = new Engine(static options => options.UseWebApis(WebApiFeatures.WebLocks).LimitMemory(16_000_000));
        engine.Execute("""
            var state = { };
            function stop() { const kept = []; for (;;) { kept.push(new Array(1000).fill(kept.length)); } }
            """);

        Caught.Exception(() => engine.Execute(shape.Script)).Should().BeOfType<MemoryLimitExceededException>();

        Outcome(engine).Should().Be((shape.Name == "async callback" ? "" : "The promise job was interrupted.,") + "0 held,granted");
    }

    /// <summary>The host gets the exception, so it does not hear of the same failure as a rejection that nothing handled.</summary>
    [Test]
    public void TheHostHearsOfItOnce([ValueSource(nameof(_shapes))] Shape shape)
    {
        var engine = CreateEngine(Interruption.HostException);
        var reports = new List<string>();
        engine.Tasks.PromiseRejectionTracker += (_, args) => reports.Add($"{args.Operation} {args.Value}");

        Caught.Exception(() => engine.Execute(shape.Script)).ShouldBeTheInterruption(Interruption.HostException);
        engine.Execute("0");
        engine.Tasks.ProcessTasks();

        reports.Should().BeEmpty();
    }

    /// <summary>
    /// The next request is granted by a job of a later call. In the interrupted one its callback would run with the limits
    /// used up, or while the exception is still on its way.
    /// </summary>
    [Test]
    public void AWaitingRequestIsGrantedInALaterCall([Values] Interruption interruption)
    {
        var engine = CreateEngine(interruption);

        Caught.Exception(() => engine.Execute($$"""
            state.log = [];
            {{Request}}
            navigator.locks.request('a', () => { state.log.push('granted'); });
            """)).ShouldBeTheInterruption(interruption);
        engine.Evaluate("state.log.length").AsNumber().Should().Be(0);

        engine.Tasks.ProcessTasks();
        engine.Evaluate("state.log.join()").AsString().Should().Be("granted");
    }

    /// <summary>A lock belongs to every engine with the same manager, so the interrupted engine must not keep it from them.</summary>
    [Test]
    public void ARequestOfAnotherEngineIsGranted([Values] Interruption interruption)
    {
        var manager = new LockManager();
        var engine = CreateEngine(interruption, manager);
        var other = CreateEngine(interruption, manager);

        Caught.Exception(() => engine.Execute(Request)).ShouldBeTheInterruption(interruption);
        other.Execute("state.granted = false; navigator.locks.request('a', () => { state.granted = true; });");

        engine.Tasks.ProcessTasks();
        other.Tasks.ProcessTasks();

        other.Evaluate("state.granted").AsBoolean().Should().BeTrue();
    }

    /// <summary>A lock that was stolen is not the callback's to give back, and its request has failed for that reason.</summary>
    [Test]
    public void AStolenLockStaysWithTheOneThatTookIt([Values] Interruption interruption)
    {
        var engine = CreateEngine(interruption);

        Caught.Exception(() => engine.Execute("""
            state.request = navigator.locks.request('a', () => {
                navigator.locks.request('a', { steal: true }, () => new Promise(resolve => { state.release = resolve; }));
                stop();
            });
            """)).ShouldBeTheInterruption(interruption);
        engine.Execute("state.log = []; state.request.catch(e => { state.log.push(e.name); });");
        engine.Tasks.ProcessTasks();
        engine.Execute("navigator.locks.request('a', () => { state.log.push('granted'); });");
        engine.Tasks.ProcessTasks();
        engine.Evaluate("state.log.join()").AsString().Should().Be("AbortError");

        engine.Execute("state.release();");
        engine.Tasks.ProcessTasks();
        engine.Evaluate("state.log.join()").AsString().Should().Be("AbortError,granted");
    }
}
#endif
