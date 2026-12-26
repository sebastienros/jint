# Agent instructions: CLR interop

Governs `Jint/Runtime/Interop/`. The generator project and its package are in
[`Jint.SourceGenerators/AGENTS.md`](../../../Jint.SourceGenerators/AGENTS.md), trimming and Native AOT in
[`Jint.AotExample/AGENTS.md`](../../../Jint.AotExample/AGENTS.md).

### Registrations that switch off a compiled lane for the whole engine

| The host registers | Switched off | Narrowed by |
| --- | --- | --- |
| `AddObjectConverter` | compiled member reads and method calls | the types it declares; one converter without a declaration widens it to all |
| `SetTypeConverter` | compiled member writes and method calls, shared accessors of types with an indexer that is not `int` | the target types it declares |
| a reference resolver | caches for member reads, array reads and callees | `ReferenceResolverInterests` |

- **A new lane asks the same filter as the others, and its host-contract verifier asks that filter too.** The engine takes a
  declaration at its word, so only the verifier finds a wrong one.
- **Member resolution asks the converter one question**, whether a name converts to an indexer's key. A second question has to be added
  to `TypeResolver.IsConverterNeutral`, or engines with different converters read each other's cached accessors.

### Wrappers

- **Build a wrapper for another realm inside that realm** (`RealmScope`, `ShadowRealm.EnterRealm`), because prototypes come from the
  running realm. Functions that a host builds are the exception; they use `engine._originalIntrinsics`.
- **Before you read by index, ask `ObjectWrapper.HasIndexedElements`, not `IsArrayLike`.** The second only says that there is a count:
  `Queue<T>` and `HashSet<T>` have one and no index.
- **On a wrapped collection an index-shaped key is the wrapper's to answer, in every operation.** Use `ClassifyElementKey`, and ask the
  resolver's `MemberFilter` before you ask whether the element can be written. Otherwise `in` and `hasOwnProperty` disagree, or a CLR
  exception leaves `Evaluate`.
- **Dispose a CLR enumerator exactly once: on early exit, at the end, and when a step throws.** `ObjectWrapper.EnumerableIterator` is
  the model.

### Choosing an overload

- **Only a negative score rejects a candidate.** A rule that is unsure asks the installed converter. Scoring reads only the first
  elements of an array, so every caller takes the next candidate when the conversion of an argument declines.
- **Score by what the conversion accepts:** the range of the number, the elements of the array.
- **A score may convert, so a user's conversion can run twice.** It should not throw and catch: ask `InteropHelper.ChangeTypeMustFail`
  first.

### `[JsAccessible]`

- **`GeneratedMemberAccessor` and `CompilableMemberAccessor` are twins: change both.** `HostGeneratedInteropTests` runs each case
  against an annotated type and a plain one.
- **Do not generate what reflection would do differently.** Before you widen the set, show that both give the same result for the new
  shape: null, a wrong type, a setter that is not public.
- **Indexers are asked before members**, so the generated lane is consulted after `IndexerAccessor.TryFindIndexer`.
