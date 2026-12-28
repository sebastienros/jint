#nullable enable

using Jint.Native;
using Jint.Runtime;

namespace Jint.Tests.PublicInterface;

/// <summary>
/// What an import finds after an exception that script cannot catch, a limit or one of a host function, has ended the
/// body of a module. As after a <c>throw</c> (https://tc39.es/ecma262/#sec-moduleevaluation, step 9), the module is
/// evaluated and keeps its error, and so does every module that needs it. A new evaluation cycle gives them a new start.
/// </summary>
/// <remarks>
/// A module that was left in the middle of its evaluation used to be handed out half run, or to make the next import wait
/// for <c>PromiseTimeout</c>. No import here waits for anything but jobs, so only a fault reaches that timeout.
/// </remarks>
public class HostModuleInterruptionTests
{
    private const string InterruptedMessage = "The evaluation of the module was interrupted.";

    public enum Interruption
    {
        HostException,
        StatementLimit,
#if NET8_0_OR_GREATER
        TimeLimit,
#endif
    }

    /// <summary>
    /// An engine with modules whose body ends in <c>stop()</c>. <c>log</c> records each start of a body, and
    /// <c>state.passes</c> lets a body run to its end.
    /// </summary>
    private sealed class Host
    {
        private readonly List<string> _log = [];

        internal Host(Interruption interruption = Interruption.HostException, bool afterAwait = false, Action<Options>? configure = null)
        {
            var interrupt = new Action(static () => { });
            Engine = new Engine(options =>
            {
                switch (interruption)
                {
                    case Interruption.HostException:
                        interrupt = static () => throw new InvalidOperationException("secret of the host");
                        break;
                    case Interruption.StatementLimit:
                        options.LimitStatements(1_000);
                        break;
#if NET8_0_OR_GREATER
                    case Interruption.TimeLimit:
                        var clock = new ShiftedClock();
                        options.Constraints.TimeProvider = clock;
                        options.LimitExecutionTime(TimeSpan.FromHours(1));
                        interrupt = () => clock.Shift(TimeSpan.FromHours(2));
                        break;
#endif
                }

                configure?.Invoke(options);
            });

            Engine.SetValue("log", new Action<string>(_log.Add));
            Engine.SetValue("interrupt", interrupt);
            Engine.SetValue("attempt", new Action<string[]>(specifiers => Attempts.AddRange(specifiers.Select(Import))));
            Engine.Execute("var state = { passes: false }; function stop() { if (!state.passes) { interrupt(); for (;;) { } } }");

            var wait = afterAwait ? "await null; " : "";
            Engine.Modules.Add("m", $"log('m'); {wait}stop(); export const v = 1;");
            Engine.Modules.Add("main", "import { v } from 'm'; log('main'); export const w = v + 1;");
            Engine.Modules.Add("other", "import { v } from 'm'; log('other'); export const w = v + 2;");
            Engine.Modules.Add("cycleA", $"import {{ b }} from 'cycleB'; log('a'); {wait}stop(); export const a = 1; export const sum = () => a + b;");
            Engine.Modules.Add("cycleB", "import { a } from 'cycleA'; log('b'); export const b = 10; export const sum = () => a + b;");
            Engine.Modules.Add("defers", "import defer * as d from 'm'; export const read = () => d.v;");
        }

        internal Engine Engine { get; }

        internal string Log => string.Join(",", _log);

        /// <summary>How each import ended that a script made with <c>attempt(specifiers)</c>.</summary>
        internal List<Exception?> Attempts { get; } = [];

        internal Exception? Import(string specifier) => Caught.Exception(() => Engine.Modules.Import(specifier));

        internal Exception? Pump() => Caught.Exception(() => Engine.Tasks.ProcessTasks());
    }

#if NET8_0_OR_GREATER
    /// <summary>The real clock, so that <c>PromiseTimeout</c> works, which a test can put forward.</summary>
    private sealed class ShiftedClock : TimeProvider
    {
        private long _shift;

        public override long GetTimestamp() => base.GetTimestamp() + _shift;

        internal void Shift(TimeSpan time) => _shift += (long) (time.TotalSeconds * TimestampFrequency);
    }
#endif

    private static void ShouldBeTheInterruption(Exception? failure, Interruption interruption)
    {
        switch (interruption)
        {
            case Interruption.HostException:
                failure.Should().BeOfType<InvalidOperationException>().Which.Message.Should().Be("secret of the host");
                break;
            case Interruption.StatementLimit:
                failure.Should().BeOfType<StatementsCountOverflowException>();
                break;
            default:
                failure.Should().BeOfType<TimeoutException>();
                break;
        }
    }

    /// <summary>The error that a module keeps, which stands for <paramref name="original"/>.</summary>
    private static void ShouldBeKeptErrorOf(Exception? failure, Exception? original)
    {
        failure.Should().BeOfType<JavaScriptException>().Which.Message.Should().Be(InterruptedMessage);
        JintException.TryGetClrException(failure, out var clrException).Should().BeTrue();
        clrException.Should().BeSameAs(original);
    }

    [Test]
    public void ALaterCallGetsTheErrorOfAnInterruptedModule(
        [Values] Interruption interruption,
        [Values] bool afterAwait,
        [Values("m", "main")] string first,
        [Values("m", "main", "other", "defers")] string second)
    {
        var host = new Host(interruption, afterAwait);

        var failure = host.Import(first);
        ShouldBeTheInterruption(failure, interruption);

        if (second == "defers")
        {
            // A module that has failed is evaluated, so a deferred import has nothing to wait for. Reading it throws.
            var read = host.Engine.Modules.Import("defers").Get("read");
            ShouldBeKeptErrorOf(Caught.Exception(() => read.Call()), failure);
        }
        else
        {
            ShouldBeKeptErrorOf(host.Import(second), failure);
            ShouldBeKeptErrorOf(host.Import(second), failure);
        }

        host.Log.Should().Be("m", "a body is run once, and not at all when a module it needs has failed");
    }

    /// <summary>
    /// A host function can keep the exception of a nested import to itself and import again. A limit is still exceeded
    /// then, so it may be what ends the second import too.
    /// </summary>
    [Test]
    public void TheSameCallGetsTheErrorOfAnInterruptedModule(
        [Values] Interruption interruption,
        [Values] bool afterAwait,
        [Values("m", "main")] string first,
        [Values("m", "main", "other")] string second)
    {
        var host = new Host(interruption, afterAwait);

        Caught.Exception(() => host.Engine.Execute($"attempt(['{first}', '{second}']);"));

        host.Attempts.Should().HaveCount(2);
        ShouldBeTheInterruption(host.Attempts[0], interruption);
        if (host.Attempts[1] is JavaScriptException)
        {
            ShouldBeKeptErrorOf(host.Attempts[1], host.Attempts[0]);
        }
        else
        {
            interruption.Should().NotBe(Interruption.HostException);
            ShouldBeTheInterruption(host.Attempts[1], interruption);
        }

        ShouldBeKeptErrorOf(host.Import(second), host.Attempts[0]);
        host.Log.Should().Be("m");
    }

    [Test]
    public void EveryMemberOfACycleGetsTheError(
        [Values] Interruption interruption,
        [Values] bool afterAwait,
        [Values("cycleA", "cycleB")] string first,
        [Values("cycleA", "cycleB")] string second)
    {
        var host = new Host(interruption, afterAwait);

        var failure = host.Import(first);
        ShouldBeTheInterruption(failure, interruption);
        var log = host.Log;

        ShouldBeKeptErrorOf(host.Import(second), failure);
        host.Log.Should().Be(log);
    }

    /// <summary>A host that polls has to learn that its import has ended, although the exception came out of the pump.</summary>
    [Test]
    public void AnImportThatTheHostPollsEnds(
        [Values] Interruption interruption,
        [Values] bool afterAwait,
        [Values("m", "main")] string specifier)
    {
        var host = new Host(interruption, afterAwait);
        var import = host.Engine.Modules.StartImport(specifier);

        var failure = host.Pump();
        ShouldBeTheInterruption(failure, interruption);
        host.Pump().Should().BeNull();

        import.IsFaulted.Should().BeTrue();
        JintException.TryGetClrException(Caught.Exception(() => import.GetResult()), out var clrException).Should().BeTrue();
        clrException.Should().BeSameAs(failure);
    }

    [Test]
    public async Task TheTaskOfAnImportFailsWithTheInterruptionAndALaterOneWithTheErrorOfTheModule(
        [Values] Interruption interruption,
        [Values] bool afterAwait)
    {
        var host = new Host(interruption, afterAwait);

        var failure = await Caught.ExceptionAsync(() => host.Engine.Modules.ImportAsync("main"));
        ShouldBeTheInterruption(failure, interruption);

        var later = await Caught.ExceptionAsync(() => host.Engine.Modules.ImportAsync("main"));
        later.Should().BeOfType<PromiseRejectedException>();
        JintException.TryGetClrException(later, out var clrException).Should().BeTrue();
        clrException.Should().BeSameAs(failure);
        host.Log.Should().Be("m");
    }

    /// <summary>
    /// Script hears of the interruption only in a later call, because the exception ends the one it happens in. What it
    /// reads names no detail of the host, unless the host allows that.
    /// </summary>
    [Test]
    public void AnImportOfAScriptIsRejectedOnceTheCallHasEnded(
        [Values] bool afterAwait,
        [Values("import('m')", "import('main')", "import.defer('stopsThenAwaits')")] string import,
        [Values] bool exposeDetails)
    {
        var host = new Host(afterAwait: afterAwait, configure: options => options.Interop.ExposeDetailedExceptionMessages = exposeDetails);
        host.Engine.Modules.Add("stopsThenAwaits", "stop(); await null;");

        ShouldBeTheInterruption(
            Caught.Exception(() => host.Engine.Execute($"{import}.then(ns => ns.v).catch(e => {{ state.first = e; }});")),
            Interruption.HostException);
        host.Engine.Execute($"{import}.then(ns => ns.v).catch(e => {{ state.second = e; }});");

        host.Engine.Evaluate("state.first.message").AsString().Should().Be(exposeDetails ? $"{InterruptedMessage} secret of the host" : InterruptedMessage);
        host.Engine.Evaluate("state.first === state.second").AsBoolean().Should().BeTrue("a module has one error for all who import it");
    }

    /// <summary>
    /// An <c>import()</c> without a handler that was under way fails with the exception that the host gets, so that is the
    /// only report. One that starts later fails without an exception, so its rejection is reported as any other. A deferred
    /// one succeeds then, because its module is evaluated, and only reading the namespace throws.
    /// </summary>
    [Test]
    public void OnlyALaterImportOfAScriptIsReportedAsAnUnhandledRejection(
        [Values] bool afterAwait,
        [Values("import('m')", "import('main')", "import.defer('stopsThenAwaits')", "import.defer('awaitsThenStops')")] string import)
    {
        var host = new Host(afterAwait: afterAwait);
        host.Engine.Modules.Add("stopsThenAwaits", "stop(); await null;");
        host.Engine.Modules.Add("awaitsThenStops", "await null; stop();");
        var reports = new List<string>();
        host.Engine.Tasks.PromiseRejectionTracker += (_, args) => reports.Add(args.Value?.ToString() ?? "");

        ShouldBeTheInterruption(Caught.Exception(() => host.Engine.Execute(import)), Interruption.HostException);
        host.Pump().Should().BeNull();
        host.Engine.Execute("0");
        reports.Should().BeEmpty("the host has got the exception");

        host.Engine.Execute(import);
        string[] expected = import.StartsWith("import.defer", StringComparison.Ordinal) ? [] : [$"Error: {InterruptedMessage}"];
        reports.Should().Equal(expected);
    }

    /// <summary>
    /// A member of a cycle and its root can fail with two errors, one of them an interruption. An import of the member waits
    /// for the root, so the error of the root is what decides whether the host has heard of it. A module hears of a
    /// <c>throw</c> one job later than of an interruption, so the interrupted one waits once more.
    /// </summary>
    [Test]
    public void AnImportOfACycleMemberIsReportedByTheErrorOfTheCycleRoot([Values] bool rootIsInterrupted)
    {
        var host = new Host();
        host.Engine.Modules.Add("dependency", rootIsInterrupted ? "await 0; await 0; stop();" : "await 0; throw new Error('of dependency');");
        host.Engine.Modules.Add("root", "import 'dependency'; import 'member';");
        host.Engine.Modules.Add("member", $"import 'root'; await 0; {(rootIsInterrupted ? "throw new Error('of member');" : "await 0; stop();")}");
        var reports = new List<string>();
        host.Engine.Tasks.PromiseRejectionTracker += (_, args) => reports.Add(args.Value?.ToString() ?? "");

        ShouldBeTheInterruption(Caught.Exception(() => host.Engine.Execute("import('root').catch(() => {}); import('member');")), Interruption.HostException);
        host.Pump().Should().BeNull();

        string[] expected = rootIsInterrupted ? [] : ["Error: of dependency"];
        reports.Should().Equal(expected);
    }

    /// <summary>The host gets the exception, so it is not told of the same failure as a rejection that nothing handled.</summary>
    [Test]
    public void AnInterruptedImportIsNotReportedAsAnUnhandledRejection([Values] bool afterAwait)
    {
        var host = new Host(afterAwait: afterAwait);
        var reports = new List<string>();
        host.Engine.Tasks.PromiseRejectionTracker += (_, args) => reports.Add(args.Value?.ToString() ?? "");

        ShouldBeTheInterruption(host.Import("main"), Interruption.HostException);
        host.Pump().Should().BeNull();

        reports.Should().BeEmpty();
    }

    /// <summary>
    /// A restore ends the evaluation cycle, and with it all that the interrupted evaluation had started. A module that
    /// failed only because it needs the interrupted one starts over with it.
    /// </summary>
    [Test]
    public void AfterARestoreTheModulesRunAgain(
        [Values] Interruption interruption,
        [Values] bool afterAwait,
        [Values("m", "main", "other")] string imported)
    {
        var host = new Host(interruption, afterAwait);
        var snapshot = host.Engine.Advanced.CaptureGlobalSnapshot();
        ShouldBeTheInterruption(host.Import("main"), interruption);
        host.Import("other").Should().BeOfType<JavaScriptException>();

        host.Engine.Advanced.RestoreGlobalSnapshot(snapshot);
        host.Engine.Execute("state.passes = true;");

        host.Import(imported).Should().BeNull();
        host.Engine.Modules.Import("m").Get("v").AsNumber().Should().Be(1);
        host.Engine.Modules.Import("main").Get("w").AsNumber().Should().Be(2);
        host.Engine.Modules.Import("other").Get("w").AsNumber().Should().Be(3);
        host.Log.Should().Be(imported == "other" ? "m,m,other,main" : "m,m,main,other");
    }

    /// <summary>
    /// The error of an interrupted module also reaches a module that asks for it while its own body runs, and ends that
    /// body as a <c>throw</c>. It failed only because of the interrupted one all the same.
    /// </summary>
    [Test]
    public void AfterARestoreAModuleThatImportedTheInterruptedOneInItsBodyRunsAgain(
        [Values] bool afterAwait,
        [Values("export const { v } = await import('m');", "import defer * as m from 'm'; export const v = m.v;")] string body,
        [Values] bool failedBefore)
    {
        var host = new Host(afterAwait: afterAwait);
        host.Engine.Modules.Add("asks", $"{body} log('asks');");
        var snapshot = host.Engine.Advanced.CaptureGlobalSnapshot();
        if (failedBefore)
        {
            ShouldBeTheInterruption(host.Import("m"), Interruption.HostException);
            host.Import("asks").Should().BeOfType<JavaScriptException>();
        }
        else
        {
            ShouldBeTheInterruption(host.Import("asks"), Interruption.HostException);
            host.Pump().Should().BeNull();
        }

        host.Import("asks").Should().BeOfType<JavaScriptException>("within the cycle it keeps the error");
        host.Log.Should().Be("m");

        host.Engine.Advanced.RestoreGlobalSnapshot(snapshot);
        host.Engine.Execute("state.passes = true;");

        host.Engine.Modules.Import("asks").Get("v").AsNumber().Should().Be(1);
        host.Log.Should().Be("m,m,asks");
    }

    [Test]
    public void AfterARestoreTheModulesOfACycleRunAgain(
        [Values] bool afterAwait,
        [Values("cycleA", "cycleB")] string first,
        [Values("cycleA", "cycleB")] string second)
    {
        var host = new Host(afterAwait: afterAwait);
        var snapshot = host.Engine.Advanced.CaptureGlobalSnapshot();
        ShouldBeTheInterruption(host.Import(first), Interruption.HostException);

        host.Engine.Advanced.RestoreGlobalSnapshot(snapshot);
        host.Engine.Execute("state.passes = true;");

        host.Engine.Modules.Import(second).Get("sum").Call().AsNumber().Should().Be(11);
        host.Engine.Modules.Import("cycleA").Get("sum").Call().AsNumber().Should().Be(11);
        host.Engine.Modules.Import("cycleB").Get("sum").Call().AsNumber().Should().Be(11);
    }

    /// <summary>
    /// Two modules wait for the same one and are run by one job. The exception of the first ends that job, and the second,
    /// which does not need the first, still has to run.
    /// </summary>
    [Test]
    public void AModuleThatOnlyWaitsForTheSameModuleStillRuns(
        [Values] Interruption interruption,
        [Values("", "await null; ")] string wait)
    {
        var host = new Host(interruption);
        host.Engine.Execute("state.gate = new Promise(resolve => { state.open = resolve; });");
        host.Engine.Modules.Add("slow", "await state.gate;");
        host.Engine.Modules.Add("stops", "import 'slow'; log('stops'); stop();");
        host.Engine.Modules.Add("needsBoth", "import 'stops'; import 'slow'; log('needsBoth');");
        host.Engine.Modules.Add("runs", $"import 'slow'; log('runs'); {wait}export const v = 5;");
        var stops = host.Engine.Modules.StartImport("stops");
        var needsBoth = host.Engine.Modules.StartImport("needsBoth");
        var runs = host.Engine.Modules.StartImport("runs");
        host.Pump().Should().BeNull();
        host.Log.Should().BeEmpty();

        ShouldBeTheInterruption(Caught.Exception(() => host.Engine.Execute("state.open();")), interruption);
        host.Pump().Should().BeNull();

        host.Log.Should().Be("stops,runs");
        stops.IsFaulted.Should().BeTrue();
        needsBoth.IsFaulted.Should().BeTrue();
        runs.GetResult().Get("v").AsNumber().Should().Be(5);
    }

    /// <summary>
    /// A module that fails can leave another one of its graph suspended. That one goes on when its <c>await</c> ends, and
    /// must find that the modules around it have failed, whatever they failed with.
    /// </summary>
    [Test]
    public void AModuleThatStaysSuspendedBesideAFailedOneFinishes(
        [Values("throw new Error('of script')", "stop()")] string fail,
        [Values] bool inACycle)
    {
        var host = new Host();
        host.Engine.Execute("state.gate = new Promise(resolve => { state.open = resolve; });");
        host.Engine.Modules.Add("root", "import 'suspended'; import 'fails'; log('root');");
        host.Engine.Modules.Add("suspended", (inACycle ? "import 'root'; " : "") + "log('suspended'); await state.gate; log('resumed');");
        host.Engine.Modules.Add("fails", (inACycle ? "import 'root'; " : "") + $"log('fails'); {fail};");

        host.Import("root").Should().NotBeNull();
        host.Engine.Execute("state.open();");

        host.Log.Should().Be("suspended,fails,resumed");
        host.Import("root").Should().BeOfType<JavaScriptException>();
        host.Import("fails").Should().BeOfType<JavaScriptException>();
        if (!inACycle)
        {
            host.Import("suspended").Should().BeNull();
        }
    }

    /// <summary>What disposes of the resources of a body is part of it, also in a job of its own.</summary>
    [Test]
    public void AnExceptionWhileTheResourcesOfTheBodyAreDisposedInterruptsTheModule(
        [Values("", "await null; ")] string wait,
        [Values(
            "using r = { [Symbol.dispose]() { stop(); } };",
            "await using r = { [Symbol.asyncDispose]() { stop(); } };",
            "await using r = { [Symbol.asyncDispose]() { stop(); } }, first = { async [Symbol.asyncDispose]() { } };",
            "await using r = { [Symbol.asyncDispose]() { return stopsWhenAwaited(); } };",
            "await using r = { [Symbol.asyncDispose]() { return stopsWhenAwaited(); } }, first = { async [Symbol.asyncDispose]() { } };")] string resources,
        [Values("", " throw new Error('of script');")] string end)
    {
        var host = new Host();
        // An await reads the constructor of a promise, which runs code of the script outside of any dispose method.
        host.Engine.Execute("""
            function stopsWhenAwaited() {
                return Object.defineProperty(Promise.resolve(), 'constructor', { get() { stop(); return Promise; } });
            }
            """);
        host.Engine.Modules.Add("disposes", $"log('disposes'); {wait}{resources}{end}");
        host.Engine.Modules.Add("needsIt", "import 'disposes'; log('needsIt');");
        var snapshot = host.Engine.Advanced.CaptureGlobalSnapshot();

        var failure = host.Import("needsIt");
        ShouldBeTheInterruption(failure, Interruption.HostException);

        ShouldBeKeptErrorOf(host.Import("disposes"), failure);
        ShouldBeKeptErrorOf(host.Import("needsIt"), failure);
        host.Log.Should().Be("disposes");

        host.Engine.Advanced.RestoreGlobalSnapshot(snapshot);
        host.Engine.Execute("state.passes = true;");
        (host.Import("needsIt") is null).Should().Be(end == "");
        host.Log.Should().Be(end == "" ? "disposes,disposes,needsIt" : "disposes,disposes");
    }

    [Test]
    public void AModuleThatDoesNotNeedTheInterruptedOneRuns([Values] Interruption interruption, [Values] bool afterAwait)
    {
        var host = new Host(interruption, afterAwait);
        host.Engine.Modules.Add("fine", "log('fine'); await null; export const v = 7;");
        ShouldBeTheInterruption(host.Import("main"), interruption);

        host.Engine.Modules.Import("fine").Get("v").AsNumber().Should().Be(7);
        host.Engine.Evaluate("1 + 1").AsNumber().Should().Be(2);
    }
}
