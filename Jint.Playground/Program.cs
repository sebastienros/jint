using System.Reflection;
using System.Runtime.InteropServices.JavaScript;
using System.Text.Json;

[assembly: System.Runtime.Versioning.SupportedOSPlatform("browser")]

namespace Jint.Playground;

internal static class Program
{
    // The runtime calls Main when it starts; the worker then calls the exports below.
    public static void Main()
    {
    }
}

/// <summary>The functions wwwroot/worker.js calls, and the one it provides.</summary>
public static partial class PlaygroundExports
{
    /// <summary>The informational version of Jint, such as <c>5.0.0-beta-1234+abcdef</c>.</summary>
    [JSExport]
    public static string Version() =>
        typeof(Engine).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "";

    /// <summary>Runs a request (JSON of <see cref="PlaygroundRequest"/>) and returns its <see cref="PlaygroundResult"/> as JSON.</summary>
    [JSExport]
    public static async Task<string> Run(string request)
    {
        var parsed = JsonSerializer.Deserialize(request, PlaygroundJsonContext.Default.PlaygroundRequest) ?? new PlaygroundRequest();
        var result = await new PlaygroundRunner(PostConsole).RunAsync(parsed).ConfigureAwait(false);
        return JsonSerializer.Serialize(result, PlaygroundJsonContext.Default.PlaygroundResult);
    }

    /// <summary>Posts a console line to the page as soon as it is printed.</summary>
    [JSImport("console", "playground")]
    internal static partial void PostConsole(string level, int depth, string text);
}
