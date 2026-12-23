---
paths:
  - "Jint.Browser/**"
  - "Jint.Tests.Browser/**"
  - "tools/dom-bindings/**"
---

Each file below loads when you open something in its directory, and from nowhere else. Read the ones that match the
change before you edit a file they do not load from: anything under `Jint.Tests.Browser/` or `tools/dom-bindings/`,
and the parts of `Jint.Browser/` named with their file below.

- [`Jint.Browser/AGENTS.md`](../../Jint.Browser/AGENTS.md): native parser versus Browser ownership, parsing-performance hooks, the
  LightPanda scope, observer delivery, public seams and the public API baseline.
- [`Jint.Browser/Dom/AGENTS.md`](../../Jint.Browser/Dom/AGENTS.md): the binding contract, conversions, native identity and shared shapes. The
  regeneration commands are in [`tools/dom-bindings/README.md`](../../tools/dom-bindings/README.md).
- [`Jint.Browser/Events/AGENTS.md`](../../Jint.Browser/Events/AGENTS.md): dispatch, activation, focus and input.
- [`Jint.Browser/Runtime/AGENTS.md`](../../Jint.Browser/Runtime/AGENTS.md): the page loop, budgets, navigation and the flat geometry documented in
  [`Layout/box-model.md`](../../Jint.Browser/Layout/box-model.md). It also governs `Layout/`, `Workers/` and the `Page*.cs` files.
- [`Jint.Browser/Runtime/Parsing/AGENTS.md`](../../Jint.Browser/Runtime/Parsing/AGENTS.md): cooperative native parsing on the page loop, resource pumping
  and child-frame realms.
- [`Jint.Browser/DevTools/AGENTS.md`](../../Jint.Browser/DevTools/AGENTS.md): page targets and protocol domains.
- [`Jint.Browser/Accessibility/AGENTS.md`](../../Jint.Browser/Accessibility/AGENTS.md): accessibility and extraction. It also governs `Extraction/`.
