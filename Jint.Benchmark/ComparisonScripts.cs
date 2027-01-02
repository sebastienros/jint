using System.Text.Json;

namespace Jint.Benchmark;

/// <summary>
/// The sources of the engine comparison. Every engine runs the same text. Each script does the same work in
/// every run, and all but <c>minimal</c> throw when the result is not the expected one.
/// </summary>
internal static class ComparisonScripts
{
    // The dromaeo scripts call these. A fixed seed replaces Math.random, and each test adds what it left in
    // `ret` to the checksum.
    private const string DromaeoPrologue = """
        var seed = 42;
        Math.random = function () { seed = seed * 16807 % 2147483647; return seed / 2147483647; };
        var checksum = 0;
        var digest = function (value) {
            if (typeof value === 'number') { return value; }
            if (typeof value === 'string') { return value.length + (value.length > 0 ? value.charCodeAt(value.length >> 1) : 0); }
            if (Array.isArray(value)) { return value.length + (value.length > 0 ? digest(value[value.length >> 1]) : 0); }
            return value ? 1 : 2;
        };
        var startTest = function () { };
        var endTest = function () { };
        var prep = function (fn) { fn(); };
        var test = function (name, fn) { fn(); checksum = (checksum * 31 + digest(typeof ret === 'undefined' ? 0 : ret)) % 1000003; };

        """;

    // An expression over the globals of the script, and its value. The scripts without an entry throw by themselves,
    // except `minimal`, where a check would be most of the work.
    private static readonly Dictionary<string, (string Expression, string Result)> _checks = new()
    {
        ["json-parse-modern"] = ("Math.round(checksum)", "4962518"),
        ["linq-js"] = ("Enumerable.range(1, 3).count()", "3"),
        ["linq-queries"] = ("checksum", "75605"),
        ["modern-language"] = ("checksum", "731059"),
        ["stopwatch-modern"] = ("sw.IsRunning() || !(sw.ElapsedMilliseconds() >= 0)", "false"),
        ["dromaeo-3d-cube-modern"] = ("Math.round(1000 * (Q[0].V[0] + Q[3].V[1] + Q[6].V[2]))", "261606"),
        ["dromaeo-core-eval-modern"] = ("checksum", "35104"),
        ["dromaeo-object-array-modern"] = ("checksum", "87697"),
        ["dromaeo-object-regexp-modern"] = ("checksum", "62203"),
        ["dromaeo-object-string-modern"] = ("checksum", "196964"),
    };

    /// <summary>
    /// What an engine is known to get wrong: the result it has instead, or null when it cannot run the script.
    /// The report shows each with its reason.
    /// </summary>
    private sealed record Deviation(string Engine, string Script, string Result, string Reason);

    private static readonly Deviation[] _deviations = JsonSerializer.Deserialize<Deviation[]>(
        File.ReadAllText("comparison-deviations.json"), JsonSerializerOptions.Web);

    public static bool CannotRun(string name, string engine) => Find(name, engine) is { Result: null };

    private static Deviation Find(string name, string engine)
        => Array.Find(_deviations, d => d.Script == name && d.Engine == engine);

    /// <summary>The source of a script with its check, in strict mode also where an engine has no switch for it.</summary>
    public static string Load(string name, string engine)
    {
        var script = Read(name);
        if (name.StartsWith("dromaeo", StringComparison.Ordinal))
        {
            script = DromaeoPrologue + script;
        }
        else if (name == "linq-queries")
        {
            script = Read("linq-js") + ";\n" + script;
        }

        script = "\"use strict\";\n" + script + "\n";
        if (_checks.TryGetValue(name, out var check))
        {
            var expected = Find(name, engine)?.Result ?? check.Result;
            script += $"if (({check.Expression}) !== {expected}) {{ throw new Error('wrong result: ' + ({check.Expression})); }}\n";
        }

        return script;
    }

    private static string Read(string name) => File.ReadAllText(Path.Combine("Scripts", name + ".js")).TrimStart('\uFEFF');
}
