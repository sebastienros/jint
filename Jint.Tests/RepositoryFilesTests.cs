#nullable enable

namespace Jint.Tests;

public class RepositoryFilesTests
{
    /// <summary>
    /// A checkout inside the repository is not read, nor is build output, and every other directory still is.
    /// </summary>
    /// <remarks>
    /// Agents keep the worktrees of their sessions inside the main checkout, where each one is a whole copy of
    /// the repository on another branch. The root of this tree is a worktree too, by its <c>.git</c> file: the
    /// suite also runs from one, and has to read it.
    /// </remarks>
    [Test]
    public void ACheckoutInsideTheRepositoryIsNotRead()
    {
        var root = Path.Combine(Path.GetTempPath(), "jint-repository-files-" + Guid.NewGuid().ToString("N"));
        string[] read =
        [
            ".git",
            "AGENTS.md",
            ".alta/plans/plan.md",
            ".alta/worktrees/notes.md",
            ".claude/rules/rule.md",
            "Area/Source.cs",
            "docs/_content/packages/page.md",
        ];
        string[] notRead =
        [
            ".alta/worktrees/session/.git",
            ".alta/worktrees/session/AGENTS.md",
            ".alta/worktrees/session/Area/Source.cs",
            ".claude/worktrees/session/.git",
            ".claude/worktrees/session/AGENTS.md",
            "Clone/.git/config",
            "Clone/Area/Source.cs",
            "Area/obj/Generated.cs",
            "artifacts/bin/Area/AGENTS.md",
            "docs/_site/index.html",
        ];

        try
        {
            foreach (var path in read.Concat(notRead).Select(relative => Path.Combine(root, relative)))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, "text");
            }

            RepositoryFiles.Below(root)
                .Select(path => path.Substring(root.Length + 1).Replace('\\', '/'))
                .Should().BeEquivalentTo(read);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
