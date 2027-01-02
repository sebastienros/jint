using System.Collections;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using Jint.Native.Object;
using Jint.Native.Symbol;
using Jint.Pooling;
using Jint.Runtime;
using Jint.Runtime.Descriptors;

namespace Jint.Native.Array;

public class ArrayInstance : ObjectInstance, IEnumerable<JsValue>
{
    // The "length" own property. To avoid a per-array PropertyDescriptor allocation in the common case,
    // the value is stored inline in _lengthValue and a descriptor (_lengthDescriptor) is materialized and
    // cached only when a caller needs the object: [[GetOwnProperty]], [[DefineOwnProperty]] (incl. making
    // length non-writable), or reflection. Once _lengthDescriptor is non-null it is authoritative.
    // Inline state is always the default (writable, non-enumerable, non-configurable) because the only ways
    // to alter length's attributes go through DefineLength, which materializes first. Both fields null means
    // length has been removed (only reachable internally; length is normally non-configurable).
    private JsNumber? _lengthValue;
    private protected PropertyDescriptor? _lengthDescriptor;

    /// <summary>Current length value (PositiveZero if length was removed).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private JsNumber GetJsNumberLength()
        => _lengthDescriptor is not null ? (JsNumber) _lengthDescriptor._value! : (_lengthValue ?? JsNumber.PositiveZero);

    private bool HasLength => _lengthDescriptor is not null || _lengthValue is not null;

    // Matches `_length is { Writable: true }`: present AND writable. Inline length is always writable
    // (non-writable length only arises via DefineLength, which materializes the descriptor first).
    private bool LengthIsWritable => _lengthDescriptor is not null ? _lengthDescriptor.Writable : _lengthValue is not null;

    /// <summary>Materialize and cache the length descriptor for spec/reflection paths. Null only if removed.</summary>
    private PropertyDescriptor? GetLengthDescriptor()
        => _lengthDescriptor ??= _lengthValue is null ? null : new PropertyDescriptor(_lengthValue, PropertyFlag.OnlyWritable);

    /// <summary>Update the length value (mutates the materialized descriptor when present, else inline).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void SetLengthValue(JsNumber value)
    {
        if (_lengthDescriptor is not null)
        {
            _lengthDescriptor.Value = value;
        }
        else
        {
            _lengthValue = value;
        }
    }

    internal ulong GetLongLength() => (ulong) GetJsNumberLength()._value;

    private const int MaxDenseArrayLength = 10_000_000;
    internal const int MaxDenseArrayLengthInternal = MaxDenseArrayLength;

    // we have dense and sparse, we usually can start with dense and fall back to sparse when necessary
    // when we have plain JsValues, _denseValues is used - if any operation occurs which requires setting more property flags
    // we convert to _sparse and _denseValues is set to null - it will be a slow array
    internal JsValue?[]? _dense;

    private Dictionary<uint, PropertyDescriptor?>? _sparse;

    /// <summary>
    /// The sparse element storage, or <see langword="null"/> while the array is still dense. Read by
    /// <see cref="Engine.DiagnosticOperations.GetMemoryReport(int)"/>'s object census, which walks the values
    /// an array is already holding rather than asking for one key object per element.
    /// </summary>
    internal Dictionary<uint, PropertyDescriptor?>? SparseElements => _sparse;

    private ObjectChangeFlags _objectChangeFlags;

    private ArrayConstructor? _constructor;

    private protected ArrayInstance(Engine engine, InternalTypes type) : base(engine, type: type)
    {
        _dense = [];
    }

    private protected ArrayInstance(Engine engine, uint capacity = 0, uint length = 0, ArrayConstructor? constructor = null) : base(engine, type: InternalTypes.Object | InternalTypes.Array)
    {
        InitializePrototypeAndValidateCapacity(engine, System.Math.Max(capacity, length), constructor);

        if (capacity <= MaxDenseArrayLength)
        {
            _dense = capacity > 0 ? new JsValue?[capacity] : [];
        }
        else
        {
            _sparse = new Dictionary<uint, PropertyDescriptor?>(1024);
        }

        _lengthValue = JsNumber.Create(length);
    }

    private protected ArrayInstance(Engine engine, JsValue[] items, ArrayConstructor? constructor = null) : base(engine, type: InternalTypes.Object | InternalTypes.Array)
    {
        InitializePrototypeAndValidateCapacity(engine, capacity: 0, constructor);

        // _dense must be an exact JsValue[] so the dense element-write fast paths can store any JsValue
        // without paying a per-write CLR array-covariance check (see WriteDenseUnchecked). Array covariance
        // lets a caller hand us a subtype array (e.g. a JsString[]) through the JsValue[] parameter, so
        // normalize anything that is not exactly JsValue[] into a real one. This costs a single type check
        // on the common (already-exact) path and also removes a latent ArrayTypeMismatchException that a
        // subtype-backed array would throw on the first heterogeneous element write.
        if (items.GetType() == typeof(JsValue[]))
        {
            _dense = items;
        }
        else
        {
            var exact = new JsValue?[items.Length];
            System.Array.Copy(items, exact, items.Length);
            _dense = exact;
        }

        _lengthValue = JsNumber.Create(items.Length);
    }

    /// <summary>
    /// A <paramref name="constructor"/> of <c>null</c> means "whichever realm is running", which is what
    /// the public <see cref="JsArray"/> constructors have always done and must keep doing. Every in-box
    /// built-in that creates a result array names its own <c>%Array%</c> instead, so a cross-realm call
    /// produces an array inheriting from the callee's <c>Array.prototype</c> rather than the caller's.
    /// </summary>
    private void InitializePrototypeAndValidateCapacity(Engine engine, uint capacity, ArrayConstructor? constructor)
    {
        _constructor = constructor ?? engine.Realm.Intrinsics.Array;
        _prototype = _constructor.PrototypeObject;

        // Validates against the larger of the physical backing capacity and the declared length:
        // a `new Array(N)` with capacity 0 but length N must still respect MaxArraySize so callers
        // can't sidestep the constraint via a logical-only allocation followed by `.join()` etc.
        if (capacity > 0 && capacity > engine.Options.Constraints.MaxArraySize)
        {
            ThrowMaximumArraySizeReachedException(engine, capacity);
        }
    }

    internal sealed override bool IsSpecArray() => true;

    // Both methods GetIterator reaches have to be the built-ins: @@iterator, GetIterator's one property read, which has
    // to resolve to this array's realm's %Array.prototype.values% (sebastienros/jint#4418), and `next` on the fresh array
    // iterator that function creates. The read comes first and is the only one: when this answers false the caller
    // takes what it found as GetIterator's method, and `next` is asked after it because a getter can replace `next`
    // (sebastienros/jint#4426). Until a script has touched an %ArrayIteratorPrototype% of this engine, `next` is one byte
    // test (Engine._arrayIteratorNextMayBeReplaced); after that the realm's Array.prototype answers, out of line.
    internal sealed override bool HasOriginalIterator(out JsValue? iteratorMethod)
    {
        var method = Get(GlobalSymbolRegistry.Iterator);
        iteratorMethod = method;
        return ReferenceEquals(method, _constructor?.PrototypeObject._originalIteratorFunction)
               && (!_engine._arrayIteratorNextMayBeReplaced || ArrayIteratorsStepNatively());
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private bool ArrayIteratorsStepNatively() => _constructor?.PrototypeObject.ArrayIteratorsStepNatively() == true;

    /// <summary>
    /// Whether the iterator the <c>%Array.prototype.values%</c> that <see cref="HasOriginalIterator"/> found would create
    /// has no <c>return</c>. It inherits that function's realm's <c>%ArrayIteratorPrototype%</c>, which is this array's
    /// constructor's realm. The destructuring lanes read the array by index in place of that iterator, and the pattern
    /// closes it unless it ran out (https://tc39.es/ecma262/#sec-iteratorclose), so they may do so only while there is
    /// no <c>return</c> to call (sebastienros/jint#4406).
    /// </summary>
    internal bool OriginalIteratorInheritsNoReturnMethod
        => (_constructor?._realm ?? _engine.Realm).Intrinsics.ArrayIteratorPrototype.InstancesInheritNoReturnMethod();

    /// <summary>
    /// Checks whether there have been changes to object prototype chain which could render fast access patterns impossible.
    /// </summary>
    internal bool CanUseFastAccess
    {
        get
        {
            if ((_objectChangeFlags & ObjectChangeFlags.NonDefaultDataDescriptorUsage) != ObjectChangeFlags.None)
            {
                // could be a mutating property for example, length might change, not safe anymore
                return false;
            }

            if (_prototype is not ArrayPrototype arrayPrototype
                || !ReferenceEquals(_prototype, _constructor?.PrototypeObject))
            {
                // somebody has switched prototype
                return false;
            }

            if ((arrayPrototype._objectChangeFlags & ObjectChangeFlags.ArrayIndex) != ObjectChangeFlags.None)
            {
                // maybe somebody moved integer property to prototype? not safe anymore
                return false;
            }

            if (arrayPrototype.Prototype is not ObjectPrototype arrayPrototypePrototype
                || !ReferenceEquals(arrayPrototypePrototype, _constructor.PrototypeObject.Prototype))
            {
                return false;
            }

            return (arrayPrototypePrototype._objectChangeFlags & ObjectChangeFlags.ArrayIndex) == ObjectChangeFlags.None;
        }
    }

    public sealed override bool DefineOwnProperty(JsValue property, PropertyDescriptor desc)
    {
        if (CommonProperties.Length.Equals(property))
        {
            var defined = DefineLength(desc);
            TrackReadOnlyLength();
            return defined;
        }

        var isArrayIndex = IsArrayIndex(property, out var index);
        TrackChanges(property, desc, isArrayIndex);

        if (isArrayIndex)
        {
            ConvertToSparse();
            return DefineOwnProperty(index, desc);
        }

        return base.DefineOwnProperty(property, desc);
    }

    private bool DefineLength(PropertyDescriptor desc)
    {
        var value = desc.Value;
        if (value is null)
        {
            return base.DefineOwnProperty(CommonProperties.Length, desc);
        }

        var newLenDesc = new PropertyDescriptor(desc);
        // https://tc39.es/ecma262/#sec-arraysetlength steps 3 and 4 convert the value twice, which a script can see
        var newLen = TypeConverter.ToUint32(TypeConverter.ToNumber(value, _engine));
        if (newLen != TypeConverter.ToNumber(value, _engine))
        {
            Throw.RangeError(_engine.Realm);
        }

        var oldLenDesc = GetLengthDescriptor();
        var oldLen = (uint) TypeConverter.ToNumber(oldLenDesc!.Value);

        newLenDesc.Value = newLen;
        if (newLen >= oldLen)
        {
            return base.DefineOwnProperty(CommonProperties.Length, newLenDesc);
        }

        if (!oldLenDesc.Writable)
        {
            return false;
        }

        bool newWritable;
        if (!newLenDesc.WritableSet || newLenDesc.Writable)
        {
            newWritable = true;
        }
        else
        {
            newWritable = false;
            newLenDesc.Writable = true;
        }

        var succeeded = base.DefineOwnProperty(CommonProperties.Length, newLenDesc);
        if (!succeeded)
        {
            return false;
        }

        // ArraySetLength step 17 walks the range downwards from oldLen - 1 and stops at the first index
        // whose [[Delete]] fails, leaving everything below it in place and reporting that index + 1 as the
        // length (https://tc39.es/ecma262/#sec-arraysetlength). Both branches below skip the indices that
        // provably hold nothing -- deleting an absent index always succeeds, so that is unobservable -- but
        // the *order* is not an optimization detail: an ascending walk deletes elements that a
        // non-configurable one above them should have shielded.
        var count = _dense?.Length ?? _sparse!.Count;
        if (count < oldLen - newLen)
        {
            var dense = _dense;
            if (dense != null)
            {
                var highest = (uint) System.Math.Min((ulong) dense.Length, oldLen);
                for (var keyIndex = highest; keyIndex > newLen;)
                {
                    keyIndex--;
                    if (dense[keyIndex] is null)
                    {
                        continue;
                    }

                    var deleteSucceeded = Delete(keyIndex);
                    if (!deleteSucceeded)
                    {
                        newLenDesc.Value = keyIndex + 1;
                        if (!newWritable)
                        {
                            newLenDesc.Writable = false;
                        }

                        base.DefineOwnProperty(CommonProperties.Length, newLenDesc);
                        return false;
                    }
                }
            }
            else
            {
                // in the case of sparse arrays, treat each concrete element instead of
                // iterating over all indexes
                var keys = new List<uint>();
                foreach (var key in _sparse!.Keys)
                {
                    // is it the index of the array
                    if (key >= newLen && key < oldLen)
                    {
                        keys.Add(key);
                    }
                }

                keys.Sort();
                for (var i = keys.Count - 1; i >= 0; i--)
                {
                    var keyIndex = keys[i];
                    var deleteSucceeded = Delete(TypeConverter.ToString(keyIndex));
                    if (!deleteSucceeded)
                    {
                        newLenDesc.Value = JsNumber.Create(keyIndex + 1);
                        if (!newWritable)
                        {
                            newLenDesc.Writable = false;
                        }

                        base.DefineOwnProperty(CommonProperties.Length, newLenDesc);
                        return false;
                    }
                }
            }
        }
        else
        {
            while (newLen < oldLen)
            {
                // algorithm as per the spec
                oldLen--;
                var deleteSucceeded = Delete(oldLen);
                if (!deleteSucceeded)
                {
                    newLenDesc.Value = oldLen + 1;
                    if (!newWritable)
                    {
                        newLenDesc.Writable = false;
                    }

                    base.DefineOwnProperty(CommonProperties.Length, newLenDesc);
                    return false;
                }
            }
        }

        if (!newWritable)
        {
            base.DefineOwnProperty(CommonProperties.Length, new PropertyDescriptor(value: null, PropertyFlag.WritableSet));
        }

        return true;
    }

    private bool DefineOwnProperty(uint index, PropertyDescriptor desc)
    {
        var oldLenDesc = GetLengthDescriptor();
        var oldLen = (uint) TypeConverter.ToNumber(oldLenDesc!.Value);

        if (index >= oldLen && !oldLenDesc.Writable)
        {
            return false;
        }

        var succeeded = base.DefineOwnProperty(index, desc);
        if (!succeeded)
        {
            return false;
        }

        if (index >= oldLen)
        {
            oldLenDesc.Value = index + 1;
            base.DefineOwnProperty(CommonProperties.Length, oldLenDesc);
        }

        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal uint GetLength() => (uint) GetJsNumberLength()._value;

    // An array's "length" is an own data property that is always an array length, so the read observes nothing.
    internal sealed override ulong LengthOfArrayLike() => GetLength();

    protected sealed override bool TryGetProperty(JsValue property, [NotNullWhen(true)] out PropertyDescriptor? descriptor)
    {
        if (CommonProperties.Length.Equals(property))
        {
            descriptor = GetLengthDescriptor();
            return descriptor != null;
        }

        return base.TryGetProperty(property, out descriptor);
    }

    public sealed override List<JsValue> GetOwnPropertyKeys(Types types = Types.Empty | Types.String | Types.Symbol)
    {
        if ((types & Types.String) == Types.Empty)
        {
            return base.GetOwnPropertyKeys(types);
        }

        var temp = _dense;
        var properties = new List<JsValue>((temp?.Length ?? _sparse!.Count) + 1);
        if (temp != null)
        {
            var length = System.Math.Min(temp.Length, GetLength());
            for (var i = 0; i < length; i++)
            {
                if (temp[i] is not null)
                {
                    properties.Add(JsString.Create(i));
                }
            }
        }
        else
        {
            var unordered = SparseKeysSortedIfUnordered();
            if (unordered is null)
            {
                foreach (var entry in _sparse!)
                {
                    properties.Add(JsString.Create(entry.Key));
                }
            }
            else
            {
                foreach (var key in unordered)
                {
                    properties.Add(JsString.Create(key));
                }
            }
        }

        if (HasLength)
        {
            properties.Add(CommonProperties.Length);
        }

        properties.AddRange(base.GetOwnPropertyKeys(types));

        return properties;
    }

    /// <summary>
    /// The sparse store's keys in ascending order, or <see langword="null"/> when the dictionary already
    /// enumerates them that way. Every own-key route over an array lists its indices in ascending numeric
    /// order (https://tc39.es/ecma262/#sec-ordinaryownpropertykeys step 2), but a dictionary hands keys back
    /// in insertion order, and in no particular order once a removal has freed a slot for reuse. The common
    /// case, indices written upwards, costs one comparison per key and allocates nothing.
    /// </summary>
    private uint[]? SparseKeysSortedIfUnordered()
    {
        var sparse = _sparse!;
        var ascending = true;
        var first = true;
        uint previous = 0;
        foreach (var key in sparse.Keys)
        {
            if (!first && key < previous)
            {
                ascending = false;
                break;
            }

            first = false;
            previous = key;
        }

        if (ascending)
        {
            return null;
        }

        var keys = new uint[sparse.Count];
        sparse.Keys.CopyTo(keys, 0);
        System.Array.Sort(keys);
        return keys;
    }

    /// <summary>
    /// Returns key and value pairs for actual array entries, excludes parent and optionally length.
    /// </summary>
    /// <param name="includeLength">Whether to return length and it's value.</param>
    public IEnumerable<KeyValuePair<string, JsValue>> GetEntries(bool includeLength = false)
    {
        foreach (var (index, value) in this.Enumerate())
        {
            yield return new KeyValuePair<string, JsValue>(TypeConverter.ToString(index), value);
        }

        if (includeLength && HasLength)
        {
            yield return new KeyValuePair<string, JsValue>(CommonProperties.Length._value, GetJsNumberLength());
        }
    }

    public sealed override PropertyDescriptor GetOwnProperty(JsValue property)
    {
        if (CommonProperties.Length.Equals(property))
        {
            return GetLengthDescriptor() ?? PropertyDescriptor.Undefined;
        }

        if (IsArrayIndex(property, out var index))
        {
            if (TryGetDescriptor(index, createIfMissing: true, out var result))
            {
                return result;
            }

            return PropertyDescriptor.Undefined;
        }

        return base.GetOwnProperty(property);
    }

    /// <summary>
    /// Element probe without the <see cref="TryGetDescriptor"/> materialization: enumerating a
    /// dense array (for-in, Object.keys/values/entries, spread, assign) previously allocated one
    /// CEW descriptor per touched index AND grew a permanent <c>_sparse</c> shadow dictionary
    /// beside <c>_dense</c>. Presence and flags answer here allocation-free; a previously
    /// materialized descriptor (if any) stays authoritative for its flags.
    /// </summary>
    protected internal override OwnPropertyProbe ProbeOwnProperty(JsValue property)
    {
        if (CommonProperties.Length.Equals(property))
        {
            // the length property is never enumerable
            return HasLength ? OwnPropertyProbe.NonEnumerable : base.ProbeOwnProperty(property);
        }

        if (IsArrayIndex(property, out var index))
        {
            var temp = _dense;
            if (temp is not null)
            {
                if (index < (uint) temp.Length && temp[index] is not null)
                {
                    if (_sparse is not null && _sparse.TryGetValue(index, out var materialized) && materialized is not null)
                    {
                        return materialized.Enumerable ? OwnPropertyProbe.Enumerable : OwnPropertyProbe.NonEnumerable;
                    }

                    return OwnPropertyProbe.Enumerable;
                }

                return OwnPropertyProbe.Missing;
            }

            if (_sparse is not null && _sparse.TryGetValue(index, out var descriptor) && descriptor is not null)
            {
                return descriptor.Enumerable ? OwnPropertyProbe.Enumerable : OwnPropertyProbe.NonEnumerable;
            }

            return OwnPropertyProbe.Missing;
        }

        return base.ProbeOwnProperty(property);
    }

    /// <summary>
    /// True when any own index-keyed element exists: a present dense element or a materialized
    /// per-index descriptor. O(1) for the pristine case that matters (Array.prototype's empty
    /// backing store) — the dense scan only runs over slots the object actually allocated.
    /// </summary>
    internal bool HasAnyOwnIndex()
    {
        if (_sparse is { Count: > 0 })
        {
            return true;
        }

        var dense = _dense;
        if (dense is not null)
        {
            foreach (var element in dense)
            {
                if (element is not null)
                {
                    return true;
                }
            }
        }

        return false;
    }

    // Any present element is treated as potentially enumerable (a _sparse shadow could in theory
    // hold only non-enumerable descriptors, but scanning for that buys nothing — false only means
    // the caller takes the exact snapshot path). ArrayPrototype reaches Core with an empty _dense.
    internal override bool HasNoEnumerableOwnStringKeys()
        => !HasAnyOwnIndex() && HasNoEnumerableOwnStringKeysCore();

    /// <summary>
    /// Gate for the for-in index-enumeration fast path: a dense-backed array with no materialized
    /// per-index descriptors and no named own string properties has exactly its present indices
    /// (plus non-enumerable length) as own string keys, in ascending order. <paramref name="bound"/>
    /// is the index stepping limit — everything at or beyond it is provably a hole.
    /// <para>
    /// The range has to be <em>hole-free</em>, which is what makes stepping it live equivalent to the
    /// snapshot the exact path takes. With every index below the bound present at head evaluation, the
    /// snapshot is exactly [0, bound), so an index that has gone missing by the time its turn comes is a
    /// property "deleted before it is processed", which
    /// <a href="https://tc39.es/ecma262/#sec-enumerate-object-properties">EnumerateObjectProperties</a>
    /// requires be ignored — precisely what skipping it does. A hole below the bound breaks that: it is
    /// absent from the snapshot, so filling it mid-loop (an <c>unshift</c> or a <c>splice</c> from inside
    /// the body, which shifts the elements down over it) would hand out a key the snapshot never held.
    /// Such an array takes the exact path instead.
    /// </para>
    /// </summary>
    internal bool TryStartForInIndexMode(out uint bound)
    {
        var dense = _dense;
        if (dense is null || _sparse is not null || _properties is { Count: > 0 })
        {
            bound = 0;
            return false;
        }

        bound = (uint) System.Math.Min((ulong) dense.Length, GetLongLength());
        if (System.Array.IndexOf(dense, null, 0, (int) bound) >= 0)
        {
            bound = 0;
            return false;
        }

        return true;
    }

    /// <summary>
    /// One for-in step over the index range: advances <paramref name="index"/> past holes and hands
    /// out the key of the next present element, or returns false when the range is exhausted.
    /// Re-reads the representation on every call so mid-loop mutations (dense growth/shrink,
    /// dense→sparse conversion, materialized descriptors) are picked up: the pristine
    /// representation steps allocation-free, anything else falls back to a per-index probe that
    /// honors current enumerability. Indices at or past <paramref name="bound"/> are never yielded
    /// (elements appended mid-enumeration are not visited, matching the snapshot the exact path
    /// takes).
    /// </summary>
    internal bool TryFastForInStep(ref uint index, uint bound, [NotNullWhen(true)] out JsValue? key)
    {
        var dense = _dense;
        if (dense is not null && _sparse is null)
        {
            while (index < bound)
            {
                var i = index++;
                if (i < (uint) dense.Length && dense[i] is not null)
                {
                    key = JsString.Create(i);
                    return true;
                }
            }

            key = null;
            return false;
        }

        // deopted mid-loop; probe each remaining index against the live representation
        while (index < bound)
        {
            var candidate = JsString.Create(index++);
            if (ProbeOwnPropertyChecked(candidate) == OwnPropertyProbe.Enumerable)
            {
                key = candidate;
                return true;
            }
        }

        key = null;
        return false;
    }

    /// <summary>
    /// <c>Get(O, ! ToString(𝔽(index)))</c> with this array as the receiver; see <see cref="GetElement"/>. Kept out
    /// of line: <c>ArrayReadOperations.Get</c> calls it only for a hole once the chain has changed, and inlining it
    /// there grows that hot method by the whole of the lane it never takes.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal JsValue Get(uint index) => GetElement(index);

    public sealed override JsValue Get(JsValue property, JsValue receiver)
    {
        if (IsSafeSelfTarget(receiver) && IsArrayIndex(property, out var index))
        {
            // the whole of [[Get]] for an index: an own element, or the prototype chain's answer, which
            // GetElement settles itself, so nothing is left for the generic read below to find
            return GetElement(index);
        }

        if (CommonProperties.Length.Equals(property))
        {
            if (HasLength)
            {
                return GetJsNumberLength();
            }
        }

        return base.Get(property, receiver);
    }

    public sealed override bool Set(JsValue property, JsValue value, JsValue receiver)
    {
        var isSafeSelfTarget = IsSafeSelfTarget(receiver);
        if (isSafeSelfTarget && CanUseFastAccess)
        {
            if (!ReferenceEquals(property, CommonProperties.Length) && IsArrayIndex(property, out var index))
            {
                SetIndexValue(index, value, updateLength: true);
                return true;
            }

            if (CommonProperties.Length.Equals(property)
                && LengthIsWritable
                && value is JsNumber jsNumber
                && jsNumber.IsInteger()
                && jsNumber._value <= MaxDenseArrayLength
                && jsNumber._value >= GetLength())
            {
                // we don't need explicit resize
                SetLengthValue(jsNumber);
                return true;
            }
        }

        // slow path
        return base.Set(property, value, receiver);
    }

    private bool IsSafeSelfTarget(JsValue receiver) => ReferenceEquals(receiver, this) && Extensible;

    public sealed override bool HasProperty(JsValue property)
    {
        if (IsArrayIndex(property, out var index))
        {
            if (GetValue(index, unwrapFromNonDataDescriptor: false) is not null)
            {
                return true;
            }

            // absent index with pristine prototypes: the chain walk provably finds nothing
            // (same invariant as Get; exotic own descriptors clear CanUseFastAccess)
            if (CanUseFastAccess)
            {
                return false;
            }
        }

        return base.HasProperty(property);
    }

    internal bool HasProperty(ulong index)
    {
        if (index < uint.MaxValue)
        {
            var temp = _dense;
            if (temp != null)
            {
                if (index < (uint) temp.Length && temp[index] is not null)
                {
                    return true;
                }
            }
            else if (_sparse!.ContainsKey((uint) index))
            {
                return true;
            }
        }

        return base.HasProperty(index);
    }

    /// <summary>
    /// The own-property half of <see cref="HasProperty(ulong)"/>: whether this array itself holds an
    /// element at <paramref name="index"/>, without the prototype walk. This is the question
    /// [[Set]] asks before refusing to create a property on a non-extensible object
    /// (https://tc39.es/ecma262/#sec-ordinarysetwithowndescriptor step 3.b), where an inherited
    /// element must not count as present.
    /// </summary>
    internal bool HasOwnIndexProperty(ulong index)
    {
        if (index >= uint.MaxValue)
        {
            return false;
        }

        var temp = _dense;
        if (temp is not null)
        {
            return index < (uint) temp.Length && temp[index] is not null;
        }

        return _sparse!.ContainsKey((uint) index);
    }

    protected internal sealed override void SetOwnProperty(JsValue property, PropertyDescriptor desc)
    {
        var isArrayIndex = IsArrayIndex(property, out var index);
        TrackChanges(property, desc, isArrayIndex);
        if (isArrayIndex)
        {
            WriteArrayValue(index, desc);
        }
        else if (CommonProperties.Length.Equals(property))
        {
            _lengthDescriptor = desc;
            _lengthValue = null;
            TrackReadOnlyLength();
        }
        else
        {
            base.SetOwnProperty(property, desc);
        }
    }

    /// <summary>
    /// The raw store of the unchecked defines. <see cref="SetOwnProperty"/> does not use it, because its callers keep
    /// <c>length</c> in step themselves.
    /// </summary>
    private protected sealed override bool TrySetFieldProperty(JsValue property, PropertyDescriptor desc)
    {
        if (IsArrayIndex(property, out var index))
        {
            TrackChanges(property, desc, isArrayIndex: true);
            if (!desc.IsDefaultArrayValueDescriptor())
            {
                _objectChangeFlags |= ObjectChangeFlags.NonDefaultDataDescriptorUsage;
            }

            // a descriptor materialized for the replaced element would pass its attributes on to this one
            _sparse?.Remove(index);
            WriteArrayValue(index, desc);
            if (index >= GetLength())
            {
                SetLengthValue(JsNumber.Create(index + 1));
            }

            return true;
        }

        if (CommonProperties.Length.Equals(property))
        {
            ReplaceLength(desc);
            return true;
        }

        return false;
    }

    /// <summary>
    /// Takes the value and the writability of <paramref name="desc"/> whatever the present length and elements allow. The
    /// engine reads the length as a number everywhere, so a value that is no array length is refused.
    /// </summary>
    private void ReplaceLength(PropertyDescriptor desc)
    {
        if (desc.Value is not JsNumber number || number._value != (uint) number._value)
        {
            Throw.RangeError(_engine.Realm, "Invalid array length");
            return;
        }

        var length = (uint) number._value;
        if (_dense is { } dense)
        {
            if (length < (uint) dense.Length)
            {
                ClearDenseRange(length, (uint) dense.Length - length);
            }
        }
        else
        {
            foreach (var index in new List<uint>(_sparse!.Keys))
            {
                if (index >= length)
                {
                    _sparse.Remove(index);
                }
            }
        }

        // the mark that Array.prototype puts on its length has to stay
        var flags = desc.Writable ? PropertyFlag.OnlyWritable : PropertyFlag.AllForbidden;
        if (_lengthDescriptor is { } current)
        {
            flags |= current._flags & PropertyDescriptor.WritesThroughDefineOwnProperty;
        }

        _lengthDescriptor = new PropertyDescriptor(JsNumber.Create(length), flags);
        _lengthValue = null;
        TrackReadOnlyLength();
    }

    private void TrackChanges(JsValue property, PropertyDescriptor desc, bool isArrayIndex)
    {
        EnsureInitialized();

        if (isArrayIndex)
        {
            if (!desc.IsDefaultArrayValueDescriptor() && desc.Flags != PropertyFlag.None)
            {
                _objectChangeFlags |= ObjectChangeFlags.NonDefaultDataDescriptorUsage;
            }

            if (GetType() != typeof(JsArray))
            {
                _objectChangeFlags |= ObjectChangeFlags.ArrayIndex;
            }
        }
        else
        {
            _objectChangeFlags |= property.IsSymbol() ? ObjectChangeFlags.Symbol : ObjectChangeFlags.Property;
        }
    }

    /// <summary>
    /// A non-writable <c>length</c> makes every index at or past it a refusal: the array's
    /// [[DefineOwnProperty]] returns false there (https://tc39.es/ecma262/#sec-array-exotic-objects-defineownproperty-p-desc
    /// step 1.f), which [[Set]] reports and only strict code turns into a TypeError
    /// (https://tc39.es/ecma262/#sec-putvalue). The fast element lanes — [[Set]]'s own, the interpreter's
    /// dense write and append, <see cref="ArrayOperations"/>' writes, <c>push</c> — grow the length as a
    /// side effect and never ask, so this takes the array off all of them at once, the way a non-default
    /// element descriptor does: <see cref="CanUseFastAccess"/> already reads the flag, and a length that is
    /// non-writable can never become writable again. Called only where length is defined or replaced,
    /// so an array that keeps a writable length pays nothing for it.
    /// </summary>
    private void TrackReadOnlyLength()
    {
        if (_lengthDescriptor is { Writable: false })
        {
            _objectChangeFlags |= ObjectChangeFlags.NonDefaultDataDescriptorUsage;
        }
    }

    public sealed override void RemoveOwnProperty(JsValue property)
    {
        if (IsArrayIndex(property, out var index))
        {
            Delete(index);
        }

        if (CommonProperties.Length.Equals(property))
        {
            _lengthDescriptor = null;
            _lengthValue = null;
        }

        base.RemoveOwnProperty(property);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool IsArrayIndex(double value, out uint index)
    {
        index = (uint) value;
        return value == index && index != uint.MaxValue;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool IsArrayIndex(JsValue p, out uint index)
    {
        if (p.IsNumber())
        {
            return IsArrayIndex(((JsNumber) p)._value, out index);
        }

        index = !p.IsSymbol() ? ParseArrayIndex(p.ToString()) : uint.MaxValue;
        return index != uint.MaxValue;

        // 15.4 - Use an optimized version of the specification
        // return TypeConverter.ToString(index) == TypeConverter.ToString(p) && index != uint.MaxValue;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static uint ParseArrayIndex(string p)
    {
        // An array index is the canonical decimal spelling of its value, so it both begins and ends in a
        // digit - and the first-digit test is also what rules out the leading zero of a non-canonical "01".
        // uint.TryParse alone tolerates padding an index may not carry: white space on either side, a leading
        // sign, and a trailing U+0000 run it reads as a C string terminator whatever the styles say
        // (sebastienros/jint#3541). Every one of those puts a non-digit at one end or the other.
        if (p.Length == 0
            || p.Length > 1 && (!IsInRange(p[0], '1', '9') || !IsInRange(p[p.Length - 1], '0', '9'))
            || !uint.TryParse(p, out var d))
        {
            return uint.MaxValue;
        }

        return d;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsInRange(char c, char min, char max) => c - (uint) min <= max - (uint) min;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void SetIndexValue(uint index, JsValue? value, bool updateLength)
    {
        if (updateLength)
        {
            EnsureCorrectLength(index);
        }

        WriteArrayValue(index, value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void EnsureCorrectLength(uint index)
    {
        var length = GetLength();
        if (index >= length)
        {
            SetLength(index + 1);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void SetLength(ulong length)
    {
        if (length > ArrayOperations.MaxArrayLength)
        {
            // https://tc39.es/ecma262/#sec-arraysetlength refuses it with a RangeError
            Set(CommonProperties.Length, JsNumber.Create(length), true);
            return;
        }

        SetLength(JsNumber.Create(length));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void SetLength(JsNumber length)
    {
        // Fast path requires length present with the default (writable, non-enum, non-config) attributes —
        // which is exactly the inline state, or a materialized descriptor still carrying OnlyWritable.
        if (Extensible && (_lengthDescriptor is null ? _lengthValue is not null : _lengthDescriptor._flags == PropertyFlag.OnlyWritable))
        {
            SetLengthValue(length);
        }
        else
        {
            // slow path
            Set(CommonProperties.Length, length, true);
        }
    }

    internal uint GetSmallestIndex()
    {
        if (_dense != null)
        {
            return 0;
        }

        uint smallest = 0;
        // only try to help if collection reasonable small
        if (_sparse!.Count > 0 && _sparse.Count < 100 && !_sparse.ContainsKey(0))
        {
            smallest = uint.MaxValue;
            foreach (var key in _sparse.Keys)
            {
                smallest = System.Math.Min(key, smallest);
            }
        }

        return smallest;
    }

    internal bool DeletePropertyOrThrow(uint index)
    {
        if (!Delete(index))
        {
            Throw.TypeError(_engine.Realm);
        }
        return true;
    }

    private bool Delete(uint index) => Delete(index, unwrapFromNonDataDescriptor: false, out _);

    private bool Delete(uint index, bool unwrapFromNonDataDescriptor, out JsValue? deletedValue)
    {
        TryGetDescriptor(index, createIfMissing: false, out var desc);

        // check fast path
        var temp = _dense;
        if (temp != null)
        {
            if (index < (uint) temp.Length)
            {
                if (desc is null || desc.Configurable)
                {
                    deletedValue = temp[index];
                    temp[index] = null;
                    if (desc is not null)
                    {
                        ForgetDescriptorsOfHoles(index, index + 1);
                    }

                    return true;
                }
            }
        }

        if (desc is null)
        {
            deletedValue = null;
            return true;
        }

        if (desc.Configurable)
        {
            _sparse!.Remove(index);
            deletedValue = desc.IsDataDescriptor() || unwrapFromNonDataDescriptor
                ? UnwrapJsValue(desc)
                : null;

            return true;
        }

        deletedValue = null;
        return false;
    }

    /// <summary>
    /// Drops the materialized descriptors of the slots from <paramref name="start"/> up to <paramref name="end"/> that hold
    /// no element any more. Whatever empties a slot of the dense store calls it; otherwise an element that is put there
    /// later gets the attributes of the one that is gone.
    /// </summary>
    private void ForgetDescriptorsOfHoles(uint start, uint end)
    {
        if (_sparse is not { Count: > 0 } sparse || _dense is not { } dense)
        {
            return;
        }

        for (var i = start; i < end; i++)
        {
            if (dense[i] is null)
            {
                sparse.Remove(i);
            }
        }
    }

    private bool TryGetDescriptor(uint index, bool createIfMissing, [NotNullWhen(true)] out PropertyDescriptor? descriptor)
    {
        if (!createIfMissing && _sparse is null)
        {
            descriptor = null;
            return false;
        }

        descriptor = null;
        var temp = _dense;
        if (temp != null)
        {
            if (index < (uint) temp.Length)
            {
                var value = temp[index];
                if (value is not null)
                {
                    if (_sparse is null || !_sparse.TryGetValue(index, out descriptor) || descriptor is null)
                    {
                        _sparse ??= new Dictionary<uint, PropertyDescriptor?>();
                        _sparse[index] = descriptor = new PropertyDescriptor(value, PropertyFlag.ConfigurableEnumerableWritable);
                    }

                    descriptor.Value = value;
                    return true;
                }
            }
            return false;
        }

        _sparse?.TryGetValue(index, out descriptor);
        return descriptor is not null;
    }

    /// <summary>
    /// Hole-aware indexed read: returns <see langword="false"/> when <paramref name="index"/> resolves to
    /// nothing — an array hole or an index past the end with no inherited property — and
    /// <see langword="true"/> with the resolved value otherwise. Unlike <c>this[uint]</c>, which cannot
    /// distinguish a hole from a stored <c>undefined</c>, this preserves that distinction, so host code
    /// bridging a JavaScript array into a sparse-aware representation can tell the two apart in a single
    /// pass. Getters on the array or its prototype chain are invoked, exactly as an indexed read from
    /// script would.
    /// <para>
    /// An index the array does not hold is answered as <c>HasProperty</c> and then <c>Get</c> would answer it
    /// (https://tc39.es/ecma262/#sec-hasproperty, https://tc39.es/ecma262/#sec-get-o-p). For a chain of ordinary
    /// objects that is one walk; an object on the chain whose <c>[[Get]]</c> is not the ordinary one — a Proxy, a
    /// typed array, an arguments object, a host object overriding <c>Get</c> — is asked both questions, so a Proxy
    /// there runs its <c>has</c> trap and then, when that answers <see langword="true"/>, its <c>get</c> trap with
    /// this array as the receiver.
    /// </para>
    /// </summary>
    /// <param name="index">The array index to read.</param>
    /// <param name="value">The resolved value, or <see cref="JsValue.Undefined"/> when the result is <see langword="false"/>.</param>
    /// <returns>Whether the index resolved to a value.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryGetValue(uint index, out JsValue value)
    {
        value = GetValue(index, unwrapFromNonDataDescriptor: true)!;

        if (value is not null)
        {
            return true;
        }

        return TryGetValueUnlikely(index, out value);
    }

    /// <summary>
    /// <c>Get(O, ! ToString(𝔽(index)))</c> with this array as the receiver, for the readers that want the value
    /// and not whether the index exists: an indexed read, a step of the array iterator
    /// (https://tc39.es/ecma262/#sec-createarrayiterator), and the array-pattern lanes that stand in for that
    /// iterator. A hole, or an index past the end, reads on the prototype chain, where an object whose
    /// <c>[[Get]]</c> is not the ordinary one is asked only that, so a Proxy there runs its <c>get</c> trap and
    /// nothing else. <see cref="TryGetValue(uint, out JsValue)"/> asks it <c>HasProperty</c> first.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal JsValue GetElement(uint index)
        => GetValue(index, unwrapFromNonDataDescriptor: true) ?? GetInheritedElement(index);

    /// <summary>
    /// Fast read of a present dense element: returns true only when <paramref name="index"/> is in
    /// range and the slot is non-null (a real element, not a hole). Holes and out-of-range indices
    /// return false so the caller falls back to the full lookup (prototype chain etc.). The caller
    /// must have already verified <see cref="CanUseFastAccess"/>.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool TryGetValueFast(uint index, out JsValue value)
    {
        var temp = _dense;
        if (temp is not null && index < (uint) temp.Length)
        {
            var v = temp[index];
            if (v is not null)
            {
                value = v;
                return true;
            }
        }

        value = Undefined;
        return false;
    }

    /// <summary>
    /// The elements from index 0 up to the first one that is not a plain value in the dense store: a hole, the end of the
    /// store or the length. Each read of one of them is the value and runs no script, whatever the prototypes hold, so a
    /// reader by index may copy them in one pass. It reads the rest one by one.
    /// </summary>
    internal ReadOnlySpan<JsValue> GetPresentElements()
    {
        if (_dense is not { } dense)
        {
            return default;
        }

        var elements = dense.AsSpan(0, (int) System.Math.Min((uint) dense.Length, GetLength()));
        var count = 0;
        while (count < elements.Length && elements[count] is not null)
        {
            count++;
        }

        return elements.Slice(0, count)!;
    }

    /// <summary>
    /// Stores <paramref name="value"/> into <paramref name="dense"/> without the CLR array-covariance
    /// check that a plain <c>dense[index] = value</c> pays on every write (<c>stelem.ref</c> →
    /// <c>CastHelpers.StelemRef_Helper</c>) because <see cref="JsValue"/> is not sealed. Sound only because
    /// <c>_dense</c> is always an exact <see cref="JsValue"/>[]: the <c>items</c> constructor normalizes any
    /// covariant input, every other assignment allocates <c>new JsValue?[]</c>, and
    /// <see cref="System.Array.Resize{T}"/> yields an exact array. Callers must have already bounds-checked
    /// <paramref name="index"/> (both invariants are asserted in debug builds). Mirrors
    /// <see cref="Jint.Runtime.Arguments.WriteNoTypeCheck"/> for the dense backing store.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteDenseUnchecked(JsValue?[] dense, uint index, JsValue? value)
    {
        System.Diagnostics.Debug.Assert(dense.GetType() == typeof(JsValue[]), "_dense must be an exact JsValue[]");
        System.Diagnostics.Debug.Assert(index < (uint) dense.Length, "index must be within the dense backing");

        ref var slot = ref System.Runtime.InteropServices.MemoryMarshal.GetArrayDataReference(dense);
        Unsafe.Add(ref slot, (nint) index) = value;
    }

    /// <summary>
    /// Fast overwrite of an existing dense element: returns true only when <paramref name="index"/>
    /// is in range and the slot is already non-null. This never grows the array, fills a hole, or
    /// changes length, so growing/hole-filling writes return false and defer to the full set path.
    /// The caller must have already verified <see cref="CanUseFastAccess"/>.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool TryWriteExistingDense(uint index, JsValue value)
    {
        var temp = _dense;
        if (temp is not null && index < (uint) temp.Length && temp[index] is not null)
        {
            // A non-writable element descriptor can coexist with the dense backing when descriptors have
            // been materialized (GetOwnProperties / for-in lazily populate _sparse alongside _dense) and
            // one is then turned read-only in place. Bail to the full Set/PutValue path so writability is
            // enforced, but only when the array is also non-extensible: an extensible array's fallback
            // ArrayInstance.Set re-enters this same dense fast path and would write through regardless, so
            // the lookup would be wasted work there. The cheap _sparse null check comes first so the common
            // (non-materialized) write stays free; the dictionary probe is reached only for the rare
            // materialized + non-extensible array.
            if (_sparse is not null && !Extensible && _sparse.TryGetValue(index, out var descriptor) && descriptor is not null && !descriptor.Writable)
            {
                return false;
            }

            WriteDenseUnchecked(temp, index, value);
            return true;
        }

        return false;
    }

    /// <summary>
    /// Fast append of the next dense element (<paramref name="index"/> == length): grows capacity
    /// with the standard doubling policy and bumps length in place. Returns false for anything
    /// else — non-append indices, non-writable or materialized-non-default length, non-extensible
    /// arrays, sparse mode, dense cap — so the caller falls back to the full set path (which
    /// enforces the corresponding spec errors). The caller must have already verified
    /// <see cref="CanUseFastAccess"/>. An index below the backing length writes into spare
    /// capacity: by the dense invariant slots at or beyond length are null holes.
    /// </summary>
    internal bool TryAppendDense(uint index, JsValue value)
    {
        var temp = _dense;
        if (temp is null || !Extensible || !LengthIsWritable)
        {
            return false;
        }

        if (index != (uint) GetJsNumberLength()._value || index >= MaxDenseArrayLength)
        {
            return false;
        }

        EnsureCapacityAmortized(index + 1);
        WriteDenseUnchecked(_dense!, index, value);
        SetLengthValue(JsNumber.Create(index + 1));
        return true;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private bool TryGetValueUnlikely(uint index, out JsValue value)
    {
        if (!CanUseFastAccess)
        {
            // slow path must be checked for prototype
            return TryGetFromPrototypeChain(index, askPresence: true, out value);
        }

        value = Undefined;
        return false;
    }

    /// <summary>
    /// The missing-element half of <see cref="FindWithCallback"/>'s read, so that its loops inline one own-element
    /// read each, as they did when they read through <see cref="TryGetValue(uint, out JsValue)"/>. FindViaPredicate,
    /// behind <c>find</c>, <c>findIndex</c>, <c>findLast</c> and <c>findLastIndex</c>, visits every index and reads
    /// it with <c>Get</c> alone (https://tc39.es/ecma262/#sec-findviapredicate); <c>some</c> skips an index
    /// <c>HasProperty</c> says is absent. Only an element the array does not hold tells the two apart.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private bool TryGetMissingElement(uint index, bool visitUnassigned, out JsValue value)
    {
        if (CanUseFastAccess)
        {
            value = Undefined;
            return visitUnassigned;
        }

        return TryGetFromPrototypeChain(index, askPresence: !visitUnassigned, out value) || visitUnassigned;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private JsValue GetInheritedElement(uint index)
    {
        if (!CanUseFastAccess)
        {
            // A getter of the host can answer a C# null, which is undefined here.
            TryGetFromPrototypeChain(index, askPresence: false, out var value);
            return value ?? Undefined;
        }

        // Reading a hole walks the prototype chain, but when nothing relevant has changed (no exotic
        // descriptors here, prototypes pristine — the same invariant the write fast path trusts) the walk
        // provably yields undefined: skip it and the per-hole key the probe would allocate.
        return Undefined;
    }

    /// <summary>
    /// OrdinaryGet once this array has no own element at <paramref name="index"/>: <c>parent.[[Get]](P, Receiver)</c>
    /// (https://tc39.es/ecma262/#sec-ordinary-object-internal-methods-and-internal-slots-get-p-receiver, OrdinaryGet
    /// step 2.c). An ordinary parent answers that from its own property or hands the same step to its own parent,
    /// which is why the walk can run it as a loop asking each link for an own value — but only while the link's
    /// <c>[[Get]]</c> is the ordinary one. A link carrying <see cref="InternalTypes.ExoticGet"/> has an algorithm of
    /// its own: a Proxy's runs its <c>get</c> trap, never <c>getOwnPropertyDescriptor</c> or <c>getPrototypeOf</c>
    /// (https://tc39.es/ecma262/#sec-proxy-object-internal-methods-and-internal-slots-get-p-receiver), and a typed
    /// array's answers a canonical numeric key itself without consulting its own prototype
    /// (https://tc39.es/ecma262/#sec-typedarray-get). So the walk hands the rest of the read to the first such link, as
    /// <c>ObjectInstance</c>'s own chain walk does. <paramref name="askPresence"/> says whether the caller needs to
    /// know the index exists — asks <c>HasProperty</c> before <c>Get</c> — which only an exotic link makes a second
    /// question.
    /// </summary>
    private bool TryGetFromPrototypeChain(uint index, bool askPresence, out JsValue value)
    {
        var prototype = Prototype;
        JsValue key = index;
        while (prototype is not null)
        {
            if ((prototype._type & InternalTypes.ExoticGet) != InternalTypes.Empty)
            {
                return TryGetFromExoticPrototype(prototype, index, askPresence, out value);
            }

            // The hook's base body is this level's GetOwnProperty plus the same unwrap against the
            // same receiver (the one-argument UnwrapJsValue forwards `this`), so nothing in the walk
            // changes for an in-box prototype; a host one gets to answer without a descriptor.
            if (prototype.TryGetOwnPropertyValue(key, this, out value))
            {
                return true;
            }

            prototype = prototype.Prototype;
        }

        value = Undefined;
        return false;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private bool TryGetFromExoticPrototype(ObjectInstance prototype, uint index, bool askPresence, out JsValue value)
    {
        // The hand-over is a native frame, and what the link does next is its own algorithm — a Proxy forwarding
        // to a chain of proxies is a recursion script controls — so this is where the walk probes the stack, as
        // ObjectInstance's does (sebastienros/jint#4076).
        _engine._stackGuard.EnsureNativeStackHeadroom();

        var property = JsString.Create(index);
        if (askPresence)
        {
            // HasProperty(O, P), whose ordinary part the walk has just done, and then Get(O, P) from the array
            // itself: a has trap that changes the chain is seen by the read after it, as by the two operations.
            if (!prototype.HasProperty(property))
            {
                value = Undefined;
                return false;
            }

            value = Get(property, this);
            return true;
        }

        value = prototype.Get(property, this);
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private JsValue? GetValue(uint index, bool unwrapFromNonDataDescriptor)
    {
        var temp = _dense;
        if (temp != null)
        {
            if (index < (uint) temp.Length)
            {
                return temp[index];
            }
            return null;
        }

        return GetValueUnlikely(index, unwrapFromNonDataDescriptor);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private JsValue? GetValueUnlikely(uint index, bool unwrapFromNonDataDescriptor)
    {
        JsValue? value = null;
        if (_sparse!.TryGetValue(index, out var descriptor) && descriptor != null)
        {
            value = descriptor.IsDataDescriptor() || unwrapFromNonDataDescriptor
                ? UnwrapJsValue(descriptor)
                : null;
        }

        return value;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void WriteArrayValue(uint index, PropertyDescriptor descriptor)
    {
        var temp = _dense;
        if (temp != null && descriptor.IsDefaultArrayValueDescriptor())
        {
            if (index < (uint) temp.Length)
            {
                WriteDenseUnchecked(temp, index, descriptor.Value);
            }
            else
            {
                WriteArrayValueUnlikely(index, descriptor.Value);
            }
        }
        else
        {
            WriteArrayValueUnlikely(index, descriptor);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void WriteArrayValue(uint index, JsValue? value)
    {
        var temp = _dense;
        if (temp != null)
        {
            if (index < (uint) temp.Length)
            {
                WriteDenseUnchecked(temp, index, value);
                return;
            }
        }

        WriteArrayValueUnlikely(index, value);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void WriteArrayValueUnlikely(uint index, JsValue? value)
    {
        var dense = _dense;

        // Lazy-backed arrays from `new Array(N)` start with _dense.Length=0 but _length=N;
        // a write to an index within N is not sparse intent, just realising the lazy capacity.
        // Compare against the larger of the physical backing length and the declared length.
        var declaredLength = (uint) GetJsNumberLength()._value;
        var denseHeadroom = System.Math.Max((uint) (dense?.Length ?? 0), declaredLength);

        var canUseDense = dense != null
                          && index < MaxDenseArrayLength
                          && index < denseHeadroom + 50; // looks sparse

        if (canUseDense)
        {
            EnsureCapacityAmortized(index + 1);
            WriteDenseUnchecked(_dense!, index, value);
        }
        else
        {
            ConvertToSparse();
            _sparse![index] = new PropertyDescriptor(value, PropertyFlag.ConfigurableEnumerableWritable);
        }
    }

    private void WriteArrayValueUnlikely(uint index, PropertyDescriptor? value)
    {
        // Not only without a sparse store: one that holds materialized descriptors stands beside the dense values, which
        // are what a read asks for as long as they exist.
        ConvertToSparse();
        _sparse![index] = value;
    }

    private void ConvertToSparse()
    {
        // need to move data
        var temp = _dense;

        if (temp is null)
        {
            return;
        }

        if (_sparse is null)
        {
            // Fast path: first conversion. Single dictionary touch per slot, no Remove calls
            // (a brand-new dictionary has nothing to remove).
            _sparse = new Dictionary<uint, PropertyDescriptor?>(temp.Length);
            for (uint i = 0; i < (uint) temp.Length; ++i)
            {
                var value = temp[i];
                if (value is not null)
                {
                    _sparse[i] = new PropertyDescriptor(value, PropertyFlag.ConfigurableEnumerableWritable);
                }
            }
        }
        else
        {
            for (uint i = 0; i < (uint) temp.Length; ++i)
            {
                var value = temp[i];
                if (value is not null)
                {
                    if (_sparse.TryGetValue(i, out var descriptor) && descriptor is not null)
                    {
                        descriptor.Value = value;
                    }
                    else
                    {
                        _sparse[i] = new PropertyDescriptor(value, PropertyFlag.ConfigurableEnumerableWritable);
                    }
                }
                else
                {
                    _sparse.Remove(i);
                }
            }
        }

        _dense = null;
    }

    /// <summary>
    /// Moves the elements of <paramref name="count"/> slots from <paramref name="sourceIndex"/> to
    /// <paramref name="destIndex"/>, holes included. Only what the dense store holds is copied: every slot behind it is
    /// a hole and arrives as one, so a length far beyond the store costs nothing.
    /// <para>
    /// The caller must have verified that the array is dense and that <see cref="CanUseFastAccess"/> holds, without which
    /// the prototype chain can observe element access and per-element semantics differ from a memmove, and that what the
    /// store holds still fits <see cref="MaxDenseArrayLength"/> after the move. It is responsible for clearing any vacated
    /// tail slots and updating <c>_length</c>.
    /// </para>
    /// </summary>
    internal void MoveDenseRange(uint sourceIndex, uint destIndex, uint count)
    {
        var dense = _dense!;
        var held = sourceIndex < (uint) dense.Length ? System.Math.Min(count, (uint) dense.Length - sourceIndex) : 0;
        if (held > 0)
        {
            if (destIndex + held > (uint) dense.Length)
            {
                EnsureCapacityAmortized(destIndex + held);
                dense = _dense!;
            }

            System.Array.Copy(dense, (int) sourceIndex, dense, (int) destIndex, (int) held);

            if (_sparse is not null)
            {
                // a hole that moved has emptied the slot it moved to
                ForgetDescriptorsOfHoles(destIndex, destIndex + held);
            }
        }

        if (held < count)
        {
            ClearDenseRange(destIndex + held, count - held);
        }
    }

    /// <summary>
    /// Variant of <see cref="EnsureCapacity"/> that grows geometrically when a grow is needed: it doubles the
    /// current size, or goes to the largest size <see cref="MaxDenseArrayLength"/> and <c>MaxArraySize</c> allow when that
    /// is less. Use for whatever grows an array element by element (writes, push, unshift), so the cumulative copy cost
    /// stays amortized O(N) instead of O(N²).
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void EnsureCapacityAmortized(uint capacity)
    {
        var dense = _dense;
        if (dense is null || capacity <= (uint) dense.Length)
        {
            return;
        }

        var doubled = System.Math.Max((uint) dense.Length * 2, 4);
        var limit = System.Math.Min(MaxDenseArrayLength, _engine.Options.Constraints.MaxArraySize);
        EnsureCapacity(System.Math.Max(capacity, System.Math.Min(doubled, limit)));
    }

    /// <summary>
    /// Sets <c>_dense[startIndex .. startIndex + count]</c> to null, clamped to the current
    /// dense length. No-op if the array is sparse.
    /// </summary>
    internal void ClearDenseRange(uint startIndex, uint count)
    {
        var dense = _dense;
        if (dense is null || count == 0)
        {
            return;
        }
        var end = System.Math.Min(startIndex + count, (uint) dense.Length);
        if (startIndex < end)
        {
            System.Array.Clear(dense, (int) startIndex, (int) (end - startIndex));
            if (_sparse is not null)
            {
                ForgetDescriptorsOfHoles(startIndex, end);
            }
        }
    }

    internal void EnsureCapacity(uint capacity, bool force = false)
    {
        var dense = _dense;

        if (dense is null)
        {
            return;
        }

        if (!force && (capacity > MaxDenseArrayLength || capacity <= (uint) dense.Length))
        {
            return;
        }

        if (capacity > _engine.Options.Constraints.MaxArraySize)
        {
            ThrowMaximumArraySizeReachedException(_engine, capacity);
        }

        // need to grow
        System.Array.Resize(ref _dense, (int) capacity);
    }

    public JsValue[] ToArray()
    {
        var length = GetLength();
        var array = new JsValue[length];
        for (uint i = 0; i < length; i++)
        {
            array[i] = GetElement(i);
        }

        return array;
    }

    IEnumerator IEnumerable.GetEnumerator()
    {
        return GetEnumerator();
    }

    public IEnumerator<JsValue> GetEnumerator()
    {
        foreach (var (_, value) in this.Enumerate())
        {
            yield return value;
        }
    }

    private readonly record struct IndexedEntry(int Index, JsValue Value);

    private IEnumerable<IndexedEntry> Enumerate()
    {
        if (!CanUseFastAccess)
        {
            // slow path where prototype is also checked
            var length = GetLength();
            for (uint i = 0; i < length; i++)
            {
                yield return new IndexedEntry((int) i, GetElement(i));
            }

            yield break;
        }

        var temp = _dense;
        if (temp != null)
        {
            var length = System.Math.Min(temp.Length, GetLength());
            for (var i = 0; i < length; i++)
            {
                var value = temp[i];
                if (value is not null)
                {
                    yield return new IndexedEntry(i, value);
                }
            }
        }
        else
        {
            var unordered = SparseKeysSortedIfUnordered();
            if (unordered is null)
            {
                foreach (var entry in _sparse!)
                {
                    var descriptor = entry.Value;
                    if (descriptor is not null)
                    {
                        yield return new IndexedEntry((int) entry.Key, descriptor.Value);
                    }
                }
            }
            else
            {
                foreach (var key in unordered)
                {
                    if (_sparse!.TryGetValue(key, out var descriptor) && descriptor is not null)
                    {
                        yield return new IndexedEntry((int) key, descriptor.Value);
                    }
                }
            }
        }
    }

    /// <summary>
    /// Pushes the value to the end of the array instance.
    /// </summary>
    public void Push(JsValue value)
    {
        var initialLength = GetLength();
        var newLength = initialLength + 1;

        var temp = _dense;
        var canUseDirectIndexSet = temp != null && newLength <= temp.Length;

        double n = initialLength;
        if (canUseDirectIndexSet)
        {
            temp![(uint) n] = value;
        }
        else
        {
            WriteValueSlow(n, value);
        }

        // check if we can set length fast without breaking ECMA specification
        if (n < uint.MaxValue && CanSetLength())
        {
            SetLengthValue(JsNumber.Create(newLength));
        }
        else
        {
            if (!Set(CommonProperties.Length, newLength))
            {
                Throw.TypeError(_engine.Realm);
            }
        }
    }

    /// <summary>
    /// Pushes the given values to the end of the array.
    /// </summary>
    public uint Push(JsValue[] values) => Push(new ReadOnlySpan<JsValue>(values));

    /// <summary>
    /// The span form of <see cref="Push(JsValue[])"/>, so a caller whose arguments are not already in
    /// an array — the variadic fast-call lane, which holds them in stack storage — does not have to
    /// materialize one to reach it.
    /// </summary>
    internal uint Push(ReadOnlySpan<JsValue> values)
    {
        var initialLength = GetLength();
        var newLength = initialLength + values.Length;

        // if we see that we are bringing more than normal growth algorithm handles, ensure capacity eagerly
        if (_dense != null
            && initialLength != 0
            && values.Length > initialLength * 2
            && newLength <= MaxDenseArrayLength)
        {
            EnsureCapacity((uint) newLength);
        }

        var temp = _dense;
        ulong n = initialLength;
        foreach (var argument in values)
        {
            if (n < ArrayOperations.MaxArrayLength)
            {
                WriteArrayValue((uint) n, argument);
            }
            else
            {
                DefineOwnProperty(n, new PropertyDescriptor(argument, PropertyFlag.ConfigurableEnumerableWritable));
            }

            n++;
        }

        // check if we can set length fast without breaking ECMA specification
        if (n < ArrayOperations.MaxArrayLength && CanSetLength())
        {
            SetLengthValue(JsNumber.Create(n));
        }
        else
        {
            if (!Set(CommonProperties.Length, newLength))
            {
                Throw.TypeError(_engine.Realm);
            }
        }

        return (uint) n;
    }

    public JsValue Pop()
    {
        var len = GetJsNumberLength();
        if (JsNumber.PositiveZero.Equals(len))
        {
            SetLength(len);
            return Undefined;
        }

        var newLength = (uint) len._value - 1;

        if (!Delete(newLength, unwrapFromNonDataDescriptor: true, out var element))
        {
            Throw.TypeError(_engine.Realm);
        }

        SetLength(newLength);

        return element ?? Undefined;
    }

    private bool CanSetLength()
    {
        var desc = _lengthDescriptor;
        if (desc is null)
        {
            // inline length is always writable
            return true;
        }
        if (!desc.IsAccessorDescriptor())
        {
            return desc.Writable;
        }
        var set = desc.Set;
        return set is not null && !set.IsUndefined();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void WriteValueSlow(double n, JsValue value)
    {
        if (n < ArrayOperations.MaxArrayLength)
        {
            WriteArrayValue((uint) n, value);
        }
        else
        {
            DefinePropertyOrThrow((uint) n, new PropertyDescriptor(value, PropertyFlag.ConfigurableEnumerableWritable));
        }
    }

    /// <param name="calleeRealm">
    /// The realm of the <c>Array.prototype.map</c> that delegated here -- <c>this</c> is only the receiver,
    /// so it cannot supply it. Both the callback's TypeError and the result array belong to the called
    /// built-in's [[Realm]], which for a cross-realm call is not the running one.
    /// </param>
    /// <param name="arguments">The <c>map</c> arguments: the callback and its <c>thisArg</c>.</param>
    internal JsArray Map(Realm calleeRealm, JsCallArguments arguments)
    {
        var callbackfn = arguments.At(0);
        var thisArg = arguments.At(1);

        var len = GetLength();

        var callable = callbackfn.GetCallable(calleeRealm);
        var a = calleeRealm.Intrinsics.Array.ArrayCreate(len);
        var invoker = CallbackInvoker.Rent(_engine, callable, 3, this);
        for (uint k = 0; k < len; k++)
        {
            if (k > 0 && k % Engine.ConstraintCheckInterval == 0)
            {
                _engine.Constraints.Check();
            }

            if (TryGetValue(k, out var kvalue))
            {
                var mappedValue = invoker.Call(thisArg, kvalue, k);
                if (a._dense != null && k < (uint) a._dense.Length)
                {
                    a._dense[k] = mappedValue;
                }
                else
                {
                    a.WriteArrayValue(k, mappedValue);
                }
            }
        }

        invoker.Return();
        return a;
    }

    /// <param name="calleeRealm">
    /// The realm of the <c>Array.prototype.filter</c> that delegated here; see <see cref="Map"/>.
    /// </param>
    /// <param name="arguments">The <c>filter</c> arguments: the callback and its <c>thisArg</c>.</param>
    internal JsArray Filter(Realm calleeRealm, JsCallArguments arguments)
    {
        var callbackfn = arguments.At(0);
        var thisArg = arguments.At(1);

        var len = GetLength();

        var callable = callbackfn.GetCallable(calleeRealm);

        // Output size is unknown (only bounded by len); accumulate into a pooled buffer and
        // materialize an exact-size result instead of growing the result's dense backing by
        // doubling. Capped initial rent so a large low-selectivity source doesn't rent ~len slots.
        var builder = new JsValueListBuilder((int) System.Math.Min(len, 1024));
        var invoker = CallbackInvoker.Rent(_engine, callable, 3, this);

        // try/finally so the rented args array and the pooled builder buffer are released
        // when the callback or a periodic Check() throws.
        try
        {
            for (uint k = 0; k < len; k++)
            {
                if (k > 0 && k % Engine.ConstraintCheckInterval == 0)
                {
                    _engine.Constraints.Check();
                }

                if (TryGetValue(k, out var kvalue))
                {
                    var selected = invoker.Call(thisArg, kvalue, k);
                    if (TypeConverter.ToBoolean(selected))
                    {
                        builder.Add(kvalue);
                    }
                }
            }

            return calleeRealm.Intrinsics.Array.ConstructFromBuilder(ref builder);
        }
        finally
        {
            builder.Dispose();
            invoker.Return();
        }
    }

    /// <inheritdoc />
    internal sealed override bool FindWithCallback(
        JsValue callbackfn,
        JsValue thisArg,
        out ulong index,
        out JsValue value,
        bool visitUnassigned,
        bool fromEnd = false)
    {
        // `this` is the receiver, not the built-in that owns the algorithm (ArrayPrototype delegates
        // here), so no callee realm is reachable and the running one is the best available answer.
        var callable = callbackfn.GetCallable(_engine.Realm);

        var len = GetLength();
        if (len == 0)
        {
            index = 0;
            value = Undefined;
            return false;
        }

        var invoker = CallbackInvoker.Rent(_engine, callable, 3, this);

        // try/finally so the rented pool array is returned on every exit path: the early
        // return-on-match below and a periodic Check() throw both previously leaked it.
        try
        {
            if (!fromEnd)
            {
                for (uint k = 0; k < len; k++)
                {
                    if (k > 0 && k % Engine.ConstraintCheckInterval == 0)
                    {
                        _engine.Constraints.Check();
                    }

                    var kvalue = GetValue(k, unwrapFromNonDataDescriptor: true);
                    if (kvalue is null && !TryGetMissingElement(k, visitUnassigned, out kvalue))
                    {
                        continue;
                    }

                    var testResult = invoker.Call(thisArg, kvalue, k);
                    if (TypeConverter.ToBoolean(testResult))
                    {
                        index = k;
                        value = kvalue;
                        return true;
                    }
                }
            }
            else
            {
                for (long k = len - 1; k >= 0; k--)
                {
                    if (k % Engine.ConstraintCheckInterval == 0)
                    {
                        _engine.Constraints.Check();
                    }

                    var idx = (uint) k;
                    var kvalue = GetValue(idx, unwrapFromNonDataDescriptor: true);
                    if (kvalue is null && !TryGetMissingElement(idx, visitUnassigned, out kvalue))
                    {
                        continue;
                    }

                    var testResult = invoker.Call(thisArg, kvalue, idx);
                    if (TypeConverter.ToBoolean(testResult))
                    {
                        index = idx;
                        value = kvalue;
                        return true;
                    }
                }
            }
        }
        finally
        {
            invoker.Return();
        }

        index = 0;
        value = Undefined;
        return false;
    }

    internal sealed override bool IsIntegerIndexedArray => true;

    public JsValue this[uint index]
    {
        get => GetElement(index);
        set
        {
            SetIndexValue(index, value, updateLength: true);
        }
    }

    public JsValue this[int index]
    {
        get
        {
            if (index >= 0)
            {
                return GetElement((uint) index);
            }

            // slow path
            TryGetValue(JsNumber.Create(index), out var kValue);
            return kValue;
        }
        set
        {
            if (index >= 0)
            {
                SetIndexValue((uint) index, value, updateLength: true);
            }
            else
            {
                Set(index, value);
            }
        }
    }

    /// <summary>
    /// Copies <paramref name="length"/> elements of <paramref name="source"/>, starting at
    /// <paramref name="sourceStartIndex"/>, to <paramref name="targetStartIndex"/> onward, skipping every index
    /// the source does not have: the <c>HasProperty</c> then <c>Get</c> loop of
    /// https://tc39.es/ecma262/#sec-array.prototype.slice and https://tc39.es/ecma262/#sec-array.prototype.concat.
    /// <c>HasProperty</c> asks the prototype chain too, so a hole is only a hole when nothing inherited fills it,
    /// and a hole adds no property to the target, so whatever the target already holds at that index stays.
    /// The caller sizes the result and sets its length; this never does.
    /// </summary>
    /// <remarks>
    /// The dense lane copies the backing store as it stands, which answers every index of it without asking
    /// anyone, so it is sound only while no prototype holds an index and no element is an accessor: exactly
    /// <see cref="CanUseFastAccess"/>, tested once up front because nothing in the lane can run script. Under it
    /// the part of the range past the backing is nothing but holes, so it is neither visited nor given room, and
    /// a null slot inside it is skipped rather than written: a target that was not freshly allocated (a species
    /// constructor can return an array it filled) keeps its element there. A source that fails the test is read
    /// an index at a time through <see cref="TryGetValue(uint, out JsValue)"/>, which resolves a hole against the
    /// chain afresh each turn, so an accessor that mutates the source is observed by the indices after it.
    /// </remarks>
    internal void CopyValues(JsArray source, uint sourceStartIndex, uint targetStartIndex, uint length)
    {
        if (length == 0)
        {
            return;
        }

        var sourceDense = source._dense;

        if (sourceDense is not null)
        {
            var fastAccess = source.CanUseFastAccess;

            // the part of the range the backing store holds; everything after it is a hole
            var backing = (uint) sourceDense.Length;
            var count = sourceStartIndex < backing ? System.Math.Min(length, backing - sourceStartIndex) : 0u;
            if (fastAccess && count == 0)
            {
                return;
            }

            var needed = (ulong) targetStartIndex + count;
            if (needed <= MaxDenseArrayLength)
            {
                EnsureCapacity((uint) needed);
            }

            var dense = _dense;

            // A species constructor can return the source itself. A copy upwards inside it reads elements that it has
            // already written, so it goes one element at a time.
            var readsWhatItWrote = ReferenceEquals(source, this) && targetStartIndex > sourceStartIndex;
            if (fastAccess && !readsWhatItWrote && dense is not null && (ulong) dense.Length >= needed)
            {
                // without a hole there is nothing to skip, and the range moves as a block
                if (System.Array.IndexOf(sourceDense, null, (int) sourceStartIndex, (int) count) < 0)
                {
                    System.Array.Copy(sourceDense, (int) sourceStartIndex, dense, (int) targetStartIndex, (int) count);
                    return;
                }

                var targetIndex = targetStartIndex;
                for (var i = sourceStartIndex; i < sourceStartIndex + count; ++i, ++targetIndex)
                {
                    var sourceValue = sourceDense[i];
                    if (sourceValue is not null)
                    {
                        WriteDenseUnchecked(dense, targetIndex, sourceValue);
                    }
                }

                return;
            }
        }

        // slower version: counted rather than bounded by an end index, so the range is `length` elements
        // whatever the start, and the end cannot wrap
        for (uint c = 0; c < length; c++)
        {
            if (c > 0 && c % Engine.ConstraintCheckInterval == 0)
            {
                _engine.Constraints.Check();
            }

            if (source.TryGetValue(sourceStartIndex + c, out var subElement))
            {
                SetIndexValue(targetStartIndex, subElement, updateLength: false);
            }

            targetStartIndex++;
        }
    }

    /// <summary>
    /// The copy of https://tc39.es/ecma262/#sec-array.prototype.slice into this result: <paramref name="length"/>
    /// elements of <paramref name="source"/> from <paramref name="sourceStartIndex"/> to index 0, and then the length
    /// its closing <c>Set(A, "length", n, true)</c> gives it. <c>ArrayCreate(count)</c> already gave a default result
    /// that length, so the fresh case pays one comparison; a species constructor can return an array of any other,
    /// which the <c>Set</c> grows or truncates.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal void CopySlice(JsArray source, uint sourceStartIndex, uint length)
    {
        CopyValues(source, sourceStartIndex, 0, length);

        // a length that is not writable refuses the Set whatever the value (OrdinarySetWithOwnDescriptor), so it is
        // asked even when the length already matches
        if (!LengthIsWritable || GetJsNumberLength()._value != length)
        {
            Set(CommonProperties.Length, JsNumber.Create(length), true);
        }
    }

    public sealed override string ToString()
    {
        // debugger can make things hard when evaluates computed values.
        // Render the JsNumber rather than its raw double: that routes through TypeConverter.ToString,
        // which is Jint's own number-to-string and independent of the host's ambient culture, where
        // double.ToString() would take both the format and the negative sign from CultureInfo.CurrentCulture.
        return "(" + GetJsNumberLength() + ")[]";
    }

    /// <summary>
    /// The <c>MaxArraySize</c> check for a list whose length script chose and which is built without an array
    /// constructor to make it: an argument list a run-time count lengthens, or a list a web API hands out. A call, not
    /// an inlined compare, because every caller is either cold or has already found the limit set
    /// (<see cref="Engine._hasMaxArraySize"/>).
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static void ValidateListLength(Engine engine, ulong length)
    {
        if (length > engine.Options.Constraints.MaxArraySize)
        {
            ThrowMaximumArraySizeReachedException(engine, length);
        }
    }

    internal static void ThrowMaximumArraySizeReachedException(Engine engine, uint capacity)
    {
        Throw.MemoryLimitExceededException(
            $"The array size {capacity} is larger than maximum allowed ({engine.Options.Constraints.MaxArraySize})"
        );
    }

    /// <summary>
    /// <see cref="ThrowMaximumArraySizeReachedException(Engine, uint)"/> for a list whose count can pass
    /// <see cref="uint.MaxValue"/>, such as a spread list's running total. Same message.
    /// </summary>
    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static void ThrowMaximumArraySizeReachedException(Engine engine, ulong capacity)
    {
        throw CreateMaximumArraySizeReachedException(engine, capacity);
    }

    /// <summary>
    /// The exception of <see cref="ThrowMaximumArraySizeReachedException(Engine, ulong)"/>, for a caller that has something
    /// to do with it before it throws it.
    /// </summary>
    internal static MemoryLimitExceededException CreateMaximumArraySizeReachedException(Engine engine, ulong capacity)
        => new($"The array size {capacity} is larger than maximum allowed ({engine.Options.Constraints.MaxArraySize})");
}

internal static class ArrayPropertyDescriptorExtensions
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool IsDefaultArrayValueDescriptor(this PropertyDescriptor propertyDescriptor)
        => propertyDescriptor.Flags == PropertyFlag.ConfigurableEnumerableWritable && propertyDescriptor.IsDataDescriptor();
}
