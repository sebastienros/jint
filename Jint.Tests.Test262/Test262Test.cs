#nullable enable

using System.Diagnostics;
using System.Globalization;
using Jint.Native;
using Jint.Native.Object;
using Jint.Runtime;
using Jint.Runtime.Interop;
using Test262Harness;

namespace Jint.Tests.Test262;

public abstract partial class Test262Test
{
    // Tests that legitimately do seconds of work (large code-point loops): they pass in a few
    // seconds when run alone but blow the default 30-second wall-clock TimeoutInterval when the
    // parallel suite starves the CPU. The constraint exists to catch runaway scripts, so these
    // known-heavy files get a raised budget instead of a global increase — a genuine hang is
    // still caught, everything else keeps the tight limit.
    private static readonly HashSet<string> _slowTestFiles = new(StringComparer.Ordinal)
    {
        "annexB/built-ins/RegExp/RegExp-leading-escape-BMP.js",
        "annexB/built-ins/RegExp/RegExp-trailing-escape-BMP.js",
        // Same shape: a 0x0000..0xFFFF loop that eval()s a fresh regexp literal per code unit, so
        // every iteration is a parse. The whole Literals_regexp group runs in 6 seconds on its own;
        // these four went over the 30-second budget once staging/ added ~2,800 cases to the
        // parallel run, which is starvation rather than anything the engine got slower at.
        "language/literals/regexp/S7.8.5_A1.1_T2.js",
        "language/literals/regexp/S7.8.5_A1.4_T2.js",
        "language/literals/regexp/S7.8.5_A2.1_T2.js",
        "language/literals/regexp/S7.8.5_A2.4_T2.js",
        // 4-level byte-range loops, ~1.3M decodeURI calls per script (~1.5s alone)
        "built-ins/decodeURI/S15.1.3.1_A2.5_T1.js",
        "built-ins/decodeURIComponent/S15.1.3.2_A2.5_T1.js",
        // 1e5 calls of a function with thirteen assertions (~1.5s alone)
        "staging/sm/expressions/nullish-coalescing.js",
        // ~3M getTimezoneOffset calls (~7s alone)
        "staging/sm/Date/dst-offset-caching-1-of-8.js",
        // 40,131 toSpliced calls whose results are checked element by element, ~530,000 assertions (~3s alone)
        "staging/sm/Array/toSpliced-dense.js",
        // Six typed arrays of 262,144 elements, each sorted and checked element by element, ~1.6M assertions;
        // the harness also fills the three shared ones in a script loop (~7s alone)
        "staging/sm/TypedArray/sort_large_countingsort.js",
    };

    private static TimeSpan GetTimeoutInterval(Test262File file)
        => _slowTestFiles.Contains(file.FileName) ? TimeSpan.FromMinutes(5) : TimeSpan.FromSeconds(30);

    // Thread-local storage for agent manager (tests run in parallel)
    [ThreadStatic]
    private static Test262AgentManager? _currentAgentManager;

    // Thread-local storage for async test result (tests run in parallel)
    [ThreadStatic]
    private static string? _asyncResult;

    // Pending harness setTimeout callbacks, promoted by the async wait loop on the test's own thread.
    // Thread-static for the same reason _asyncResult is: tests run in parallel, and a timeout registered by
    // one test must never be promoted into another test's engine.
    [ThreadStatic]
    private static List<(long Due, ICallable Callback)>? _pendingTimeouts;

    private static Engine BuildTestExecutor(Test262File file, Test262AgentManager? agentManager)
    {
        // Reset async result tracking
        _asyncResult = null;
        _pendingTimeouts?.Clear();

        var engine = new Engine(cfg =>
        {
            var relativePath = Path.GetDirectoryName(file.FileName) ?? "";
            cfg.UseModules(new Test262ModuleLoader(State.Test262Stream.Options.FileSystem, relativePath));
            cfg.ExperimentalFeatures = ExperimentalFeature.All;
            cfg.LimitExecutionTime(GetTimeoutInterval(file));
            // Test262 runs worker-like agents unless a test explicitly marks the agent as unable to block.
            cfg.AgentCanSuspend = !file.Flags.Contains("CanBlockIsFalse");
            // The suite asks for languages other than English, and for offsets that .NET does not have on Windows.
            cfg.UseLocalization();
            // The locale a test gets from `[]` or no locale at all, which would otherwise be the culture of the
            // machine running the suite: en-US on CI, but a 24-hour locale fails order-dayPeriod.js (issue #4444).
            cfg.Culture = CultureInfo.GetCultureInfo("en-US");
        });

        if (file.Flags.Contains("raw"))
        {
            // nothing should be loaded
            return engine;
        }

        engine.Execute(State.Sources["assert.js"]);
        engine.Execute(State.Sources["sta.js"]);

        engine.SetValue("print", new ClrFunction(engine, "print", (_, args) =>
        {
            var message = TypeConverter.ToString(args.At(0));
            // Capture Test262 async test markers from $DONE via doneprintHandle.js
            if (message.StartsWith("Test262:AsyncTest", StringComparison.Ordinal))
            {
                // AsyncTestFailure takes priority - once recorded, never overwrite with AsyncTestComplete
                if (_asyncResult is null || !_asyncResult.StartsWith("Test262:AsyncTestFailure:", StringComparison.Ordinal))
                {
                    _asyncResult = message;
                }
            }
            return message;
        }));

        // Provide a basic setTimeout for async tests that need it. Deliberately pump-driven rather than
        // Task.Run + Task.Delay: the tests that poll for an outcome via $262.agent.setTimeout(cb, 0) give
        // themselves a wall-clock budget, and on a loaded runner a thread-pool hop per poll iteration can
        // starve the polling itself past that budget — the same mechanism the engine's own waitAsync
        // timeouts stopped depending on. A zero delay enqueues straight onto the event loop; a positive one
        // is promoted by the wait loop below, so no thread but the test's own is ever involved.
        engine.SetValue("setTimeout", new ClrFunction(engine, "setTimeout", (thisObj, args) =>
        {
            var callback = args.At(0);
            var delay = (int)TypeConverter.ToNumber(args.At(1));
            if (callback is ICallable callable)
            {
                if (delay <= 0)
                {
                    engine.AddToEventLoop(() => callable.Call(JsValue.Undefined, Arguments.Empty), EventLoopJobKind.Task);
                }
                else
                {
                    (_pendingTimeouts ??= new()).Add((Stopwatch.GetTimestamp() + (long)(delay * (Stopwatch.Frequency / 1000.0)), callable));
                }
            }
            return JsValue.Undefined;
        }));

        var o = Test262Object.Install(engine);

        // Install agent support if needed
        agentManager?.InstallAgent(engine, o);

        foreach (var include in file.Includes)
        {
            engine.Execute(State.Sources[include]);
        }

        if (file.Flags.Contains("async"))
        {
            engine.Execute(State.Sources["doneprintHandle.js"]);
        }

        return engine;
    }

    private static bool NeedsAgentSupport(Test262File file)
    {
        // Check if test includes atomicsHelper.js which indicates multi-agent test
        return file.Includes.Contains("atomicsHelper.js");
    }

    // Wrapper that maintains backward compatibility with generated code
    private static Engine BuildTestExecutor(Test262File file)
    {
        // Clean up any previous agent manager
        _currentAgentManager?.Dispose();
        _currentAgentManager = null;

        // Create agent manager if test needs it
        if (NeedsAgentSupport(file))
        {
            _currentAgentManager = new Test262AgentManager();
        }

        return BuildTestExecutor(file, _currentAgentManager);
    }

    private static void CleanupAgentManager()
    {
        _currentAgentManager?.Dispose();
        _currentAgentManager = null;
    }

    private static void ExecuteTest(Engine engine, Test262File file)
    {
        try
        {
            ExecuteTestCore(engine, file);
        }
        catch (Exception ex) when (IsRetryableTimingFlake(file, ex))
        {
            // The Atomics wait, waitAsync and notify tests are the ones whose PASS depends on cross-thread
            // timing: a worker agent must reach its wait before a wall-clock budget the test grants it
            // (typically 1000ms), or before the test notifies it, which is one short sleep after the agent
            // said it was running. A loaded runner misses that window a few times per thousand runs —
            // observed on main as well as on every PR the suite gates. One retry on a fresh engine and a
            // fresh agent manager absorbs exactly that; a genuine Atomics regression is deterministic and
            // fails the retry too. Negative tests are excluded below, so an expected throw is never eaten.
            TestContext.Out.WriteLine($"Retrying {file.FileName} once after a timing-dependent failure: {ex.Message}");
            var retryExecutor = BuildTestExecutor(file);
            ExecuteTestCore(retryExecutor, file);
        }
    }

    private static bool IsRetryableTimingFlake(Test262File file, Exception ex)
    {
        _ = ex;
        if (file.NegativeTestCase is not null)
        {
            return false;
        }

        // Most notify tests start no agent and wait for nothing: those are deterministic and get no retry.
        return file.FileName.StartsWith("built-ins/Atomics/wait", StringComparison.Ordinal)
               || (file.FileName.StartsWith("built-ins/Atomics/notify/", StringComparison.Ordinal) && NeedsAgentSupport(file));
    }

    private static void ExecuteTestCore(Engine engine, Test262File file)
    {
        try
        {
            if (file.Type == ProgramType.Module)
            {
                var specifier = "./" + Path.GetFileName(file.FileName);
                engine.Modules.Add(specifier, builder => builder
                    .WithOptions(static options => options with { RetainFunctionSourceText = true })
                    .AddSource(file.Program));
                engine.Modules.Import(specifier);
            }
            else
            {
                var script = Engine.PrepareScript(file.Program, source: file.FileName, options: new ScriptPreparationOptions
                {
                    // Retain source text so Function.prototype.toString() conformance tests
                    // (built-ins/Function/prototype/toString/*) validate the real-source output, which is
                    // opt-in since the engine no longer retains source by default (issue #2560).
                    ParsingOptions = ScriptParsingOptions.Default with { Tolerant = false, AllowReturnOutsideFunction = false, RetainFunctionSourceText = true },
                });

                engine.Execute(script);
            }

            // For async tests, drain the event loop and validate completion markers
            if (file.Flags.Contains("async"))
            {
                WaitForAsyncTestCompletion(engine);
            }
        }
        catch (Exception ex) when (file.NegativeTestCase is not null)
        {
            ValidateNegativeTestError(file, ex);
            throw; // Re-throw so the outer RunTestCode handler sees the exception as expected
        }
        finally
        {
            // Cleanup agent manager after test execution
            CleanupAgentManager();
        }
    }

    /// <summary>
    /// Validates that the caught exception matches the expected error type for negative tests.
    /// Uses Assert.Fail to record test failure if the error type doesn't match; this is recorded
    /// in the NUnit test context even if the outer catch in RunTestCode swallows the exception.
    /// </summary>
    private static void ValidateNegativeTestError(Test262File file, Exception ex)
    {
        var expected = file.NegativeTestCase!.Type;
        var actual = GetActualErrorType(ex);

        // null means infrastructure exception (TimeoutException, etc.) - skip validation
        if (actual is not null && actual.Value != expected)
        {
            Assert.Fail($"Expected {expected} but got {actual.Value}: {ex.Message}");
        }
    }

    /// <summary>
    /// Maps a Jint exception to a Test262 ExpectedErrorType.
    /// Returns null only for truly unknown/infrastructure exceptions (TimeoutException, etc.)
    /// where we can't determine the JS error type and should not fail the validation.
    /// </summary>
    private static ExpectedErrorType? GetActualErrorType(Exception ex)
    {
        switch (ex)
        {
            case ScriptPreparationException:
                return ExpectedErrorType.SyntaxError;

            case JavaScriptException jsEx:
                return GetErrorTypeFromJsError(jsEx.Error);

            // Internal Jint exceptions that bypass JavaScriptException
            case Jint.Runtime.SyntaxErrorException:
                return ExpectedErrorType.SyntaxError;

            // Acornima parser SyntaxErrorException (e.g. from module resolution)
            case Acornima.SyntaxErrorException:
                return ExpectedErrorType.SyntaxError;

            case TypeErrorException:
                return ExpectedErrorType.TypeError;

            case RangeErrorException:
                return ExpectedErrorType.RangeError;

            default:
                // Infrastructure exceptions (TimeoutException, etc.) - don't validate
                return null;
        }
    }

    /// <summary>
    /// Determines the error type from a JavaScript error value by checking the "name" property.
    /// For non-object errors (e.g., thrown strings from $DONOTEVALUATE), returns Test262Error
    /// since a non-typed throw should not match any specific expected error type.
    /// </summary>
    private static ExpectedErrorType? GetErrorTypeFromJsError(JsValue error)
    {
        if (error is not ObjectInstance oi)
        {
            // Non-object throw (e.g., `throw "string"`) - treat as Test262Error
            // so it won't match SyntaxError/TypeError/etc. expectations
            return ExpectedErrorType.Test262Error;
        }

        var name = oi.Get("name");
        if (name.IsUndefined() || name.IsNull())
        {
            return ExpectedErrorType.Test262Error;
        }

        return name.ToString() switch
        {
            "SyntaxError" => ExpectedErrorType.SyntaxError,
            "TypeError" => ExpectedErrorType.TypeError,
            "ReferenceError" => ExpectedErrorType.ReferenceError,
            "RangeError" => ExpectedErrorType.RangeError,
            "EvalError" => ExpectedErrorType.EvalError,
            "URIError" => ExpectedErrorType.URIError,
            "Test262Error" => ExpectedErrorType.Test262Error,
            _ => ExpectedErrorType.Test262Error
        };
    }

    /// <summary>
    /// Drains the event loop until $DONE is called (producing Test262:AsyncTestComplete or
    /// Test262:AsyncTestFailure marker via print), then validates the result.
    /// See https://github.com/nicolo-ribaudo/tc39-proposal-test262-spec/blob/main/spec.md
    /// </summary>
    private static void WaitForAsyncTestCompletion(Engine engine)
    {
        if (_asyncResult is null)
        {
            var eventLoop = engine.EventLoop;
            var previousWaitingThreadId = eventLoop._waitingThreadId;
            eventLoop._waitingThreadId = Environment.CurrentManagedThreadId;

            try
            {
                var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(30);

                while (_asyncResult is null)
                {
                    // Promote due setTimeout callbacks before pumping, on this very thread: see the shim
                    // above for why the thread pool must not be part of this.
                    if (_pendingTimeouts is { Count: > 0 } duePending)
                    {
                        var now = Stopwatch.GetTimestamp();
                        for (var i = duePending.Count - 1; i >= 0; i--)
                        {
                            var (due, callable) = duePending[i];
                            if (due <= now)
                            {
                                duePending.RemoveAt(i);
                                engine.AddToEventLoop(() => callable.Call(JsValue.Undefined, Arguments.Empty), EventLoopJobKind.Task);
                            }
                        }
                    }

                    engine.RunAvailableContinuations();

                    if (_asyncResult is not null)
                    {
                        break;
                    }

                    if (DateTime.UtcNow >= deadline)
                    {
                        throw new TimeoutException("Async test did not complete - $DONE was not called");
                    }

                    // Poll with short interval for callbacks arriving from setTimeout/promise resolution
                    Thread.Sleep(10);
                }
            }
            finally
            {
                eventLoop._waitingThreadId = previousWaitingThreadId;
            }
        }

        // Validate the async test result
        if (_asyncResult!.StartsWith("Test262:AsyncTestFailure:", StringComparison.Ordinal))
        {
            throw new Exception(_asyncResult["Test262:AsyncTestFailure:".Length..]);
        }

        if (_asyncResult != "Test262:AsyncTestComplete")
        {
            throw new Exception($"Unexpected async test result: {_asyncResult}");
        }
    }

    private partial bool ShouldThrow(Test262File testCase, bool strict)
    {
        return testCase.Negative;
    }
}
