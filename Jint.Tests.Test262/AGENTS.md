# Agent instructions: the test262 conformance suite

Governs conformance failures, `Test262Harness.settings.json` and the version of Test262Harness. To move to a newer test262
commit, use the skill [`test262-update`](../.claude/skills/test262-update/SKILL.md).

### A test that fails

- **Fix the engine, never the test.** The suite is downloaded, and `Generated/` is not in git.
- **test262 at our commit wins over the published text of the specification**, which can be older.
- The output holds the script that failed. Remove the line numbers to run it with `Jint.Repl`.
- A clone of the suite is next to the main checkout. This path works from a worktree too:
  `"$(git rev-parse --path-format=absolute --git-common-dir)/../../test262"`. Tests are in `test/`, their helpers in `harness/`.

### Exclusions

- **`ExcludedFiles` is debt.** Each entry has a comment that says what removes it.
- **`PERMANENT EXCLUSIONS` is only for a test that asserts something the specification does not require.** The comment has the
  citation. Age is no reason to move an entry there. To remove one, argue against the decision in its comment.
- **`ExcludedFeatures` holds features that Jint does not have yet.** The change that adds one removes its entry.

### Updating Test262Harness itself

- **The library and the generator have the same version, and move together.** The library is in `Directory.Packages.props`, the
  generator `test262harness.console` in `Jint.Tests.Test262/.config/dotnet-tools.json`. Dependabot moves only the first; the build
  then fails in `CheckTest262HarnessLockstep`.
- **Compare the tests, not the files.** The sorted `[TestCase(...)]` lines of `Generated/`, and the numbers of passed, failed and
  skipped tests, must be the same before and after.
- **Do not replace `Test262CorpusAcquisition` by a direct call of `FromGitHub(sha, cacheDirectory)`.** The library stores an
  archive before anything has checked its content.
