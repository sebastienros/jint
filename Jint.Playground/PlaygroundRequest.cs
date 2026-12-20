using System.Text.Json.Serialization;

namespace Jint.Playground;

/// <summary>One run, as the page sends it: the code, how to evaluate it, the options and the formatter.</summary>
internal sealed class PlaygroundRequest
{
    /// <summary>The JavaScript source.</summary>
    public string Code { get; set; } = "";

    /// <summary>Evaluates the code as a module instead of a script.</summary>
    public bool Module { get; set; }

    /// <summary>
    /// The source of the value formatter (docs/.vitepress/theme/playground/runtime/format.js), evaluated in the engine
    /// before the code so that both engines print values with the same code.
    /// </summary>
    public string Formatter { get; set; } = "";

    /// <summary>The engine options.</summary>
    public PlaygroundOptions Options { get; set; } = new();
}

/// <summary>
/// The engine options the playground lets a visitor change. The page normalizes and clamps them before sending, and
/// <see cref="PlaygroundRunner"/> clamps them again: a shared link must not be able to freeze the tab.
/// </summary>
internal sealed class PlaygroundOptions
{
    /// <summary><see cref="Options.Strict"/>.</summary>
    public bool Strict { get; set; }

    /// <summary>The time limit of the run, in milliseconds: <c>LimitExecutionTime</c> and the pump's deadline.</summary>
    public int TimeoutMs { get; set; } = 5000;

    /// <summary><c>LimitStatements</c>, or 0 for none.</summary>
    public int MaxStatements { get; set; }

    /// <summary><c>LimitMemory</c> in megabytes, or 0 for none.</summary>
    public int MemoryMb { get; set; }

    /// <summary><see cref="Options.ConstraintOptions.MaxRecursionDepth"/>, or 0 for none.</summary>
    public int MaxRecursion { get; set; }

    /// <summary><see cref="Options.HostOptions.StringCompilationAllowed"/>: <c>eval</c> and <c>new Function</c>.</summary>
    public bool AllowEval { get; set; } = true;

    /// <summary>The culture name, or empty for the browser's.</summary>
    public string Culture { get; set; } = "";

    /// <summary>The IANA time zone, or empty for the browser's.</summary>
    public string TimeZone { get; set; } = "";

    /// <summary>The names of the <c>WebApiFeatures</c> to install. <c>Console</c> is always installed.</summary>
    public string[] WebApis { get; set; } = [];
}

/// <summary>The outcome of a run. Console lines are not part of it: they are posted as they are printed.</summary>
internal sealed class PlaygroundResult
{
    /// <summary><c>ok</c>, <c>error</c> or <c>timeout</c>.</summary>
    public string Status { get; set; } = "ok";

    /// <summary>The formatted completion value of a script, or namespace of a module.</summary>
    public string? Value { get; set; }

    /// <summary>The formatted error.</summary>
    public string? Error { get; set; }

    /// <summary>The line of the error, when the engine knows it.</summary>
    public int? Line { get; set; }

    /// <summary>The column of the error, when the engine knows it.</summary>
    public int? Column { get; set; }

    /// <summary>Whether timers or other tasks were still pending when the run stopped.</summary>
    public bool Pending { get; set; }

    /// <summary>The time of the run, from the engine's creation to the last task.</summary>
    public double DurationMs { get; set; }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(PlaygroundRequest))]
[JsonSerializable(typeof(PlaygroundResult))]
internal sealed partial class PlaygroundJsonContext : JsonSerializerContext;
