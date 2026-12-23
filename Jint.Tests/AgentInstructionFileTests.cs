#nullable enable

using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Jint.Tests;

/// <summary>
/// The repository's agent instruction files — the root <c>AGENTS.md</c> and the co-located ones it indexes —
/// held to the byte budgets that file states, and to the routing map that makes them reachable at all.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why a test and not a build target.</b> The budget is not decorative: it is OpenAI Codex's
/// <c>project_doc_max_bytes</c> default and the Devin CLI's always-on rule-file cap, and crossing either
/// truncates the file mid-byte at a log level neither CLI prints. So the cost of crossing is invisible on both
/// sides — the tail of the file simply stops arriving, and the agent that never read it cannot know. It has
/// happened twice: <see href="https://github.com/sebastienros/jint/issues/3323">#3323</see> found
/// <c>Jint/AGENTS.md</c> over, and two pull requests after the relocation that fixed it,
/// <c>Jint/Runtime/Interop/AGENTS.md</c> was 1,689 bytes over with nothing saying so. Relocation is therefore
/// not a durable fix on its own; something has to fail. A test is what a developer already runs before pushing
/// — <c>dotnet test -c Release</c> is the root file's own instruction — so the signal arrives before the
/// branch leaves the machine rather than only in CI, and it costs one pass over fifteen small files. An
/// MSBuild target would beat it to the news by a few seconds and pay for that by failing an ordinary compile
/// on a documentation edit, which is the wrong error at the wrong moment; a CI step alone would be the gate
/// this repository explicitly does not want, since by then the work is already pushed.
/// </para>
/// <para>
/// <b>The budgets are not one number.</b> <see cref="AgentInstructionFiles.RootBudget"/> is 24 KiB and
/// <see cref="AgentInstructionFiles.CoLocatedBudget"/> is 32 KiB, because Codex spends one 32 KiB allowance
/// across the whole root-to-cwd chain rather than per file: a fat root file starves the nested one an agent
/// needs. <see cref="TheRootFileStatesTheBudgetsThisTestEnforces"/> holds the two constants to the prose that
/// explains them, so neither can drift into being the only place the number is written down.
/// </para>
/// <para>
/// <b>Line endings are counted as CRLF, always.</b> <c>.gitattributes</c> normalizes these files with
/// <c>text=auto</c>, so the same commit is LF on a Linux checkout and CRLF on a Windows one — a difference of
/// one byte per line, which is 300 bytes on a file this size. Measuring what happens to be on disk would let a
/// file pass in CI and truncate for every Windows user of the very agents the budget exists for. So
/// <see cref="AgentInstructionFiles.MeasureAsCrlf"/> counts the largest form a checkout can take, and the
/// verdict is the same on every operating system.
/// </para>
/// <para>
/// <b>When it fails it reports every file, not the offender.</b> The question at that moment is never "which
/// file is over" — the author knows, they just wrote it — but "where does this material belong instead", and
/// that is answered by headroom across the whole set. The checks beside the budget are what make an answer to
/// it safe: a relocated file is worth nothing if no route leads to it. An agent that never descends into a
/// directory arrives through the root index, and Claude Code through the one-line <c>CLAUDE.md</c> beside each
/// file, whose whole content is the import that pulls it in. Both are checked, and
/// <c>docs/agent-instruction-files.md</c> says which agent takes which.
/// </para>
/// </remarks>
public class AgentInstructionFileTests
{
    /// <summary>
    /// No instruction file crosses the budget the root <c>AGENTS.md</c> sets for it.
    /// </summary>
    [Test]
    public void EveryInstructionFileFitsTheBudgetTheRootFileStates()
    {
        var over = AgentInstructionFiles.All
            .Where(file => file.Bytes > file.Budget)
            .ToArray();

        if (over.Length == 0)
        {
            return;
        }

        var offenders = string.Join(
            Environment.NewLine,
            over.Select(file => string.Format(
                CultureInfo.InvariantCulture,
                "  {0} is {1:N0} bytes, {2:N0} over its {3:N0} cap.",
                file.RelativePath,
                file.Bytes,
                file.Bytes - file.Budget,
                file.Budget)));

        Assert.Fail(
            $"""
            {over.Length} agent instruction file(s) cross the budget the root AGENTS.md states, so the tail of
            each one is silently truncated for the agents that read it - Codex stops at project_doc_max_bytes
            and the Devin CLI at its rule-file cap, neither with a message anybody sees.

            {offenders}

            Do not trim to fit. Relocate the material to the AGENTS.md that governs it, the way #3377 did,
            and keep both halves of the routing map - the root index row and the one-line CLAUDE.md beside
            the file - so the moved rules stay reachable. Here is where there is room:

            {AgentInstructionFiles.Report()}
            """);
    }

    /// <summary>
    /// Every relative link and heading anchor between the instruction files resolves.
    /// </summary>
    /// <remarks>
    /// Relocation is the sanctioned way to fit the budget, and relocation is exactly what breaks a link: the
    /// depth of a <c>../../..</c> changes with the destination's directory, and a moved section takes its
    /// anchor with it. Both were checked by hand in #3377, which is not a thing to rely on twice.
    /// </remarks>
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
            {broken.Count} link(s) between the agent instruction files do not resolve. A broken one is worse
            than no link: it is how a rule that was relocated rather than deleted becomes unreachable.

            {string.Join(Environment.NewLine, broken)}
            """);
    }

    /// <summary>
    /// Every co-located instruction file is named by the root index, which names none that does not exist, and
    /// every instruction file has the one-line <c>CLAUDE.md</c> beside it that imports it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// These are the two halves of the routing map, and they serve different audiences. An agent that never
    /// descends into a directory reaches a co-located file only because the index names it. Claude Code loads
    /// the <c>CLAUDE.md</c> of a directory when it opens a file there, and because the root has one, it reads an
    /// <c>AGENTS.md</c> only where a <c>CLAUDE.md</c> imports it. A file missing from either half is invisible
    /// to everyone on that side of the split, which is the same outcome as truncation and just as quiet.
    /// </para>
    /// <para>
    /// A <c>.claude/rules</c> file is not asked for, because one whose paths stay inside the directory repeats
    /// that load. It is for files elsewhere that the same <c>AGENTS.md</c> governs, and only has to name one.
    /// </para>
    /// </remarks>
    [Test]
    public void EveryInstructionFileIsReachableFromBothHalvesOfTheRoutingMap()
    {
        var coLocated = new HashSet<string>(
            AgentInstructionFiles.All.Where(file => !file.IsRoot).Select(file => file.RelativePath),
            StringComparer.Ordinal);

        var indexed = AgentInstructionFiles.InstructionFilesNamedBy(AgentInstructionFiles.Root);
        var notImported = AgentInstructionFiles.All.Where(file => !AgentInstructionFiles.IsImportedByClaudeFile(file));
        var silentRules = AgentInstructionFiles.ClaudeRules.Where(rule => AgentInstructionFiles.InstructionFilesNamedBy(rule).Count == 0);

        var complaints = new List<string>();
        complaints.AddRange(coLocated.Except(indexed).Select(path => $"  {path} exists but the root index does not name it."));
        complaints.AddRange(indexed.Except(coLocated).Select(path => $"  the root index names {path}, which is not a co-located instruction file."));
        complaints.AddRange(notImported.Select(file => $"  {file.RelativePath} exists but the CLAUDE.md beside it is missing, or is not the single line {AgentInstructionFiles.ClaudeImport}."));
        complaints.AddRange(silentRules.Select(rule => $"  {rule.RelativePath} is a rule that names no AGENTS.md, so it routes nowhere."));

        Assert.That(
            complaints.Count == 0,
            $"""
            The routing map has {complaints.Count} inconsistency(ies). An instruction file is only read because
            something points at it: the root index for the agents that never descend into a subdirectory, and
            the one-line CLAUDE.md beside it for Claude Code, which loads that file and what it imports.

            {string.Join(Environment.NewLine, complaints)}
            """);
    }

    /// <summary>
    /// A rebase can commit conflict markers into any Markdown document, including README files and design
    /// notes. Checking only instruction files missed the WPT README conflict repaired by #3812.
    /// </summary>
    [Test]
    public void NoMarkdownFileCarriesAConflictMarker()
    {
        var offending = new List<string>();

        foreach (var path in AgentInstructionFiles.MarkdownFilesIn(AgentInstructionFiles.RepositoryRoot))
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

    /// <summary>
    /// A checkout inside the repository is not read, and every other directory still is.
    /// </summary>
    /// <remarks>
    /// Agents keep the worktrees of their sessions inside the main checkout, where each one is a whole copy of
    /// the repository on another branch. The root of this tree is a worktree too: the suite also runs from one,
    /// and has to read it.
    /// </remarks>
    [Test]
    public void ACheckoutInsideTheRepositoryIsNotRead()
    {
        var root = Path.Combine(Path.GetTempPath(), "jint-instruction-files-" + Guid.NewGuid().ToString("N"));
        string[] read =
        [
            "AGENTS.md",
            ".alta/plans/plan.md",
            ".alta/worktrees/notes.md",
            ".claude/rules/rule.md",
            "Area/AGENTS.md",
        ];
        string[] notRead =
        [
            ".alta/worktrees/session/AGENTS.md",
            ".alta/worktrees/session/Area/AGENTS.md",
            ".claude/worktrees/session/AGENTS.md",
            "Clone/Area/AGENTS.md",
        ];

        try
        {
            foreach (var path in read.Concat(notRead).Select(relative => Path.Combine(root, relative)))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, "text");
            }

            foreach (var worktree in new[] { "", ".alta/worktrees/session", ".claude/worktrees/session" })
            {
                File.WriteAllText(Path.Combine(root, worktree, ".git"), "gitdir: elsewhere");
            }

            Directory.CreateDirectory(Path.Combine(root, "Clone", ".git"));

            AgentInstructionFiles.MarkdownFilesIn(root)
                .Select(path => path.Substring(root.Length + 1).Replace('\\', '/'))
                .Should().BeEquivalentTo(read);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// The budgets this test enforces are the ones the root file states in prose.
    /// </summary>
    /// <remarks>
    /// The prose is where the numbers are argued — which agent truncates at which byte, and why the root file's
    /// allowance is the smaller one. A constant that quietly disagreed with it would enforce a rule nobody had
    /// read, so the two are held together rather than merely written twice.
    /// </remarks>
    [Test]
    public void TheRootFileStatesTheBudgetsThisTestEnforces()
    {
        var text = File.ReadAllText(AgentInstructionFiles.Root.FullPath);

        foreach (var budget in new[] { AgentInstructionFiles.RootBudget, AgentInstructionFiles.CoLocatedBudget })
        {
            var stated = string.Format(CultureInfo.InvariantCulture, "under **{0} KiB**", budget / 1024);

            Assert.That(
                text.Contains(stated, StringComparison.Ordinal),
                $"""
                The root AGENTS.md no longer says "{stated}", but this test still enforces {budget:N0} bytes.
                Whichever of the two is wrong, they have to say the same thing: the prose is where the number
                is argued and the constant is what fails, and a rule nobody can read is not enforced.
                """);
        }
    }
}

/// <summary>
/// The agent instruction files on disk, their budgets, and the links between them.
/// </summary>
internal static class AgentInstructionFiles
{
    /// <summary>
    /// What the root <c>AGENTS.md</c> may weigh. Smaller than the co-located allowance because Codex spends one
    /// budget across the whole root-to-cwd chain, so the root file's size comes out of every nested file's.
    /// </summary>
    internal const int RootBudget = 24 * 1024;

    /// <summary>
    /// What a co-located <c>AGENTS.md</c> may weigh — Codex's <c>project_doc_max_bytes</c> default, which is
    /// also the Devin CLI's always-on rule-file cap.
    /// </summary>
    internal const int CoLocatedBudget = 32 * 1024;

    /// <summary>
    /// Directories a repository checkout carries that are not the repository: build output, package caches and
    /// version control. A restored package can perfectly well ship an <c>AGENTS.md</c> of its own, and
    /// <c>tools/package-consumer</c> restores into the tree.
    /// </summary>
    private static readonly string[] NotSourceDirectories =
    [
        ".git", ".vs", ".idea", "artifacts", "bin", "obj", "node_modules", "packages", "TestResults"
    ];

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
    /// Everything that routes an agent somewhere: the instruction files themselves and the rules that point at
    /// them. These are the documents whose links have to resolve.
    /// </summary>
    internal static IReadOnlyList<InstructionFile> RoutingDocuments { get; } = All.Concat(ClaudeRules).ToList();

    /// <summary>
    /// The size of a file measured with CRLF line endings, which is the largest form a checkout can take.
    /// </summary>
    /// <remarks>
    /// <c>.gitattributes</c> normalizes markdown with <c>text=auto</c>, so the bytes on disk depend on the
    /// operating system that checked them out. Measuring those would make a file that truncates for every
    /// Windows agent pass on a Linux runner.
    /// </remarks>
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

    /// <summary>
    /// Every file's size against its budget, fullest first — the table to read when deciding where relocated
    /// material can go.
    /// </summary>
    internal static string Report()
    {
        var builder = new StringBuilder();
        builder.AppendLine(string.Format(CultureInfo.InvariantCulture, "{0,-42} {1,8} {2,8} {3,10} {4,7}", "file", "bytes", "cap", "headroom", "used"));

        foreach (var file in All.OrderByDescending(file => (double) file.Bytes / file.Budget))
        {
            builder.AppendLine(string.Format(
                CultureInfo.InvariantCulture,
                "{0,-42} {1,8:N0} {2,8:N0} {3,10:N0} {4,6:F1}%{5}",
                file.RelativePath,
                file.Bytes,
                file.Budget,
                file.Budget - file.Bytes,
                100.0 * file.Bytes / file.Budget,
                file.Bytes > file.Budget ? "  <-- over" : ""));
        }

        return builder.ToString();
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
        return MarkdownFilesIn(RepositoryRoot)
            .Where(path => Path.GetFileName(path).Equals("AGENTS.md", StringComparison.Ordinal))
            .Select(path => Describe(path, budget: Path.GetDirectoryName(path) == RepositoryRoot ? RootBudget : CoLocatedBudget))
            .OrderBy(file => file.IsRoot ? 0 : 1)
            .ThenBy(file => file.RelativePath, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>
    /// Every Markdown file below a directory, except in <see cref="NotSourceDirectories"/> and in a checkout
    /// nested in it. The directory asked about may be a checkout itself, as the repository root is.
    /// </summary>
    internal static IEnumerable<string> MarkdownFilesIn(string directory)
    {
        foreach (var path in Directory.EnumerateFiles(directory))
        {
            if (Path.GetExtension(path).Equals(".md", StringComparison.OrdinalIgnoreCase))
            {
                yield return path;
            }
        }

        foreach (var child in Directory.GetDirectories(directory))
        {
            if (!NotSourceDirectories.Contains(Path.GetFileName(child), StringComparer.OrdinalIgnoreCase) && !IsCheckout(child))
            {
                foreach (var path in MarkdownFilesIn(child))
                {
                    yield return path;
                }
            }
        }
    }

    /// <summary>
    /// Whether a directory is the root of a checkout: its <c>.git</c> is a directory in a clone, and a file in
    /// a worktree or a submodule.
    /// </summary>
    private static bool IsCheckout(string directory)
    {
        var git = Path.Combine(directory, ".git");
        return File.Exists(git) || Directory.Exists(git);
    }

    private static IReadOnlyList<InstructionFile> DiscoverClaudeRules()
    {
        var directory = Path.Combine(RepositoryRoot, ".claude", "rules");

        return Directory.GetFiles(directory, "*.md")
            .OrderBy(path => path, StringComparer.Ordinal)
            .Select(path => Describe(path, budget: CoLocatedBudget))
            .ToList();
    }

    private static InstructionFile Describe(string path, int budget)
    {
        return new InstructionFile(Relative(path), path, MeasureAsCrlf(File.ReadAllBytes(path)), budget);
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
/// One instruction file: where it is, what it weighs measured as CRLF, and what it may weigh.
/// </summary>
internal sealed record InstructionFile(string RelativePath, string FullPath, int Bytes, int Budget)
{
    /// <summary>
    /// Whether this is the repository-root <c>AGENTS.md</c>, which carries the smaller budget and the index.
    /// </summary>
    internal bool IsRoot => RelativePath.Equals("AGENTS.md", StringComparison.Ordinal);
}
