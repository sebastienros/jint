---
paths:
  - "Jint/WebApi/**"
  - "Jint/Options.WebApi.cs"
  - "Jint/Engine.WebApi.cs"
---

[`Jint/WebApi/AGENTS.md`](../../Jint/WebApi/AGENTS.md) governs the opt-in WHATWG surface. It loads when you open a file under
`Jint/WebApi/`. `Jint/Options.WebApi.cs` and `Jint/Engine.WebApi.cs` do not load it, so read it first when the
change is only there, and [`Jint/WebApi/Fetch/AGENTS.md`](../../Jint/WebApi/Fetch/AGENTS.md) too when the setting is one of `fetch`'s.
