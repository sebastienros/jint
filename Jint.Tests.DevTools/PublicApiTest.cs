#if PUBLIC_API_BASELINES

using PublicApiGenerator;

namespace Jint.Tests.DevTools;

/// <summary>
/// Snapshots Jint.DevTools' public API surface, so that every change to it arrives as a reviewable diff.
/// </summary>
/// <remarks>
/// <para>
/// Today the baseline is empty, and that is the interesting part: everything the package has is
/// <c>internal</c>, so a third party can reach none of it and the first member promoted out of that is a
/// diff somebody reads. The protocol surface follows a living upstream document, so what gets published is
/// a decision rather than a consequence — this is where the decision shows up.
/// </para>
/// <para>
/// One baseline, not one per target framework, because the package has no conditional compilation:
/// <see cref="NoSourceFileIsGatedByTargetFramework"/> is what keeps that true rather than assumed. Jint's
/// own suite needs five because everything under <c>Jint/WebApi/</c> is behind <c>#if NET8_0_OR_GREATER</c>.
/// </para>
/// </remarks>
public class PublicApiTest
{
    /// <summary>
    /// The line the baseline carries when the package publishes nothing: an empty file would be
    /// indistinguishable from a baseline that was never written.
    /// </summary>
    private const string NothingIsPublic = "// Jint.DevTools publishes no public API.";

    [Test]
    public void PublicApiHasNotChangedUnintentionally()
    {
        var options = new ApiGeneratorOptions
        {
            // These say how the compiler encoded something rather than what the contract is, and they churn
            // the baseline whenever an unrelated file is touched.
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

        var publicApi = typeof(global::Jint.DevTools.Protocol.ProtocolEvent).Assembly.GeneratePublicApi(options);

        Snapshot.Verify("Verify/PublicApiTest.txt", string.IsNullOrWhiteSpace(publicApi) ? NothingIsPublic : publicApi);
    }

    /// <summary>
    /// No source file in the package is gated on a target framework, which is what makes one baseline
    /// enough for both assets.
    /// </summary>
    [Test]
    public void NoSourceFileIsGatedByTargetFramework()
    {
        var gated = new List<string>();

        foreach (var file in Directory.EnumerateFiles(RepositoryPaths.SourceDirectory, "*.cs", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(RepositoryPaths.Root, file).Replace('\\', '/');
            if (relative.Contains("/obj/", StringComparison.Ordinal) || relative.Contains("/bin/", StringComparison.Ordinal))
            {
                continue;
            }

            var line = 0;
            foreach (var text in File.ReadLines(file))
            {
                line++;
                var trimmed = text.TrimStart();
                if (trimmed.StartsWith("#if", StringComparison.Ordinal) || trimmed.StartsWith("#elif", StringComparison.Ordinal))
                {
                    gated.Add($"  {relative}:{line}: {trimmed}");
                }
            }
        }

        Assert.That(
            gated.Count == 0,
            $"""
            {gated.Count} source line(s) in Jint.DevTools compile conditionally, so its net10.0 and net11.0
            assets no longer necessarily have the same public surface and one baseline no longer covers both.

            {string.Join(Environment.NewLine, gated)}

            Either drop the condition, or split PublicApiTest into a baseline per target framework the way
            Jint.Tests.PublicInterface does.
            """);
    }
}

#endif
