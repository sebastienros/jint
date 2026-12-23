---
paths:
  - "Jint.Browser.Mcp/**"
  - "Jint.Tests.Browser/Mcp/**"
---

[`Jint.Browser.Mcp/AGENTS.md`](../../Jint.Browser.Mcp/AGENTS.md) governs the Model Context Protocol server and its tests. It loads
when you open a file under `Jint.Browser.Mcp/`. Files under `Jint.Tests.Browser/Mcp/` do not load it, so read it
first when the change is only there.

[`Jint.Browser.Tool/AGENTS.md`](../../Jint.Browser.Tool/AGENTS.md) holds the rule both packages keep, that neither takes an `InternalsVisibleTo`
grant from `Jint.Browser`, and the table of seams published because of it. Read it when a tool needs something
`Page` does not publish.
