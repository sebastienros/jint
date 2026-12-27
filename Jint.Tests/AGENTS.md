# Agent instructions: tests

Governs the tests of every project, and the tests that check this repository. The web-platform-tests have their own file,
[`Wpt/AGENTS.md`](Wpt/AGENTS.md).

### Where a test belongs

The project that needs the test is often not the one you edit.

| Project | What it holds |
| --- | --- |
| `Jint.Tests` | The engine and the web APIs. It can see internals. |
| `Jint.Tests.PublicInterface` | What an embedder can reach. It cannot see internals: [its rules](../Jint.Tests.PublicInterface/AGENTS.md). |
| `Jint.Tests.Test262` | The conformance suite of the language. Do not write tests here: [its rules](../Jint.Tests.Test262/AGENTS.md). |
| `Jint.Tests.CommonScripts` | Whole real scripts. |
| `Jint.Tests.DevTools` | `Jint.DevTools`, and whether the generated protocol is current. |
| `Jint.Tests.Browser` | `Jint.Browser` with its tool and MCP server, and the web-platform-tests that need a page. |
| `Jint.Tests.HtmlParser` | `Jint.HtmlParser` alone. |
| `Jint.Tests.SourceGenerators` | The source generators. |

`Jint.Tests.Browser` refers to `Jint.Tests` for the web-platform-tests files. Nothing in `Jint.Tests` may refer to
`Jint.Browser`.

### Writing a test

- **For a fix, run the new test once without the fix.** It must fail there; otherwise it does not show the fault.
- **Each test gets its own fixture instance, and fixtures run in parallel.** `TestFrameworkConventions.cs` says so for seven
  assemblies, so a change there changes all seven.
- **Mark a fixture `[NonParallelizable]`** when nothing else may run beside it, such as one that measures garbage collection.
- **A new file starts with `#nullable enable`.** The project leaves it off.
- **Tests also compile for `net472` on Windows.** For an API that it lacks, see
  [`Jint/Extensions/AGENTS.md`](../Jint/Extensions/AGENTS.md).
- **A script file goes into `Runtime/Scripts/` or `Parser/Scripts/`.** The project embeds what is there.

### A wall-clock number is either the assertion or a ceiling

- **A ceiling only stops a test that hangs.** Use `TestBudgets.WedgeCeiling`, two minutes, for a wait that something outside the
  engine ends. The test then asserts a result, never a duration.
- **When the test asserts that a limit works, the number is the assertion.** Write it in the test, and do not use the shared
  constant.
- **Before you raise a timeout, ask:** would the test still fail if the behaviour broke? If not, the number is the assertion.

### Use the helper that exists

| You want | Use | Not |
| --- | --- | --- |
| what a delegate threw, or `null` | `Caught.Exception`, `Caught.ExceptionAsync` | `Assert.Throws`, which fails when nothing is thrown |
| typed rows for `[TestCaseSource]` | `TestCases<T>` | a list of `object[]` |
| a test that depends on how the run was started | `[IgnoreUnless(nameof(Condition), "reason")]` | an early `return`, which reports a pass |
| a test that needs a debugger or the network | `[RunnableInDebugOnly]` | a test in a comment |
| a bigger stack, or a thread outside the pool | `DedicatedThread.Run`, `RunAsync` | `new Thread(...)` |
| `engine.Evaluate("1 + 1").Should().Be(2)` | `JsValueAssertions` | converting to a CLR value first |
| a wait in `WaitForScheduledWork` on another thread | `TopLevelPark` | `Task.Run` and a sleep |
| every file of the repository | `RepositoryFiles.Below` | `SearchOption.AllDirectories`, which also reads build output and worktrees |
| a text baseline beside the test | `Snapshot.Verify` | the Verify package, dropped for its license |
| to assert that an assembly has no access to internals | `InternalAccess.ShouldHaveNone` | a comment |

### Tests that check the repository

- **`AgentInstructionFileTests`** checks the size, the links and the routing of every `AGENTS.md`. When a file is too large:
  first remove what the code or a test says, then shorten. Move a procedure to a skill or a named file.
- **`SpecCitationTests`** compares every `tc39.es` link with `SpecAnchors.txt`. Do not add an anchor by hand:
  `JINT_SPEC_ANCHORS=update` looks new anchors up in the published documents and writes it, also after a merge conflict.
  `JINT_SPEC_ANCHORS=verify` looks every anchor up again and moves the date. A line with `!` is a known fault and carries its
  reason.
- **`UpgradeGuideTests`** checks the fields and the length of the files in `docs/_data/changes/`. Shorten a text that does not
  fit, or move details to the page of the feature.

### Running

- `--output Detailed` prints diagnostics, and `--list-tests` lists the tests.
- Run `Jint.Tests.Test262` apart from the other large suites. Together they overload the machine, and tests time out.
- **`JINT_HOST_CONTRACT_VERIFICATION=1` turns on the checks of host contracts** in a Release run. It has to be set before the
  process starts. It is not the default: tests in `Jint.Tests.PublicInterface` prove that the checks cost nothing when they are
  off.
