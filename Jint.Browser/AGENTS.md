# The browser package

Governs `Jint.Browser/` and `tools/dom-bindings/`. This file has what holds in every folder. Read the folder's own file
before you change code there.

| Folder | File |
| --- | --- |
| `Page*.cs`, `Runtime/`, `Layout/`, `Workers/` | [Runtime](Runtime/AGENTS.md) |
| `Runtime/Parsing/`: loading a document, its scripts, styles, images and frames | [Runtime/Parsing](Runtime/Parsing/AGENTS.md) |
| `Dom/`, `tools/dom-bindings/`, XPath, the `CSS` object | [Dom](Dom/AGENTS.md) |
| `Styling/`, the cascade in `Dom/Views/` | [Styling](Styling/AGENTS.md) |
| `Events/` | [Events](Events/AGENTS.md) |
| `Observers/` | [Observers](Observers/AGENTS.md) |
| `CustomElements/` | [CustomElements](CustomElements/AGENTS.md) |
| `DevTools/` | [DevTools](DevTools/AGENTS.md) |
| `Accessibility/`, `Extraction/` | [Accessibility](Accessibility/AGENTS.md) |

## What belongs here

- `Jint.HtmlParser` owns the tree, CSS, selectors, XPath, XML and serialization. This package owns script: bindings,
  events, scheduling, loading, observers, and geometry without a layout. Fix an algorithm where it lives. Keep no second
  copy of the tree.
- The scope is what [LightPanda](https://github.com/lightpanda-io/browser) does for automation, not a rendering engine.
  Real layout, full computed values, rare at-rules and DTD entities may stay unsupported. State such a limit in
  [`Dom/divergences.md`](Dom/divergences.md).
- A correction cites the specification, has a test, and updates `Dom/divergences.md`.

## Rules for every folder

- **One thread, the page loop, owns a page's engine and its DOM.** No `JsValue` and no node leaves it, not in a returned
  task either. From another thread, post a request.
- **Write to the native tree inside `DomRealm.MutateLayout()` or `PageLayout.BeginMutation()`.** Generated members do it
  for you. Boxes are reused between reads, so a write outside a scope leaves later reads wrong.
- **A native callback records and does nothing else.** It fires in the middle of a change. Script runs when the operation
  is complete.
- **Add no work per parsed node**: no wrapper, no realm record, no listener for what the parser knows. A node's realm is
  recorded when it is adopted (`Document.AdoptionObserver`). Until then it is the realm of its document.
- One question has one implementation. A click, a box, a role or a form owner is answered by the same code for script,
  selectors, the protocol and `Page`.
- Convert a WebIDL sequence with `DomConvert.SequenceIterator`. It reads the iterator once and refuses a string. For a union
  with a sequence in it, read `@@iterator` once with `GetMethod` and pass that method to `GetIterator`. When to close the
  iterator is in [the web API rules](../Jint/WebApi/AGENTS.md).
- Do not edit a `.g.cs`. Change `contract.json` and regenerate with `JINT_DOM_BINDINGS=update`.

## Public surface

- `Jint.Browser.Tool` and `Jint.Browser.Mcp` get no `InternalsVisibleTo`. They show that the public API is enough. When
  they need more, publish a documented `Page` member over the existing internal one.
- The public API hands out no DOM node. `Jint.Tests.Browser/Verify/PublicApiTest.verified.txt` is the baseline to review.

## Tests

Assert the final DOM and that `Page.Errors` is empty: a framework that failed halfway can still show something. A failing
page in `Jint.Tests.Browser/Fixtures/` is recorded, not deleted. Its
[README](../Jint.Tests.Browser/Fixtures/README.md) says how.
