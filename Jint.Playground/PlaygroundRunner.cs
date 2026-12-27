using System.Diagnostics;
using System.Globalization;
using Jint.Native;
using Jint.Native.Object;
using Jint.Runtime;
using Jint.WebApi;

namespace Jint.Playground;

/// <summary>
/// Runs one request in a new engine: evaluates the script or module, then pumps the engine's tasks (timers, promise
/// jobs, fetches) until none is left or the time limit is reached. Console lines go to the callback as they are
/// printed, formatted by the request's formatter inside the engine.
/// </summary>
/// <remarks>
/// <para>
/// <c>LimitExecutionTime</c> counts the time the engine works, not the time it waits (see
/// Jint/Constraints/AGENTS.md), so a <c>setInterval</c> that does little would not be stopped by it. The pump therefore keeps a deadline of its own for the whole run.
/// A synchronous loop is stopped by the constraint; the page terminates the worker as a last resort.
/// </para>
/// <para>
/// This is browser WebAssembly without threads: nothing here may block. Waits are <c>await</c>s, which return to
/// the worker's event loop.
/// </para>
/// </remarks>
internal sealed class PlaygroundRunner
{
    internal const int MinTimeoutMs = 100;
    internal const int MaxTimeoutMs = 60_000;
    internal const int MaxConsoleLines = 5_000;

    // How long the pump waits for host work that has no due time (a crypto.subtle operation, a stream) once nothing
    // else is scheduled, before it decides that the run is over.
    private const int IdleGraceMs = 30;

    private static readonly (string Name, WebApiFeatures Feature)[] s_features =
    [
        ("Timers", WebApiFeatures.Timers),
        ("Encoding", WebApiFeatures.Encoding),
        ("Base64", WebApiFeatures.Base64),
        ("StructuredClone", WebApiFeatures.StructuredClone),
        ("Crypto", WebApiFeatures.Crypto),
        ("Performance", WebApiFeatures.Performance),
        ("Events", WebApiFeatures.Events),
        ("Url", WebApiFeatures.Url),
        ("Files", WebApiFeatures.Files),
        ("Navigator", WebApiFeatures.Navigator),
        ("Streams", WebApiFeatures.Streams),
        ("Scheduler", WebApiFeatures.Scheduler),
        ("Messaging", WebApiFeatures.Messaging),
        ("Compression", WebApiFeatures.Compression),
        ("IdleCallback", WebApiFeatures.IdleCallback),
        ("GlobalEvents", WebApiFeatures.GlobalEvents),
        ("WebLocks", WebApiFeatures.WebLocks),
        ("Storage", WebApiFeatures.Storage),
        ("IndexedDb", WebApiFeatures.IndexedDb),
    ];

    private readonly Action<string, int, string> _console;

    /// <param name="console">Receives each console line: its level, its group depth and its text.</param>
    public PlaygroundRunner(Action<string, int, string> console)
    {
        _console = console;
    }

    public async Task<PlaygroundResult> RunAsync(PlaygroundRequest request)
    {
        var options = request.Options;
        var timeout = TimeSpan.FromMilliseconds(Math.Clamp(options.TimeoutMs, MinTimeoutMs, MaxTimeoutMs));
        var features = WebApiFeatures.Console | ParseFeatures(options.WebApis);
        var stopwatch = Stopwatch.StartNew();
        var result = new PlaygroundResult();
        var printer = new Printer(_console);

        CultureInfo? culture = null;
        TimeZoneInfo? timeZone = null;
        try
        {
            if (options.Culture.Length > 0)
            {
                culture = CultureInfo.GetCultureInfo(options.Culture);
            }

            if (options.TimeZone.Length > 0)
            {
                timeZone = TimeZoneInfo.FindSystemTimeZoneById(options.TimeZone);
            }
        }
        catch (Exception e) when (e is CultureNotFoundException or TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            result.Status = "error";
            result.Error = "Invalid option: " + e.Message;
            return result;
        }

        using var engine = new Engine(o =>
        {
            o.Strict = options.Strict;

            // The formatter tells a class from a function by its text, and a browser's engine always has the text.
            o.RetainFunctionSourceText = true;
            o.UseLocalization();
            if (culture is not null)
            {
                o.Culture = culture;
            }

            if (timeZone is not null)
            {
                o.TimeZone = timeZone;
            }

            o.LimitExecutionTime(timeout);
            o.Constraints.PromiseTimeout = timeout;
            if (options.MaxStatements > 0)
            {
                o.LimitStatements(options.MaxStatements);
            }

            if (options.MemoryMb > 0)
            {
                o.LimitMemory(options.MemoryMb * 1024L * 1024L);
            }

            if (options.MaxRecursion > 0)
            {
                o.Constraints.MaxRecursionDepth = options.MaxRecursion;
            }

            o.Host.StringCompilationAllowed = options.AllowEval;
            o.UseWebApis(features);
            o.UseConsole(printer);
            o.UseDiagnostics(new DiagnosticsPrinter(printer));
        });

        using var deadline = new CancellationTokenSource(timeout);
        var keepPumping = true;
        try
        {
            // The formatter is a script whose completion value is an object of functions: kept by the host, never
            // reachable from the user's code.
            var formatter = engine.Evaluate(request.Formatter, "playground-format.js").AsObject();
            printer.Attach(engine, formatter);

            JsValue value;
            if (request.Module)
            {
                engine.Modules.Add("playground.js", request.Code);
                value = await engine.Modules.ImportAsync("playground.js", deadline.Token).ConfigureAwait(false);
            }
            else
            {
                value = await engine.EvaluateAsync(request.Code, "playground.js", deadline.Token).ConfigureAwait(false);
            }

            result.Value = printer.Format("inspect", value);
        }
        catch (Exception e)
        {
            Report(e, result, printer, timeout);

            // An error thrown by the script is its result, and the event loop goes on - timers still fire - as in a
            // browser. A limit that stopped the script stops the run.
            keepPumping = e is JavaScriptException or PromiseRejectedException;
        }

        if (keepPumping)
        {
            try
            {
                if (!await PumpAsync(engine, stopwatch, timeout, IdleGraceMs, deadline.Token).ConfigureAwait(false))
                {
                    result.Pending = true;
                    if (result.Status == "ok")
                    {
                        result.Status = "timeout";
                        result.Error = $"The run was stopped after {timeout.TotalMilliseconds:0} ms with tasks still pending (a setInterval?).";
                    }
                }
            }
            catch (Exception e)
            {
                Report(e, result, printer, timeout);
            }
        }

        result.DurationMs = stopwatch.Elapsed.TotalMilliseconds;
        return result;
    }

    // Runs the engine's tasks until none is left (true) or the deadline (false).
    private static async Task<bool> PumpAsync(Engine engine, Stopwatch stopwatch, TimeSpan timeout, int graceMs, CancellationToken cancellationToken)
    {
        while (true)
        {
            var remaining = timeout - stopwatch.Elapsed;
            if (remaining <= TimeSpan.Zero)
            {
                return engine.Tasks.TimeUntilNextScheduledWork is null;
            }

            var until = engine.Tasks.TimeUntilNextScheduledWork;
            if (until is null)
            {
                // Nothing scheduled: give host work that has no due time a moment to arrive.
                var grace = TimeSpan.FromMilliseconds(Math.Min(graceMs, remaining.TotalMilliseconds));
                if (!await engine.Tasks.WaitForScheduledWorkAsync(grace, cancellationToken).ConfigureAwait(false))
                {
                    return true;
                }
            }
            else if (until.Value > TimeSpan.Zero)
            {
                await Task.Delay(until.Value < remaining ? until.Value : remaining, cancellationToken).ConfigureAwait(false);
                continue;
            }

            engine.Tasks.ProcessTasks();
        }
    }

    private static void Report(Exception exception, PlaygroundResult result, Printer printer, TimeSpan timeout)
    {
        result.Status = "error";
        switch (exception)
        {
            case JavaScriptException js:
                result.Error = printer.Format("formatError", js.Error);
                if (js.Location.Start.Line > 0)
                {
                    result.Line = js.Location.Start.Line;
                    result.Column = js.Location.Start.Column + 1;
                }

                break;
            case PromiseRejectedException rejected:
                result.Error = printer.Format("formatError", rejected.RejectedValue);
                break;
            case TimeoutException:
                result.Status = "timeout";
                result.Error = $"The run was stopped by its time limit ({timeout.TotalMilliseconds:0} ms): LimitExecutionTime.";
                break;
            case OperationCanceledException:
                // The run's own deadline, reached while waiting: for a timer, a promise or a module.
                result.Status = "timeout";
                result.Pending = true;
                result.Error = $"The run was stopped after {timeout.TotalMilliseconds:0} ms with tasks still pending (a setInterval?).";
                break;
            case StatementsCountOverflowException:
                result.Error = "The run was stopped by its statement limit: LimitStatements.";
                break;
            case MemoryLimitExceededException:
                result.Error = "The run was stopped by its memory limit: LimitMemory. " + exception.Message;
                break;
            case RecursionDepthOverflowException:
                result.Error = "The run was stopped by its recursion limit: MaxRecursionDepth. " + exception.Message;
                break;
            case ResultLimitExceededException:
                result.Error = "The run was stopped by a result limit. " + exception.Message;
                break;
            default:
                result.Error = exception.GetType().Name + ": " + exception.Message;
                break;
        }
    }

    private static WebApiFeatures ParseFeatures(string[] names)
    {
        var features = WebApiFeatures.None;
        foreach (var name in names)
        {
            foreach (var (featureName, feature) in s_features)
            {
                if (string.Equals(name, featureName, StringComparison.Ordinal))
                {
                    features |= feature;
                }
            }
        }

        return features;
    }

    /// <summary>
    /// The console sink and diagnostics sink of the run: formats each record with the formatter's functions, inside the
    /// engine, while the record's values are still valid.
    /// </summary>
    private sealed class Printer : ConsoleSink
    {
        private readonly Action<string, int, string> _post;
        private Engine? _engine;
        private ObjectInstance? _formatter;
        private int _lines;

        public Printer(Action<string, int, string> post)
        {
            _post = post;
        }

        public void Attach(Engine engine, ObjectInstance formatter)
        {
            _engine = engine;
            _formatter = formatter;
        }

        public string Format(string function, JsValue value) => Call(function, value);

        public override void Write(ConsoleLogLevel level, string message) => Post(level, 0, message);

        public override void Write(in ConsoleRecord record)
        {
            var arguments = record.Arguments;
            string? text;
            switch (record.Method)
            {
                case ConsoleMethod.Log:
                case ConsoleMethod.Debug:
                case ConsoleMethod.Info:
                case ConsoleMethod.Warn:
                case ConsoleMethod.Error:
                case ConsoleMethod.Trace:
                    text = FormatArguments(arguments);
                    break;
                case ConsoleMethod.Group:
                case ConsoleMethod.GroupCollapsed:
                    text = arguments.Count == 0 ? "console.group" : FormatArguments(arguments);
                    break;
                case ConsoleMethod.Dir:
                    text = arguments.Count == 0 ? "undefined" : Call("inspect", arguments[0]);
                    break;
                case ConsoleMethod.Assert:
                    text = arguments.Count == 0 ? "Assertion failed" : "Assertion failed: " + FormatArguments(arguments);
                    break;
                case ConsoleMethod.Table:
                    text = arguments.Count switch
                    {
                        0 => null,
                        1 => Call("formatTable", arguments[0]),
                        _ => Call("formatTable", arguments[0], arguments[1]),
                    };
                    break;
                default:
                    // count, countReset, time, timeLog, timeEnd, timeStamp: the line the engine printed, without the
                    // group indentation it carries (the page indents by depth).
                    text = record.Message is { } message ? StripIndent(message, record.GroupDepth) : null;
                    break;
            }

            if (text is not null)
            {
                Post(record.Level, record.GroupDepth, text);
            }
        }

        // An error escaping a timer callback, or a rejection nobody handled: printed as the browser's console does.
        public void Report(DiagnosticEvent report)
        {
            var prefix = report.Kind == DiagnosticEventKind.UnhandledPromiseRejection ? "Uncaught (in promise) " : "Uncaught ";
            Post(ConsoleLogLevel.Error, 0, prefix + Call("formatError", report.Value));
        }

        private string FormatArguments(IReadOnlyList<JsValue> arguments)
        {
            var array = new JsValue[arguments.Count];
            for (var i = 0; i < array.Length; i++)
            {
                array[i] = arguments[i];
            }

            return Call("formatArgs", new JsArray(_engine!, array));
        }

        private string Call(string function, params JsValue[] arguments)
        {
            if (_engine is null || _formatter is null)
            {
                return arguments.Length > 0 ? arguments[0].ToString() : "";
            }

            return _engine.Call(_formatter.Get(function), JsValue.Undefined, arguments).ToString();
        }

        private void Post(ConsoleLogLevel level, int depth, string text)
        {
            if (_lines > MaxConsoleLines)
            {
                return;
            }

            if (++_lines > MaxConsoleLines)
            {
                _post("warn", 0, $"The console printed more than {MaxConsoleLines:N0} lines: the rest is not shown.");
                return;
            }

            var name = level switch
            {
                ConsoleLogLevel.Debug => "debug",
                ConsoleLogLevel.Info => "info",
                ConsoleLogLevel.Warn => "warn",
                ConsoleLogLevel.Error => "error",
                _ => "log",
            };
            _post(name, depth, text);
        }

        private static string StripIndent(string message, int depth)
        {
            var indent = 0;
            while (indent < message.Length && indent < depth * 2 && message[indent] == ' ')
            {
                indent++;
            }

            return message.Substring(indent);
        }
    }

    private sealed class DiagnosticsPrinter : DiagnosticsSink
    {
        private readonly Printer _printer;

        public DiagnosticsPrinter(Printer printer)
        {
            _printer = printer;
        }

        public override void Report(DiagnosticEvent report) => _printer.Report(report);
    }
}
