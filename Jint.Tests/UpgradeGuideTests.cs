#nullable enable

using System.Text.RegularExpressions;

namespace Jint.Tests;

/// <summary>
/// The files of <c>docs/_data/changes</c>, one per change from 4.x to 5, from which the tables of the upgrade guide are
/// built. <c>docs/README.md</c> says how to write one. A row is only useful while it is short, and nothing else stops
/// it from growing.
/// </summary>
[Parallelizable(ParallelScope.All)]
public class UpgradeGuideTests
{
    private const int MaxTitleWords = 12;
    private const int MaxCellWords = 20;

    private static readonly Regex Field = new(@"^(?<name>[a-z0-9]+): (?:""(?<value>(?:[^""\\]|\\.)*)""|(?<value>[^""#]+))$", RegexOptions.Compiled);
    private static readonly string[] Fields = ["page", "kind", "title", "v4", "v5", "todo", "restore", "must", "also", "refs"];

    public static IEnumerable<string> Changes
        => Directory.EnumerateFiles(Path.Combine(Docs, "_data", "changes"), "*.yml").Select(static path => Path.GetFileNameWithoutExtension(path)!);

    private static Version Stable
        => Version.Parse(Regex.Match(File.ReadAllText(Path.Combine(Docs, "_data", "versions.yml")), @"package: ""([\d.]+)""").Groups[1].Value);

    private static string Docs => Path.Combine(AgentInstructionFiles.RepositoryRoot, "docs");

    [TestCaseSource(nameof(Changes))]
    public void AChangeIsOneShortRow(string name)
    {
        var fields = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var line in File.ReadAllLines(Path.Combine(Docs, "_data", "changes", name + ".yml")))
        {
            var field = Field.Match(line);
            field.Success.Should().BeTrue($"every line is `name: value`, with text in double quotes, unlike: {line}");
            fields.Add(field.Groups["name"].Value, field.Groups["value"].Value);
        }

        fields.Keys.Except(Fields).Should().BeEmpty("these are the fields that _includes/changes.liquid shows");

        var page = Path.Combine(Docs, "_content", "upgrade", fields["page"] + ".md");
        File.Exists(page).Should().BeTrue("`page` names a page of the upgrade guide");
        File.ReadAllText(page).Should().Contain($"area: \"{fields["page"]}\"", "the page has to show its changes");

        Regex.IsMatch(fields["refs"], @"^\[\d+(, \d+)*\]$").Should().BeTrue("`refs` lists the issues or pull requests, where the reasons are");
        Words(fields["title"]).Should().BeLessThanOrEqualTo(MaxTitleWords, "`title` names the change");

        if (fields.TryGetValue("also", out var also) && also != "the next 4.x")
        {
            Version.Parse(also).Should().BeLessThanOrEqualTo(Stable, "`also` is a release that _data/versions.yml knows, or `the next 4.x`");
        }

        string[] cells = ["v4", "v5", "todo"];
        if (fields["kind"] == "fix")
        {
            fields.Keys.Intersect(cells).Should().BeEmpty("a fix is one line. If a reader has something to do, it is a `change`");
            return;
        }

        fields["kind"].Should().Be("change");
        foreach (var cell in cells)
        {
            Words(fields[cell]).Should().BeInRange(1, MaxCellWords, $"`{cell}` is a cell of a table. Details belong on the page of the feature");
        }
    }

    private static int Words(string text) => text.Split([' '], StringSplitOptions.RemoveEmptyEntries).Length;
}
