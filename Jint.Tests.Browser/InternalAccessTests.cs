using System.Reflection;

namespace Jint.Tests.Browser;

/// <summary>
/// The command line and the Model Context Protocol server use the packages as a third party does. What they
/// need and cannot reach has to become public instead.
/// </summary>
public class InternalAccessTests
{
    private static IEnumerable<Assembly> Consumers()
    {
        yield return typeof(global::Jint.Browser.Tool.ToolProgram).Assembly;
        yield return typeof(global::Jint.Browser.Mcp.BrowserTools).Assembly;
    }

    [TestCaseSource(nameof(Consumers))]
    public void AnEmbeddersProgramHasNoAccessToInternals(Assembly consumer)
    {
        InternalAccess.ShouldHaveNone(consumer);
    }
}
