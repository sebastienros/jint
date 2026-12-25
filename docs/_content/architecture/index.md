---
title: "Architecture"
description: "Jint parses JavaScript with Acornima and interprets the resulting abstract syntax tree directly."
---
It does not use
the DLR, generate bytecode, or require a native JavaScript runtime.

```mermaid title="From source text to your objects"
flowchart TD
  accDescr: JavaScript source goes through the Acornima parser and becomes a syntax tree, which the Jint interpreter runs. The interpreter uses values, promises and modules, your .NET objects, and web APIs if you enable them.
  JS[JavaScript source] --> P[Acornima parser] --> T[Syntax tree] --> I[Jint interpreter]
  I --> R[Values, promises, modules]
  I --> H[Your .NET objects]
  I -.->|if enabled| W[Web APIs]
```

## Architecture topics

Start with the execution model, then use the detailed design records for substantial runtime work:

- [Execution model](execution-model.md)
- [Async Context](https://github.com/sebastienros/jint/blob/main/docs/design/async-context.md)
- [Prepared script serialization](https://github.com/sebastienros/jint/blob/main/docs/design/prepared-serialization.md)
- [Chrome DevTools Protocol](https://github.com/sebastienros/jint/blob/main/docs/design/devtools-protocol.md)
- [Headless browser](https://github.com/sebastienros/jint/blob/main/docs/design/headless-browser.md)
- [Web Workers](https://github.com/sebastienros/jint/blob/main/docs/design/web-workers.md)

Each record states its own implementation status. Design-only and feasibility documents describe decisions and
tradeoffs; they are not promises that the proposed API is available.
