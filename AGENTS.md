# Jint

Jint is a JavaScript interpreter for .NET: `Acornima parser → AST → interpreter → runtime → interop`, with no bytecode and
no DLR ([the stages](Jint/Runtime/Interpreter/AGENTS.md#the-execution-pipeline)).

Work from `main` of `sebastienros/jint` and target pull requests at it. A fork may report another default branch, such as
`dev`: ignore that.

## Where the rules are

Before you edit a file, read the `AGENTS.md` in its folder and in each folder above it, unless your tool has loaded them.
These files also govern code elsewhere:

| Before you change | Read |
| --- | --- |
| anything that bounds execution, `Jint/Constraint.cs` | [Constraints](Jint/Constraints/AGENTS.md) |
| `Jint/Engine.Modules.cs` | [Modules](Jint/Runtime/Modules/AGENTS.md) |
| `Jint/Runtime/Coverage/`, anything stored on the AST or a `Prepared<T>` | [Interpreter](Jint/Runtime/Interpreter/AGENTS.md) |
| an operator, or when a statement is counted | [Compilation](Jint/Runtime/Compilation/AGENTS.md), which calls the same methods |
| `JsObject*.cs`, a type or hook that a host subclasses | [Object](Jint/Native/Object/AGENTS.md) |
| `[JsAccessible]`, a CLR exception that reaches script | [Interop](Jint/Runtime/Interop/AGENTS.md) |
| a call to an API that `net472` or `netstandard` lacks | [Extensions](Jint/Extensions/AGENTS.md) |
| `Options.WebApi.cs`, `Engine.WebApi.cs` | [WebApi](Jint/WebApi/AGENTS.md), and [Fetch](Jint/WebApi/Fetch/AGENTS.md) for its settings |
| `Jint.SourceGenerators.Interop/`, `Jint.Tests.SourceGenerators/` | [SourceGenerators](Jint.SourceGenerators/AGENTS.md) |
| reflection, a trimming or AOT annotation | [AotExample](Jint.AotExample/AGENTS.md) |
| a public API, or behaviour an embedder can see | [PublicInterface](Jint.Tests.PublicInterface/AGENTS.md), which holds the list of contracts |
| a test, in any test project | [Tests](Jint.Tests/AGENTS.md), which says where a test belongs |
| the test262 pin, a conformance failure | [Test262](Jint.Tests.Test262/AGENTS.md) |
| a benchmark, or a number you quote | [Benchmark](Jint.Benchmark/AGENTS.md) |
| `Jint.Tests.DevTools/`, `tools/devtools-protocol/` | [DevTools](Jint.DevTools/AGENTS.md), and [Session](Jint.DevTools/Session/AGENTS.md) for `Transport/` and the target files beside `DevToolsTarget.cs` |
| `Jint.Tests.HtmlParser/`, `tools/html-parser-package-consumer/`, `tools/sync_html5lib_corpus.py` | [HtmlParser](Jint.HtmlParser/AGENTS.md) |
| `Jint.Tests.Browser/` | [Browser](Jint.Browser/AGENTS.md) and the file of the area you test; for `Tool/` [Tool](Jint.Browser.Tool/AGENTS.md), for `Mcp/` [Mcp](Jint.Browser.Mcp/AGENTS.md) |
| `tools/dom-bindings/` | [Dom](Jint.Browser/Dom/AGENTS.md) |
| `Jint.Browser/Page*.cs`, `Layout/`, `Workers/` | [Runtime](Jint.Browser/Runtime/AGENTS.md) |
| `Jint.Browser/Extraction/` | [Accessibility](Jint.Browser/Accessibility/AGENTS.md) |
| the web-platform-tests files or their pin, also for the browser | [Wpt](Jint.Tests/Wpt/AGENTS.md) |
| an instruction file | [which agent loads what](docs/agent-instruction-files.md) |

## Build and test

```powershell
dotnet build -c Release                                          # or one project: Jint/Jint.csproj
dotnet test --project Jint.Tests/Jint.Tests.csproj -c Release    # one test project
dotnet test --project Jint.Tests/Jint.Tests.csproj -c Release --filter "FullyQualifiedName~EngineTests.CanAccessCLR" --timeout 30s
dotnet run --project Jint.Repl -c Release -- -f script.js -t 10  # a quick try; -t stops a script that never ends
```

- Build and test in Release, and never with `--no-build`: it tests old code.
- `--timeout` bounds the whole run, not one test. A full run that it cuts off still prints "Passed!", so use it only with a
  filter.
- The runner is Microsoft Testing Platform: its options follow directly, without `--`.
- Every warning is an error. Package versions are in `Directory.Packages.props`, global usings in `Directory.Build.props`.

### What to run for a change

While you work, run the fixtures of what you change. When the change is finished, run what its rows name, once. The pull
request runs every test project on Linux, Windows and macOS, so leave the rest to CI, and do not repeat a run that passed.

| The change touches | Run before the pull request |
| --- | --- |
| anything under `Jint/` | `Jint.Tests` and `Jint.Tests.PublicInterface` |
| what the language defines: a built-in, a coercion, a statement or expression handler, the parser package | `Jint.Tests.Test262` as well |
| `ObjectInstance`, or a hook a host overrides | the fixtures you changed a second time with `JINT_HOST_CONTRACT_VERIFICATION=1`; the pull request runs the rest |
| `Jint.Browser` with its tool and MCP server, `Jint.DevTools`, `Jint.HtmlParser`, a source generator | its own test project, and `Jint.Tests.Browser` for a parser or protocol change the browser uses |
| a reflection lane, or a trimming or AOT annotation | the native leg in [AotExample](Jint.AotExample/AGENTS.md), which no pull request runs |
| code behind a target-framework condition | a build of the whole solution |
| a path most scripts run, or a claim to be faster | the paired comparison in [Benchmark](Jint.Benchmark/AGENTS.md); nothing else needs a benchmark |
| only instructions or documentation | `AgentInstructionFileTests`, `UpgradeGuideTests` for the upgrade guide, and the build in [`docs/README.md`](docs/README.md#check) for a page of the site |

Go further, and repeat runs, where one green run proves little: a race, state shared between engines or threads, a limit on
execution, suspension and resume, a failure that comes and goes.

## Jint is embedded

Hosts run Jint in their own process, show it their own objects and limit what a script may use. For them a change of
observable behaviour is breaking, even when no signature changes. Four rules that look like internal details:

- **A constraint bounds one entry into the engine, not a series of entries.** `Execute`, `Evaluate`, `Invoke` and `Call`
  each start with fresh limits, so a host that calls a function in a loop gets a new time, statement and memory budget per
  call. What a host does instead: [Constraints](Jint/Constraints/AGENTS.md#bounding-a-host-driven-sequence).
- **`DefineOwnPropertyUnchecked` and `DefineOwnDataPropertyUnchecked` always create an own property.** They call no
  inherited setter, run no validation, and cost an ordinary object its shape cache.
  [When to use them](Jint/Native/Object/AGENTS.md#the-unchecked-defines-when-to-reach-for-them).
- **`GetOwnPropertyKeys` is the only enumeration hook.** `GetOwnProperties` is derived from it and `GetOwnProperty`, and is
  not virtual, so a host declares its keys once.
- **A `JsValue` belongs to the engine that created it.** Nothing checks this. Do not pass one to another engine.

A new rule goes into the file of the area it governs, not here.

## Conventions

- Do what was asked. Fix a fault you see on the way when it is in the lines you change or your change depends on it. List
  other faults and other work at the end of your report or pull request.
- A review comment, from a person or an agent, is a claim to check against the code, the specification or a test. Fix what
  holds, and answer what does not with the reason.
- A path that most scripts run: read the [performance checklist](Jint/AGENTS.md#performance-checklist) first.
- Name the section of the specification that a change implements.
- Give a new member the narrowest visibility that compiles.
- Keep every `AGENTS.md` under **12 KiB**. `AgentInstructionFileTests` checks it.
