#nullable enable

using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Jint.Tests;

/// <summary>
/// Checks the agent instruction files: their size, their links, and that every tool finds them.
/// </summary>
/// <remarks>
/// Some tools drop the end of a long file without a message, and a file that nothing points at is never read. Nobody
/// notices either, so a test has to fail. <c>docs/agent-instruction-files.md</c> says which tool loads which file.
/// </remarks>
public class AgentInstructionFileTests
{
    [Test]
    public void EveryInstructionFileFitsTheBudget()
    {
        var over = AgentInstructionFiles.All.Where(file => file.Bytes > AgentInstructionFiles.Budget).Select(file => file.RelativePath).ToArray();

        Assert.That(
            over.Length == 0,
            $"""
            {over.Length} agent instruction file(s) are longer than {AgentInstructionFiles.Budget:N0} bytes: {string.Join(", ", over)}.

            First remove what the code or a test says, history, and what another file says. Then move a procedure into a
            skill or a named file. Keep what to do, where it applies and a short reason. The size of every file:

            {AgentInstructionFiles.Report()}
            """);
    }

    [Test]
    public void EveryLinkAndAnchorBetweenInstructionFilesResolves()
    {
        var broken = new List<string>();

        foreach (var document in AgentInstructionFiles.RoutingDocuments)
        {
            var directory = Path.GetDirectoryName(document.FullPath)!;

            foreach (var link in AgentInstructionFiles.LinksIn(document.FullPath))
            {
                var separator = link.IndexOf('#');
                var path = separator < 0 ? link : link.Substring(0, separator);
                var anchor = separator < 0 ? null : link.Substring(separator + 1);

                var target = path.Length == 0
                    ? document.FullPath
                    : Path.GetFullPath(Path.Combine(directory, path.Replace('/', Path.DirectorySeparatorChar)));

                if (!File.Exists(target))
                {
                    broken.Add($"  {document.RelativePath} -> {link} (no such file)");
                    continue;
                }

                if (anchor is null || !target.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (!AgentInstructionFiles.HeadingSlugsOf(target).Contains(anchor))
                {
                    broken.Add($"  {document.RelativePath} -> {link} (the file has no heading with that anchor)");
                }
            }
        }

        Assert.That(
            broken.Count == 0,
            $"""
            {broken.Count} link(s) in the agent instruction files lead nowhere:

            {string.Join(Environment.NewLine, broken)}
            """);
    }

    /// <summary>
    /// Every tool finds every file: Claude Code through the <c>CLAUDE.md</c> beside it, and for code outside its folder
    /// through <c>.claude/rules</c>; the other tools through the folder and the table of the root file.
    /// </summary>
    [Test]
    public void EveryInstructionFileIsFound()
    {
        var nested = new HashSet<string>(
            AgentInstructionFiles.All.Where(file => !file.IsRoot).Select(file => file.RelativePath),
            StringComparer.Ordinal);

        var inRootTable = AgentInstructionFiles.InstructionFilesNamedBy(AgentInstructionFiles.Root);

        var complaints = new List<string>();
        complaints.AddRange(inRootTable.Except(nested).Select(path => $"  The root file names {path}, which does not exist."));
        complaints.AddRange(AgentInstructionFiles.All
            .Where(file => !AgentInstructionFiles.IsImportedByClaudeFile(file))
            .Select(file => $"  {file.RelativePath} needs a CLAUDE.md beside it with the single line {AgentInstructionFiles.ClaudeImport}."));

        foreach (var rule in AgentInstructionFiles.ClaudeRules)
        {
            var named = AgentInstructionFiles.InstructionFilesNamedBy(rule);
            if (named.Count == 0)
            {
                complaints.Add($"  {rule.RelativePath} names no AGENTS.md.");
            }

            complaints.AddRange(named.Except(inRootTable).Select(path => $"  {rule.RelativePath} names {path}, which the table of the root file does not name."));
        }

        complaints.Should().BeEmpty("an instruction file is only read when a tool finds it:" + Environment.NewLine + string.Join(Environment.NewLine, complaints));
    }

    [Test]
    public void NoMarkdownFileCarriesAConflictMarker()
    {
        var offending = new List<string>();

        foreach (var path in AgentInstructionFiles.MarkdownFiles())
        {
            var lines = File.ReadAllLines(path);
            for (var i = 0; i < lines.Length; i++)
            {
                if (lines[i].StartsWith("<<<<<<< ", StringComparison.Ordinal) || lines[i].StartsWith(">>>>>>> ", StringComparison.Ordinal))
                {
                    offending.Add($"  {AgentInstructionFiles.Relative(path)}:{i + 1}: {lines[i]}");
                }
            }
        }

        offending.Should().BeEmpty("a committed conflict marker leaves a document unresolved:" + Environment.NewLine + string.Join(Environment.NewLine, offending));
    }

    [Test]
    public void TheRootFileStatesTheBudget()
    {
        File.ReadAllText(AgentInstructionFiles.Root.FullPath).Should().Contain($"under **{AgentInstructionFiles.Budget / 1024} KiB**");
    }
}

/// <summary>
/// The agent instruction files on disk, their size, and the links between them.
/// </summary>
internal static class AgentInstructionFiles
{
    /// <summary>
    /// The largest size of an <c>AGENTS.md</c>. Codex reads 32 KiB for all files on the way to the working folder together.
    /// </summary>
    internal const int Budget = 12 * 1024;

    /// <summary>
    /// The whole content of the <c>CLAUDE.md</c> beside an instruction file. Anything more would be a second
    /// copy of the rules that nothing holds to the first.
    /// </summary>
    internal const string ClaudeImport = "@AGENTS.md";

    private static readonly Regex LinkTarget = new(@"\]\(([^)\s]+)\)", RegexOptions.Compiled);

    private static readonly Dictionary<string, HashSet<string>> SlugCache = new(StringComparer.OrdinalIgnoreCase);

    internal static string RepositoryRoot { get; } = FindRepositoryRoot();

    /// <summary>
    /// Every <c>AGENTS.md</c> in the repository, the root one first.
    /// </summary>
    internal static IReadOnlyList<InstructionFile> All { get; } = Discover();

    internal static InstructionFile Root { get; } = All.Single(file => file.IsRoot);

    /// <summary>
    /// The path-triggered rule files that point Claude Code at an <c>AGENTS.md</c> from outside its directory.
    /// </summary>
    internal static IReadOnlyList<InstructionFile> ClaudeRules { get; } = DiscoverClaudeRules();

    /// <summary>
    /// The files whose links are checked.
    /// </summary>
    internal static IReadOnlyList<InstructionFile> RoutingDocuments { get; } = All.Concat(ClaudeRules).ToList();

    /// <summary>
    /// The size of a file with CRLF line endings, as a Windows checkout has it, so that every system gives the same verdict.
    /// </summary>
    internal static int MeasureAsCrlf(byte[] bytes)
    {
        var bare = 0;
        for (var i = 0; i < bytes.Length; i++)
        {
            if (bytes[i] == (byte) '\n' && (i == 0 || bytes[i - 1] != (byte) '\r'))
            {
                bare++;
            }
        }

        return bytes.Length + bare;
    }

    internal static string Report()
    {
        return string.Join(
            Environment.NewLine,
            All.OrderByDescending(file => file.Bytes).Select(file => string.Format(CultureInfo.InvariantCulture, "{0,8:N0}  {1}", file.Bytes, file.RelativePath)));
    }

    /// <summary>
    /// The link targets in a markdown file, ignoring fenced code and anything with a scheme.
    /// </summary>
    internal static IEnumerable<string> LinksIn(string path)
    {
        var fenced = false;

        foreach (var line in File.ReadAllLines(path))
        {
            if (line.StartsWith("```", StringComparison.Ordinal))
            {
                fenced = !fenced;
                continue;
            }

            if (fenced)
            {
                continue;
            }

            foreach (Match match in LinkTarget.Matches(line))
            {
                var target = match.Groups[1].Value;
                if (target.IndexOf("://", StringComparison.Ordinal) < 0 && !target.StartsWith("mailto:", StringComparison.Ordinal))
                {
                    yield return target;
                }
            }
        }
    }

    /// <summary>
    /// The repository-relative paths of the <c>AGENTS.md</c> files a document links to.
    /// </summary>
    internal static HashSet<string> InstructionFilesNamedBy(InstructionFile document)
    {
        var directory = Path.GetDirectoryName(document.FullPath)!;
        var named = new HashSet<string>(StringComparer.Ordinal);

        foreach (var link in LinksIn(document.FullPath))
        {
            var separator = link.IndexOf('#');
            var path = separator < 0 ? link : link.Substring(0, separator);
            if (!path.EndsWith("AGENTS.md", StringComparison.Ordinal))
            {
                continue;
            }

            var target = Path.GetFullPath(Path.Combine(directory, path.Replace('/', Path.DirectorySeparatorChar)));
            named.Add(Relative(target));
        }

        return named;
    }

    /// <summary>
    /// Whether the <c>CLAUDE.md</c> beside an instruction file exists and is <see cref="ClaudeImport"/> alone.
    /// </summary>
    internal static bool IsImportedByClaudeFile(InstructionFile file)
    {
        var path = Path.Combine(Path.GetDirectoryName(file.FullPath)!, "CLAUDE.md");
        return File.Exists(path) && File.ReadAllText(path).Trim().Equals(ClaudeImport, StringComparison.Ordinal);
    }

    /// <summary>
    /// The GitHub heading anchors a markdown file offers.
    /// </summary>
    internal static HashSet<string> HeadingSlugsOf(string path)
    {
        lock (SlugCache)
        {
            if (SlugCache.TryGetValue(path, out var cached))
            {
                return cached;
            }

            var slugs = new HashSet<string>(StringComparer.Ordinal);
            var fenced = false;

            foreach (var line in File.ReadAllLines(path))
            {
                if (line.StartsWith("```", StringComparison.Ordinal))
                {
                    fenced = !fenced;
                    continue;
                }

                if (!fenced && line.StartsWith("#", StringComparison.Ordinal))
                {
                    slugs.Add(Slug(line.TrimStart('#').Trim()));
                }
            }

            SlugCache[path] = slugs;
            return slugs;
        }
    }

    /// <summary>
    /// GitHub's heading-to-anchor rule: lower-case, drop everything that is not a letter, a digit, a hyphen or
    /// an underscore, and turn spaces into hyphens.
    /// </summary>
    private static string Slug(string heading)
    {
        var builder = new StringBuilder(heading.Length);

        foreach (var character in heading)
        {
            if (char.IsLetterOrDigit(character))
            {
                builder.Append(char.ToLowerInvariant(character));
            }
            else if (character == ' ')
            {
                builder.Append('-');
            }
            else if (character is '-' or '_')
            {
                builder.Append(character);
            }
        }

        return builder.ToString();
    }

    private static IReadOnlyList<InstructionFile> Discover()
    {
        return MarkdownFiles()
            .Where(path => Path.GetFileName(path).Equals("AGENTS.md", StringComparison.Ordinal))
            .Select(Describe)
            .OrderBy(file => file.IsRoot ? 0 : 1)
            .ThenBy(file => file.RelativePath, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>
    /// Every Markdown file in the repository.
    /// </summary>
    internal static IEnumerable<string> MarkdownFiles()
    {
        return RepositoryFiles.Below(RepositoryRoot)
            .Where(path => Path.GetExtension(path).Equals(".md", StringComparison.OrdinalIgnoreCase));
    }

    private static IReadOnlyList<InstructionFile> DiscoverClaudeRules()
    {
        var directory = Path.Combine(RepositoryRoot, ".claude", "rules");

        return Directory.GetFiles(directory, "*.md")
            .OrderBy(path => path, StringComparer.Ordinal)
            .Select(Describe)
            .ToList();
    }

    private static InstructionFile Describe(string path)
    {
        return new InstructionFile(Relative(path), path, MeasureAsCrlf(File.ReadAllBytes(path)));
    }

    internal static string Relative(string path)
    {
        return path.Length > RepositoryRoot.Length && path.StartsWith(RepositoryRoot, StringComparison.OrdinalIgnoreCase)
            ? path.Substring(RepositoryRoot.Length).TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Replace('\\', '/')
            : path;
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "AGENTS.md")) && Directory.Exists(Path.Combine(directory.FullName, ".claude", "rules")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new InvalidOperationException(
            $"No repository root with an 'AGENTS.md' and a '.claude/rules' directory above '{AppContext.BaseDirectory}'. The agent instruction files are checked in the repository they live in and cannot be checked from a detached copy of this assembly.");
    }
}

/// <summary>
/// An instruction file and its size with CRLF line endings.
/// </summary>
internal sealed record InstructionFile(string RelativePath, string FullPath, int Bytes)
{
    internal bool IsRoot => RelativePath.Equals("AGENTS.md", StringComparison.Ordinal);
}
