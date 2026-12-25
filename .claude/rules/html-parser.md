---
paths:
  - "Jint.HtmlParser/**"
  - "Jint.Tests.HtmlParser/**"
  - "tools/html-parser-package-consumer/**"
  - "tools/sync_html5lib_corpus.py"
---

[`Jint.HtmlParser/AGENTS.md`](../../Jint.HtmlParser/AGENTS.md) governs the parser, its tests and its package contracts. It loads
when you open a file under `Jint.HtmlParser/`. The tests and `tools/` do not load it, so read it first when the
change is only there, and [`Jint.Tests/AGENTS.md`](../../Jint.Tests/AGENTS.md) before you write a parser test.

[The contributor guide](../../Jint.HtmlParser/CONTRIBUTING.md) holds the regeneration, corpus and package/AOT
recipes, and [the package README](../../Jint.HtmlParser/README.md) embedding usage and defaults.
