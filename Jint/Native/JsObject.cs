using System.Runtime.CompilerServices;
using Jint.Native.Object;
using Jint.Runtime;

namespace Jint.Native;

/// <summary>
/// Dynamically constructed JavaScript object instance.
/// </summary>
public sealed partial class JsObject : ObjectInstance
{
    // Hidden-class shape storage lives here (not on base ObjectInstance) so only plain objects — the
    // population that benefits from shapes — carry these fields; JsDate/JsArray/TypedArray/wrappers/
    // built-ins keep their (smaller) size. In-object properties: a small shaped object keeps its shape
    // reference and its first InlineCapacity slot values in-object (no separate array), so it allocates a
    // SINGLE object; only an object whose layout exceeds InlineCapacity spills the surplus into _overflow.
    // Null _shape = dictionary mode (mutually exclusive with the base _properties for string keys).
    // Reached only via `this is JsObject` / the ShapeMode type flag.
    private Shape? _shape;
    private InlineSlots _inline;
    private JsValue[]? _overflow;

    // [[PrivateElements]] of an instance of a class declaring #private members, in insertion order and
    // packed from the start (the first null ends the list). Class instances are plain objects, so keeping
    // the list here spares them the engine's weak table, which every other receiver still uses.
    internal PrivateElement[]? _privateElements;

    // Slots [0, InlineCapacity) live in-object; the rest (rare) in _overflow[slot - InlineCapacity].
    private const int InlineCapacity = 4;

    public JsObject(Engine engine) : base(engine, type: InternalTypes.Object | InternalTypes.PlainObject)
    {
        // A dynamically constructed object has no lazy intrinsic members to populate (Initialize() is the
        // base no-op), so mark it initialized up front. This skips the per-object virtual Initialize() call
        // that EnsureInitialized() would otherwise make on first property access, and lets value-creating
        // fast paths (e.g. CreateDataProperty) run without that overhead.
        _initialized = true;
    }

    /// <summary>The hidden-class shape. Only valid when in shape mode.</summary>
    internal Shape ShapeOf
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => _shape!;
    }

    /// <summary>
    /// Non-virtual extensibility check for sealed <see cref="JsObject"/>, which never overrides
    /// <see cref="ObjectInstance.IsExtensible"/>.
    /// </summary>
    internal bool IsOrdinaryExtensible
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => _extensible;
    }

    /// <summary>
    /// Applies a pre-validated shape-add transition (from <see cref="Jint.Runtime.Interpreter.Expressions.JintMemberExpression"/>'s
    /// transition inline cache): writes <paramref name="value"/> into <paramref name="slot"/> and
    /// advances <c>_shape</c> to <paramref name="targetShape"/> without consulting <c>Shape._transitions</c>.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void ApplyCachedShapeAdd(Shape targetShape, int slot, JsValue value)
    {
        if (slot < InlineCapacity)
        {
            _inline[slot] = value;
        }
        else
        {
            WriteOverflowWithGrow(slot - InlineCapacity, value);
        }

        _shape = targetShape;
        unchecked { _propertiesVersion++; }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void WriteOverflowWithGrow(int overflowIndex, JsValue value)
    {
        if (_overflow is null)
        {
            _overflow = new JsValue[4];
        }
        else if (overflowIndex >= _overflow.Length)
        {
            System.Array.Resize(ref _overflow, _overflow.Length * 2);
        }

        WriteOverflowUnchecked(_overflow, overflowIndex, value);
    }

    /// <summary>The hidden-class shape, or <see langword="null"/> when in dictionary mode.</summary>
    internal Shape? ShapeOfOrNull
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => _shape;
    }

    // plain objects have no exotic own keys; shape/dictionary state answers exactly
    internal override bool HasNoEnumerableOwnStringKeys() => HasNoEnumerableOwnStringKeysCore();

    /// <summary>
    /// Installs <paramref name="shape"/> and prepares slot storage — allocating the overflow array only
    /// when the layout exceeds the in-object capacity — then flips on shape mode. The caller fills the
    /// slots via <see cref="SetSlot"/>, so a small object allocates no slot array at all.
    /// </summary>
    internal void InitShape(Shape shape)
    {
        _shape = shape;
        var slotCount = shape.SlotCount;
        if (slotCount > InlineCapacity)
        {
            _overflow = new JsValue[slotCount - InlineCapacity];
        }
        _type |= InternalTypes.ShapeMode;
        unchecked { _propertiesVersion++; }
    }

    // Slot accessors used by the hot shape paths. The slot is always proven in range by the caller (it
    // comes from this object's Shape). Slots below InlineCapacity are read straight from the in-object
    // fields (no array indirection); the rest from the overflow array.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal JsValue GetSlot(int slot)
    {
        if (slot < InlineCapacity)
        {
            return _inline[slot]!;
        }
        return _overflow![slot - InlineCapacity];
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void SetSlot(int slot, JsValue value)
    {
        if (slot < InlineCapacity)
        {
            _inline[slot] = value;
        }
        else
        {
            WriteOverflowUnchecked(_overflow!, slot - InlineCapacity, value);
        }
    }

    /// <summary>
    /// Stores into the overflow slot array without the CLR array-covariance check that a plain
    /// <c>_overflow[index] = value</c> pays on every write (<c>stelem.ref</c> → <c>CastHelpers.StelemRef</c>)
    /// because <see cref="JsValue"/> is not sealed. Sound because <c>_overflow</c> is always an exact
    /// <see cref="JsValue"/>[]: every assignment allocates <c>new JsValue[]</c> and growth uses
    /// <see cref="System.Array.Resize{T}"/>, neither of which yields a covariant subtype. The caller has
    /// already proven <paramref name="index"/> in range (both invariants asserted in debug builds).
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteOverflowUnchecked(JsValue[] overflow, int index, JsValue value)
    {
        System.Diagnostics.Debug.Assert(overflow.GetType() == typeof(JsValue[]), "_overflow must be an exact JsValue[]");
        System.Diagnostics.Debug.Assert((uint) index < (uint) overflow.Length, "overflow index must be in range");

        ref var slot = ref System.Runtime.InteropServices.MemoryMarshal.GetArrayDataReference(overflow);
        Unsafe.Add(ref slot, (nint) index) = value;
    }

    /// <summary>Drops shape mode back to dictionary mode's starting state (clears the shape and slot
    /// storage and the <see cref="InternalTypes.ShapeMode"/> flag). Callers must populate <c>_properties</c>.
    /// <see cref="InternalTypes.HasLazySlots"/> goes with it: nothing can hold a sentinel once the slots are
    /// gone, and any still-unmaterialized slot is carried into the dictionary by the caller as a lazy
    /// descriptor instead.</summary>
    internal void ClearShape()
    {
        _shape = null;
        _overflow = null;
        _inline = default; // release in-object slot references so they don't outlive shape mode
        _type &= ~(InternalTypes.ShapeMode | InternalTypes.ShapeBuilding | InternalTypes.HasLazySlots);
    }

    /// <summary>
    /// True when nothing observable has been stored on this object yet: no string or symbol property,
    /// not in shape mode, and extensible. Such an object can switch representation — e.g. start
    /// incremental shape building via <see cref="StartShapeBuilding"/> — with no behavioral difference.
    /// Ordered to fail fastest for the common non-virgin case: a used target virtually always has
    /// <c>_properties</c> (or is shaped, caught by the flags test right after), so a plain field load
    /// decides before the <see cref="ObjectInstance.Extensible"/> getter is ever invoked.
    /// </summary>
    internal bool IsVirginPlainObject => _properties is null
        && !HasSymbolProperties
        && (_type & InternalTypes.ShapeMode) == InternalTypes.Empty
        && Extensible;

    /// <summary>
    /// Starts incremental shape mode for a still-empty object (a constructor's <c>this</c>, or a
    /// copy-idiom target such as object spread/rest or Object.fromEntries): installs the prototype's
    /// empty root shape with no slot storage, so subsequent adds (<c>this.x=</c> / CreateDataProperty)
    /// transition the shape (interned, shared across objects built the same way) and fill an in-object
    /// slot — an object that stays within InlineCapacity properties allocates no slot array.
    /// </summary>
    internal void StartShapeBuilding(Shape emptyRoot)
    {
        _shape = emptyRoot;
        _type |= InternalTypes.ShapeMode | InternalTypes.ShapeBuilding;
        unchecked { _propertiesVersion++; }
    }

    /// <summary>
    /// <see cref="StartShapeBuilding"/> for an object that script fills with writes such as <c>o.a = 1</c>. Only such
    /// writes create new shapes for it. A name that may be computed takes a transition that exists, and otherwise the
    /// object becomes a dictionary: word counts and other maps often start with a fixed name, and their keys would fill
    /// the tree of <c>Object.prototype</c>, which every plain object shares for as long as the engine lives.
    /// </summary>
    internal void StartShapeBuildingWithFixedNames(Shape emptyRoot)
    {
        StartShapeBuilding(emptyRoot);
        _newShapesForFixedNamesOnly = true;
    }

    /// <summary>
    /// Adds a brand-new configurable+enumerable+writable data property to a shape-mode object by
    /// transitioning to the interned child shape and storing the value in the next slot (in-object, or
    /// growing the overflow array). Returns <c>false</c> — leaving the object untouched — when a megamorphic
    /// guard trips (too many own properties, or a new transition where the shape or its tree has too many already, see
    /// <see cref="Shape.TryAdd"/>), so the caller deopts to the dictionary representation. The key must be
    /// known-absent (callers check).
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool TryShapeAdd(in Key key, JsValue value) => TryShapeAdd(in key, value, out _);

    /// <summary>
    /// <see cref="TryShapeAdd(in Key, JsValue)"/> for a name that may come from data, see
    /// <see cref="StartShapeBuildingWithFixedNames"/>.
    /// </summary>
    internal bool TryShapeAddData(in Key key, JsValue value)
    {
        if (!_newShapesForFixedNamesOnly)
        {
            return TryShapeAdd(in key, value);
        }

        if (!_shape!.TryGetChild(in key, out var child))
        {
            return false;
        }

        ApplyCachedShapeAdd(child, _shape.SlotCount, value);
        return true;
    }

    /// <summary>
    /// Same as <see cref="TryShapeAdd(in Key, JsValue)"/>, additionally reporting whether the shape
    /// transition was newly interned rather than reused (see <see cref="Shape.Add(in Key, out bool)"/>)
    /// so callers can bound transition-tree growth.
    /// </summary>
    internal bool TryShapeAdd(in Key key, JsValue value, out bool created)
    {
        var shape = _shape!;
        var child = shape.TryAdd(in key, out created);
        if (child is null)
        {
            return false;
        }

        var slot = shape.SlotCount; // the new value occupies slot index == current SlotCount
        if (slot < InlineCapacity)
        {
            _inline[slot] = value;
        }
        else
        {
            var overflowIndex = slot - InlineCapacity;
            if (_overflow is null)
            {
                _overflow = new JsValue[4];
            }
            else if (overflowIndex >= _overflow.Length)
            {
                System.Array.Resize(ref _overflow, _overflow.Length * 2);
            }
            WriteOverflowUnchecked(_overflow, overflowIndex, value);
        }

        _shape = child;
        unchecked { _propertiesVersion++; }
        return true;
    }

    /// <summary>
    /// Fast path for the object-spread copy idiom <c>{ ...src }</c>. When this target is a still-empty
    /// shape-building object (the spread is the first element and nothing has been stored yet) and
    /// <paramref name="source"/> is a shape-mode plain object that shares this object's prototype and
    /// carries no symbol properties, the spread's result layout is <em>exactly</em> the source's: every
    /// shape slot is an enumerable + writable + configurable data property — precisely the set
    /// <see cref="ObjectInstance.CopyDataProperties"/> copies. So adopt the source's interned leaf
    /// <see cref="Shape"/> and shallow-copy its slot values (value references, per spread semantics) in one
    /// shot — O(slots) — instead of streaming O(keys) interned transitions through CreateDataProperty. The
    /// <see cref="InternalTypes.ShapeBuilding"/> flag is left on so a trailing static key
    /// (<c>{ ...src, x: 1 }</c>) still extends the adopted shape via <see cref="TryShapeAdd(in Key, JsValue)"/>.
    /// Returns <c>false</c> — leaving this object untouched — when any precondition fails, so the caller
    /// falls back to streaming.
    /// </summary>
    internal bool TryAdoptShapeFrom(JsObject source)
    {
        // Target (this) must be a fresh, empty shape-building object with no symbols yet. ShapeBuilding
        // implies a non-null _shape, so the SlotCount read is safe once that flag is confirmed set.
        if ((_type & InternalTypes.ShapeBuilding) == InternalTypes.Empty
            || _shape!.SlotCount != 0
            || HasSymbolProperties)
        {
            return false;
        }

        // Source must be a shape-mode plain object — which guarantees every own string property is an
        // enumerable CEW data property (no getters, no non-enumerables), the exact set spread copies —
        // carry no symbol properties (those live in _symbols, outside the shape; spread would copy the
        // enumerable ones, so decline and let the caller stream them), and share this object's prototype.
        // The prototype check keeps layouts in the transition tree of their own prototype
        // (Engine.GetEmptyShape). It is not a proof: a source whose prototype was changed keeps a shape of
        // another tree. Installing that one is harmless, because a shape only maps keys to slots.
        //
        // A source with lazy layout slots is also refused: the raw slot copy below would clone the
        // unmaterialized sentinel into the target, so the factory would run once per derived object (or,
        // after the source materialized, not at all) — CopyDataProperties reads each source value exactly
        // once, which is what the streaming fallback does. Conservative in the harmless direction: an object
        // whose sentinels were all overwritten by writes still carries the flag until something materializes,
        // and merely streams instead of adopting.
        if ((source._type & (InternalTypes.ShapeMode | InternalTypes.HasLazySlots)) != InternalTypes.ShapeMode
            || source.HasSymbolProperties
            || !ReferenceEquals(source._prototype, _prototype))
        {
            return false;
        }

        var sourceShape = source._shape!;
        _shape = sourceShape;

        // In-object slots: one value-type copy brings over all InlineCapacity references at once. A layout
        // smaller than InlineCapacity leaves the source's unused inline slots null, so the target's clear
        // too; each object keeps its own storage, so a later write to a target slot never aliases back into
        // the source.
        _inline = source._inline;

        var slotCount = sourceShape.SlotCount;
        if (slotCount > InlineCapacity)
        {
            var overflowLength = slotCount - InlineCapacity;
            var overflow = new JsValue[overflowLength];
            System.Array.Copy(source._overflow!, overflow, overflowLength);
            _overflow = overflow;
        }

        unchecked { _propertiesVersion++; }
        return true;
    }

    // The in-object slot block. On modern runtimes this is a single-field [InlineArray] so `_inline[i]`
    // lowers to a bounds-check-free field-offset access; on legacy TFMs it is an equivalent hand-rolled
    // fixed struct. InlineCapacity must equal the element count.
#if NET8_0_OR_GREATER
    [System.Runtime.CompilerServices.InlineArray(InlineCapacity)]
    private struct InlineSlots
    {
        private JsValue? _slot0;
    }
#else
    private struct InlineSlots
    {
        private JsValue? _slot0;
        private JsValue? _slot1;
        private JsValue? _slot2;
        private JsValue? _slot3;

        public JsValue? this[int index]
        {
            get => index switch { 0 => _slot0, 1 => _slot1, 2 => _slot2, _ => _slot3 };
            set
            {
                switch (index)
                {
                    case 0: _slot0 = value; break;
                    case 1: _slot1 = value; break;
                    case 2: _slot2 = value; break;
                    default: _slot3 = value; break;
                }
            }
        }
    }
#endif
}
