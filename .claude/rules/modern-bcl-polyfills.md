---
paths:
  - "Jint/**/*.cs"
---

`Jint` also targets `net472` and .NET Standard. Write a call as you would for .NET 10. When an older target lacks the API, add it
to `Jint/Extensions/Polyfills.cs`, without `#if` at the call. Before you do, or before you give script text to a .NET parser
or to `char.IsWhiteSpace`, read [Extensions](../../Jint/Extensions/AGENTS.md).
