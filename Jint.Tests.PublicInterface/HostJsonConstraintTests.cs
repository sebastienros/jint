#nullable enable

using System.Buffers;
using System.Text;
using Jint.Constraints;
using Jint.Native;
using Jint.Native.Json;
using Jint.Runtime;
using Jint.Runtime.Modules;
using Module = Jint.Runtime.Modules.Module;

namespace Jint.Tests.PublicInterface;

/// <summary>
/// <see cref="JsonParser"/> and <see cref="JsonSerializer"/> check the execution constraints, so a long document is
/// interruptible. A call the host makes on an idle engine is a run of its own, with this engine's budget armed for it. A
/// call that comes from something the engine is running spends that run's budget and arms nothing.
/// </summary>
public class HostJsonConstraintTests
{
    /// <summary>Longer than the 10 000 characters between two checks of the scanner, several times over.</summary>
    private static readonly string LongDocument = "{\"a\":\"" + new string('x', 60_000) + "\"}";

    /// <summary>
    /// Checked more than once: an array charges per element, where a long string literal is charged whole and checked once.
    /// </summary>
    private static readonly string RepeatedlyCheckedDocument =
        "[" + string.Join(",", Enumerable.Repeat("1", 25_000)) + "]";

    private static readonly TimeSpan Budget = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan LongerThanTheBudget = TimeSpan.FromMilliseconds(1_200);

    /// <summary>Records the order in which the engine arms and checks its constraints.</summary>
    private sealed class Ledger : Constraint
    {
        private readonly List<string> _events = [];

        public string Read()
        {
            lock (_events)
            {
                return string.Join(",", _events);
            }
        }

        public int Count(string name)
        {
            lock (_events)
            {
                return _events.Count(e => e == name);
            }
        }

        public void Clear()
        {
            lock (_events)
            {
                _events.Clear();
            }
        }

        public override void Check()
        {
            lock (_events)
            {
                _events.Add("Check");
            }
        }

        public override void Reset()
        {
            lock (_events)
            {
                _events.Add("Reset");
            }
        }
    }

    private static Engine WithLedger(out Ledger ledger, Action<Options>? configure = null)
    {
        var constraint = new Ledger();
        ledger = constraint;
        return new Engine(options =>
        {
            configure?.Invoke(options);
            options.Constraint(constraint);
        });
    }

    [Fact]
    public void AHostParseArmsThisRunsConstraintsAndRewindsThemAfterwards()
    {
        var engine = WithLedger(out var ledger);

        engine.Evaluate("1 + 1");
        ledger.Read().Should().StartWith("Reset").And.EndWith("Reset", "a top-level entry brackets itself");
        ledger.Clear();

        new JsonParser(engine).Parse(LongDocument);

        ledger.Read().Should().Be("Reset,Check,Reset");
    }

    [Theory]
    [InlineData("string")]
    [InlineData("chars")]
    [InlineData("utf8")]
    public void EveryParseOverloadIsTheSameRun(string overload)
    {
        var engine = WithLedger(out var ledger);
        var parser = new JsonParser(engine);
        ledger.Clear();

        _ = overload switch
        {
            "string" => parser.Parse(LongDocument),
            "chars" => parser.Parse(LongDocument.AsSpan()),
            _ => parser.Parse(Encoding.UTF8.GetBytes(LongDocument).AsSpan()),
        };

        ledger.Read().Should().Be("Reset,Check,Reset");
    }

    [Theory]
    [InlineData("string")]
    [InlineData("stringWithReplacer")]
    [InlineData("utf8")]
    [InlineData("utf8WithReplacer")]
    public void EverySerializeOverloadIsARunOfItsOwn(string overload)
    {
        var engine = WithLedger(out var ledger);
        var value = new JsonParser(engine).Parse(RepeatedlyCheckedDocument);
        var serializer = new JsonSerializer(engine);
        ledger.Clear();

        var writer = new Writer();
        var length = overload switch
        {
            "string" => serializer.Serialize(value).AsString().Length,
            "stringWithReplacer" => serializer.Serialize(value, JsValue.Undefined, JsValue.Undefined).AsString().Length,
            "utf8" => serializer.Serialize(value, writer) ? writer.WrittenCount : -1,
            _ => serializer.Serialize(value, JsValue.Undefined, JsValue.Undefined, writer) ? writer.WrittenCount : -1,
        };

        length.Should().Be(RepeatedlyCheckedDocument.Length);
        ledger.Read().Should().StartWith("Reset,Check").And.EndWith("Check,Reset");
        ledger.Count("Reset").Should().Be(2);
    }

    [Theory]
    [InlineData("JSON.parse(doc).length")]
    [InlineData("JSON.stringify(values).length")]
    [InlineData("hostParse()")]
    [InlineData("hostSerialize()")]
    public void ACallReachedFromScriptSpendsTheSurroundingRunsBudget(string script)
    {
        var engine = WithLedger(out var ledger);
        engine.SetValue("doc", RepeatedlyCheckedDocument);
        var values = new JsonParser(engine).Parse(RepeatedlyCheckedDocument);
        engine.SetValue("values", values);
        engine.SetValue("hostParse", new Func<double>(() => new JsonParser(engine).Parse(RepeatedlyCheckedDocument).AsArray().Length));
        engine.SetValue("hostSerialize", new Func<double>(() => new JsonSerializer(engine).Serialize(values).AsString().Length));
        ledger.Clear();

        engine.Evaluate(script).AsNumber().Should().BeGreaterThan(0);

        ledger.Read().Should().StartWith("Reset").And.EndWith("Reset");
        ledger.Count("Reset").Should().Be(2, "the call is part of the evaluation: one bracket, not two");
        ledger.Count("Check").Should().BeGreaterThan(1);
    }

    /// <summary>
    /// A host function the host calls through the engine puts no script on the stack, but the call is a run.
    /// </summary>
    [Fact]
    public void AParseInsideAHostFunctionTheHostCallsBelongsToThatCall()
    {
        var engine = WithLedger(out var ledger);
        engine.SetValue("hostParse", new Func<double>(() => new JsonParser(engine).Parse(LongDocument).AsObject().Get("a").AsString().Length));
        ledger.Clear();

        engine.Invoke("hostParse").AsNumber().Should().Be(60_000);

        ledger.Count("Reset").Should().Be(2);
    }

    /// <summary>
    /// A job of the event loop may have no script on the stack either: here the reaction itself is the host's function.
    /// </summary>
    [Fact]
    public void AParseInsideAnEventLoopJobArmsNothing()
    {
        var engine = WithLedger(out var ledger);
        var parsed = 0;
        engine.SetValue("hostParse", new Action<JsValue>(_ =>
        {
            new JsonParser(engine).Parse(LongDocument);
            parsed++;
        }));
        var pending = engine.Advanced.RegisterPromise();
        engine.SetValue("pending", pending.Promise);
        engine.Execute("pending.then(hostParse);");
        ledger.Clear();

        pending.Resolve(JsValue.Undefined);
        engine.Advanced.ProcessTasks();

        parsed.Should().Be(1);
        ledger.Count("Reset").Should().Be(0, "whatever the pump runs is not a new run each time it parses");
    }

    /// <summary>
    /// The script awaits host work that parses JSON on the way: the evaluation has unwound but is not over, and the script
    /// must not be able to refresh its budget by awaiting once more.
    /// </summary>
    [Fact]
    public async Task AParseWhileAnEvaluationAwaitsItsPromiseArmsNothing()
    {
        var engine = WithLedger(out var ledger);
        var release = new TaskCompletionSource<object?>(TaskCreationOptions.RunContinuationsAsynchronously);
        engine.SetValue("work", new Func<Task>(() => release.Task));

        var evaluation = engine.EvaluateAsync("(async () => { await work(); return 1; })()", cancellationToken: TestContext.Current.CancellationToken);
        ledger.Clear();
        new JsonParser(engine).Parse(LongDocument);

        ledger.Read().Should().Be("Check");

        release.SetResult(null);
        (await evaluation).AsNumber().Should().Be(1);
    }

    /// <summary>
    /// A load the host started has no budget of its own, and its JSON modules are parsed as any host parse is. One that a
    /// script started spends that script's budget.
    /// </summary>
    [Fact]
    public void AJsonModuleOfAHostImportIsParsedAgainstItsOwnBudget()
    {
        var engine = new Engine(options =>
        {
            options.TimeoutInterval(Budget);
            options.EnableModules(new JsonLoader());
        });
        engine.Evaluate("1 + 1");
        Thread.Sleep(LongerThanTheBudget);

        engine.Modules.Import("main").Get("length").AsNumber().Should().Be(60_000);
    }

    [Fact]
    public void AJsonModuleAScriptImportsSpendsThatScriptsBudget()
    {
        var engine = WithLedger(out var ledger, options => options.EnableModules(new JsonLoader()));
        ledger.Clear();

        engine.Evaluate("import('main').then(ns => ns.length)").UnwrapIfPromise().AsNumber().Should().Be(60_000);

        ledger.Count("Reset").Should().Be(2);
    }

    [Fact]
    public void AHostCallIsBoundedByTheMemoryLimit()
    {
        var document = "[" + string.Join(",", Enumerable.Repeat("{\"a\":1,\"b\":2,\"c\":3}", 50_000)) + "]";

        var generous = new Engine(options => options.LimitMemory(400_000_000));
        Invoking(() => new JsonParser(generous).Parse(document)).Should().NotThrow();

        var tight = new Engine(options => options.LimitMemory(4_000_000));
        Invoking(() => new JsonParser(tight).Parse(document)).Should().Throw<MemoryLimitExceededException>();
    }

    [Fact]
    public void AHostCallIsNotBudgetedAgainstADeadlineArmedByAnEarlierRun()
    {
        var engine = new Engine(options => options.TimeoutInterval(Budget));
        var values = new JsonParser(engine).Parse(RepeatedlyCheckedDocument);

        engine.Evaluate("1 + 1");
        Thread.Sleep(LongerThanTheBudget);
        Invoking(() => new JsonParser(engine).Parse(LongDocument)).Should().NotThrow();

        Thread.Sleep(LongerThanTheBudget);
        Invoking(() => new JsonSerializer(engine).Serialize(values)).Should().NotThrow();
    }

    [Fact]
    public void AParseInsideAScriptCannotRefreshThatScriptsSpentBudget()
    {
        var engine = new Engine(options => options.TimeoutInterval(Budget));
        engine.SetValue("burn", new Action(() => Thread.Sleep(LongerThanTheBudget)));
        engine.SetValue("doc", LongDocument);

        Invoking(() => engine.Evaluate("burn(); JSON.parse(doc).a.length")).Should().Throw<TimeoutException>();
    }

    [Fact]
    public void AHostParseThatOutlivesItsOwnBudgetStillFails()
    {
        // Spends the budget inside the parse, on its first check.
        var engine = new Engine(options =>
        {
            options.TimeoutInterval(Budget);
            options.Constraint(new SleepOnce(LongerThanTheBudget));
        });

        Invoking(() => new JsonParser(engine).Parse(RepeatedlyCheckedDocument)).Should().Throw<TimeoutException>();
    }

    [Fact]
    public void ScriptThatAHostSerializeRunsIsBounded()
    {
        var engine = new Engine(options => options.MaxStatements(1_000));
        var value = engine.Evaluate("({ toJSON() { for (;;) { } } })");

        Invoking(() => new JsonSerializer(engine).Serialize(value)).Should().Throw<StatementsCountOverflowException>();

        // Each call has the whole budget, however much the ones before it spent.
        var cheap = engine.Evaluate("({ toJSON() { let n = 0; for (let i = 0; i < 200; i++) { n++; } return n; } })");
        for (var i = 0; i < 20; i++)
        {
            new JsonSerializer(engine).Serialize(cheap).AsString().Should().Be("200");
        }
    }

    private sealed class SleepOnce(TimeSpan duration) : Constraint
    {
        private bool _slept;

        public override void Check()
        {
            if (!_slept)
            {
                _slept = true;
                Thread.Sleep(duration);
            }
        }

        public override void Reset()
        {
        }
    }

    private sealed class Writer : IBufferWriter<byte>
    {
        private byte[] _buffer = new byte[256];

        public int WrittenCount { get; private set; }

        public void Advance(int count) => WrittenCount += count;

        public Memory<byte> GetMemory(int sizeHint = 0)
        {
            if (_buffer.Length - WrittenCount < Math.Max(sizeHint, 1))
            {
                Array.Resize(ref _buffer, Math.Max(_buffer.Length * 2, WrittenCount + sizeHint));
            }

            return _buffer.AsMemory(WrittenCount);
        }

        public Span<byte> GetSpan(int sizeHint = 0) => GetMemory(sizeHint).Span;
    }

    /// <summary><c>main</c> imports a long JSON module.</summary>
    private sealed class JsonLoader : IModuleLoader
    {
        public ResolvedSpecifier Resolve(string? referencingModuleLocation, ModuleRequest moduleRequest)
            => new(moduleRequest, moduleRequest.Specifier, Uri: null, SpecifierType.Bare);

        public Module LoadModule(Engine engine, ResolvedSpecifier resolved)
            => resolved.Key == "main"
                ? ModuleFactory.BuildSourceTextModule(engine, resolved, "import data from 'data' with { type: 'json' }; export const length = data.a.length;")
                : ModuleFactory.BuildJsonModule(engine, resolved, LongDocument);
    }
}
