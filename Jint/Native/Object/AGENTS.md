# Agent instructions: objects, properties and host objects

Governs `ObjectInstance`, the property access lanes, and everything a host subclasses. That includes `JsObject*.cs` one folder up.
Descriptors are in [`Jint/Runtime/Descriptors/AGENTS.md`](../../Runtime/Descriptors/AGENTS.md).

### What a host subclass gets

A host reaches only the `protected` constructor of `ObjectInstance`. Its object never carries `InternalTypes.PlainObject` or
`ShapeMode`, which let the engine read the storage directly. So the engine asks the object on every read. How it asks follows from the
type:

| The host type | Semantics | A read |
| --- | --- | --- |
| does not override `Get` | `Ordinary` | one `GetOwnProperty`, then the prototype chain |
| overrides `Get` | `Exotic` | goes to `Get`; the engine probes nothing |

- **`SetPropertyAccessSemantics` is for the two cases the rule gets wrong:** a type that overrides `Get` and is still ordinary, and one
  that does not and is still exotic.
- **Keep the one probe on a warm prototype read.** The host's own properties live outside the engine, so no version counter tells the
  cache that a property has appeared. `HostObjectProbeCountTests` pins the counts.
- **A host type should not write the property hooks by hand.** Five ready shapes derive them and keep them consistent:
  [`host-object-shapes.md`](host-object-shapes.md) says which one fits.

### Hooks that have to agree

- **A name that `GetOwnProperty` answers is also in the key list.** Override `GetOwnPropertyKeys`, or `GetInitialOwnStringPropertyKeys`
  for a type inside Jint. Otherwise `hasOwnProperty` reports the property and `Object.keys`, spread, `JSON.stringify` and the
  conversion to CLR objects miss it.
- **`TryGetOwnPropertyValue` returns `false` only when the property does not exist.** For a key that you cannot serve, call the base
  method. A wrong `false` makes the read go on to the prototype.
- **`ProbeOwnProperty` agrees with `GetOwnProperty` at the same moment.** New engine code that needs the answer calls
  `ProbeOwnPropertyChecked`, which can verify it.
- **An object that stays extensible overrides `PreventExtensions` and returns `false`.** An override that returns `true` calls the base
  method. `IsExtensible()` is internal, for the Proxy and the module namespace.

### Host-contract verification

The engine trusts these hooks on the hot path. With `HostContractVerification.Enabled` it checks them and throws at the first
disagreement. The remarks on that class say how a host switches it on.

- **A new promise that a host has to keep gets a verifier:** `if (HostContractVerification.Enabled)` at the call site, so that the JIT
  can remove it, and `HostContractVerification.Fail` to report.
- **Do not rely on `Debug.Assert` for something that has to hold.** No pipeline here builds Debug. Write a test that shows it in
  Release, as `CallableFlagTests` does.
- **A test whose numbers differ under verification asks `HostContractVerificationSwitch.Enabled`** or uses `[IgnoreUnless]`. Numbers of
  probes and descriptors are quoted from a run without verification.

### Fast lanes

- **When you add a lane, decide whether a host type can reach it.** A lane that tests an internal flag puts every embedder on the slow
  path, and nobody sees it. Prefer a flag that the engine derives from the type, as `PropertyAccessSemantics` is.
- **A type that carries `InternalTypes.PlainObject` overrides none of `Get`, `Set` and `HasProperty`**, because the walks over the
  prototype chain skip its overrides. A type inside Jint that overrides none of them should carry it. `PrototypeChainWalkTests` checks
  both.
- **Every object in a cached prototype chain has to show changes of its own properties in its version.** Ask
  `VersionWitnessesOwnProperty` for the holder and for each object between.
- **A type inside Jint that overrides `GetOwnProperty` says how the caches learn of its names.** The internal constructor sets no
  flag, and then the version counts as proof. For names that live elsewhere, use the `protected` constructor or
  `SetPropertyAccessSemantics`; for names in a field, move the version in `SetOwnProperty`. `OwnPropertyOverrideTests` has the list.
- **A shape does not say what the prototype is.** `setPrototypeOf` keeps the shape and moves no version, so a cache that compares
  shapes also compares the prototype when its answer depends on it. `PrototypeChangeShapeTests` covers what exists.
- **Walk a prototype chain in a loop.** Script decides its length. Hand over to the first object with an algorithm of its own, and
  probe the stack there.

### The unchecked defines: when to reach for them

`DefineOwnPropertyUnchecked` and `DefineOwnDataPropertyUnchecked` are for writes while an object is set up. An ordinary object loses
its shape, and with it the inline caches.

- **To change a value later, use `Set`.**
- **To build an object whose members you know, use `JsObject.Create` or `JsObject.CreateFromEntries`.** Both keep the shape.
- **An object with a shared built-in shape keeps it in three cases:** the key is a symbol, the name is already declared, or the name is
  a new string that does not start with a digit. Deleting a declared member loses the shape.

### Lazy values

Each mechanism serves one kind of object:

| The value belongs to | Use |
| --- | --- |
| a record with a fixed layout | `JsObjectLayout.Builder.AddLazy` |
| a prototype | `JsObjectShape` |
| a descriptor that the host stores or returns itself | `PropertyDescriptor.CreateLazy` |
