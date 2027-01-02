# Agent instructions: trimming and Native AOT

Governs reflection, trimming and AOT annotations in `Jint/`, and the projects that test them: `Jint.AotExample`,
`Jint.AotExample.UnrootedHost` and `Jint.TrimmedExample`. What a host has to do is in
[the Native AOT page](../docs/_content/reference/native-aot.md).

### Run the native leg

No pull request runs it; a release does. Run it for a change to a reflection lane or an annotation, or start
`.github/workflows/aot.yml` for your branch. A publish on your own machine needs the C++ build tools:

```bash
dotnet publish Jint.AotExample/Jint.AotExample.csproj --configuration Release
./artifacts/publish/Jint.AotExample/release/Jint.AotExample   # expect "ALL PROBES PASSED"
```

A green build proves little. `Jint.csproj` hides nine IL codes, and only from Jint's own compilation: a host that publishes sees all of
them.

### A new reflection lane

- **It needs an annotation and a probe.** Add a `Probe` to `Jint.AotExample/Program.cs`. For a generic lane add two, one with a
  reference type and one with a value type.
- **It goes through `HostInterop`,** the only place that chooses between reflection and native interop. Add a virtual there, put the
  reflection into `ReflectionHostInterop`, and let `NativeHostInterop` refuse with a message that names the switch. Test the refusal in
  `NativeHostInteropTests`, and in `Jint.TrimmedExample` when a host can reach it. That program fails to publish when a lane goes
  around `HostInterop`.
- **A generic type or method built at run time over a value type fails natively**, because the compiler never saw it. If a value that is
  not generic can answer, fall back to it, as `ObjectWrapper.IsMissingGenericInstantiation` does. If none can, let it throw: a wider
  `catch` would report "no matching overload" for a method that exists.
- **A fallback catches what the native runtime throws:** `NotSupportedException` or `MissingMethodException`.
- **Test a fallback with writes and resizes too**, not only with reads.
- **Code that builds .NET code only to be faster than reflection is reached after `DynamicCode.CanCompile`,** asked in the method that
  leads to it. A native build drops what is behind that check, and keeps the code when a method it calls asks instead.
- **Do not root generic types for the host.** Each one makes every AOT program larger, and Jint cannot know which ones a host needs.

### Annotations

- **Prefer `[DynamicallyAccessedMembers]` on a `Type` or type parameter.** It keeps the members. `[RequiresUnreferencedCode]` only
  warns; use it on the public entry when the members cannot be named.
- **Use `[RequiresDynamicCode]` only for what a native run has shown to fail.** A warning on an API that works teaches hosts to ignore
  warnings.
- **Annotate the element, not the array:** `SetValue<T>(string, T[])` keeps the members of `T`. The attribute has no effect on a
  `Type[]`.
- **Ask for the members the method reads, and no more.** Each extra demand becomes a warning in the host's build.
- **Do not annotate a member that only carries `object.GetType()`,** such as `ObjectWrapper.ClrType`. Nothing keeps that promise, and
  the analyzer would believe it.
- **Do not add to `InteropHelper.DefaultDynamicallyAccessedMemberTypes`, and do not remove from it.** Its remarks have the
  measurements.
- **`Engine.SetValue` and `ShadowRealm.SetValue` share `GlobalValueRegistration`.** Annotate there, so that both stay equal.
- **`SetValue<T>` with a delegate warns in the host's build.** The cast to `Delegate` is the answer; a new overload would be ambiguous.

### Before you suppress a warning

Use `[UnconditionalSuppressMessage]`, with a justification that is true. A `#pragma` and `NoWarn` reach only Jint's own build. These
changes often remove the warning instead:

- Write `typeof(X)` in the reflection call, not a static field that holds it.
- Do the reflection in the annotated method, not in the lambda of `GetOrAdd`: a lambda parameter carries no annotation.
- Ask `DynamicCode.CanCompile` in the method that makes the call.
- Write `BindingFlags` as a constant when only constants reach the call.

### Probes

- **A probe has to fail when the annotation it tests is removed.** Delete one that passes either way.
- **The type that tests an annotation lives in `Jint.AotExample.UnrootedHost`.** `Jint.AotExample` keeps all of its own types, so a
  probe over one of those proves nothing. No C# code may read a member of a type in the unrooted project, because that would keep it.
- **`KnownAotGap` marks what has to keep throwing, `KnownTrimmedAway` what has to keep answering wrongly.** Both fail when the gap
  closes.
