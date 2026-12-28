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
        TimeLimit,
    }

    private static Interruption[] Interruptions =>
    [
        Interruption.HostException,
        Interruption.StatementLimit,
        Interruption.TimeLimit,
    ];

    /// <summary>
    /// An engine with modules whose body ends in <c>stop()</c>. <c>log</c> records each start of a body, and
    /// <c>state.passes</c> lets a body run to its end.
    /// </summary>
    private sealed class Host
    {
        private readonly List<string> _log = [];

        internal Host(Interruption interruption = Interruption.HostException, bool afterAwait = false)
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
                        options.MaxStatements(1_000);
                        break;
                    case Interruption.TimeLimit:
                        var limit = new Deadline();
                        options.Constraint(limit);
                        interrupt = limit.Pass;
                        break;
                }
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

        internal Exception? Import(string specifier) => Record.Exception(() => Engine.Modules.Import(specifier));

        internal Exception? Pump() => Record.Exception(() => Engine.Advanced.ProcessTasks());
    }

    /// <summary>A time limit that a test exceeds without waiting for it. Each call into the engine starts it again.</summary>
    private sealed class Deadline : Constraint
    {
        private bool _passed;

        internal void Pass() => _passed = true;

        public override void Check()
        {
            if (_passed)
            {
                throw new TimeoutException();
            }
        }

        public override void Reset() => _passed = false;
    }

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

    public static MatrixTheoryData<Interruption, bool, string, string> ALaterCallGetsTheErrorOfAnInterruptedModuleCases => new(Interruptions, [false, true], ["m", "main"], ["m", "main", "other", "defers"]);

    [Theory]
    [MemberData(nameof(ALaterCallGetsTheErrorOfAnInterruptedModuleCases))]
    public void ALaterCallGetsTheErrorOfAnInterruptedModule(Interruption interruption, bool afterAwait, string first, string second)
    {
        var host = new Host(interruption, afterAwait);

        var failure = host.Import(first);
        ShouldBeTheInterruption(failure, interruption);

        if (second == "defers")
        {
            // A module that has failed is evaluated, so a deferred import has nothing to wait for. Reading it throws.
            var read = host.Engine.Modules.Import("defers").Get("read");
            ShouldBeKeptErrorOf(Record.Exception(() => read.Call()), failure);
        }
        else
        {
            ShouldBeKeptErrorOf(host.Import(second), failure);
            ShouldBeKeptErrorOf(host.Import(second), failure);
        }

        host.Log.Should().Be("m", "a body is run once, and not at all when a module it needs has failed");
    }

    public static MatrixTheoryData<Interruption, bool, string, string> TheSameCallGetsTheErrorOfAnInterruptedModuleCases => new(Interruptions, [false, true], ["m", "main"], ["m", "main", "other"]);

    /// <summary>
    /// A host function can keep the exception of a nested import to itself and import again. A limit is still exceeded
    /// then, so it may be what ends the second import too.
    /// </summary>
    [Theory]
    [MemberData(nameof(TheSameCallGetsTheErrorOfAnInterruptedModuleCases))]
    public void TheSameCallGetsTheErrorOfAnInterruptedModule(Interruption interruption, bool afterAwait, string first, string second)
    {
        var host = new Host(interruption, afterAwait);

        Record.Exception(() => host.Engine.Execute($"attempt(['{first}', '{second}']);"));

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

    public static MatrixTheoryData<Interruption, bool, string, string> EveryMemberOfACycleGetsTheErrorCases => new(Interruptions, [false, true], ["cycleA", "cycleB"], ["cycleA", "cycleB"]);

    [Theory]
    [MemberData(nameof(EveryMemberOfACycleGetsTheErrorCases))]
    public void EveryMemberOfACycleGetsTheError(Interruption interruption, bool afterAwait, string first, string second)
    {
        var host = new Host(interruption, afterAwait);

        var failure = host.Import(first);
        ShouldBeTheInterruption(failure, interruption);
        var log = host.Log;

        ShouldBeKeptErrorOf(host.Import(second), failure);
        host.Log.Should().Be(log);
    }

    public static MatrixTheoryData<Interruption, bool, string> AnImportThatTheHostPollsEndsCases => new(Interruptions, [false, true], ["m", "main"]);

    /// <summary>A host that polls has to learn that its import has ended, although the exception came out of the pump.</summary>
    [Theory]
    [MemberData(nameof(AnImportThatTheHostPollsEndsCases))]
    public void AnImportThatTheHostPollsEnds(Interruption interruption, bool afterAwait, string specifier)
    {
        var host = new Host(interruption, afterAwait);
        var import = host.Engine.Modules.StartImport(specifier);

        var failure = host.Pump();
        ShouldBeTheInterruption(failure, interruption);
        host.Pump().Should().BeNull();

        import.IsFaulted.Should().BeTrue();
        JintException.TryGetClrException(Record.Exception(() => import.GetResult()), out var clrException).Should().BeTrue();
        clrException.Should().BeSameAs(failure);
    }

    public static MatrixTheoryData<Interruption, bool> TheTaskOfAnImportFailsWithTheInterruptionAndALaterOneWithTheErrorOfTheModuleCases => new(Interruptions, [false, true]);

    [Theory]
    [MemberData(nameof(TheTaskOfAnImportFailsWithTheInterruptionAndALaterOneWithTheErrorOfTheModuleCases))]
    public async Task TheTaskOfAnImportFailsWithTheInterruptionAndALaterOneWithTheErrorOfTheModule(Interruption interruption, bool afterAwait)
    {
        var host = new Host(interruption, afterAwait);

        var failure = await Record.ExceptionAsync(() => host.Engine.Modules.ImportAsync("main"));
        ShouldBeTheInterruption(failure, interruption);

        var later = await Record.ExceptionAsync(() => host.Engine.Modules.ImportAsync("main"));
        later.Should().BeOfType<PromiseRejectedException>();
        JintException.TryGetClrException(later, out var clrException).Should().BeTrue();
        clrException.Should().BeSameAs(failure);
        host.Log.Should().Be("m");
    }

    public static MatrixTheoryData<bool, string> AnImportOfAScriptIsRejectedOnceTheCallHasEndedCases => new([false, true], ["import('m')", "import('main')", "import.defer('stopsThenAwaits')"]);

    /// <summary>
    /// Script hears of the interruption only in a later call, because the exception ends the one it happens in. What it
    /// reads names no detail of the host.
    /// </summary>
    [Theory]
    [MemberData(nameof(AnImportOfAScriptIsRejectedOnceTheCallHasEndedCases))]
    public void AnImportOfAScriptIsRejectedOnceTheCallHasEnded(bool afterAwait, string import)
    {
        var host = new Host(afterAwait: afterAwait);
        host.Engine.Modules.Add("stopsThenAwaits", "stop(); await null;");

        ShouldBeTheInterruption(
            Record.Exception(() => host.Engine.Execute($"{import}.then(ns => ns.v).catch(e => {{ state.first = e; }});")),
            Interruption.HostException);
        host.Engine.Execute($"{import}.then(ns => ns.v).catch(e => {{ state.second = e; }});");

        host.Engine.Evaluate("state.first.message").AsString().Should().Be(InterruptedMessage);
        host.Engine.Evaluate("state.first === state.second").AsBoolean().Should().BeTrue("a module has one error for all who import it");
    }

    public static MatrixTheoryData<bool, string> OnlyALaterImportOfAScriptIsReportedAsAnUnhandledRejectionCases => new([false, true], ["import('m')", "import('main')", "import.defer('stopsThenAwaits')", "import.defer('awaitsThenStops')"]);

    /// <summary>
    /// An <c>import()</c> without a handler that was under way fails with the exception that the host gets, so that is the
    /// only report. One that starts later fails without an exception, so its rejection is reported as any other. A deferred
    /// one succeeds then, because its module is evaluated, and only reading the namespace throws.
    /// </summary>
    [Theory]
    [MemberData(nameof(OnlyALaterImportOfAScriptIsReportedAsAnUnhandledRejectionCases))]
    public void OnlyALaterImportOfAScriptIsReportedAsAnUnhandledRejection(bool afterAwait, string import)
    {
        var host = new Host(afterAwait: afterAwait);
        host.Engine.Modules.Add("stopsThenAwaits", "stop(); await null;");
        host.Engine.Modules.Add("awaitsThenStops", "await null; stop();");
        var reports = new List<string>();
        host.Engine.Advanced.PromiseRejectionTracker += (_, args) => reports.Add(args.Value?.ToString() ?? "");

        ShouldBeTheInterruption(Record.Exception(() => host.Engine.Execute(import)), Interruption.HostException);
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
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnImportOfACycleMemberIsReportedByTheErrorOfTheCycleRoot(bool rootIsInterrupted)
    {
        var host = new Host();
        host.Engine.Modules.Add("dependency", rootIsInterrupted ? "await 0; await 0; stop();" : "await 0; throw new Error('of dependency');");
        host.Engine.Modules.Add("root", "import 'dependency'; import 'member';");
        host.Engine.Modules.Add("member", $"import 'root'; await 0; {(rootIsInterrupted ? "throw new Error('of member');" : "await 0; stop();")}");
        var reports = new List<string>();
        host.Engine.Advanced.PromiseRejectionTracker += (_, args) => reports.Add(args.Value?.ToString() ?? "");

        ShouldBeTheInterruption(Record.Exception(() => host.Engine.Execute("import('root').catch(() => {}); import('member');")), Interruption.HostException);
        host.Pump().Should().BeNull();

        string[] expected = rootIsInterrupted ? [] : ["Error: of dependency"];
        reports.Should().Equal(expected);
    }

    /// <summary>The host gets the exception, so it is not told of the same failure as a rejection that nothing handled.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnInterruptedImportIsNotReportedAsAnUnhandledRejection(bool afterAwait)
    {
        var host = new Host(afterAwait: afterAwait);
        var reports = new List<string>();
        host.Engine.Advanced.PromiseRejectionTracker += (_, args) => reports.Add(args.Value?.ToString() ?? "");

        ShouldBeTheInterruption(host.Import("main"), Interruption.HostException);
        host.Pump().Should().BeNull();

        reports.Should().BeEmpty();
    }

    public static MatrixTheoryData<Interruption, bool, string> AfterARestoreTheModulesRunAgainCases => new(Interruptions, [false, true], ["m", "main", "other"]);

    /// <summary>
    /// A restore ends the evaluation cycle, and with it all that the interrupted evaluation had started. A module that
    /// failed only because it needs the interrupted one starts over with it.
    /// </summary>
    [Theory]
    [MemberData(nameof(AfterARestoreTheModulesRunAgainCases))]
    public void AfterARestoreTheModulesRunAgain(Interruption interruption, bool afterAwait, string imported)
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

    public static MatrixTheoryData<bool, string, bool> AfterARestoreAModuleThatImportedTheInterruptedOneInItsBodyRunsAgainCases => new([false, true], ["export const { v } = await import('m');", "import defer * as m from 'm'; export const v = m.v;"], [false, true]);

    /// <summary>
    /// The error of an interrupted module also reaches a module that asks for it while its own body runs, and ends that
    /// body as a <c>throw</c>. It failed only because of the interrupted one all the same.
    /// </summary>
    [Theory]
    [MemberData(nameof(AfterARestoreAModuleThatImportedTheInterruptedOneInItsBodyRunsAgainCases))]
    public void AfterARestoreAModuleThatImportedTheInterruptedOneInItsBodyRunsAgain(bool afterAwait, string body, bool failedBefore)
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

    public static MatrixTheoryData<bool, string, string> AfterARestoreTheModulesOfACycleRunAgainCases => new([false, true], ["cycleA", "cycleB"], ["cycleA", "cycleB"]);

    [Theory]
    [MemberData(nameof(AfterARestoreTheModulesOfACycleRunAgainCases))]
    public void AfterARestoreTheModulesOfACycleRunAgain(bool afterAwait, string first, string second)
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

    public static MatrixTheoryData<Interruption, string> AModuleThatOnlyWaitsForTheSameModuleStillRunsCases => new(Interruptions, ["", "await null; "]);

    /// <summary>
    /// Two modules wait for the same one and are run by one job. The exception of the first ends that job, and the second,
    /// which does not need the first, still has to run.
    /// </summary>
    [Theory]
    [MemberData(nameof(AModuleThatOnlyWaitsForTheSameModuleStillRunsCases))]
    public void AModuleThatOnlyWaitsForTheSameModuleStillRuns(Interruption interruption, string wait)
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

        ShouldBeTheInterruption(Record.Exception(() => host.Engine.Execute("state.open();")), interruption);
        host.Pump().Should().BeNull();

        host.Log.Should().Be("stops,runs");
        stops.IsFaulted.Should().BeTrue();
        needsBoth.IsFaulted.Should().BeTrue();
        runs.GetResult().Get("v").AsNumber().Should().Be(5);
    }

    public static MatrixTheoryData<string, bool> AModuleThatStaysSuspendedBesideAFailedOneFinishesCases => new(["throw new Error('of script')", "stop()"], [false, true]);

    /// <summary>
    /// A module that fails can leave another one of its graph suspended. That one goes on when its <c>await</c> ends, and
    /// must find that the modules around it have failed, whatever they failed with.
    /// </summary>
    [Theory]
    [MemberData(nameof(AModuleThatStaysSuspendedBesideAFailedOneFinishesCases))]
    public void AModuleThatStaysSuspendedBesideAFailedOneFinishes(string fail, bool inACycle)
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

    public static MatrixTheoryData<string, string, string> AnExceptionWhileTheResourcesOfTheBodyAreDisposedInterruptsTheModuleCases => new(["", "await null; "], [
            "using r = { [Symbol.dispose]() { stop(); } };",
            "await using r = { [Symbol.asyncDispose]() { stop(); } };",
            "await using r = { [Symbol.asyncDispose]() { stop(); } }, first = { async [Symbol.asyncDispose]() { } };",
            "await using r = { [Symbol.asyncDispose]() { return stopsWhenAwaited(); } };",
            "await using r = { [Symbol.asyncDispose]() { return stopsWhenAwaited(); } }, first = { async [Symbol.asyncDispose]() { } };"
        ], ["", " throw new Error('of script');"]);

    /// <summary>What disposes of the resources of a body is part of it, also in a job of its own.</summary>
    [Theory]
    [MemberData(nameof(AnExceptionWhileTheResourcesOfTheBodyAreDisposedInterruptsTheModuleCases))]
    public void AnExceptionWhileTheResourcesOfTheBodyAreDisposedInterruptsTheModule(string wait, string resources, string end)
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

    public static MatrixTheoryData<Interruption, bool> AModuleThatDoesNotNeedTheInterruptedOneRunsCases => new(Interruptions, [false, true]);

    [Theory]
    [MemberData(nameof(AModuleThatDoesNotNeedTheInterruptedOneRunsCases))]
    public void AModuleThatDoesNotNeedTheInterruptedOneRuns(Interruption interruption, bool afterAwait)
    {
        var host = new Host(interruption, afterAwait);
        host.Engine.Modules.Add("fine", "log('fine'); await null; export const v = 7;");
        ShouldBeTheInterruption(host.Import("main"), interruption);

        host.Engine.Modules.Import("fine").Get("v").AsNumber().Should().Be(7);
        host.Engine.Evaluate("1 + 1").AsNumber().Should().Be(2);
    }
}
