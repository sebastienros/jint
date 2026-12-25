---
paths:
  - "/Jint.SourceGenerators/**"
  - "/Jint.SourceGenerators.Interop/**"
  - "/Jint.Tests.SourceGenerators/**"
---

[`Jint.SourceGenerators/AGENTS.md`](../../Jint.SourceGenerators/AGENTS.md) governs both generators and their tests. It loads
when you open a file under `Jint.SourceGenerators/`. `Jint.SourceGenerators.Interop/` and
`Jint.Tests.SourceGenerators/` do not load it, so read it first when the change is only there.

Read [`Jint/Runtime/Interop/AGENTS.md`](../../Jint/Runtime/Interop/AGENTS.md) as well when the change is to what `[JsAccessible]` emits or declines.
