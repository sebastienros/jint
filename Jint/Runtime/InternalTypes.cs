namespace Jint.Runtime;

[Flags]
internal enum InternalTypes
{
    // should not be used, used for empty match
    Empty = 0,

    Undefined = 1,
    Null = 2,

    // primitive  types range start
    Boolean = 4,
    String = 8,
    Number = 16,
    Integer = 32,
    Symbol = 64,
    BigInt = 128,

    // primitive  types range end
    Object = 256,

    PrivateName = 512,

    // internal usage
    ObjectEnvironmentRecord = 1024,

    // An identifier read must act on this value before handing it on: a pooled arguments object leaving its frame
    // (JsArguments carries the bit for life), or a string a binding owns and may still extend in place
    // (JsString.ConcatenatedString carries it only while owned). One bit, so the identifier lane's existing check
    // answers both with a single test of the _type it already loads.
    ReadHook = 2048,
    Module = 4096,

    // the object doesn't override important GetOwnProperty etc which change behavior. Set only through the
    // internal constructor, by JsObject, JsDate, GlobalObject, NumberPrototype, SharedShapeObject (what a
    // host's JsObjectShape instantiates) and Prototype (the base of every built-in prototype) — none of
    // which overrides a property internal method. It is orthogonal to BuiltinShapeMode rather than
    // exclusive with it: the three lanes that read it as a *storage* claim spell the test
    // `(_type & (PlainObject | BuiltinShapeMode)) == PlainObject` precisely so that a shaped object is
    // excluded while its shape is installed and served again once a deopt has made it a dictionary.
    //
    // ObjectInstance's [[Set]] and [[HasProperty]] chain walks read it as exactly that claim: a LINK
    // carrying it is resolved by the walk itself, anything else is handed the rest of the algorithm. So a
    // type that takes this flag must not override Get, Set or HasProperty — declaring it while overriding
    // one would make another object's walk skip that override. The direction is safe: a type that does not
    // take the flag is merely handed over to, which is what always happened. Pinned by
    // Jint.Tests/Runtime/PrototypeChainWalkTests over every object a built engine can reach.
    PlainObject = 8192,
    // our native array
    Array = 16384,
    // IsHTMLDDA internal slot
    IsHTMLDDA = 32768,
    // the object is a JsObject currently in hidden-class shape mode (string-keyed own properties live in a
    // Shape + slot array, not _properties). Set when a shape store is installed, cleared on deopt to
    // dictionary mode. Lets the hot property paths discriminate shape vs dictionary storage with a single
    // flag test on the already-loaded _type instead of a `this is JsObject` type-check plus a field read.
    ShapeMode = 65536,
    // a shape-mode JsObject that is still being built up incrementally (a hot constructor's `this`), so a
    // brand-new property grows the shape via a transition. Plain shaped objects (object literals) lack this
    // flag and deopt to a dictionary when they gain a key, since they aren't a reused allocation site.
    ShapeBuilding = 131072,
    // the object's [[Get]] / [[GetOwnProperty]] may deviate from ordinary semantics (Proxy, TypedArray
    // integer-index access, IteratorResult). Set explicitly by those built-ins, and otherwise derived for
    // a host subclass that overrides Get — conservatively, since the engine cannot tell whether such an
    // override actually deviates; a subclass that knows it does not declares OrdinaryGet through
    // ObjectInstance.SetPropertyAccessSemantics. The prototype-member inline cache skips such a receiver
    // outright, and hands the rest of a prototype walk to the first LINK carrying this flag, so it never
    // bypasses their custom property resolution.
    ExoticGet = 262144,
    // a built-in whose string-keyed own properties live in a shared BuiltinShape + a per-realm descriptor
    // array reached via IBuiltinShaped, not _properties. Set when the shape is installed, cleared on deopt
    // to dictionary mode. Mutually exclusive with ShapeMode; lets ObjectInstance's property virtuals
    // discriminate built-in-shape vs dictionary storage with a single flag test on the already-loaded _type.
    BuiltinShapeMode = 524288,
    // the value implements ICallable. Set by every ICallable root (Function, IsHTMLDDA, the callable
    // JsProxy, NamespaceReference) so a call site can decide callability with a flag test on the
    // already-loaded _type plus an Unsafe.As, instead of an `is ICallable` interface-map scan —
    // measured at 1.2% of dromaeo-object-string-modern, all of it from JintCallExpression, which
    // tests it twice per call. Implementing ICallable is also exactly IsCallable: a proxy over a
    // non-callable target is a plain JsProxy, which implements neither ICallable nor the flag (#4780).
    Callable = 1048576,
    // the value is a Function. Implies Callable, and narrows it: the other ICallable roots (IsHTMLDDA,
    // JsProxy, NamespaceReference) do not carry it, while BindFunction does — it derives from Function
    // rather than implementing ICallable itself, and so gets a frame like any other function. Function is
    // an abstract class with many subclasses, so `is Function` costs a CastHelpers.IsInstanceOfClass
    // hierarchy walk; the flag replaces it on the call-dispatch path, where it decides whether the callee
    // gets a call-stack frame, and in ObjectInstance.UnwrapFromGetter, where it decides whether an
    // accessor's getter can be Unsafe.As'd to Function and called through Engine.Call's Function overload.
    // Because that second use reinterprets memory rather than picking a branch, the equivalence with
    // `is Function` is not merely an optimisation detail: CallableFlagTests pins it, in Release, for every
    // shape that can hold the flag — a Debug.Assert would not, since CI never builds Debug.
    Function = 2097152,
    // the object promises ORDINARY [[Get]] semantics even though it is not a PlainObject: Get(p, receiver)
    // returns exactly UnwrapJsValue(GetOwnProperty(p), receiver) for an existing own property and otherwise
    // walks the prototype chain. Derived in the public ObjectInstance(Engine) constructor from whether the
    // runtime type overrides Get(JsValue, JsValue) — a subclass that does not gets this flag, one that does
    // gets ExoticGet instead; the probe is cached per Type. ObjectInstance.SetPropertyAccessSemantics stays
    // as the escape hatch for the two shapes that rule cannot see. Unlike PlainObject (a *storage* claim, which
    // lets the engine read _properties / the shape directly and so cannot be honoured by an object that
    // projects properties lazily from native state) this is purely a *semantics* claim, so the interpreter
    // may resolve a read from a single GetOwnProperty probe. Mutually exclusive with ExoticGet.
    OrdinaryGet = 4194304,
    // the runtime type overrides ObjectInstance.TryGetOwnPropertyValue, so it can resolve an own read straight
    // from its own storage and asking it is worth a virtual call. Derived in the public ObjectInstance(Engine)
    // constructor alongside OrdinaryGet / ExoticGet and cached per Type with them. Purely a *routing* flag: the
    // base implementation answers exactly what GetOwnProperty does, so an object without the flag would get the
    // same answer — one probe and one discarded descriptor later. Orthogonal to the Ordinary/Exotic pair,
    // because what the hook answers (own property or not) does not depend on what Get does with the answer.
    OwnValueHook = 8388608,
    // a shape-mode JsObject at least one of whose slots may still hold the UnmaterializedSlots sentinel —
    // a lazy layout slot whose factory has not run yet (JsObjectLayout.Builder.AddLazy). Conservative in
    // one direction only: set means "check the slot before handing its value out", clear means "no slot
    // can hold a sentinel". Cleared when a materialization finds no sentinel left, and on deopt to
    // dictionary mode; a raw write over a sentinel (which discards the factory, by design) does not
    // bother clearing it, since the lazy read lane is correct for a fully-materialized object too.
    // Implies ShapeMode. Exists so the hot shape read lanes can keep their single AND+CMP gate — they
    // test the pair against ShapeMode, so an object with no lazy slots runs byte-identical code — and a
    // sibling arm serves lazy objects through the checked JsObject.GetSlotForRead.
    HasLazySlots = 16777216,
    // a built-in-shape host on which the shared layout index is the only declarer of a string-keyed own
    // property besides _properties: a string probe that reaches the base builtin-shape lane and misses
    // shape.Index can then only be answered by _properties (the hybrid side dictionary), so with that
    // dictionary still empty the miss is authoritative and ProbeOwnProperty may report it without the
    // confirming virtual GetOwnProperty call. Subclasses whose own storage resolves string names ahead of the
    // shared layout must either intercept those names in their own ProbeOwnProperty before calling base
    // (ArrayInstance does, for length and every canonical index) or override GetInitialOwnStringPropertyKeys
    // (Function and StringInstance do), which suppresses this flag at derivation. Derived in
    // InitializeBuiltinShape, cleared on deopt, and only meaningful while BuiltinShapeMode is set.
    BuiltinShapeIndexAuthoritative = 33554432,
    // Internal payload in the place of a returned value: a tail call for its trampoline, a ThrownValue or a LoopJump.
    // Deliberately neither Undefined, Empty nor any other ECMAScript type: if one escapes its path, ordinary value
    // operations must fail rather than silently observing it as `undefined`.
    TailCall = 67108864,

    // the object is a JsMap. Set by the JsMap constructor, which every Map goes through — including one
    // built for a `class MyMap extends Map` through OrdinaryCreateFromConstructor — so the bit means
    // exactly "MapPrototype.AssertMapInstance would succeed". It exists for FastCallGuard.Map: spelling
    // that guard as a bit keeps the frameless lane's receiver test one mask test on the already-loaded
    // _type, for the receivers that pass it AND for the ones that do not, instead of the type-test walk
    // every failing guard of any kind would then pay.
    Map = 134217728,
    // the object is a JsSet. The sibling of Map, and a bit of its own precisely so a guard can tell the
    // two apart: Map.prototype.get on a Set receiver must still reach its TypeError, with its frame.
    Set = 268435456,
    // No int flag bits remain: FastCallGuard borrows the two above this enum's top (1 << 29 for
    // AnyValue, 1 << 30 for Date) for kinds that have no _type of their own, and Map/Set now hold
    // 1 << 27 and 1 << 28. The next flag means relocating the borrowed guard kinds;
    // FastCallGuardValuesMatchInternalTypes fails loudly if anything grows into them.

    Primitive = Boolean | String | Number | Integer | BigInt | Symbol,
    InternalFlags = ObjectEnvironmentRecord | ReadHook | PlainObject | Array | Module | IsHTMLDDA | ShapeMode | ShapeBuilding | ExoticGet | BuiltinShapeMode | Callable | Function | OrdinaryGet | OwnValueHook | HasLazySlots | BuiltinShapeIndexAuthoritative | TailCall | Map | Set
}
