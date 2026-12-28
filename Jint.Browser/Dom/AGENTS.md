# The DOM bindings

Governs `Dom/` and `tools/dom-bindings/`: the generated bindings, the hand-written wrappers, XPath and the `CSS` object.
Styles are in [Styling](../Styling/AGENTS.md).

## The contract

- `tools/dom-bindings/contract.json` is the only input. Change it, regenerate, and review the diff. The commands are in the
  [README](../../tools/dom-bindings/README.md).
- The member bodies in the contract hold the conversions, so a changed native signature does not change what script sees.
- When you replace a getter, setter or operation, keep its name, length, conversions and attributes.
- A getter and its setter can be different algorithms: a meter's getter clamps, its setter does not.

## Interfaces and conversions

- `DomTypeMap.Native.cs` selects an element's interface by namespace and local name, because one native `Element` class
  stands for all of them. SVG names are case-sensitive.
- Elements the generator cannot tell apart are manual shapes (`DomManualShapes`). Declare the right interface. Do not put
  its members on `HTMLElement`.
- `Svg/` keeps parsed values in a weak table and reads an attribute again when it is asked. Add no SVG state to the native
  elements.
- `DomConstructors` and `DomInterfaceObject` decide what script can construct. An ordinary element interface is an illegal
  constructor.
- A return of type `DOMString` turns CLR null into `""` (`DomConvert.Text`). A nullable one keeps null (`NullableText`).
- An argument is a separate decision: `el.id = null` writes `"null"`. Turn null into `""` only where WebIDL says so.
- `DomConvert.Window` answers the global of a browsing context. Make no second wrapper for a window.

## Rules that a change breaks without a visible sign

- **A collection's `length` is an accessor on the prototype.** Readers use `[[Get]]`, because a page can replace it.
  `DomRealm.CaptureLengthAccessor` keeps the original for the fast path. A new collection kind takes part in it.
- `Symbol.iterator` belongs on the interface that declares indexed access, and is `%Array.prototype.values%`.
- An ARIA element reference that script has set is kept until the attribute's value changes. Writing the same empty string
  by hand keeps it, which differs from a browser.
- Only the getter of an ARIA element list touches its cached array. A set of equal elements keeps the array's identity.
- Repeated reads of `document.all[name]` with several matches answer the same live collection.
- An absent `tabindex` reflects as 0. That does not say whether the element can take focus: ask `FocusController`.
- When a sequence conversion closes its iterator is in [the web API rules](../../Jint/WebApi/AGENTS.md).
  `BrowserWebIdlSequenceCloseTests` checks each caller.

## Failures and mutations

- `DomFailures.Guard` wraps reads, `GuardMutation` everything else. A new operation counts as a mutation until the emitter's
  list of reads names it.
- `GuardMutation` finishes the native call, then runs what it caused: resources, custom element reactions, file changes.
- A native `DomException` becomes a `DOMException`, an `ArgumentException` a `TypeError`. Script exceptions, constraints and
  cancellation pass through.
- Use `DomFailures.Refuse` for a refusal of a Browser algorithm.
- `DomSelectors` compiles a selector before it matches, so a wrong one fails on an empty tree too. Do not rewrite selector
  text.

## XPath and `CSS`

- Browser's XPath ignores namespaces, so `//div` matches HTML elements. The native navigator keeps them. A name with a
  prefix, such as `svg:circle`, matches nothing.
- A node set is fixed at evaluation. A later change does not invalidate the iterator.
- `CSS.supports` does not check the value of a known property. It reads no style sheet and no element.

## Wrappers

- **One weak table per engine maps a native object to its wrapper.** `childNodes`, `children`, `attributes` and `classList`
  live on the node instead (`DomNodeViews`), because pages read them on most nodes. Add a view there only for the same
  reason.
- A node or view keeps a wrapper only where `DomRealm.CanUseNodeHostSlots` allows it. Do not return a wrapper that another
  engine stored.
- Prototypes belong to a realm. Read `DomRealm.OwningRealm`, not the realm that is running. Adoption makes no second wrapper.
- Associate a document with its realm before its nodes leave it. The adoption hook cannot find the realm later.
- `DomNodeObject` is an event target. `DomIndexedNodeObject` (documents, forms, selects) has to stay one, so it cannot be an
  `ArrayLikeObject`.
- Serve a new collection from `DomCollectionObject`. A second wrapper class slows every place that reads collections by
  index.
- Only the static `NodeList` caches wrappers by index. In a live list the cache would answer removed nodes.
- The value, descriptor and keys of a wrapper describe the same members at any time. `JINT_HOST_CONTRACT_VERIFICATION=1`
  checks this. Read [the object rules](../../Jint/Native/Object/AGENTS.md) before you change a wrapper.
- `DomRealm.MaxNodes` counts wrappers, not parsed nodes. More of them is a `RangeError`.

## Shapes

- Every interface prototype comes from a `JsObjectShape`. Adding an undeclared property loses the shape and its caches.
  `DomPrototypeTests` checks it.
- An operation is enumerable, as WebIDL says. `WebIdlPropertyAttributeTests` checks it.
- A shape is shared by the whole process. Keep engine and realm state out of it, and use a per-realm slot.
