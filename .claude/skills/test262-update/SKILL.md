---
name: test262-update
description: Bump Jint's pinned tc39/test262 SHA in Jint.Tests.Test262/Test262Harness.settings.json, triage the upstream commit range for normative changes, run the conformance suite, and fix whatever the new tests expose. Use when asked to update/upgrade test262, bump SuiteGitSha, pull in the latest conformance tests, or investigate a test262 conformance failure after a bump.
---

# Updating the pinned test262 suite

The visible change is two lines: `SuiteGitSha` in `Jint.Tests.Test262/Test262Harness.settings.json`, and its digest
`CorpusContentSha256` in `Jint.Tests.Test262/State.cs`. It is still a code change. Upstream adds tests for changes of the
specification that Jint does not have yet. Read the new commits first, then fix the engine.

The rules for exclusions, and "fix the engine, never the test", are in
[`Jint.Tests.Test262/AGENTS.md`](../../../Jint.Tests.Test262/AGENTS.md).

## 1. Find the range

The test run downloads the suite from GitHub. The clone is only for reading. `../test262` does not exist beside a worktree, so
use this path. Its remote `upstream` is `tc39/test262`.

```bash
T262="$(git rev-parse --path-format=absolute --git-common-dir)/../../test262"
git -C "$T262" fetch upstream
git -C "$T262" log --oneline <pinned-sha>..upstream/main            # or ..<target-sha> if one was given
git -C "$T262" diff <pinned-sha>..upstream/main -- features.txt
git -C "$T262" diff --name-only <pinned-sha>..upstream/main | grep -v '^test/'
```

Each shell call starts without the variable, so set `T262` again where you use it.

**Order commits by ancestry, not by author date.** test262 merges rebased branches, so an older date can be the newer commit. Use
`git merge-base --is-ancestor`. `git ls-remote https://github.com/tc39/test262.git main` shows the newest commit.

## 2. Read every commit

| Signal | Meaning |
| --- | --- |
| only `.github/**`, `tools/**`, `package.json` | no effect on the run |
| a new line in `features.txt` | a new feature. If Jint lacks it, add it to `ExcludedFeatures` with a comment |
| `src/**.case`, `src/**.template` | generated tests changed. Read the generated tests, not the template |
| new files under `test/built-ins/**` or `test/language/**` | the risk is here: go to step 3 |
| a message that names a proposal, "normative" or `ecma262#NNNN` | read the change of the algorithm: step 3 |

The `info:` block of a test usually quotes the algorithm. It is the quickest way to see the order of the steps.

Try a new behaviour in `Jint.Repl` before the full run: seconds instead of minutes.

```bash
dotnet run --project Jint.Repl -c Release -- -f scratch.js -t 10
```

The REPL has none of the test262 helpers. Assert with `if (...) throw new Error(...)`, and remove `$DONOTEVALUATE()`.

## 3. Find the change in the specification

**The published specification can be older than test262.** A change with consensus gets its tests while
`tc39.es/ecma262` still shows the old steps. The page of a merged proposal stays at its old text for good. Where text and test262
disagree, test262 at the pinned commit wins.

Read the pull request, not the page. `spec.html` is also too large for a fetch tool, which then reports "not found".

```bash
gh api -X GET search/issues -f q='repo:tc39/ecma262 <feature> <keyword>' \
  --jq '.items[] | "\(.number) \(.state) \(.title)"'
gh pr view <n> --repo tc39/ecma262 --json title,state,mergedAt,labels
gh pr diff <n> --repo tc39/ecma262
```

The labels `has consensus` and `needs implementations` mean: implement it, also when it is not merged.

- Cite the document that owns the feature now. A merged proposal moves to `https://tc39.es/ecma262/#sec-...`, with new anchors.
- Name the pull request in a comment, so that the next reader knows why code and published text differ.
- When a step moves, test the paths that it now reaches. An old fault may have been out of reach before.
- Test the failing paths too: a throw inside a step may have to reject a promise, and one outside it has to reach the caller.

## 4. Change the pin and run

`CorpusContentSha256` covers every path and every file under `harness/` and `test/`. `ComputeDigest` in
`Test262CorpusAcquisition.cs` has the exact format.

1. Compute the digest from the clone with `git -c core.autocrlf=false archive`. Without that setting Windows gives other line ends
   and another digest.
2. Do it for the old commit first. The result must be the old constant; that proves your computation.
3. Compute it for the new commit, and change both lines.
4. Run the suite, as a background job:

```bash
dotnet test -c Release --project Jint.Tests.Test262/Jint.Tests.Test262.csproj
```

**A run with 18 passed and about 103,000 skipped had no test files. It is not a success.** The one failure is
`Test262CorpusUnavailableException`. Read its inner exception first: a network failure ends the same way. When it is an
`InvalidDataException`, the digest was wrong, and the message names the one it got. Do not copy that value without your own
computation.

The build generates the tests again when the settings change. Check that it did:

```bash
grep -c "<new-test-name>" Jint.Tests.Test262/Generated/Tests262Harness.Tests.language.generated.cs
```

## 5. Fix what fails

Fix the engine. Add a test to `Jint.Tests` for what test262 does not cover, such as a crash that you found on the way. Then run the
suites that the root `AGENTS.md` names for the change.

## 6. Decide about the pull request

If everything passes with only the two lines changed, say so and ask before you open a pull request. If the engine needed fixes,
the pull request holds the pin, the fixes and their tests.
