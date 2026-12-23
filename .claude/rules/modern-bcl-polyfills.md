---
paths:
  - "Jint/**/*.cs"
---

`Jint` multi-targets down to `net472`. Write the call site the way you would on .NET 10, and when it needs an
API an older target lacks, add that API to `Jint/Extensions/Polyfills.cs` instead of open-coding an equivalent or
putting `#if` into a spec algorithm.

[`Jint/Extensions/AGENTS.md`](../../Jint/Extensions/AGENTS.md) has the container rules and the places where the BCL's answer is not
JavaScript's. It loads only from its own directory, so read it before you add a polyfill, and before you hand
script text to a BCL parser or `char.IsWhiteSpace`.
