#nullable enable
using System.Runtime.Versioning;
using Jint.HtmlParser;
using PublicApiGenerator;

namespace Jint.Tests.HtmlParser.Parsing;

/// <summary>Records the implemented Jint.HtmlParser public surface on each shipped framework.</summary>
public class PublicApiTest
{
    [Test]
    public void PublicApiHasNotChangedUnintentionally()
    {
        var assembly = typeof(Document).Assembly;
        var framework = assembly.GetCustomAttributes(typeof(TargetFrameworkAttribute), false)
            .Cast<TargetFrameworkAttribute>().Single().FrameworkName;
        var targetFramework = framework switch
        {
            ".NETCoreApp,Version=v10.0" => "net10.0",
            ".NETCoreApp,Version=v11.0" => "net11.0",
            _ => throw new InvalidOperationException($"Unexpected parser target framework: {framework}")
        };

        var options = new ApiGeneratorOptions
        {
            ExcludeAttributes =
            [
                "System.Diagnostics.DebuggerDisplayAttribute",
                "System.Reflection.AssemblyMetadataAttribute",
                "System.Runtime.CompilerServices.CompilerGeneratedAttribute",
                "System.Runtime.CompilerServices.InternalsVisibleToAttribute",
                "System.Runtime.CompilerServices.IsReadOnlyAttribute",
                "System.Runtime.CompilerServices.NullableAttribute",
                "System.Runtime.CompilerServices.NullableContextAttribute",
                "System.Runtime.CompilerServices.RefSafetyRulesAttribute",
                "System.Runtime.Versioning.TargetFrameworkAttribute",
            ],
        };

        var publicApi = assembly.GeneratePublicApi(options);
        Snapshot.Verify($"Parsing/Verify/PublicApiTest_{targetFramework}.txt", publicApi);
    }
}
