#nullable enable

namespace Jint.Tests;

/// <summary>
/// The files of a checkout, for a test that reads the whole repository rather than one project of it.
/// </summary>
/// <remarks>
/// <c>&lt;Compile Include&gt;</c>-linked into <c>Jint.Tests.DevTools</c>, so that what counts as the repository is
/// one rule for every such test.
/// </remarks>
internal static class RepositoryFiles
{
    /// <summary>
    /// Directories a repository checkout carries that are not the repository: version control and build output,
    /// that of the documentation (<c>_api</c>, <c>_site</c>) included. The package consumers below <c>tools</c> restore
    /// into <c>artifacts</c>. <c>packages</c> is not here: <c>docs/_content/packages</c> holds pages.
    /// </summary>
    private static readonly string[] _notSourceDirectories =
    [
        ".git", ".vs", ".idea", "artifacts", "bin", "obj", "node_modules", "TestResults", "_api", "_site"
    ];

    /// <summary>
    /// Every file below a directory, except in <see cref="_notSourceDirectories"/> and in a checkout nested in
    /// it. The directory asked about may be a checkout itself, as the repository root is.
    /// </summary>
    internal static IEnumerable<string> Below(string directory)
    {
        foreach (var path in Directory.EnumerateFiles(directory))
        {
            yield return path;
        }

        foreach (var child in Directory.EnumerateDirectories(directory))
        {
            if (!_notSourceDirectories.Contains(Path.GetFileName(child), StringComparer.OrdinalIgnoreCase) && !IsCheckout(child))
            {
                foreach (var path in Below(child))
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
}
