---
paths:
  - "Jint.DevTools/**"
  - "Jint.Tests.DevTools/**"
  - "tools/devtools-protocol/**"
---

Each file below loads when you open something in its directory, and from nowhere else. Read the ones that match the
change before you edit a file they do not load from: anything under `Jint.Tests.DevTools/` or
`tools/devtools-protocol/`, and the parts of `Jint.DevTools/` named with their file below.

- [`Jint.DevTools/AGENTS.md`](../../Jint.DevTools/AGENTS.md): which thread may touch the engine, the protocol pin and its regeneration, the
  manifest rule.
- [`Jint.DevTools/Session/AGENTS.md`](../../Jint.DevTools/Session/AGENTS.md): the mailbox, sessions and targets, and the pause-time message loop. It also
  governs `Transport/` and the target files beside `DevToolsTarget.cs`.
- [`Jint.DevTools/Domains/AGENTS.md`](../../Jint.DevTools/Domains/AGENTS.md): what a command, an event or a handle promises a client.
