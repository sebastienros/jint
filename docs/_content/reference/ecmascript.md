---
title: "ECMAScript support"
description: "Which JavaScript features Jint has, and how it is tested."
---
## Editions

The engine supports language features through ECMAScript 2025, including modules, async functions, generators,
typed arrays, `BigInt`, private fields, top-level `await`, and iterator helpers.

<div data-playground>

```js
const groups = Object.groupBy([1, 2, 3], x => x % 2 ? "odd" : "even");
const squares = [1, 2, 3, 4].values().filter(x => x % 2).map(x => x * x).toArray();
const due = Temporal.PlainDate.from("2026-02-01").add({ months: 1 });

console.log(groups.odd, squares, due.toString()); // [ 1, 3 ] [ 1, 9 ] 2026-03-01
```

</div>

Selected proposals are also available before they receive an edition number. Proposal APIs can change as their
specifications evolve.

Current proposal-stage features include decorators, explicit resource management, immutable `ArrayBuffer`,
import bytes, iterator chunking and sequencing, JSON parse source text access, `Math.sumPrecise`, RegExp buffer
boundaries (`\A`, `\z`, `\Z`), `ShadowRealm`, `Temporal`, `Uint8Array` base64 conversion, and upsert operations. Jint
follows each proposal's current specification rather than treating proposal behavior as a frozen contract.

## Runtime differences

ECMAScript does not define browser or Node.js globals. Jint therefore installs neither by default:

- enable standards-based runtime APIs through [Web APIs](../guide/web-apis.md);
- enable supported Node modules through [Node compatibility](../guide/node-compatibility.md);
- use [`Jint.Browser`](../packages/jint-browser/index.md) when scripts require a document and DOM.

## Measured conformance

At the pinned test262 commit, Jint passes **103,664 of 103,750 generated cases (99.9%)**. The run covers
`annexB`, `built-ins`, `intl402`, `language`, and `staging`; 86 generated cases are skipped.

This percentage describes the configured corpus, not every file in test262. The active pin and the reasons for
each exclusion are recorded in
[`Test262Harness.settings.json`](https://github.com/sebastienros/jint/blob/main/Jint.Tests.Test262/Test262Harness.settings.json).
