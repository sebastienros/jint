#nullable enable

using System.Reflection;
using System.Text;
using DiffPlex.DiffBuilder;
using DiffPlex.DiffBuilder.Model;

namespace Jint.Tests;

/// <summary>
/// Compares text with a checked-in <c>*.verified.*</c> baseline and fails with the changed lines when they
/// differ.
/// </summary>
/// <remarks>
/// <para>
/// A path names the baseline without its <c>.verified</c> part and relative to the test project's directory:
/// <c>Verify/PublicApiTest.txt</c> is compared with <c>Verify/PublicApiTest.verified.txt</c>. The comparison is
/// exact except for line endings and trailing newlines.
/// </para>
/// <para>
/// A mismatch also writes the text to the <c>*.received.*</c> file beside the baseline, byte for byte what the
/// baseline should become (UTF-8 with a BOM, LF line endings): copying it over the <c>*.verified.*</c> file
/// accepts the change, and reading the diff first is the review.
/// </para>
/// <para>
/// The project directory is the <c>ProjectDirectory</c> assembly metadata the test project's <c>.csproj</c>
/// records. <c>[CallerFilePath]</c> cannot stand in for it: a deterministic CI build maps source paths away.
/// </para>
/// </remarks>
internal static class Snapshot
{
    private static readonly string ProjectDirectory =
        typeof(Snapshot).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().SingleOrDefault(static x => x.Key == "ProjectDirectory")?.Value
        ?? throw new InvalidOperationException(
            $"{typeof(Snapshot).Assembly.GetName().Name} records no ProjectDirectory; add "
            + "<AssemblyMetadata Include=\"ProjectDirectory\" Value=\"$(MSBuildProjectDirectory)\" /> to its .csproj.");

    private static readonly Encoding Utf8WithBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true);

    /// <summary>Compares <paramref name="text"/> with the baseline <paramref name="path"/> names.</summary>
    public static void Verify(string path, string text) => VerifyAll(WithoutExtension(path), [(path, text)]);

    /// <summary>
    /// Compares a set of texts with their baselines, which all share <paramref name="stem"/>: <c>{stem}.{ext}</c>
    /// and <c>{stem}#{part}.{ext}</c>. A baseline of that stem the set no longer holds fails as well, so a file
    /// that stops being produced is a failure rather than a stale baseline nobody notices.
    /// </summary>
    public static void VerifyAll(string stem, IReadOnlyCollection<(string Path, string Text)> files)
    {
        var directory = Path.GetDirectoryName(Path.Combine(ProjectDirectory, stem))!;
        var stemName = Path.GetFileName(stem);

        foreach (var received in OwnFiles(directory, stemName, ".received."))
        {
            File.Delete(received);
        }

        var report = new StringBuilder();
        var produced = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (path, text) in files)
        {
            var name = Path.GetFileNameWithoutExtension(path);
            var extension = Path.GetExtension(path);
            var verifiedName = $"{name}.verified{extension}";
            var receivedName = $"{name}.received{extension}";
            var verifiedPath = Path.Combine(directory, verifiedName);
            produced.Add(verifiedName);

            var actual = text.Replace("\r\n", "\n");
            var expected = File.Exists(verifiedPath) ? File.ReadAllText(verifiedPath).Replace("\r\n", "\n") : null;
            if (expected is not null && string.Equals(expected.TrimEnd('\n'), actual.TrimEnd('\n'), StringComparison.Ordinal))
            {
                continue;
            }

            Directory.CreateDirectory(directory);
            File.WriteAllText(Path.Combine(directory, receivedName), actual, Utf8WithBom);

            report.AppendLine(expected is null
                ? $"{verifiedName} does not exist; accept {receivedName} by copying it to that name."
                : $"{verifiedName} differs; accept the change by copying {receivedName} over it.");

            // DiffPlex ignores whitespace by default; the verdict above is exact, and so must the diff be.
            report.Append(Describe(InlineDiffBuilder.Diff(expected?.TrimEnd('\n') ?? "", actual.TrimEnd('\n'), ignoreWhiteSpace: false)));
        }

        foreach (var verified in OwnFiles(directory, stemName, ".verified."))
        {
            var verifiedName = Path.GetFileName(verified);
            if (!produced.Contains(verifiedName))
            {
                report.AppendLine($"{verifiedName} is no longer produced; delete it.");
            }
        }

        if (report.Length > 0)
        {
            Assert.Fail(report.ToString());
        }
    }

    private static string WithoutExtension(string path) => path.Substring(0, path.Length - Path.GetExtension(path).Length);

    /// <summary>The <c>{stem}.*</c> and <c>{stem}#*</c> files of one kind, received or verified.</summary>
    private static string[] OwnFiles(string directory, string stemName, string kind)
    {
        if (!Directory.Exists(directory))
        {
            return [];
        }

        return Directory.EnumerateFiles(directory, stemName + "*")
            .Where(file =>
            {
                var name = Path.GetFileName(file);
                return name.StartsWith(stemName + kind, StringComparison.Ordinal)
                       || (name.StartsWith(stemName + "#", StringComparison.Ordinal) && name.Contains(kind));
            })
            .ToArray();
    }

    /// <summary>Lists the changed lines, each run of them headed by its line number in the received text.</summary>
    private static string Describe(DiffPaneModel diff)
    {
        var builder = new StringBuilder();
        var line = 1;
        var inChange = false;
        foreach (var piece in diff.Lines)
        {
            if (piece.Type == ChangeType.Unchanged)
            {
                line++;
                inChange = false;
                continue;
            }

            if (!inChange)
            {
                builder.Append("@@ line ").Append(line).AppendLine(" @@");
                inChange = true;
            }

            if (piece.Type == ChangeType.Inserted)
            {
                builder.Append("+ ").AppendLine(piece.Text);
                line++;
            }
            else
            {
                builder.Append("- ").AppendLine(piece.Text);
            }
        }

        return builder.ToString();
    }
}
