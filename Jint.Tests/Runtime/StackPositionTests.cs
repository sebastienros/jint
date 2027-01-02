#nullable enable

using Jint.Profiling;
using Jint.Runtime;
using Jint.Runtime.Debugger;
#if NET8_0_OR_GREATER
using Jint.WebApi;
#endif

namespace Jint.Tests.Runtime;

/// <summary>
/// A stack frame shows line and column of one and the same place in the source, and every reader of frames shows that place.
/// </summary>
public class StackPositionTests
{
    private const string Chain = """
        const a = { b() { return this; }, c() { trace(); } };
        a
          .b()
            .c();
        """;

    private static string Frames(string? stack) => string.Join("|", (stack ?? "")
        .Split('\n')
        .Select(line => line.Trim().Replace("at ", "").Replace("t.js", ""))
        .Where(line => line.Length > 0));

    // a member that is called or read: its name
    [TestCase("const a = { b() { return this; }, c() { throw new Error(); } };\na\n  .b()\n    .c();", "c (:1:47)|:4:6")]
    [TestCase("const a = { b() { return this; }, c() { throw new Error(); } };\na.b().c();", "c (:1:47)|:2:7")]
    [TestCase("const a = { c() { throw new Error(); } };\na\n  ?.c\n    ?.();", "c (:1:25)|:3:5")]
    [TestCase("const a = { c() { throw new Error(); } };\na\n  ['c']\n    ();", "c (:1:25)|:3:4")]
    [TestCase("const a = {};\na\n  .b();", ":3:4")]
    [TestCase("const a = {};\na\n  .b\n    .c = 1;", ":4:6")]
    [TestCase("const n = { K: class { constructor() { throw new Error(); } } };\nnew n\n  .K(\n1);", "K (:1:46)|:3:4")]
    [TestCase("[1].map(\n  function (v) {\n    throw new Error();\n  });", "(anonymous) (:3:11)|map (:1:5)|:1:5")]
    // a function that is called where it is written: its end
    [TestCase("(function () {\n  throw new Error();\n}());", "(anonymous) (:2:9)|:3:2")]
    [TestCase("  (() => {\n  throw new Error();\n    })();", "(anonymous) (:2:9)|:3:6")]
    // everything else: its start
    [TestCase("function f() { throw new Error(); }\n  f(\n1,\n2);", "f (:1:22)|:2:3")]
    [TestCase("const s = Symbol(), i = 1;\nconst total = i +\n  s;", ":2:15")]
    [TestCase("  throw new Error(\n'm'\n);", ":1:9")]
    [TestCase("const c = 1;\n  c =\n2;", ":2:3")]
    [TestCase("let x = {}\n  instanceof\n1;", ":1:9")]
    [TestCase("const a = { get x() {\n    throw new Error(); } };\na.x;", "get x (:2:11)|:1:18")]
    public void AFrameShowsAPositionThatExists(string script, string expected)
    {
        var exception = Caught.Exception(() => new Engine().Execute(script, "t.js"));

        Frames(exception.Should().BeOfType<JavaScriptException>().Which.JavaScriptStackTrace).Should().Be(expected);
    }

    [Test]
    public void TheLocationOfTheExceptionKeepsItsSpan()
    {
        var exception = (JavaScriptException) Caught.Exception(() => new Engine().Execute("const a = {};\na\n  .b();", "t.js"))!;

        exception.Location.Start.Should().Be(Position.From(2, 0));
        exception.Location.End.Should().Be(Position.From(3, 4));
    }

    [Test]
    public void AHostExceptionAndTheHostsOwnTraceShowTheSame()
    {
        var engine = new Engine();
        string? live = null;
        engine.SetValue("trace", new Action(() =>
        {
            live = engine.Diagnostics.StackTrace;
            throw new InvalidOperationException();
        }));

        var exception = Caught.Exception(() => engine.Execute(Chain, "t.js"))!;

        Frames(live).Should().Be("delegate (:1:41)|c (:1:41)|:4:6");
        Frames((string?) exception.Data[JintExceptionDataKeys.CallStack]).Should().Be("c (:1:41)|:4:6");
    }

    [Test]
    public void APausedFrameKnowsThePositionAStackShows()
    {
        var engine = new Engine(options =>
        {
            options.Debugger.Enabled = true;
            options.Debugger.StatementHandling = DebuggerStatementHandling.Script;
        });
        var positions = new List<Position>();
        var starts = new List<Position>();
        engine.Debugger.Break += (_, e) =>
        {
            positions.AddRange(e.CallStack.Select(frame => frame.Position));
            starts.AddRange(e.CallStack.Select(frame => frame.Location.Start));
            return StepMode.None;
        };

        engine.Execute(Chain.Replace("trace();", "debugger;"), "t.js");

        positions.Should().Equal(Position.From(1, 40), Position.From(4, 5));
        starts.Should().Equal(Position.From(1, 40), Position.From(2, 0));
    }

#if NET8_0_OR_GREATER
    private sealed class FrameSink : ConsoleSink
    {
        internal List<string> Frames { get; } = [];

        public override bool WantsStackTrace => true;

        public override void Write(ConsoleLogLevel level, string message)
        {
        }

        public override void Write(in ConsoleRecord record)
            => Frames.AddRange(record.StackTrace!.Select(frame => $"{frame.FunctionName}:{frame.Line}:{frame.Column}"));
    }

    [Test]
    public void AConsoleFrameShowsTheSame()
    {
        var sink = new FrameSink();
        var engine = new Engine(options => options.UseWebApis(WebApiFeatures.Console).UseConsole(sink));

        engine.Execute(Chain.Replace("trace();", "console.log(1);"), "t.js");

        sink.Frames.Should().Equal("c:1:49", ":4:6");
    }
#endif
}
