---
title: ECMAScript support
description: Which parts of JavaScript Jint 4.x has, and which it lacks.
---
Jint 4.x has the language and the built-in objects of ECMAScript 2015 to 2025, except for the [gaps](#what-is-missing) below. It is tested with [test262](https://github.com/tc39/test262), the official test suite.

| Edition | Supported |
|---|---|
| ES2015 | Classes, arrow functions, destructuring, default, rest and spread, template strings, `let` and `const`, `for…of`, generators, modules, promises, `Map`, `Set`, `WeakMap`, `WeakSet`, `Proxy`, `Reflect`, symbols, typed arrays, `ArrayBuffer`, `DataView`, tail calls in strict mode |
| ES2016 | `Array.prototype.includes`, `**` |
| ES2017 | `async` and `await`, `Object.values`, `Object.entries`, `Object.getOwnPropertyDescriptors`, `SharedArrayBuffer`, `Atomics` |
| ES2018 | `for await`, async generators, spread and rest of objects, `Promise.prototype.finally`, RegExp named groups, look-behind and Unicode properties |
| ES2019 | `flat`, `flatMap`, `Object.fromEntries`, `trimStart`, `trimEnd`, `Symbol.prototype.description`, `catch` without a variable |
| ES2020 | `BigInt`, `??`, `?.`, `import()`, `import.meta`, `export * as ns`, `globalThis`, `Promise.allSettled`, `String.prototype.matchAll` |
| ES2021 | `&&=`, <code>&#124;&#124;=</code>, `??=`, `1_000`, `Promise.any`, `AggregateError`, `replaceAll`, `WeakRef`, `FinalizationRegistry` |
| ES2022 | Class fields, private members, `#x in obj`, static blocks, top-level `await`, `at`, `Object.hasOwn`, `cause` of errors, RegExp flag `d` |
| ES2023 | `findLast`, `toSorted`, `toReversed`, `toSpliced`, `with`, `#!` in the first line, symbols as `WeakMap` keys |
| ES2024 | `Object.groupBy`, `Map.groupBy`, `Promise.withResolvers`, RegExp flag `v`, `isWellFormed`, `toWellFormed`, resizable and transferable `ArrayBuffer`, `Atomics.waitAsync` |
| ES2025 | Iterator helpers, `Set` methods, `Promise.try`, `RegExp.escape`, RegExp modifiers and duplicate named groups, JSON modules, import attributes, `Float16Array` and `Math.f16round` (only on .NET 8 and later) |

## Newer features and proposals

These are on by default. A proposal can still change, and Jint then changes with it.

| Area | Supported |
|---|---|
| Dates and languages | `Temporal`, [`Intl`](../guide/internationalization.md) |
| Syntax | `using` and `await using`, decorators |
| Arrays and iterators | `Array.fromAsync`, `Iterator.concat`, `Iterator.zip`, `Iterator.zipKeyed`, `chunks`, `windows`, `includes` and `join` of iterators, helpers of async iterators |
| Maps and promises | `getOrInsert`, `getOrInsertComputed`, `Promise.allKeyed`, `Promise.allSettledKeyed` |
| Binary data | `Uint8Array` to and from Base64 and hex, immutable `ArrayBuffer` |
| Numbers and JSON | `Math.sumPrecise`, `JSON.rawJSON`, source text in `JSON.parse` |
| Errors | `Error.isError`, `stack` as an accessor of `Error.prototype` |
| Modules | Import of `text` and `bytes`, `import defer` |
| Realms | `ShadowRealm` |

## What is missing

| Missing | Notes |
|---|---|
| `console`, `setTimeout`, `queueMicrotask`, `fetch`, `URL`, `TextEncoder`, `structuredClone`, `crypto` | Not part of ECMAScript. Add your own functions with `SetValue`. Jint 5 has [web APIs](../../guide/web-apis.md) |
| `require`, `process`, npm packages | Parts of Node.js. A simple [`require`](../guide/modules.md#use-require) can be turned on |
| `document`, `window` | There is no page |
| RegExp `\A`, `\z`, `\Z` | Proposal, in Jint 5 |
| `super()` inside `eval` | `SyntaxError` |
| `AsyncContext`, `Iterator.range`, `Math.clamp`, `Symbol.metadata`, pipeline operator, `throw` as an expression | Proposals |
| `Error.captureStackTrace`, `arguments.callee.caller` | Extensions of other engines |

## Differences that you may notice

- `toString()` of a function gives `[native code]` instead of its text. `options.RetainFunctionSourceText()` (since 4.11) keeps the text, which needs more memory.
- A tail call in strict mode replaces the function that made it, as the specification says. That function is then missing in `error.stack`.
