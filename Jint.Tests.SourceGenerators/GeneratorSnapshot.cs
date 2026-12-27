using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using Jint.Tests;
using Microsoft.CodeAnalysis;

namespace Jint.Tests.SourceGenerators;

/// <summary>
/// Snapshots a generator run under <c>Snapshots/</c>, named after the running test: one
/// <c>{Class}.{Method}#{HintName}.verified.cs</c> per generated source, and a <c>{Class}.{Method}.verified.txt</c>
/// listing the diagnostics when there are any.
/// </summary>
/// <remarks>
/// <para>
/// A source starts with a <c>//HintName:</c> line, so a file read on its own still says what the generator
/// named it.
/// </para>
/// <para>
/// A diagnostic is its compiler line, 1-based as the compiler prints it — <c>(10,19)-(10,23): info JINT036:
/// message</c> — followed by the source line it points at with its span marked, or by <c>(no syntax tree)</c>
/// when its location is a path rather than a tree. That second case is worth seeing:
/// <c>Jint.SourceGenerators/AGENTS.md</c> says why a diagnostic a host may promote has to carry a tree.
/// </para>
/// </remarks>
internal static class GeneratorSnapshot
{
    public static void Verify(GeneratorDriver driver)
    {
        var result = driver.GetRunResult();
        var exceptions = result.Results.Select(static x => x.Exception).OfType<Exception>().ToArray();
        if (exceptions.Length > 0)
        {
            throw new AggregateException("The generator threw.", exceptions);
        }

        var test = TestContext.CurrentContext.Test;
        var className = test.ClassName!;
        var stem = $"Snapshots/{className.Substring(className.LastIndexOf('.') + 1)}.{test.MethodName}";

        var files = new List<(string Path, string Text)>();
        foreach (var source in result.Results.SelectMany(static x => x.GeneratedSources).OrderBy(static x => x.HintName, StringComparer.Ordinal))
        {
            files.Add(($"{stem}#{source.HintName}", $"//HintName: {source.HintName}\n{source.SourceText}"));
        }

        if (!result.Diagnostics.IsEmpty)
        {
            files.Add(($"{stem}.txt", Describe(result.Diagnostics)));
        }

        Snapshot.VerifyAll(stem, files);
    }

    private static string Describe(ImmutableArray<Diagnostic> diagnostics)
    {
        var builder = new StringBuilder();
        foreach (var diagnostic in diagnostics)
        {
            if (builder.Length > 0)
            {
                builder.Append('\n');
            }

            var location = diagnostic.Location;
            var span = location.GetLineSpan();
            if (span.IsValid)
            {
                builder.Append(CultureInfo.InvariantCulture, $"({span.StartLinePosition.Line + 1},{span.StartLinePosition.Character + 1})-({span.EndLinePosition.Line + 1},{span.EndLinePosition.Character + 1}): ");
            }

            builder
                .Append(diagnostic.Severity.ToString().ToLowerInvariant()).Append(' ')
                .Append(diagnostic.Id).Append(": ")
                .Append(diagnostic.GetMessage(CultureInfo.InvariantCulture)).Append('\n');

            if (location.SourceTree is { } tree)
            {
                Mark(builder, tree, location.SourceSpan);
            }
            else
            {
                builder.Append(span.IsValid ? "    (no syntax tree)\n" : "    (no location)\n");
            }
        }

        return builder.ToString();
    }

    /// <summary>Writes each source line the span covers, with a line of carets under the covered part.</summary>
    private static void Mark(StringBuilder builder, SyntaxTree tree, Microsoft.CodeAnalysis.Text.TextSpan span)
    {
        var text = tree.GetText();
        var lines = text.Lines.GetLinePositionSpan(span);
        for (var i = lines.Start.Line; i <= lines.End.Line; i++)
        {
            var line = text.Lines[i].ToString();
            var from = i == lines.Start.Line ? lines.Start.Character : 0;
            var to = i == lines.End.Line ? lines.End.Character : line.Length;

            builder.Append("    ").Append(line).Append('\n').Append("    ");
            foreach (var c in line.AsSpan(0, from))
            {
                builder.Append(c == '\t' ? '\t' : ' ');
            }

            builder.Append('^', Math.Max(1, to - from)).Append('\n');
        }
    }
}
