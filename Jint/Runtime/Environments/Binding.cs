using System.Diagnostics;
using System.Runtime.CompilerServices;
using Jint.Native;

namespace Jint.Runtime.Environments;

[Flags]
internal enum BindingFlags : byte
{
    None = 0,
    CanBeDeleted = 1,
    Mutable = 2,
    Strict = 4,

    /// <summary>
    /// The binding holds a raw number in <see cref="Binding._number"/> instead of a materialized
    /// <see cref="JsValue"/>. Only ever set for slot-stored bindings by the numeric
    /// read-modify-write fast paths; a materializing read converts back (with write-back caching).
    /// </summary>
    UnboxedNumber = 8,

    /// <summary>
    /// The binding holds a <see cref="JsString.ConcatenatedString"/> that a <c>+=</c> on it produced and nothing
    /// else holds, so the next <c>+=</c> may extend it in place rather than allocate a new value. Set only by
    /// <see cref="Binding.ChangeValueOwned"/>, cleared by every other store but <see cref="Binding.WithUnboxedNumber"/>.
    /// A read that hands the value anywhere marks the string shared first (<see cref="Binding.Value"/>), which ends the
    /// ownership: see <see cref="JsString.ConcatenatedString"/> for why that keeps every string anyone can hold
    /// immutable. It means something only while the binding holds a reference value: an unboxed number may carry it
    /// stale (see <see cref="Binding.WithUnboxedNumber"/>), so a reader tests <see cref="UnboxedNumber"/> first, every
    /// store of a reference value except <see cref="Binding.ChangeValueOwned"/>'s clears it, and nothing casts the value
    /// on the strength of the flag alone.
    /// </summary>
    OwnsString = 16,

    /// <summary>
    /// The binding is a script's top-level <c>let</c>, <c>const</c> or <c>class</c>, which a host, every later script and
    /// a snapshot read, and which therefore never owns a string. Fixed when the binding is created. The <c>+=</c> lane
    /// for slots tests it before it does anything (<see cref="Binding.MutableAndMayOwnString"/>), so no such binding
    /// reaches <see cref="Binding.ChangeValueOwned"/>.
    /// </summary>
    NeverOwnsString = 32,
}

[DebuggerDisplay("Mutable: {Mutable}, Strict: {Strict}, CanBeDeleted: {CanBeDeleted}, Value: {_value}, Unboxed: {IsUnboxedNumber} ({_number})")]
internal readonly struct Binding
{
    private readonly JsValue? _value;
    private readonly double _number;
    private readonly BindingFlags _flags;

    public Binding(
        JsValue value,
        bool canBeDeleted,
        bool mutable,
        bool strict)
    {
        _value = value;
        _number = 0;
        _flags = (canBeDeleted ? BindingFlags.CanBeDeleted : BindingFlags.None)
                 | (mutable ? BindingFlags.Mutable : BindingFlags.None)
                 | (strict ? BindingFlags.Strict : BindingFlags.None);
    }

    /// <summary>
    /// What a <c>let</c>, <c>const</c> or <c>class</c> declaration creates, and a function declaration in a block: a binding in
    /// its temporal dead zone.
    /// </summary>
    internal static Binding ForLexicalDeclaration(bool isConstant, bool isGlobal)
    {
        // a constant is a strict binding in sloppy code too: CreateImmutableBinding(dn, true)
        var flags = isConstant ? BindingFlags.Strict : BindingFlags.Mutable;
        return new Binding(value: null, number: 0, isGlobal ? flags | BindingFlags.NeverOwnsString : flags);
    }

    private Binding(JsValue? value, double number, BindingFlags flags)
    {
        _value = value;
        _number = number;
        _flags = flags;
    }

    /// <summary>
    /// The materialized value; readers must check <see cref="HasReferenceValue"/> (or use the
    /// environment's materializing accessors) so unboxed bindings are not observed as null.
    /// </summary>
    /// <remarks>
    /// This is how a value leaves a binding, so it is where an owned string stops being extensible: whatever
    /// the caller does with the value, the binding's next <c>+=</c> allocates instead of writing into it. The
    /// struct is a copy here, so the flag itself stays set until the next store; the string carries the answer.
    /// </remarks>
    public JsValue Value
    {
        get
        {
            Debug.Assert(_value is not null || !IsUnboxedNumber, "unboxed binding read through Value without materialization");
            var value = _value!;
            if ((_flags & BindingFlags.OwnsString) != BindingFlags.None)
            {
                MarkShared(value);
            }

            return value;
        }
    }

    /// <summary>
    /// The value without ending an owned string's ownership. Only for a reader that cannot let a string escape, or
    /// that ends the ownership itself: the <c>+=</c> lanes reading their own operand, the number-only slot readers,
    /// the arithmetic-lane readers that use only a length or an array, the slot readers that test
    /// <see cref="IsPlainValue"/> first and leave every other case to <c>DeclarativeEnvironment.ReadSlotSlow</c>,
    /// and the identifier read, whose <c>HandOn</c> marks an owned string through its <c>ReadHook</c> bit.
    /// Every other reader uses <see cref="Value"/>.
    /// </summary>
    public JsValue? PeekValue => _value;

    /// <summary>
    /// Whether <see cref="PeekValue"/> is the value as any reader may see it: neither an unboxed number to
    /// materialize nor an owned string to mark shared. One flags test, which the hot slot readers make in place of
    /// the null test they made before strings could be owned.
    /// </summary>
    public bool IsPlainValue => (_flags & (BindingFlags.UnboxedNumber | BindingFlags.OwnsString)) == BindingFlags.None;

    public bool CanBeDeleted => (_flags & BindingFlags.CanBeDeleted) != BindingFlags.None;
    public bool Mutable => (_flags & BindingFlags.Mutable) != BindingFlags.None;
    public bool Strict => (_flags & BindingFlags.Strict) != BindingFlags.None;

    /// <summary>
    /// <see cref="Mutable"/>, for a caller that goes on to make the binding own a string: one test of the flags for both.
    /// </summary>
    public bool MutableAndMayOwnString => (_flags & (BindingFlags.Mutable | BindingFlags.NeverOwnsString)) == BindingFlags.Mutable;

    public bool IsUnboxedNumber => (_flags & BindingFlags.UnboxedNumber) != BindingFlags.None;

    public bool OwnsString => (_flags & BindingFlags.OwnsString) != BindingFlags.None;

    /// <summary>
    /// Whether the binding still holds and owns <paramref name="value"/>, which its <c>+=</c> read before it ran the
    /// right-hand side. Whether that has read the string since is for the string to say
    /// (<see cref="JsString.ConcatenatedString.IsExtensibleFrom"/>).
    /// </summary>
    public bool Owns(JsString.ConcatenatedString value) => OwnsString && ReferenceEquals(_value, value);

    public bool HasReferenceValue => _value is not null;

    public double UnboxedNumber
    {
        get
        {
            Debug.Assert(IsUnboxedNumber);
            return _number;
        }
    }

    public Binding ChangeValue(JsValue argument)
    {
        return new Binding(argument, 0, _flags & ~(BindingFlags.UnboxedNumber | BindingFlags.OwnsString));
    }

    /// <summary>
    /// Stores a string a <c>+=</c> has just created, which nothing else holds yet, and takes ownership of it so the
    /// next <c>+=</c> can extend it in place. The caller must have created <paramref name="value"/> itself; a value
    /// that has ever been handed on refuses the claim and is stored like any other.
    /// </summary>
    public Binding ChangeValueOwned(JsString.ConcatenatedString value)
    {
        Debug.Assert((_flags & BindingFlags.NeverOwnsString) == BindingFlags.None, "a script-level binding never owns a string");
        return value.TryClaimForBinding()
            ? new Binding(value, 0, (_flags & ~BindingFlags.UnboxedNumber) | BindingFlags.OwnsString)
            : ChangeValue(value);
    }

    public Binding WithUnboxedNumber(double value)
    {
        // OwnsString is not cleared here, to keep this store as cheap as it was before strings could be owned. The
        // slot held a number when its caller checked (TryGetNumberSlot), but a `+=`'s right-hand side runs between
        // that check and this store and may leave the binding owning a string, whose flag then survives on the
        // number. That is harmless: with no reference value there is nothing to own, every slot reader tests
        // UnboxedNumber before OwnsString, materializing the number (ChangeValue) clears both, and the readers that act
        // on OwnsString test the value's type rather than cast it.
        return new Binding(null, value, _flags | BindingFlags.UnboxedNumber);
    }

    public bool IsInitialized() => _value is not null || (_flags & BindingFlags.UnboxedNumber) != BindingFlags.None;

    /// <summary>
    /// A type test rather than a cast on the strength of <see cref="BindingFlags.OwnsString"/>, which an unboxed
    /// number may carry stale (see <see cref="WithUnboxedNumber"/>). Out of line, so the test costs the readers nothing.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void MarkShared(JsValue? value)
    {
        if (value is JsString.ConcatenatedString owned)
        {
            owned.MarkShared();
        }
    }
}
