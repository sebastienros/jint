#nullable enable
#pragma warning disable JINT0002 // the compiler is a preview area

using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Jint.Constraints;
using Jint.Native.Function;
using Jint.Runtime;

namespace Jint.Tests.Runtime.Compilation;

/// <summary>
/// When a function is compiled, for whom, and that a limit ends compiled code as well.
/// </summary>
public class ScriptCompilerTests
{
    private const string Script = "function f(a) { let s = 0; for (let i = 0; i < a; i++) { s += i; } return s; }";

    private static Engine CreateEngine(int? callThreshold = null, Action<Options>? configure = null) => new(options =>
    {
        options.Compilation.Enabled = true;
        options.Compilation.CallThreshold = callThreshold;
        configure?.Invoke(options);
    });

    private static bool IsCompiled(Engine engine) => ((ScriptFunction) engine.GetValue("f"))._functionDefinition!._compiledCode is not null;

    private static void Call(Engine engine, int count)
    {
        for (var i = 0; i < count; i++)
        {
            engine.Invoke("f", 4).AsNumber().Should().Be(6);
        }
    }

    [Test]
    public void AFunctionIsCompiledOnceItWasCalledOften()
    {
        using var engine = CreateEngine(callThreshold: 100);
        engine.Execute(Script);

        Call(engine, 99);
        IsCompiled(engine).Should().BeFalse();

        Call(engine, 64);
        IsCompiled(engine).Should().BeTrue();
    }

    [Test]
    public void EnginesThatRunTheSameScriptCountTogether()
    {
        var script = Engine.PrepareScript(Script);
        for (var i = 0; i < 99; i++)
        {
            using var engine = CreateEngine(callThreshold: 100);
            engine.Execute(script);
            Call(engine, 1);
            IsCompiled(engine).Should().BeFalse();
        }

        using var last = CreateEngine(callThreshold: 100);
        last.Execute(script);
        Call(last, 1);
        IsCompiled(last).Should().BeTrue();
    }

    [Test]
    public void AnEngineWithTheOptionOffDoesNotRunWhatAnotherCompiled()
    {
        var script = Engine.PrepareScript(Script);
        using var compiling = CreateEngine(callThreshold: 1);
        compiling.Execute(script);
        Call(compiling, 1);

        using var engine = new Engine(options => options.Compilation.Enabled = false);
        engine.Execute(script);
        Call(engine, 1000);

        IsCompiled(compiling).Should().BeTrue();
        IsCompiled(engine).Should().BeFalse();
    }

    [Test]
    public async Task EnginesCompileTheSameScriptAtTheSameTime()
    {
        var script = Engine.PrepareScript("function f(a) { let s = 0; for (let i = 0; i < a; i++) { s += i * step(); } return s; } function step() { return 1; }");
        using var start = new Barrier(4);
        await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => DedicatedThread.RunAsync(() =>
        {
            using var engine = CreateEngine(callThreshold: 20);
            engine.Execute(script);
            start.SignalAndWait();
            Call(engine, 500);
            IsCompiled(engine).Should().BeTrue();
        })));
    }

    [TestCase("debugger")]
    [TestCase("coverage")]
    [TestCase("operator overloading")]
    public void AnEngineThatNeedsTheHandlersInterprets(string reason)
    {
        using var engine = CreateEngine(callThreshold: 1, options =>
        {
            options.Debugger.Enabled = reason == "debugger";
            options.Coverage.Enabled = reason == "coverage";
            options.Interop.AllowOperatorOverloading = reason == "operator overloading";
        });
        engine.Execute(Script);

        Call(engine, 3);

        IsCompiled(engine).Should().BeFalse();
    }

    [Test]
    public void ADiscardedFunctionIsCompiledAgain()
    {
        using var engine = CreateEngine(callThreshold: 1);
        engine.Execute(Script);
        Call(engine, 1);

        engine.Advanced.DiscardInterpreterCaches();
        IsCompiled(engine).Should().BeFalse();

        Call(engine, 1);
        IsCompiled(engine).Should().BeTrue();
    }

    [Test]
    public void AStatementLimitEndsCompiledCodeAtTheSameStatement()
    {
        foreach (var limit in new[] { 10, 11, 12, 13 })
        {
            using var interpreting = new Engine(options =>
            {
                options.Compilation.Enabled = false;
                options.LimitStatements(limit);
            });
            using var compiling = CreateEngine(callThreshold: 1, options => options.LimitStatements(limit));
            interpreting.Execute("var rounds = 0; function f() { for (;;) { rounds++; } }");
            compiling.Execute("var rounds = 0; function f() { for (;;) { rounds++; } }");

            Invoking(() => interpreting.Invoke("f")).Should().Throw<StatementsCountOverflowException>();
            Invoking(() => compiling.Invoke("f")).Should().Throw<StatementsCountOverflowException>();

            IsCompiled(compiling).Should().BeTrue();
            compiling.GetValue("rounds").AsNumber().Should().Be(interpreting.GetValue("rounds").AsNumber());
        }
    }

    [Test]
    public void ATimeoutEndsCompiledCode()
    {
        using var engine = CreateEngine(callThreshold: 1, options => options.LimitExecutionTime(TimeSpan.FromMilliseconds(50)));
        engine.Execute("function f(a) { while (true) { a++; } }");

        Invoking(() => engine.Invoke("f", 1)).Should().Throw<TimeoutException>();

        IsCompiled(engine).Should().BeTrue();
    }

#if NET
    [Test]
    public void AMemoryLimitDoesNotCountTheCompiler()
    {
        // Almost all that this allocates is the frame of each call, which both need.
        var script = Engine.PrepareScript("function f(a) { return a * 2 + g(); } function g() { return 1; } for (let i = 0; i < 50; i++) { f(i); }");
        var needed = Run(isCompiled: false, limit: 100_000_000);

        Run(isCompiled: true, limit: needed + needed / 10);

        long Run(bool isCompiled, long limit)
        {
            var constraint = new MemoryLimitConstraint(limit);
            using var engine = new Engine(options =>
            {
                options.Compilation.Enabled = isCompiled;
                options.Compilation.CallThreshold = 10;
                options.AddConstraint(constraint);
            });
            engine.Execute(script);
            IsCompiled(engine).Should().Be(isCompiled);
            return constraint.AllocatedBytes;
        }
    }
#endif

    [Test]
    public void ARecursionLimitCountsCompiledFunctions()
    {
        using var engine = CreateEngine(callThreshold: 1, options => options.Constraints.MaxRecursionDepth = 20);
        engine.Execute("var depth = 0; function f() { depth++; return g() + 1; } function g() { return f() + 1; }");

        Invoking(() => engine.Invoke("f")).Should().Throw<RecursionDepthOverflowException>();

        IsCompiled(engine).Should().BeTrue();
        engine.GetValue("depth").AsNumber().Should().BeInRange(5, 21);
    }

    [Test]
    public void CodeThatEnginesShareKeepsNoneOfThem()
    {
        var script = Engine.PrepareScript("var outer = {}; function f(a) { return outer === a || text() + a; } function text() { return 'x'; }");

        var engine = RunAndForget(script);
        for (var i = 0; i < 5 && engine.IsAlive; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }

        engine.IsAlive.Should().BeFalse();
        GC.KeepAlive(script);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference RunAndForget(Prepared<Script> script)
    {
        var engine = CreateEngine(callThreshold: 1);
        engine.Execute(script);
        engine.Invoke("f", "y").AsString().Should().Be("xy");
        IsCompiled(engine).Should().BeTrue();
        return new WeakReference(engine);
    }
}
