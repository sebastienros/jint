---
title: "Performance"
description: "You can check out the engine comparison results, bear in mind that every use case is different and benchmarks might not reflect your real-world usage."
---

- Because Jint neither generates any .NET bytecode nor uses the DLR it runs relatively small scripts really fast
- If you repeatedly run the same script, you should prepare it for execution using `Engine.PrepareScript` or `Engine.PrepareModule`, cache the returned `Prepared<...>` object and feed it to Jint instead of the content string
- You should prefer running engine in strict mode, it improves performance

You can check out [the engine comparison results](https://github.com/sebastienros/jint/blob/4.x/Jint.Benchmark), bear in mind that every use case is different and benchmarks might not reflect your real-world usage.
