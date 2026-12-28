using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using Jint.Collections;
using Jint.Native;
using Jint.Native.Disposable;

namespace Jint.Runtime.Environments;

/// <summary>
/// Represents a declarative environment record
/// https://tc39.es/ecma262/#sec-declarative-environment-records
/// </summary>
internal class DeclarativeEnvironment : Environment
{
    internal HybridDictionary<Binding>? _dictionary;
    internal readonly bool _catchEnvironment;

    // The environment an eval's code runs in (PerformEval). The eval cache shares one source's code, and every
    // function it declares, between callers whose chains differ, so a read whose chain crosses one cannot be
    // folded for good the way a read in ordinary code can (JintIdentifierExpression.TryFoldUndefinedAtRunTime).
    internal bool _evalEnvironment;
    private DisposeCapability? _disposeCapability;

    // Fixed-slot binding storage for qualifying functions
    internal Binding[]? _slots;
    internal Key[]? _slotNames;

    /// <summary>
    /// Set, and never cleared, when this environment gains a name after it was instantiated (<see cref="AddBinding"/>), and
    /// for the variable environment of a sloppy direct eval, which may add names to it and delete them again. From then on
    /// its name set is no longer the one its layout implies, so <see cref="ScopePath"/> no longer recognises it by its layout.
    /// </summary>
    internal bool _hasInjectedBindings;

    /// <summary>
    /// Set, and never cleared, when a chain memo (<see cref="SlotChainMemo"/>, or the one of a global read in
    /// <c>JintIdentifierExpression</c>) passes this environment, and so remembers that it does not own the name of a read
    /// site. A memo can outlive the use of a pooled environment, so the next use keeps the mark.
    /// </summary>
    internal bool _isOnChainMemo;

    /// <summary>
    /// Tells an environment between a read site and the binding it found that a chain memo now relies on the names it does
    /// not have. The constructors of the memos call it, so no memo can exist without it.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void NoteOnChainMemo(Environment? passed)
    {
        if (passed is not null)
        {
            // A memo passes no object environment, and the global environment is only ever its end.
            Debug.Assert(passed is DeclarativeEnvironment);
            Unsafe.As<DeclarativeEnvironment>(passed)._isOnChainMemo = true;
        }
    }

    /// <summary>
    /// Gives this environment a name that it does not have. Every name that enters after the instantiation comes through
    /// here, whatever brings it: a sloppy direct eval, also one that the debugger evaluates in a paused scope, or an
    /// assignment that puts back a variable which <c>delete</c> removed while the right-hand side ran. So this is the one
    /// place that keeps what a read site remembers true: a name that enters an environment which a chain memo passes ends
    /// every memo, and the environment's mark ends every <see cref="ScopePath"/> over it.
    /// </summary>
    /// <remarks>
    /// The names of the instantiation itself come through here too when the environment is a new one, which no memo has
    /// passed. FunctionDeclarationInstantiation writes to the dictionary directly, because the environment it fills can be
    /// a pooled one, and it binds the same names each time.
    /// </remarks>
    private void AddBinding(Key name, in Binding binding)
    {
        // A name beside the slots, or beside what FunctionDeclarationInstantiation has bound, is never part of the layout.
        if (_isOnChainMemo || _hasInjectedBindings || _slotNames is not null || this is FunctionEnvironment)
        {
            NoteLateBinding(name);
        }

        _dictionary ??= new HybridDictionary<Binding>();
        _dictionary[name] = binding;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void NoteLateBinding(Key name)
    {
        _hasInjectedBindings = true;
        if (_isOnChainMemo)
        {
            unchecked { _engine._envBindingInjectionEpoch++; }
        }

        if (name == KnownKeys.Undefined)
        {
            // a read of `undefined` folded at run time beneath this environment would no longer see the global one
            _engine.InvalidateRuntimeUndefinedFolds();
        }
    }

    public DeclarativeEnvironment(Engine engine, bool catchEnvironment = false) : base(engine)
    {
        _catchEnvironment = catchEnvironment;
    }

    private int SlotIndexOf(Key name)
    {
        var slotNames = _slotNames!;
        for (var i = 0; i < slotNames.Length; i++)
        {
            if (slotNames[i] == name) return i;
        }
        return -1;
    }

    /// <summary>
    /// Reads a slot whose value is not plain (<see cref="Binding.IsPlainValue"/>): materializes an unboxed number,
    /// or marks an owned string shared because the caller is about to hand it somewhere, and in both cases writes
    /// the plain form back so later reads take the fast path. Returns null for an uninitialized (TDZ) binding.
    /// Cold by design: it runs at most once per unboxed write or owned store.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static JsValue? ReadSlotSlow(ref Binding binding)
    {
        // The unboxed number first: it is the case numeric code reaches here with, and an unboxed number may carry a
        // stale OwnsString (see Binding.WithUnboxedNumber), which must not be acted on.
        if (binding.IsUnboxedNumber)
        {
            var number = JsNumber.Create(binding.UnboxedNumber);
            binding = binding.ChangeValue(number);
            return number;
        }

        var value = binding.PeekValue;
        if (binding.OwnsString)
        {
            // a type test rather than a cast on the strength of the flag (see BindingFlags.OwnsString)
            if (value is JsString.ConcatenatedString owned)
            {
                owned.MarkShared();
            }

            binding = binding.ChangeValue(value!);
        }

        return value;
    }

    /// <summary>
    /// Materializes an unboxed number binding with write-back caching so subsequent reads
    /// return the same instance, or returns null when the binding is uninitialized (TDZ).
    /// Cold by design: it runs at most once per unboxed write. Marks nothing: its callers
    /// either hand the value through <c>JintIdentifierExpression.HandOn</c> or never let a
    /// string escape.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static JsValue? MaterializeUnboxedOrNull(ref Binding binding)
    {
        if (!binding.IsUnboxedNumber)
        {
            return null;
        }

        var value = JsNumber.Create(binding.UnboxedNumber);
        binding = binding.ChangeValue(value);
        return value;
    }

    /// <summary>
    /// A slot's value as any reader may see it, or null for an uninitialized (TDZ) binding: the one flags test,
    /// then <see cref="ReadSlotSlow"/> for an unboxed number or an owned string.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static JsValue? ReadSlot(ref Binding binding)
    {
        return binding.IsPlainValue ? binding.PeekValue : ReadSlotSlow(ref binding);
    }

    /// <summary>
    /// Reads a slot-stored binding as a raw number for the numeric read-modify-write fast
    /// paths. Succeeds only for initialized, mutable bindings currently holding a number
    /// (unboxed or as a JsNumber), so that <see cref="SetNumberSlot"/> may store unchecked.
    /// </summary>
    internal bool TryGetNumberSlot(int slotIndex, out double value)
    {
        // bounds-checked like the identifier slot-cache read path: a cached index is
        // deterministic per AST node, but a stale/torn cache must fall back, not throw
        var slots = _slots;
        if (slots is null || (uint) slotIndex >= (uint) slots.Length)
        {
            value = 0;
            return false;
        }

        ref var binding = ref slots[slotIndex];
        if (binding.Mutable)
        {
            if (binding.IsUnboxedNumber)
            {
                value = binding.UnboxedNumber;
                return true;
            }

            // A number is never owned, and nothing but its double leaves this method.
            if (binding.PeekValue is JsNumber number)
            {
                value = number._value;
                return true;
            }
        }

        value = 0;
        return false;
    }

    /// <summary>
    /// Read-only sibling of <see cref="TryGetNumberSlot"/> for the comparison lanes: admits
    /// immutable bindings too (a `const` number is the canonical loop-body operand). Uninitialized
    /// (TDZ) bindings have neither an unboxed number nor a reference value, so they decline here
    /// and the generic path raises the ReferenceError. Never pair with <see cref="SetNumberSlot"/>.
    /// </summary>
    internal bool TryGetNumberSlotForRead(int slotIndex, out double value)
    {
        var slots = _slots;
        if (slots is null || (uint) slotIndex >= (uint) slots.Length)
        {
            value = 0;
            return false;
        }

        ref var binding = ref slots[slotIndex];
        if (binding.IsUnboxedNumber)
        {
            value = binding.UnboxedNumber;
            return true;
        }

        // A number is never owned, and nothing but its double leaves this method.
        if (binding.PeekValue is JsNumber number)
        {
            value = number._value;
            return true;
        }

        value = 0;
        return false;
    }

    /// <summary>
    /// Pure slot read returning the binding's value object for the arithmetic-lane leaves
    /// (an unboxed number materializes with the standard write-back). Returns false for
    /// out-of-range/stale indices and uninitialized (TDZ) bindings so the caller declines
    /// to the generic path before any side effect. It does not end a string's ownership,
    /// because no caller lets a string escape: TryReadLengthBound reads only its length, and
    /// TryReadLeaf accepts only an array.
    /// </summary>
    internal bool TryGetSlotValueForRead(int slotIndex, [NotNullWhen(true)] out JsValue? value)
    {
        var slots = _slots;
        if (slots is null || (uint) slotIndex >= (uint) slots.Length)
        {
            value = null;
            return false;
        }

        ref var binding = ref slots[slotIndex];
        value = binding.HasReferenceValue ? binding.PeekValue : MaterializeUnboxedOrNull(ref binding);
        return value is not null;
    }

    /// <summary>
    /// Stores a raw number into a slot previously validated by <see cref="TryGetNumberSlot"/>
    /// without materializing a JsNumber.
    /// </summary>
    internal void SetNumberSlot(int slotIndex, double value)
    {
        ref var binding = ref _slots![slotIndex];
        Debug.Assert(binding.Mutable && binding.IsInitialized());
        binding = binding.WithUnboxedNumber(value);
    }

    /// <summary>
    /// Finds the fixed slot index for a name so callers can cache the location
    /// (same lifetime guarantees as the identifier slot-binding cache).
    /// </summary>
    internal int FindSlotIndex(Key name)
    {
        if (_slots is not null && _slotNames is not null)
        {
            return SlotIndexOf(name);
        }

        return -1;
    }

    /// <summary>
    /// Whether the binding still owns <paramref name="value"/>, which the <c>+=</c> lane read with
    /// <see cref="TryGetBindingForAppend"/> before running the right-hand side.
    /// </summary>
    internal bool StillOwns(Key name, JsString.ConcatenatedString value)
    {
        ref var binding = ref FindBinding(name);
        return !Unsafe.IsNullRef(ref binding) && binding.OwnsString && ReferenceEquals(binding.PeekValue, value);
    }

    /// <summary>
    /// Stores a string the <c>+=</c> lane has just produced, owned (<see cref="Binding.ChangeValueOwned"/>). Declines
    /// for an immutable or uninitialized binding, whose errors the caller's ordinary store raises.
    /// </summary>
    internal bool TryStoreOwnedString(Key name, JsString.ConcatenatedString value)
    {
        ref var binding = ref FindBinding(name);
        if (Unsafe.IsNullRef(ref binding) || !binding.Mutable || !binding.IsInitialized())
        {
            return false;
        }

        binding = binding.ChangeValueOwned(value);
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private ref Binding FindBinding(Key name)
    {
        if (_slots is not null)
        {
            var index = SlotIndexOf(name);
            if (index >= 0)
            {
                return ref _slots[index];
            }
        }

        return ref FindDictionaryBinding(name);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private ref Binding FindDictionaryBinding(Key name)
    {
        if (_dictionary is not null)
        {
            return ref _dictionary.GetValueRefOrNullRef(name);
        }

        return ref Unsafe.NullRef<Binding>();
    }

    internal sealed override bool HasBinding(BindingName name) => HasBinding(name.Key);

    internal sealed override bool HasBinding(Key name)
    {
        if (_slots is not null && SlotIndexOf(name) >= 0)
        {
            return true;
        }
        return _dictionary is not null && _dictionary.ContainsKey(name);
    }

    /// <summary>
    /// The <c>+=</c> lane's own read of one of this environment's bindings: what <see cref="TryGetBinding"/> reads,
    /// except that an owned string is returned without being marked shared (the lane hands it nowhere but into its
    /// result) and is reported in <paramref name="ownsString"/>. The value is null for an uninitialized (TDZ) binding.
    /// </summary>
    internal override bool TryGetBindingForAppend(BindingName name, bool strict, out JsValue? value, out bool ownsString, out bool canOwnStrings)
    {
        canOwnStrings = true;
        ref var binding = ref FindBinding(name.Key);
        if (Unsafe.IsNullRef(ref binding))
        {
            value = null;
            ownsString = false;
            return false;
        }

        // the unboxed number first, since it may carry a stale OwnsString (see Binding.WithUnboxedNumber)
        if (binding.IsUnboxedNumber)
        {
            ownsString = false;
            value = MaterializeUnboxedOrNull(ref binding);
            return true;
        }

        ownsString = binding.OwnsString;
        value = binding.PeekValue;
        return true;
    }

    internal override bool TryGetBinding(BindingName name, bool strict, [NotNullWhen(true)] out JsValue? value)
    {
        if (_slots is not null)
        {
            var index = SlotIndexOf(name.Key);
            if (index >= 0)
            {
                value = ReadSlot(ref _slots[index])!;
                return true;
            }
        }

        if (_dictionary?.TryGetValue(name.Key, out var dictionaryBinding) == true)
        {
            value = dictionaryBinding.Value;
            return true;
        }

        value = null;
        return false;
    }

    internal void CreateMutableBindingAndInitialize(Key name, bool canBeDeleted, JsValue value, DisposeHint hint)
    {
        if (_slots is not null)
        {
            var index = SlotIndexOf(name);
            if (index >= 0)
            {
                _slots[index] = new Binding(value, canBeDeleted, mutable: true, strict: false);
                if (hint != DisposeHint.Normal)
                {
                    HandleDisposal(value, hint);
                }
                return;
            }
        }
        AddBinding(name, new Binding(value, canBeDeleted, mutable: true, strict: false));
        if (hint != DisposeHint.Normal)
        {
            HandleDisposal(value, hint);
        }
    }

    internal void CreateImmutableBindingAndInitialize(Key name, bool strict, JsValue value, DisposeHint hint)
    {
        if (_slots is not null)
        {
            var index = SlotIndexOf(name);
            if (index >= 0)
            {
                _slots[index] = new Binding(value, canBeDeleted: false, mutable: false, strict);
                if (hint != DisposeHint.Normal)
                {
                    HandleDisposal(value, hint);
                }
                return;
            }
        }
        AddBinding(name, new Binding(value, canBeDeleted: false, mutable: false, strict));
        if (hint != DisposeHint.Normal)
        {
            HandleDisposal(value, hint);
        }
    }

    internal sealed override void CreateMutableBinding(Key name, bool canBeDeleted = false)
    {
        if (_slots is not null)
        {
            var index = SlotIndexOf(name);
            if (index >= 0)
            {
                _slots[index] = new Binding(null!, canBeDeleted, mutable: true, strict: false);
                return;
            }
        }
        AddBinding(name, new Binding(null!, canBeDeleted, mutable: true, strict: false));
    }

    internal sealed override void CreateImmutableBinding(Key name, bool strict = true)
    {
        if (_slots is not null)
        {
            var index = SlotIndexOf(name);
            if (index >= 0)
            {
                _slots[index] = new Binding(null!, canBeDeleted: false, mutable: false, strict);
                return;
            }
        }
        AddBinding(name, new Binding(null!, canBeDeleted: false, mutable: false, strict));
    }

    /// <summary>
    /// Slot-lane variant of <see cref="InitializeBinding"/> for lexical declarations whose slot
    /// index was already resolved against this environment's slot layout by the caller. Only
    /// valid for let/const targets (DisposeHint.Normal); mirrors the slot arm of
    /// <see cref="InitializeBinding"/> exactly.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void InitializeSlotBinding(int index, JsValue value)
    {
        ref var binding = ref _slots![index];
        binding = binding.ChangeValue(value);
    }

    internal sealed override void InitializeBinding(Key name, JsValue value, DisposeHint hint)
    {
        if (_slots is not null)
        {
            var index = SlotIndexOf(name);
            if (index >= 0)
            {
                ref var binding = ref _slots[index];
                _slots[index] = binding.ChangeValue(value);
                if (hint != DisposeHint.Normal)
                {
                    HandleDisposal(value, hint);
                }
                return;
            }
        }

        ref var existing = ref FindDictionaryBinding(name);
        if (Unsafe.IsNullRef(ref existing))
        {
            AddBinding(name, default(Binding).ChangeValue(value));
        }
        else
        {
            existing = existing.ChangeValue(value);
        }

        if (hint != DisposeHint.Normal)
        {
            HandleDisposal(value, hint);
        }
    }

    internal sealed override void SetMutableBinding(BindingName name, JsValue value, bool strict) => SetMutableBinding(name.Key, value, strict);

    internal sealed override void SetMutableBinding(Key name, JsValue value, bool strict)
    {
        if (_slots is not null)
        {
            var index = SlotIndexOf(name);
            if (index >= 0)
            {
                ref var slot = ref _slots[index];
                if (slot.Strict)
                {
                    strict = true;
                }
                if (!slot.IsInitialized())
                {
                    ThrowUninitializedBindingError(name);
                }
                if (slot.Mutable)
                {
                    _slots[index] = slot.ChangeValue(value);
                }
                else if (strict)
                {
                    Throw.TypeError(_engine.Realm, "Assignment to constant variable.");
                }
                return;
            }
        }

        ref var binding = ref FindDictionaryBinding(name);
        if (Unsafe.IsNullRef(ref binding))
        {
            // The name was here when the assignment began and has been deleted since: step 1 of
            // https://tc39.es/ecma262/#sec-declarative-environment-records-setmutablebinding-n-v-s
            if (strict)
            {
                Throw.ReferenceNameError(_engine.Realm, name);
            }

            AddBinding(name, new Binding(value, canBeDeleted: true, mutable: true, strict: false));
            return;
        }

        if (binding.Strict)
        {
            strict = true;
        }

        // Is it an uninitialized binding?
        if (!binding.IsInitialized())
        {
            ThrowUninitializedBindingError(name);
        }

        if (binding.Mutable)
        {
            binding = binding.ChangeValue(value);
        }
        else
        {
            if (strict)
            {
                Throw.TypeError(_engine.Realm, "Assignment to constant variable.");
            }
        }
    }

    internal override JsValue GetBindingValue(Key name, bool strict)
    {
        if (_slots is not null)
        {
            var index = SlotIndexOf(name);
            if (index >= 0)
            {
                var value = ReadSlot(ref _slots[index]);
                if (value is not null)
                {
                    return value;
                }

                ThrowUninitializedBindingError(name);
                return null!;
            }
        }

        if (_dictionary is not null && _dictionary.TryGetValue(name, out var dBinding) && dBinding.IsInitialized())
        {
            return dBinding.Value;
        }

        ThrowUninitializedBindingError(name);
        return null!;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void ThrowUninitializedBindingError(Key name)
    {
        Throw.ReferenceError(_engine.Realm, $"Cannot access '{name}' before initialization");
    }

    internal sealed override bool DeleteBinding(Key name)
    {
        if (_slots is not null)
        {
            var index = SlotIndexOf(name);
            if (index >= 0)
            {
                ref var binding = ref _slots[index];
                if (!binding.CanBeDeleted)
                {
                    return false;
                }
                _slots[index] = default;
                return true;
            }
        }

        if (_dictionary is null || !_dictionary.TryGetValue(name, out var dBinding))
        {
            return true;
        }

        if (!dBinding.CanBeDeleted)
        {
            return false;
        }

        _dictionary.Remove(name);
        return true;
    }

    internal override bool HasThisBinding() => false;

    internal override bool HasSuperBinding() => false;

    internal sealed override JsValue WithBaseObject() => Undefined;

    internal sealed override bool HasBindings() => _slots is not null || _dictionary?.Count > 0;

    /// <inheritdoc />
    internal sealed override string[] GetAllBindingNames()
    {
        var slotCount = _slotNames?.Length ?? 0;
        var dictCount = _dictionary?.Count ?? 0;
        var total = slotCount + dictCount;
        if (total == 0)
        {
            return [];
        }

        var keys = new string[total];
        var n = 0;
        if (_slotNames is not null)
        {
            for (var i = 0; i < _slotNames.Length; i++)
            {
                keys[n++] = _slotNames[i];
            }
        }
        if (_dictionary is not null)
        {
            foreach (var entry in _dictionary)
            {
                keys[n++] = entry.Key;
            }
        }

        return keys;
    }

    internal override JsValue GetThisBinding() => Undefined;

    internal sealed override Completion DisposeResources(Completion c) => _disposeCapability?.DisposeResources(c) ?? c;

    internal sealed override bool HasDisposeResources => _disposeCapability?.HasResources == true;

    /// <summary>
    /// Begin dispose via the state machine. Returns either Done with the final Completion,
    /// or Suspend with a Promise the caller must await before calling
    /// <see cref="ContinueDisposeResources"/>. If no resources are registered, returns
    /// Done immediately.
    /// </summary>
    internal sealed override DisposeStepResult BeginDisposeResources(Completion c)
        => _disposeCapability?.BeginDispose(c) ?? DisposeStepResult.Done(c);

    /// <summary>
    /// Continue dispose after a suspended Await settles. Returns either Done or the next Suspend.
    /// </summary>
    internal sealed override DisposeStepResult ContinueDisposeResources(JsValue awaitResult, bool awaitThrew)
        => _disposeCapability!.ContinueDispose(awaitResult, awaitThrew);

    public void Clear()
    {
        _dictionary = null;
    }

    /// <summary>
    /// Reset for env-pool reuse: drop any using/await-using disposable resources tracked from the previous call.
    /// </summary>
    internal void ClearDisposeCapability()
    {
        _disposeCapability = null;
    }

    internal void TransferTo(List<Key> names, DeclarativeEnvironment env)
    {
        var source = _dictionary!;
        var target = env._dictionary ??= new HybridDictionary<Binding>(names.Count, checkExistingKeys: true);
        for (var j = 0; j < names.Count; j++)
        {
            var bn = names[j];
            source.TryGetValue(bn, out var lastValue);
            target[bn] = new Binding(lastValue.Value, canBeDeleted: false, mutable: true, strict: false);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void HandleDisposal(JsValue value, DisposeHint hint)
    {
        _disposeCapability ??= new DisposeCapability(_engine);
        _disposeCapability.AddDisposableResource(value, hint);
    }
}

internal static class DictionaryExtensions
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void CreateMutableBinding<T>(this T dictionary, Key name, bool canBeDeleted = false) where T : IEngineDictionary<Key, Binding>
    {
        dictionary[name] = new Binding(null!, canBeDeleted, mutable: true, strict: false);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void CreateImmutableBinding<T>(this T dictionary, Key name, bool strict = true) where T : IEngineDictionary<Key, Binding>
    {
        dictionary[name] = new Binding(null!, canBeDeleted: false, mutable: false, strict);
    }
}
