# Agent instructions: the Roslyn source generators

Governs `Jint.SourceGenerators/`, `Jint.SourceGenerators.Interop/` and `Jint.Tests.SourceGenerators/`. What a generated accessor has to
do at run time is in [`Jint/Runtime/Interop/AGENTS.md`](../Jint/Runtime/Interop/AGENTS.md).

### Two projects, and only one ships

| Project | Generator | Used by |
| --- | --- | --- |
| `Jint.SourceGenerators` | `ObjectGenerator`, for `[JsObject]` classes | only `Jint.csproj` |
| `Jint.SourceGenerators.Interop` | `JsAccessibleGenerator`, for `[JsAccessible]` types | packed into the Jint package, for consumers |

- **Do not pack `Jint.SourceGenerators`, and do not merge the two.** It adds source that names internal types of Jint to every project
  that loads it, so a consumer's project would not compile.
- **Give `JsAccessibleGenerator` no post-initialization output**, for the same reason.

### What the consumer's compiler accepts

- **The code that `JsAccessibleGenerator` emits compiles as C# 7.3**, the default of a `net472` project: no `#nullable`, no `?` on a
  reference type, no `!`. `EmittedCodeCompilesAsCSharp7_3` checks it.
- **`Jint.SourceGenerators.Interop` stays on Roslyn 4.8.0**, the compiler of the .NET 8 SDK. An older compiler than the one an analyzer
  was built for skips the analyzer (`CS9057`), and the host's call to `RegisterAll()` then fails. Raising it is a breaking change.
- **The repository-wide `Microsoft.CodeAnalysis.CSharp` is not newer than the SDK in `global.json` ships.** Check every Dependabot pull
  request that touches it; the comment in `Directory.Packages.props` says why.
- **Test a change to the package with `tools/package-consumer`, and run the result.** A package without a generator still compiles, so
  only the run shows that it is missing. Keep its own `RestorePackagesPath`, or an old package comes from the shared cache.

### The model

- **Only values enter the model of a pipeline:** no `ISymbol`, `Compilation` or `Location`, and `EquatableArray<T>` instead of
  `ImmutableArray<T>`. The generator caches by equality. With anything else it runs again at each keystroke, and nothing fails.
- **A diagnostic of `JsAccessibleGenerator` carries a real `Location` with a syntax tree.** Without one, the severity that a host sets
  in an `.editorconfig` has no effect. So that generator does not use `DiagnosticInfo`, and it reports in an output of its own, apart
  from the one that emits code.
- **Attributes in `Attributes.cs` do not exist at run time.** A decision that has to be visible there needs a real member.

### Diagnostics

- **A member that the generator declines gets a diagnostic exactly when reflection would have served it.** A private member gets none; a
  public static method gets one. A diagnostic that reports no loss teaches people to switch all of them off.
- **Do not use a retired number again.** A host may have set a severity for it. `Diagnostics.cs` lists the gaps.

### Snapshots

- **Read the changed snapshot as code before you accept it.** Nothing else reviews what the generators emit.
- **To accept, copy the `*.received.*` file over the `*.verified.*` file.** Delete a baseline that the run no longer produces.
