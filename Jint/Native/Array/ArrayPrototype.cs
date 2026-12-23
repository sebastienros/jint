#pragma warning disable CA1859 // Use concrete types when possible for improved performance -- most of prototype methods return JsValue

using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using Jint.Collections;
using Jint.Native.Iterator;
using Jint.Native.Number;
using Jint.Native.Object;
using Jint.Native.Symbol;
using Jint.Pooling;
using Jint.Runtime;
using Jint.Runtime.Descriptors;
using Jint.Runtime.Descriptors.Specialized;
using Jint.Runtime.Interop;

namespace Jint.Native.Array;

/// <summary>
/// https://tc39.es/ecma262/#sec-properties-of-the-array-prototype-object
/// </summary>
// Per spec, Array.prototype[@@iterator] is the SAME function object as Array.prototype.values
// (ECMA-262 23.1.3.34); the captured field feeds ArrayInstance.HasOriginalIterator fast-path detection.
[JsSymbolAlias("Iterator", "values", CaptureField = nameof(_originalIteratorFunction))]
[JsObject(UseShape = true)]
public sealed partial class ArrayPrototype : ArrayInstance
{
    private const int ConstraintCheckInterval = Engine.ConstraintCheckInterval;

    private readonly Realm _realm;

    [JsProperty(Name = "constructor", Flags = PropertyFlag.NonEnumerable)]
    private readonly ArrayConstructor _constructor;

    private readonly ObjectTraverseStack _joinStack;
    internal JsValue? _originalIteratorFunction;

    // What ArrayIteratorsStepNatively last validated: this realm's %ArrayIteratorPrototype%, its own `next` data
    // descriptor with that prototype's own-property version, and the built-in `next`. _nextDescriptor is null while
    // nothing is validated, which is also every `next` that is not a plain data property.
    private ArrayIteratorPrototype? _arrayIteratorPrototype;
    private PropertyDescriptor? _nextDescriptor;
    private uint _nextDescriptorVersion;
    private JsValue? _builtInNext;

    /// <summary>
    /// Whether an array iterator this realm's <c>Array.prototype.values</c> creates now
    /// (https://tc39.es/ecma262/#sec-createarrayiterator) steps exactly as reading the array by index does: <c>next</c>,
    /// read off it (https://tc39.es/ecma262/#sec-getiteratorfrommethod), finds the built-in
    /// %ArrayIteratorPrototype%.next (https://tc39.es/ecma262/#sec-%arrayiteratorprototype%.next). A fresh iterator has
    /// no own property, so that prototype's own <c>next</c> decides.
    /// <para>
    /// <see cref="ObjectInstance.HasOriginalIterator"/> asks it, after its <c>@@iterator</c> read, only once
    /// <see cref="Engine._arrayIteratorNextMayBeReplaced"/> is set; until then that flag alone answers. The descriptor
    /// validated last stays that <c>next</c> while the prototype's own-property version has not moved, which replacing,
    /// deleting or redefining it as an accessor moves. An assignment writes the value in place, so the value is compared
    /// every time. Anything else, including a first ask, goes through <see cref="ValidateNextDescriptor"/>
    /// (sebastienros/jint#4418).
    /// </para>
    /// </summary>
    internal bool ArrayIteratorsStepNatively()
    {
        var descriptor = _nextDescriptor;
        if (descriptor is not null && _arrayIteratorPrototype!._propertiesVersion == _nextDescriptorVersion)
        {
            return ReferenceEquals(descriptor._value, _builtInNext);
        }

        return ValidateNextDescriptor();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private bool ValidateNextDescriptor()
    {
        // The realm's prototype is created here if nothing has created it yet, and GetOwnProperty initializes it on
        // first use, capturing the built-in `next`; the version recorded is the one after that. Reading an own property
        // of a built-in prototype runs no script.
        var prototype = _arrayIteratorPrototype ??= _realm.Intrinsics.ArrayIteratorPrototype;
        var descriptor = prototype.GetOwnProperty(CommonProperties.Next);
        var builtInNext = prototype.BuiltInNext;
        if (!descriptor.IsDataDescriptor() || (descriptor._flags & PropertyFlag.CustomJsValue) != PropertyFlag.None)
        {
            _nextDescriptor = null;
            return false;
        }

        _builtInNext = builtInNext;
        _nextDescriptorVersion = prototype._propertiesVersion;
        _nextDescriptor = descriptor;
        return ReferenceEquals(descriptor._value, builtInNext);
    }

    internal ArrayPrototype(
        Engine engine,
        Realm realm,
        ArrayConstructor arrayConstructor,
        ObjectPrototype objectPrototype) : base(engine, InternalTypes.Object)
    {
        _prototype = objectPrototype;
        // Array.prototype keeps an explicit length descriptor (preserves its exact PropertyFlag.Writable
        // attributes; it's a one-time per-realm object so there is no allocation concern here).
        // An assignment to it has to delete the elements past the new length, which DefineOwnProperty does
        // (https://tc39.es/ecma262/#sec-arraysetlength), so the member-write lanes must not store into the
        // descriptor themselves (sebastienros/jint#4981).
        _lengthDescriptor = new PropertyDescriptor(JsNumber.PositiveZero, PropertyFlag.Writable | PropertyDescriptor.WritesThroughDefineOwnProperty);
        _realm = realm;
        _constructor = arrayConstructor;
        _joinStack = new(engine);
    }

    /// <summary>
    /// Coerces a built-in's callback argument, raising the TypeError from this prototype's own realm.
    /// <see cref="ArrayPrototype"/> descends from <see cref="ArrayInstance"/> rather than from
    /// <see cref="Prototype"/>, so it needs its own copy of the helper the latter declares.
    /// </summary>
    private ICallable GetCallable(JsValue source) => source.GetCallable(_realm);

    protected override void Initialize()
    {
        CreateProperties_Generated();
        CreateSymbols_Generated();

        // @@unscopables stays hand-written: a lazily-built data object, not a function alias.
        // Appended after the generated symbols so own-symbol order stays Iterator, Unscopables.
        SetOwnProperty(GlobalSymbolRegistry.Unscopables, new LazyPropertyDescriptor<Engine>(_engine, static engine =>
            {
                var unscopables = new JsObject(engine)
                {
                    _prototype = null
                };

                unscopables.DefineOwnDataPropertyUnchecked("at", JsBoolean.True);
                unscopables.DefineOwnDataPropertyUnchecked("copyWithin", JsBoolean.True);
                unscopables.DefineOwnDataPropertyUnchecked("entries", JsBoolean.True);
                unscopables.DefineOwnDataPropertyUnchecked("fill", JsBoolean.True);
                unscopables.DefineOwnDataPropertyUnchecked("find", JsBoolean.True);
                unscopables.DefineOwnDataPropertyUnchecked("findIndex", JsBoolean.True);
                unscopables.DefineOwnDataPropertyUnchecked("findLast", JsBoolean.True);
                unscopables.DefineOwnDataPropertyUnchecked("findLastIndex", JsBoolean.True);
                unscopables.DefineOwnDataPropertyUnchecked("flat", JsBoolean.True);
                unscopables.DefineOwnDataPropertyUnchecked("flatMap", JsBoolean.True);
                unscopables.DefineOwnDataPropertyUnchecked("includes", JsBoolean.True);
                unscopables.DefineOwnDataPropertyUnchecked("keys", JsBoolean.True);
                unscopables.DefineOwnDataPropertyUnchecked("toReversed", JsBoolean.True);
                unscopables.DefineOwnDataPropertyUnchecked("toSorted", JsBoolean.True);
                unscopables.DefineOwnDataPropertyUnchecked("toSpliced", JsBoolean.True);
                unscopables.DefineOwnDataPropertyUnchecked("values", JsBoolean.True);

                return unscopables;
            }, PropertyFlag.Configurable));
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-array.prototype.keys - two steps, <i>ToObject(this)</i> and
    /// <i>CreateArrayIterator(O, key)</i>, and neither reads <c>length</c>. See <see cref="Values"/> for
    /// why there is no array-like test here.
    /// </summary>
    [JsFunction]
    private ObjectInstance Keys(JsValue thisObject)
        => _realm.Intrinsics.ArrayIteratorPrototype.Construct(TypeConverter.ToObject(_realm, thisObject), ArrayIteratorType.Key);

    /// <summary>
    /// https://tc39.es/ecma262/#sec-array.prototype.values - <i>ToObject(this)</i> followed by
    /// <i>CreateArrayIterator(O, value)</i>, and that is the whole algorithm: nothing here reads
    /// <c>length</c>, and there is no array-like precondition for the receiver to fail.
    /// <para>
    /// The <c>length</c> read belongs to the iterator instead — step 1.b of the abstract closure is
    /// <i>LengthOfArrayLike</i>, performed afresh on every <c>next()</c> — so a receiver with no
    /// <c>length</c> yields nothing, a string or boolean one is coerced, a negative one clamps to zero,
    /// and a throwing <c>length</c> getter throws from the first <c>next()</c> rather than from here.
    /// Gating on <c>ObjectInstance.IsArrayLike</c> (present, already a <c>JsNumber</c>, non-negative)
    /// made every one of those a <c>TypeError</c>, so <c>[...Array.prototype.values.call({})]</c> threw
    /// where the specification says <c>[]</c>. That is what the per-step read in
    /// <see cref="ArrayIteratorPrototype"/>'s array-like iterator already implements.
    /// </para>
    /// <para>
    /// A <see cref="JsArray"/> receiver is unaffected: <c>ToObject</c> hands an object straight back and
    /// <c>Construct</c> routes it to the dense-array iterator exactly as before — one virtual
    /// <c>IsArrayLike</c> call lighter than the gate that used to precede it. A typed-array receiver is
    /// unaffected too, and deliberately keeps its <i>ValidateTypedArray</i>: step 1.b.i of the closure asks
    /// for it whenever the receiver has a <c>[[TypedArrayName]]</c> slot, which is why a detach or an
    /// out-of-bounds resize mid-iteration is a <c>TypeError</c> here as much as it is under
    /// <c>%TypedArray%.prototype.values</c>.
    /// </para>
    /// </summary>
    [JsFunction]
    internal ObjectInstance Values(JsValue thisObject)
        => _realm.Intrinsics.ArrayIteratorPrototype.Construct(TypeConverter.ToObject(_realm, thisObject), ArrayIteratorType.Value);

    [JsFunction(Length = 2)]
    private ObjectInstance With(JsValue thisObject, JsCallArguments arguments)
    {
        var o = ArrayOperations.For(TypeConverter.ToObject(_realm, thisObject), forWrite: false);
        var len = o.GetLongLength();
        var relativeIndex = TypeConverter.ToIntegerOrInfinity(arguments.At(0));
        var value = arguments.At(1);

        long actualIndex;
        if (relativeIndex >= 0)
        {
            actualIndex = (long) relativeIndex;
        }
        else
        {
            actualIndex = (long) (len + relativeIndex);
        }

        if (actualIndex >= (long) len || actualIndex < 0)
        {
            Throw.RangeError(_realm, "Invalid start index");
        }

        var a = CreateBackingArray(len);

        // Fast path: step 9 reads every index the source still has and copies it into a brand-new array,
        // so a hole-free dense source is one Array.Copy plus the single replaced element instead of `len`
        // trips through the property protocol.
        //
        // Every condition is re-derived HERE, after step 3's ToIntegerOrInfinity has run arbitrary user
        // code, and none of it may be hoisted above that: a valueOf can switch the receiver's prototype,
        // define an accessor over an index, make the array sparse, or replace the backing store outright,
        // and step 9.c is a live `? Get(O, Pk)` that has to observe all of it. CanUseFastAccess is what
        // proves no index property lives on the prototype chain and no own index carries exotic
        // attributes; the hole scan is what proves every index in range answers from the backing store,
        // since a hole is a full [[Get]] that would walk that chain. `len` is the length captured at step
        // 2 and can exceed the live one, so the store must cover it and still report it - matching the
        // fill/copyWithin lanes, which bound by the live length as well as by capacity.
        if (o.Target is JsArray { CanUseFastAccess: true } fast
            && fast._dense is { } dense
            && len <= (ulong) dense.Length
            && len <= fast.GetLongLength())
        {
            var count = (int) len;
            if (System.Array.IndexOf(dense, null, 0, count) < 0)
            {
                System.Array.Copy(dense, a, count);
                a[actualIndex] = value;
                return new JsArray(_constructor, a);
            }
        }

        ulong k = 0;
        while (k < len)
        {
            a[k] = k == (ulong) actualIndex ? value : o.Get(k);
            k++;

            // Check constraints periodically to prevent long-running operations
            if (k > 0 && k % ConstraintCheckInterval == 0)
            {
                _engine.Constraints.Check();
            }
        }
        return new JsArray(_constructor, a);
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-array.prototype.entries - <i>ToObject(this)</i> then
    /// <i>CreateArrayIterator(O, key+value)</i>. See <see cref="Values"/> for why there is no array-like
    /// test here; the key+value kind re-reads <c>length</c> per <c>next()</c> like the other two.
    /// </summary>
    [JsFunction]
    private ObjectInstance Entries(JsValue thisObject)
        => _realm.Intrinsics.ArrayIteratorPrototype.Construct(TypeConverter.ToObject(_realm, thisObject), ArrayIteratorType.KeyAndValue);

    /// <summary>
    /// https://tc39.es/ecma262/#sec-array.prototype.fill
    /// </summary>
    [JsFunction(Length = 1)]
    private JsValue Fill(JsValue thisObject, JsCallArguments arguments)
    {
        var value = arguments.At(0);
        var start = arguments.At(1);
        var end = arguments.At(2);

        var o = TypeConverter.ToObject(_realm, thisObject);

        var operations = ArrayOperations.For(o, forWrite: true);
        var length = operations.GetLongLength();

        var relativeStart = TypeConverter.ToIntegerOrInfinity(start);

        ulong k;
        if (double.IsNegativeInfinity(relativeStart))
        {
            k = 0;
        }
        else if (relativeStart < 0)
        {
            k = (ulong) System.Math.Max(length + relativeStart, 0);
        }
        else
        {
            k = (ulong) System.Math.Min(relativeStart, length);
        }

        var relativeEnd = end.IsUndefined() ? length : TypeConverter.ToIntegerOrInfinity(end);
        ulong final;
        if (double.IsNegativeInfinity(relativeEnd))
        {
            final = 0;
        }
        else if (relativeEnd < 0)
        {
            final = (ulong) System.Math.Max(length + relativeEnd, 0);
        }
        else
        {
            final = (ulong) System.Math.Min(relativeEnd, length);
        }

        // Fast path: fill the dense backing store directly instead of paying a Set (and its
        // property-protocol dispatch) per element. Fill makes every index in the range present, so
        // holes inside it need no special handling — unlike reverse/copyWithin, which must preserve
        // them. Span.Fill is vectorized where the runtime supports it.
        // `final` can land below `k` for an inverted range (fill(v, 2, 1)), which the loop below
        // treats as a no-op, so the range must be checked as non-empty before it becomes a span length.
        // `length` was captured before the start/end coercions ran arbitrary user code (steps 3 and 5),
        // and staying with that stale bound is spec-correct for the *loop* — but not for a raw span
        // write. A `valueOf` that shrank the array leaves dense slots past the new length whose
        // capacity still covers them; writing those directly would leave own index properties at or
        // beyond `length`, a state an Array can never reach through the spec (which re-creates them via
        // Set, growing length back). So bound the span by the *live* length as well as by capacity and
        // decline the lane on any disagreement. Extensibility is likewise a lane condition: filling a
        // hole creates a property, which step 8.c requires to fail on a non-extensible array.
        if (k <= final
            && o is JsArray { CanUseFastAccess: true, Extensible: true } fast
            && fast._dense is { } dense
            && final <= (ulong) dense.Length
            && final <= fast.GetLongLength())
        {
            dense.AsSpan((int) k, (int) (final - k)).Fill(value);
            return o;
        }

        // Check constraints periodically to prevent memory exhaustion in large fills
        for (var i = k; i < final; ++i)
        {
            // https://tc39.es/ecma262/#sec-array.prototype.fill step 11.b is `Set(O, Pk, value, true)`,
            // so a failed write must throw rather than be swallowed — reverse (below) already does this.
            // `updateLength` mirrors the same step: Set on an index at or past `length` runs
            // ArrayDefineOwnProperty (10.4.2.1), which extends length — the behaviour a fill whose end
            // coercion shrank the array depends on to put it back.
            operations.Set(i, value, updateLength: true, throwOnError: true);

            if (i > k && (i - k) % ConstraintCheckInterval == 0)
            {
                _engine.Constraints.Check();
            }
        }

        return o;
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-array.prototype.copywithin
    /// </summary>
    [JsFunction(Length = 2)]
    private JsValue CopyWithin(JsValue thisObject, JsCallArguments arguments)
    {
        var o = TypeConverter.ToObject(_realm, thisObject);

        JsValue target = arguments.At(0);
        JsValue start = arguments.At(1);
        JsValue end = arguments.At(2);

        var operations = ArrayOperations.For(o, forWrite: true);
        var len = operations.GetLongLength();

        var relativeTarget = TypeConverter.ToIntegerOrInfinity(target);

        var to = relativeTarget < 0 ?
            System.Math.Max(len + relativeTarget, 0) :
            System.Math.Min(relativeTarget, len);

        var relativeStart = TypeConverter.ToIntegerOrInfinity(start);

        long from;
        if (double.IsNegativeInfinity(relativeStart))
        {
            from = 0;
        }
        else if (relativeStart < 0)
        {
            from = (long) System.Math.Max(len + relativeStart, 0);
        }
        else
        {
            from = (long) System.Math.Min(relativeStart, len);
        }

        var relativeEnd = end.IsUndefined() ? len : TypeConverter.ToIntegerOrInfinity(end);

        long final;
        if (double.IsNegativeInfinity(relativeEnd))
        {
            final = 0;
        }
        else if (relativeEnd < 0)
        {
            final = (long) System.Math.Max(len + relativeEnd, 0);
        }
        else
        {
            final = (long) System.Math.Min(relativeEnd, len);
        }

        var count = (long) System.Math.Min(final - from, len - to);
        var initialCount = count;

        // Fast path: move the elements inside the dense backing store with a single Array.Copy, which
        // already behaves as if the source were staged in a temporary — exactly the overlapping case
        // the direction flip below exists to handle. Only a hole-free source range qualifies, since a
        // hole makes the spec delete the target index rather than write it.
        // `len` was captured before the target/start/end coercions ran arbitrary user code (steps 3, 5
        // and 7), and staying with that stale bound is spec-correct for the *loop* — but not for a raw
        // Array.Copy. A `valueOf` that shrank the array leaves dense slots past the new length whose
        // capacity still covers them; copying into those would leave own index properties at or beyond
        // `length`, a state an Array can never reach through the spec (which re-creates them via Set,
        // growing length back). So bound both spans by the *live* length as well as by capacity and
        // decline the lane on any disagreement. Extensibility is likewise a lane condition: the target
        // range may hold holes, and filling one creates a property, which step 12.b.iii requires to
        // fail on a non-extensible array.
        if (count > 0
            && o is JsArray { CanUseFastAccess: true, Extensible: true } fast
            && fast._dense is { } dense
            && from + count <= dense.Length
            && to + count <= dense.Length
            && System.Math.Max(from + count, (long) to + count) <= (long) fast.GetLongLength()
            && System.Array.IndexOf(dense, null, (int) from, (int) count) < 0)
        {
            System.Array.Copy(dense, (int) from, dense, (int) to, (int) count);
            return o;
        }

        long direction = 1;

        if (from < to && to < from + count)
        {
            direction = -1;
            from += count - 1;
            to += count - 1;
        }

        while (count > 0)
        {
            var fromPresent = operations.HasProperty((ulong) from);
            if (fromPresent)
            {
                var fromValue = operations.Get((ulong) from);
                operations.Set((ulong) to, fromValue, updateLength: true, throwOnError: true);
            }
            else
            {
                operations.DeletePropertyOrThrow((ulong) to);
            }
            from += direction;
            to += direction;
            count--;

            // Check constraints periodically to prevent long-running operations
            if ((initialCount - count) % ConstraintCheckInterval == 0)
            {
                _engine.Constraints.Check();
            }
        }

        return o;
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-array.prototype.lastindexof
    /// </summary>
    [JsFunction(Length = 1)]
    private JsValue LastIndexOf(JsValue thisObject, JsCallArguments arguments)
    {
        var o = ArrayOperations.For(_realm, thisObject, forWrite: false);
        var len = o.GetLongLength();
        if (len == 0)
        {
            return JsNumber.IntegerNegativeOne;
        }

        var n = arguments.Length > 1
            ? TypeConverter.ToInteger(arguments[1])
            : len - 1;
        double k;
        if (n >= 0)
        {
            k = System.Math.Min(n, len - 1); // min
        }
        else
        {
            k = len - System.Math.Abs(n);
        }

        if (k < 0 || k > ArrayOperations.MaxArrayLikeLength)
        {
            return JsNumber.IntegerNegativeOne;
        }

        var searchElement = arguments.At(0);

        // Fast path: dense JsArray scan avoids the per-element HasProperty + Get virtual call pair,
        // mirroring indexOf's lane. Indices at or beyond _dense are holes, so the scan starts at the
        // last dense slot within the requested range and a null slot is skipped as a hole.
        if (thisObject is JsArray { CanUseFastAccess: true } fast && fast._dense is { } dense)
        {
            var start = (int) System.Math.Min(k, dense.Length - 1);
            for (var index = start; index >= 0; index--)
            {
                var v = dense[index];
                if (v is not null && v == searchElement)
                {
                    return JsNumber.Create((uint) index);
                }
            }

            return JsNumber.IntegerNegativeOne;
        }

        var i = (ulong) k;
        for (; ; i--)
        {
            // Slow scan over a (possibly huge) length; check constraints periodically.
            if (i % ConstraintCheckInterval == 0)
            {
                _engine.Constraints.Check();
            }

            var kPresent = o.HasProperty(i);
            if (kPresent)
            {
                var elementK = o.Get(i);
                if (elementK == searchElement)
                {
                    return i;
                }
            }

            if (i == 0)
            {
                break;
            }
        }

        return JsNumber.IntegerNegativeOne;
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-array.prototype.reduce
    /// </summary>
    [JsFunction(Length = 1)]
    private JsValue Reduce(JsValue thisObject, JsCallArguments arguments)
    {
        var callbackfn = arguments.At(0);
        var initialValue = arguments.At(1);

        var o = ArrayOperations.For(_realm, thisObject, forWrite: true);
        var len = o.GetLongLength();

        var callable = GetCallable(callbackfn);

        if (len == 0 && arguments.Length < 2)
        {
            Throw.TypeError(_realm, "Reduce of empty array with no initial value");
        }

        ulong k = 0;
        JsValue accumulator = Undefined;
        if (arguments.Length > 1)
        {
            accumulator = initialValue;
        }
        else
        {
            var kPresent = false;
            while (kPresent == false && k < len)
            {
                if (k > 0 && k % ConstraintCheckInterval == 0)
                {
                    _engine.Constraints.Check();
                }

                if (kPresent = o.TryGetValue(k, out var temp))
                {
                    accumulator = temp;
                }

                k++;
            }

            if (kPresent == false)
            {
                Throw.TypeError(_realm, "Reduce of empty array with no initial value");
            }
        }

        var invoker = CallbackInvoker.Create(_engine, callable, 4, o.Target);
        while (k < len)
        {
            if (k > 0 && k % ConstraintCheckInterval == 0)
            {
                _engine.Constraints.Check();
            }

            var i = k;
            if (o.TryGetValue(i, out var kvalue))
            {
                accumulator = invoker.Call(Undefined, accumulator, kvalue, i);
            }

            k++;
        }

        return accumulator;
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-array.prototype.filter
    /// </summary>
    [JsFunction(Length = 1)]
    private JsValue Filter(JsValue thisObject, JsCallArguments arguments)
    {
        if (thisObject is JsArray { CanUseFastAccess: true } arrayInstance
            && !arrayInstance.HasOwnProperty(CommonProperties.Constructor))
        {
            return arrayInstance.Filter(_realm, arguments);
        }

        var callbackfn = arguments.At(0);
        var thisArg = arguments.At(1);

        var o = ArrayOperations.For(_realm, thisObject, forWrite: false);
        var len = o.GetLongLength();

        var callable = GetCallable(callbackfn);

        var a = _realm.Intrinsics.Array.ArraySpeciesCreate(TypeConverter.ToObject(_realm, thisObject), 0);
        var operations = ArrayOperations.For(a, forWrite: true);

        ulong to = 0;
        var invoker = CallbackInvoker.Rent(_engine, callable, 3, o.Target);
        for (ulong k = 0; k < len; k++)
        {
            if (k > 0 && k % ConstraintCheckInterval == 0)
            {
                _engine.Constraints.Check();
            }

            if (o.TryGetValue(k, out var kvalue))
            {
                var selected = invoker.Call(thisArg, kvalue, k);
                if (TypeConverter.ToBoolean(selected))
                {
                    operations.CreateDataPropertyOrThrow(to, kvalue);
                    to++;
                }
            }
        }

        // https://tc39.es/ecma262/#sec-array.prototype.filter has no Set(A, "length", ...) step at all: A is
        // created with length 0 and each accepted element arrives through CreateDataPropertyOrThrow, which is
        // what grows an array's length. The write below is Jint's own bookkeeping, needed because the fast
        // JsArray lane stores elements with updateLength: false. Anything that is not an array -- a typed array
        // species, a plain object, a Proxy -- must be left alone, or the algorithm performs a Set it does not
        // have; on a typed array that Set now correctly throws, which would turn a legal filter into a TypeError.
        if (a is JsArray)
        {
            operations.SetLength(to);
        }

        invoker.Return();

        return a;
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-array.prototype.map
    /// </summary>
    [JsFunction(Length = 1)]
    private JsValue Map(JsValue thisObject, JsCallArguments arguments)
    {
        if (thisObject is JsArray { CanUseFastAccess: true } arrayInstance
            && !arrayInstance.HasOwnProperty(CommonProperties.Constructor))
        {
            return arrayInstance.Map(_realm, arguments);
        }

        var o = ArrayOperations.For(_realm, thisObject, forWrite: false);
        var len = o.GetLongLength();

        var callbackfn = arguments.At(0);
        var thisArg = arguments.At(1);
        var callable = GetCallable(callbackfn);

        // Step 4 hands len to ArraySpeciesCreate unchanged. The RangeError for a length above
        // 2^32-1 belongs to https://tc39.es/ecma262/#sec-arraycreate, which ArraySpeciesCreate
        // reaches only when nothing answered for @@species; a species constructor is entitled to
        // receive the length LengthOfArrayLike produced, and ToLength(Infinity) is 2^53-1. Raising
        // it up here refused that call before it happened.
        var a = ArrayOperations.For(_realm.Intrinsics.Array.ArraySpeciesCreate(TypeConverter.ToObject(_realm, thisObject), len), forWrite: true);
        var invoker = CallbackInvoker.Rent(_engine, callable, 3, o.Target);
        for (ulong k = 0; k < len; k++)
        {
            if (k > 0 && k % ConstraintCheckInterval == 0)
            {
                _engine.Constraints.Check();
            }

            if (o.TryGetValue(k, out var kvalue))
            {
                var mappedValue = invoker.Call(thisArg, kvalue, k);
                a.CreateDataPropertyOrThrow(k, mappedValue);
            }
        }
        invoker.Return();
        return a.Target;
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-array.prototype.flat
    /// </summary>
    [JsFunction(Length = 0, FastCall = true)]
    private JsValue Flat(JsValue thisObject, JsValue arg0)
    {
        var operations = ArrayOperations.For(_realm, thisObject, forWrite: false);
        var sourceLen = operations.GetLongLength();
        double depthNum = 1;
        var depth = arg0;
        if (!depth.IsUndefined())
        {
            depthNum = TypeConverter.ToIntegerOrInfinity(depth);
        }

        if (depthNum < 0)
        {
            depthNum = 0;
        }

        if (thisObject is JsArray { CanUseFastAccess: true } jsArray
            && !jsArray.HasOwnProperty(CommonProperties.Constructor))
        {
            // ArraySpeciesCreate would provably return a plain array; accumulate into a
            // pooled buffer and materialize an exact-size result instead.
            var builder = new JsValueListBuilder((int) System.Math.Min(sourceLen, 1024));
            try
            {
                FlattenIntoArrayDense(ref builder, operations, sourceLen, depthNum);
                return _realm.Intrinsics.Array.ConstructFromBuilder(ref builder);
            }
            finally
            {
                builder.Dispose();
            }
        }

        var A = _realm.Intrinsics.Array.ArraySpeciesCreate(operations.Target, 0);
        FlattenIntoArray(A, operations, sourceLen, 0, depthNum);
        return A;
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-array.prototype.flatmap
    /// </summary>
    [JsFunction(Length = 1, FastCall = true)]
    private JsValue FlatMap(JsValue thisObject, JsValue arg0, JsValue arg1)
    {
        var O = ArrayOperations.For(_realm, thisObject, forWrite: false);
        var mapperFunction = arg0;
        var thisArg = arg1;

        var sourceLen = O.GetLongLength();

        if (!mapperFunction.HasCall)
        {
            Throw.TypeError(_realm, "mapperFunction is not a function");
        }

        if (thisObject is JsArray { CanUseFastAccess: true } jsArray
            && !jsArray.HasOwnProperty(CommonProperties.Constructor))
        {
            var builder = new JsValueListBuilder((int) System.Math.Min(sourceLen, 1024));
            try
            {
                FlattenIntoArrayDense(ref builder, O, sourceLen, 1, (ICallable) mapperFunction, thisArg);
                return _realm.Intrinsics.Array.ConstructFromBuilder(ref builder);
            }
            finally
            {
                builder.Dispose();
            }
        }

        var A = _realm.Intrinsics.Array.ArraySpeciesCreate(O.Target, 0);
        FlattenIntoArray(A, O, sourceLen, 0, 1, (ICallable) mapperFunction, thisArg);
        return A;
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-flattenintoarray
    /// </summary>
    private ulong FlattenIntoArray(
        ObjectInstance target,
        ArrayOperations source,
        ulong sourceLen,
        ulong start,
        double depth,
        ICallable? mapperFunction = null,
        JsValue? thisArg = null)
    {
        _engine._stackGuard.EnsureNativeStackHeadroom();

        var targetIndex = start;
        ulong sourceIndex = 0;

        var invoker = mapperFunction is not null
            ? CallbackInvoker.Rent(_engine, mapperFunction, 3, source.Target)
            : default;

        while (sourceIndex < sourceLen)
        {
            if (sourceIndex > 0 && sourceIndex % ConstraintCheckInterval == 0)
            {
                _engine.Constraints.Check();
            }

            var exists = source.HasProperty(sourceIndex);
            if (exists)
            {
                var element = source.Get(sourceIndex);
                if (mapperFunction is not null)
                {
                    element = invoker.Call(thisArg ?? Undefined, element, JsNumber.Create(sourceIndex));
                }

                var shouldFlatten = false;
                if (depth > 0)
                {
                    shouldFlatten = element.IsSpecArray();
                }

                if (shouldFlatten)
                {
                    var newDepth = double.IsPositiveInfinity(depth)
                        ? depth
                        : depth - 1;

                    var objectInstance = (ObjectInstance) element;
                    var elementLen = objectInstance.LengthOfArrayLike();
                    targetIndex = FlattenIntoArray(target, ArrayOperations.For(objectInstance, forWrite: false), elementLen, targetIndex, newDepth);
                }
                else
                {
                    if (targetIndex >= NumberConstructor.MaxSafeInteger)
                    {
                        Throw.TypeError(_realm, "Invalid array length");
                    }

                    target.CreateDataPropertyOrThrow(targetIndex, element);
                    targetIndex += 1;
                }
            }

            sourceIndex++;
        }

        invoker.Return();

        return targetIndex;
    }

    /// <summary>
    /// <see cref="FlattenIntoArray"/> variant for a provably plain array result: appends
    /// into the pooled builder instead of writing per element through the target object.
    /// The textual structure is kept parallel to the generic variant; the target index is
    /// implicit in the builder length and holes are skipped per spec (the exists check),
    /// so the MaxSafeInteger target-index guard has no int-bounded equivalent here.
    /// </summary>
    private void FlattenIntoArrayDense(
        ref JsValueListBuilder builder,
        ArrayOperations source,
        ulong sourceLen,
        double depth,
        ICallable? mapperFunction = null,
        JsValue? thisArg = null)
    {
        _engine._stackGuard.EnsureNativeStackHeadroom();

        ulong sourceIndex = 0;

        var invoker = mapperFunction is not null
            ? CallbackInvoker.Rent(_engine, mapperFunction, 3, source.Target)
            : default;

        try
        {
            while (sourceIndex < sourceLen)
            {
                if (sourceIndex > 0 && sourceIndex % ConstraintCheckInterval == 0)
                {
                    _engine.Constraints.Check();
                }

                var exists = source.HasProperty(sourceIndex);
                if (exists)
                {
                    var element = source.Get(sourceIndex);
                    if (mapperFunction is not null)
                    {
                        element = invoker.Call(thisArg ?? Undefined, element, JsNumber.Create(sourceIndex));
                    }

                    var shouldFlatten = false;
                    if (depth > 0)
                    {
                        shouldFlatten = element.IsSpecArray();
                    }

                    if (shouldFlatten)
                    {
                        var newDepth = double.IsPositiveInfinity(depth)
                            ? depth
                            : depth - 1;

                        var objectInstance = (ObjectInstance) element;
                        var elementLen = objectInstance.LengthOfArrayLike();
                        FlattenIntoArrayDense(ref builder, ArrayOperations.For(objectInstance, forWrite: false), elementLen, newDepth);
                    }
                    else
                    {
                        builder.Add(element);
                    }
                }

                sourceIndex++;
            }
        }
        finally
        {
            invoker.Return();
        }
    }

    [JsFunction(Length = 1, FastCall = true)]
    private JsValue ForEach(JsValue thisObject, JsValue arg0, JsValue arg1)
    {
        var callbackfn = arg0;
        var thisArg = arg1;

        var o = ArrayOperations.For(_realm, thisObject, forWrite: false);
        var len = o.GetLongLength();

        var callable = GetCallable(callbackfn);

        var invoker = CallbackInvoker.Rent(_engine, callable, 3, o.Target);
        for (ulong k = 0; k < len; k++)
        {
            if (k > 0 && k % ConstraintCheckInterval == 0)
            {
                _engine.Constraints.Check();
            }

            if (o.TryGetValue(k, out var kvalue))
            {
                invoker.Call(thisArg, kvalue, k);
            }
        }
        invoker.Return();

        return Undefined;
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-array.prototype.includes
    /// </summary>
    [JsFunction(Length = 1, FastCall = true)]
    private JsValue Includes(JsValue thisObject, JsValue arg0, JsValue arg1)
    {
        var o = ArrayOperations.For(_realm, thisObject, forWrite: false);
        var len = (long) o.GetLongLength();

        if (len == 0)
        {
            return JsBoolean.False;
        }

        var searchElement = arg0;
        var fromIndex = arg1;

        long k = 0;
        var n = TypeConverter.ToIntegerOrInfinity(fromIndex);
        if (double.IsPositiveInfinity(n))
        {
            return JsBoolean.False;
        }
        else if (double.IsNegativeInfinity(n))
        {
            n = 0;
        }
        else if (n >= 0)
        {
            // `fromIndex` is an unbounded integral Number: step 8 sets k to it as-is and step 10 loops
            // `while k < len`, so anything at or past len simply has nothing left to scan. Answering
            // that *before* narrowing is what makes it safe — an out-of-range double-to-long conversion
            // saturates to long.MaxValue on .NET Core (and is unspecified on .NET Framework), and the
            // low 32 bits of that are -1, which the dense scan below would use as an array index.
            if (n >= len)
            {
                return JsBoolean.False;
            }

            k = (long) n;
        }
        else
        {
            // step 9 clamps a negative fromIndex to 0, and the same narrowing hazard applies, so the
            // clamp has to be decided in double arithmetic too
            k = n <= -len ? 0 : len + (long) n;
        }

        // Fast path: dense JsArray scan avoids the per-element virtual call through ArrayOperations.Get.
        if (thisObject is JsArray { CanUseFastAccess: true } fast && fast._dense is { } dense)
        {
            var actualLen = (int) System.Math.Min((uint) dense.Length, (uint) len);
            for (var i = (int) k; i < actualLen; i++)
            {
                var v = dense[i];
                // Holes count as undefined for Includes.
                v ??= Undefined;
                if (SameValueZeroComparer.Equals(v, searchElement))
                {
                    return JsBoolean.True;
                }
            }
            // Trailing positions beyond _dense are holes => undefined.
            if (actualLen < len && SameValueZeroComparer.Equals(Undefined, searchElement))
            {
                return JsBoolean.True;
            }
            return JsBoolean.False;
        }

        while (k < len)
        {
            if (k > 0 && k % ConstraintCheckInterval == 0)
            {
                _engine.Constraints.Check();
            }

            var value = o.Get((ulong) k);
            if (SameValueZeroComparer.Equals(value, searchElement))
            {
                return true;
            }
            k++;
        }
        return false;
    }

    [JsFunction(Length = 1, FastCall = true)]
    private JsValue Some(JsValue thisObject, JsValue arg0, JsValue arg1)
    {
        var target = TypeConverter.ToObject(_realm, thisObject);
        return target.FindWithCallback(arg0, arg1, out _, out _, false);
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-array.prototype.every
    /// </summary>
    [JsFunction(Length = 1, FastCall = true)]
    private JsValue Every(JsValue thisObject, JsValue arg0, JsValue arg1)
    {
        var o = ArrayOperations.For(_realm, thisObject, forWrite: false);
        ulong len = o.GetLongLength();

        var callbackfn = arg0;
        var thisArg = arg1;
        // Step 3 rejects an uncallable callback before the iteration starts, so an empty array is no
        // reason to skip it: `[].every(null)` is a TypeError, not a vacuous `true`. Every sibling
        // (some/forEach/map/filter/find*/reduce*) already validates ahead of its own length check.
        var callable = GetCallable(callbackfn);

        if (len == 0)
        {
            return JsBoolean.True;
        }

        var invoker = CallbackInvoker.Rent(_engine, callable, 3, o.Target);
        for (uint k = 0; k < len; k++)
        {
            if (k > 0 && k % ConstraintCheckInterval == 0)
            {
                _engine.Constraints.Check();
            }

            if (o.TryGetValue(k, out var kvalue))
            {
                var testResult = invoker.Call(thisArg, kvalue, k);
                if (!TypeConverter.ToBoolean(testResult))
                {
                    invoker.Return();
                    return JsBoolean.False;
                }
            }
        }
        invoker.Return();

        return JsBoolean.True;
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-array.prototype.indexof
    /// </summary>
    [JsFunction(Length = 1, FastCall = true)]
    private JsValue IndexOf(JsValue thisObject, JsValue arg0, JsValue arg1)
    {
        var o = ArrayOperations.For(_realm, thisObject, forWrite: false);
        var len = o.GetLongLength();
        if (len == 0)
        {
            return -1;
        }

        // An absent fromIndex and an explicit `undefined` both coerce to 0 (step 4 is
        // ToIntegerOrInfinity, and ToNumber(undefined) is NaN, which it maps to +0), so reading the
        // argument positionally keeps the answer the branch on arguments.Length gave.
        var startIndex = TypeConverter.ToIntegerOrInfinity(arg1);

        if (startIndex > ArrayOperations.MaxArrayLikeLength)
        {
            return JsNumber.IntegerNegativeOne;
        }

        ulong k;
        if (startIndex < 0)
        {
            var abs = System.Math.Abs(startIndex);
            ulong temp = len - (uint) abs;
            if (abs > len || temp < 0)
            {
                temp = 0;
            }

            k = temp;
        }
        else
        {
            k = (ulong) startIndex;
        }

        if (k >= len)
        {
            return -1;
        }

        ulong smallestIndex = o.GetSmallestIndex(len);
        if (smallestIndex > k)
        {
            k = smallestIndex;
        }

        var searchElement = arg0;

        // Fast path: dense JsArray scan avoids the per-element HasProperty + Get virtual call pair.
        if (thisObject is JsArray { CanUseFastAccess: true } fast && fast._dense is { } dense)
        {
            var actualLen = (int) System.Math.Min((uint) dense.Length, (uint) len);

            // IsStrictlyEqual of an object is identity (https://tc39.es/ecma262/#sec-isstrictlyequal step 2 ->
            // SameValueNonNumber step 7), so searching for one needs no virtual Equals per element. Searching
            // an array of DOM nodes for a node is how axe-core deduplicates, and this loop is the scan. Not for
            // a type whose Equals says more than identity: two ObjectWrappers of one CLR object are ===. An
            // element of such a type compares itself to an identity-equal search value by identity too.
            if (searchElement is ObjectInstance { EqualityIsIdentity: true })
            {
                for (var i = (int) k; i < actualLen; i++)
                {
                    if (ReferenceEquals(dense[i], searchElement))
                    {
                        return JsNumber.Create((uint) i);
                    }
                }

                return JsNumber.IntegerNegativeOne;
            }

            for (var i = (int) k; i < actualLen; i++)
            {
                var v = dense[i];
                if (v is not null && v.Equals(searchElement))
                {
                    return JsNumber.Create((uint) i);
                }
            }
            return JsNumber.IntegerNegativeOne;
        }

        for (; k < len; k++)
        {
            if (k % ConstraintCheckInterval == 0)
            {
                _engine.Constraints.Check();
            }

            var kPresent = o.HasProperty(k);
            if (kPresent)
            {
                var elementK = o.Get(k);
                if (elementK == searchElement)
                {
                    return k;
                }
            }
        }

        return -1;
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-array.prototype.find
    /// </summary>
    [JsFunction(Length = 1, FastCall = true)]
    private JsValue Find(JsValue thisObject, JsValue arg0, JsValue arg1)
    {
        var target = TypeConverter.ToObject(_realm, thisObject);
        target.FindWithCallback(arg0, arg1, out _, out var value, visitUnassigned: true);
        return value;
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-array.prototype.findindex
    /// </summary>
    [JsFunction(Length = 1, FastCall = true)]
    private JsValue FindIndex(JsValue thisObject, JsValue arg0, JsValue arg1)
    {
        var target = TypeConverter.ToObject(_realm, thisObject);
        if (target.FindWithCallback(arg0, arg1, out var index, out _, visitUnassigned: true))
        {
            return index;
        }
        return -1;
    }

    [JsFunction(Length = 1)]
    private JsValue FindLast(JsValue thisObject, JsCallArguments arguments)
    {
        var target = TypeConverter.ToObject(_realm, thisObject);
        target.FindWithCallback(arguments.At(0), arguments.At(1), out _, out var value, visitUnassigned: true, fromEnd: true);
        return value;
    }

    [JsFunction(Length = 1)]
    private JsValue FindLastIndex(JsValue thisObject, JsCallArguments arguments)
    {
        var target = TypeConverter.ToObject(_realm, thisObject);
        if (target.FindWithCallback(arguments.At(0), arguments.At(1), out var index, out _, visitUnassigned: true, fromEnd: true))
        {
            return index;
        }
        return -1;
    }

    /// <summary>
    /// https://tc39.es/proposal-relative-indexing-method/#sec-array-prototype-additions
    /// </summary>
    [JsFunction(Length = 1, FastCall = true)]
    private JsValue At(JsValue thisObject, JsValue arg0)
    {
        var target = TypeConverter.ToObject(_realm, thisObject);
        // At most 2^53 - 1, so signed and exact in the double arithmetic below.
        var len = (long) target.LengthOfArrayLike();
        var relativeIndex = TypeConverter.ToInteger(arg0);

        long actualIndex;
        if (relativeIndex < 0)
        {
            actualIndex = (long) (len + relativeIndex);
        }
        else
        {
            actualIndex = (long) relativeIndex;
        }

        if (actualIndex < 0 || actualIndex >= len)
        {
            return Undefined;
        }

        return target.Get((ulong) actualIndex);
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-array.prototype.splice
    /// </summary>
    [JsFunction(Length = 2)]
    private JsValue Splice(JsValue thisObject, JsCallArguments arguments)
    {
        var start = arguments.At(0);
        var deleteCount = arguments.At(1);

        var obj = TypeConverter.ToObject(_realm, thisObject);
        var o = ArrayOperations.For(_realm, obj, forWrite: true);
        var len = o.GetLongLength();
        var relativeStart = TypeConverter.ToInteger(start);

        ulong actualStart;
        if (relativeStart < 0)
        {
            actualStart = (ulong) System.Math.Max(len + relativeStart, 0);
        }
        else
        {
            actualStart = (ulong) System.Math.Min(relativeStart, len);
        }

        var items = System.Array.Empty<JsValue>();
        ulong insertCount;
        ulong actualDeleteCount;
        if (arguments.Length == 0)
        {
            insertCount = 0;
            actualDeleteCount = 0;
        }
        else if (arguments.Length == 1)
        {
            insertCount = 0;
            actualDeleteCount = len - actualStart;
        }
        else
        {
            insertCount = (ulong) (arguments.Length - 2);
            var dc = TypeConverter.ToInteger(deleteCount);
            actualDeleteCount = (ulong) System.Math.Min(System.Math.Max(dc, 0), len - actualStart);

            items = [];
            if (arguments.Length > 2)
            {
                items = new JsValue[arguments.Length - 2];
                System.Array.Copy(arguments, 2, items, 0, items.Length);
            }
        }

        if (len + insertCount - actualDeleteCount > ArrayOperations.MaxArrayLikeLength)
        {
            Throw.TypeError(_realm, "Invalid array length");
        }

        var instance = _realm.Intrinsics.Array.ArraySpeciesCreate(obj, actualDeleteCount);
        var a = ArrayOperations.For(instance, forWrite: true);

        // Fast path: dense JsArray with default prototype, fits in uint, and the result array
        // is also a fresh dense JsArray we can fill via Array.Copy. Replaces three O(n) loops
        // (capture deleted, shift tail, write inserts) with up to three Array.Copy calls.
        // Growing the array, moving an element into a hole and filling the result create properties, so a
        // non-extensible array on either side takes the loops, which refuse it.
        if (len + (ulong) items.Length <= uint.MaxValue
            && actualStart <= uint.MaxValue && actualDeleteCount <= uint.MaxValue
            && o.Target is JsArray { Extensible: true } jsArr && jsArr._dense is { } srcDense && jsArr.CanUseFastAccess
            && a.Target is JsArray { Extensible: true } resultArr && resultArr._dense is not null)
        {
            var startU = (uint) actualStart;
            var deleteU = (uint) actualDeleteCount;
            var insertU = (uint) items.Length;
            var lenU = (uint) len;
            var newLenU = (uint) (len - actualDeleteCount + (ulong) items.Length);

            // 1. Copy deleted slots into the result array.
            if (deleteU > 0)
            {
                resultArr.EnsureCapacity(deleteU);
                var availableInSource = startU < (uint) srcDense.Length
                    ? System.Math.Min(deleteU, (uint) srcDense.Length - startU)
                    : 0u;
                if (availableInSource > 0)
                {
                    System.Array.Copy(srcDense, startU, resultArr._dense!, 0, availableInSource);
                }
            }
            resultArr.SetLength(deleteU);

            // 2. Shift the tail to its new position.
            var tailStart = startU + deleteU;
            var tailCount = lenU - tailStart;
            if (tailCount > 0 && insertU != deleteU)
            {
                jsArr.TryMoveDenseRange(sourceIndex: tailStart, destIndex: startU + insertU, count: tailCount);
            }

            // 3. Clear stale slots when shrinking.
            if (newLenU < lenU)
            {
                jsArr.ClearDenseRange(newLenU, lenU - newLenU);
            }

            // 4. Write the inserted items. Amortized grow for the case where step 2 didn't
            // run (insertU == deleteU or tailCount == 0) yet we still need write capacity.
            if (insertU > 0)
            {
                jsArr.EnsureCapacityAmortized(startU + insertU);
                for (uint k = 0; k < insertU; k++)
                {
                    jsArr._dense![startU + k] = items[(int) k];
                }
            }

            jsArr.SetLength(newLenU);
            return resultArr;
        }

        for (uint k = 0; k < actualDeleteCount; k++)
        {
            if (k > 0 && k % ConstraintCheckInterval == 0)
            {
                _engine.Constraints.Check();
            }

            var index = actualStart + k;
            if (o.HasProperty(index))
            {
                var fromValue = o.Get(index);
                a.CreateDataPropertyOrThrow(k, fromValue);
            }
        }
        a.SetLength((uint) actualDeleteCount);

        var length = len - actualDeleteCount + (uint) items.Length;
        o.EnsureCapacity(length);
        if ((ulong) items.Length < actualDeleteCount)
        {
            for (ulong k = actualStart; k < len - actualDeleteCount; k++)
            {
                if (k % ConstraintCheckInterval == 0)
                {
                    _engine.Constraints.Check();
                }

                var from = k + actualDeleteCount;
                var to = k + (ulong) items.Length;
                if (o.HasProperty(from))
                {
                    var fromValue = o.Get(from);
                    // https://tc39.es/ecma262/#sec-array.prototype.splice step 15.b.iv is the throwing
                    // Set, exactly as the growing branch below already performs.
                    o.Set(to, fromValue, throwOnError: true);
                }
                else
                {
                    o.DeletePropertyOrThrow(to);
                }
            }

            for (var k = len; k > len - actualDeleteCount + (ulong) items.Length; k--)
            {
                if (k % ConstraintCheckInterval == 0)
                {
                    _engine.Constraints.Check();
                }

                o.DeletePropertyOrThrow(k - 1);
            }
        }
        else if ((ulong) items.Length > actualDeleteCount)
        {
            for (var k = len - actualDeleteCount; k > actualStart; k--)
            {
                if (k % ConstraintCheckInterval == 0)
                {
                    _engine.Constraints.Check();
                }

                var from = k + actualDeleteCount - 1;
                var to = k + (ulong) items.Length - 1;
                if (o.HasProperty(from))
                {
                    var fromValue = o.Get(from);
                    o.Set(to, fromValue, throwOnError: true);
                }
                else
                {
                    o.DeletePropertyOrThrow(to);
                }
            }
        }

        for (uint k = 0; k < items.Length; k++)
        {
            var e = items[k];
            o.Set(k + actualStart, e, throwOnError: true);
        }

        o.SetLength(length);
        return a.Target;
    }

    /// <summary>
    /// /https://tc39.es/ecma262/#sec-array.prototype.unshift
    /// </summary>
    [JsFunction(Length = 1)]
    private JsValue Unshift(JsValue thisObject, JsCallArguments arguments)
    {
        var o = ArrayOperations.For(_realm, thisObject, forWrite: true);
        var len = o.GetLongLength();
        var argCount = (uint) arguments.Length;

        if (len + argCount > ArrayOperations.MaxArrayLikeLength)
        {
            Throw.TypeError(_realm, "Invalid array length");
        }

        // Fast path: dense JsArray with default prototype — bulk Array.Copy right by argCount
        // then write the new front slots, instead of O(n) per-element Set/HasProperty. Extensible,
        // because every unshift creates a property.
        if (argCount > 0 && len <= uint.MaxValue && o.Target is JsArray { Extensible: true } jsArr
            && jsArr._dense is not null && jsArr.CanUseFastAccess
            && len + argCount <= ArrayInstance.MaxDenseArrayLengthInternal)
        {
            var lenU = (uint) len;
            var newLenU = lenU + argCount;
            // Amortized grow so back-to-back unshift loops don't incur O(N²) Array.Resize work
            // (matches the doubling growth that the slow path's per-element Set() relies on).
            jsArr.EnsureCapacityAmortized(newLenU);
            if (lenU > 0)
            {
                System.Array.Copy(jsArr._dense!, 0, jsArr._dense!, argCount, lenU);
            }
            for (uint j = 0; j < argCount; j++)
            {
                jsArr._dense![j] = arguments[(int) j];
            }
            jsArr.SetLength(newLenU);
            return newLenU;
        }

        if (argCount == 0)
        {
            // the move and the front writes run only "If argCount > 0"; otherwise just Set(O, "length", len, true)
            o.SetLength(len);
            return len;
        }

        // only prepare for larger if we cannot rely on default growth algorithm
        if (len + argCount > 2 * len)
        {
            o.EnsureCapacity(len + argCount);
        }

        var minIndex = o.GetSmallestIndex(len);
        for (var k = len; k > minIndex; k--)
        {
            if (k % ConstraintCheckInterval == 0)
            {
                _engine.Constraints.Check();
            }

            var from = k - 1;
            var to = k + argCount - 1;
            if (o.TryGetValue(from, out var fromValue))
            {
                o.Set(to, fromValue, updateLength: false);
            }
            else
            {
                o.DeletePropertyOrThrow(to);
            }
        }

        for (uint j = 0; j < argCount; j++)
        {
            o.Set(j, arguments[j], updateLength: false);
        }

        o.SetLength(len + argCount);
        return len + argCount;
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-array.prototype.sort
    /// </summary>
    [JsFunction(Length = 1, FastCall = true)]
    private JsValue Sort(JsValue thisObject, JsValue arg0)
    {
        var obj = ArrayOperations.For(_realm, thisObject, forWrite: true);
        var compareFn = GetCompareFunction(arg0);

        var len = obj.GetLongLength();
        if (len <= 1)
        {
            return obj.Target;
        }

        // capacity capped to a sane upper bound so a 1e9-length sparse array doesn't preallocate everything
        var items = new List<JsValue>((int) System.Math.Min(1024UL, len));

        // The list holds the elements that are present, so it can only pass MaxArraySize when "length" does; a longer
        // array-like that is sparse sorts as it always did (sebastienros/jint#4520). A default engine, and an array
        // within the limit, test one local per present element.
        var maxItems = _engine._hasMaxArraySize && len > _engine.Options.Constraints.MaxArraySize
            ? _engine.Options.Constraints.MaxArraySize
            : ulong.MaxValue;

        for (ulong k = 0; k < len; ++k)
        {
            if (k > 0 && k % ConstraintCheckInterval == 0)
            {
                _engine.Constraints.Check();
            }

            if (obj.TryGetValue(k, out var kValue))
            {
                if ((ulong) items.Count >= maxItems)
                {
                    ArrayInstance.ThrowMaximumArraySizeReachedException(_engine, (ulong) items.Count + 1);
                }

                items.Add(kValue);
            }
        }

        var itemCount = items.Count;

        // don't eat inner exceptions
        try
        {
            if (compareFn is null)
            {
                SortByCachedStringKeys(items);
            }
            else
            {
                var comparer = ArrayComparer.WithFunction(_engine, compareFn);
                // StableOrder, not List<T>.Sort: the spec has required stability since ES2019, and the
                // sort must terminate however inconsistent the script's comparison function is. See
                // SortExtensions.StableOrder.
                items = items.StableOrder(comparer).ToList();
            }

            for (uint j = 0; j < itemCount; j++)
            {
                if (j > 0 && j % ConstraintCheckInterval == 0)
                {
                    _engine.Constraints.Check();
                }

                obj.Set(j, items[(int) j], updateLength: false, throwOnError: true);
            }

            // Holes (TryGetValue returned false) only need clearing when the input had holes.
            for (uint j = (uint) itemCount; j < len; ++j)
            {
                if (j % ConstraintCheckInterval == 0)
                {
                    _engine.Constraints.Check();
                }

                obj.DeletePropertyOrThrow(j);
            }
        }
        catch (InvalidOperationException e)
        {
            throw e.InnerException ?? e;
        }

        return obj.Target;
    }

    /// <summary>
    /// Default ECMA Array.prototype.sort path: SortCompare coerces both operands via ToString
    /// per comparison, which is O(n log n) ToString allocations. Cache the coerced key once per
    /// element (Schwartzian transform), then sort indices stably (tiebreak by original index).
    /// </summary>
    private void SortByCachedStringKeys(List<JsValue> items)
    {
        var itemCount = items.Count;
        if (itemCount <= 1)
        {
            return;
        }

        var keys = new string?[itemCount];
        for (var i = 0; i < itemCount; i++)
        {
            // ToString coercion per element can be costly; check constraints periodically.
            if (i > 0 && i % ConstraintCheckInterval == 0)
            {
                _engine.Constraints.Check();
            }

            var v = items[i];
            // Spec: undefined elements sort to the end and are not coerced via ToString.
            keys[i] = v.IsUndefined() ? null : TypeConverter.ToString(v);
        }

        var indices = new int[itemCount];
        for (var i = 0; i < itemCount; i++)
        {
            indices[i] = i;
        }

        System.Array.Sort(indices, new CachedStringKeyComparer(keys));

        // Apply permutation via a temp buffer; cycle-permute would avoid the allocation but adds risk.
        var sorted = new JsValue[itemCount];
        for (var i = 0; i < itemCount; i++)
        {
            sorted[i] = items[indices[i]];
        }
        for (var i = 0; i < itemCount; i++)
        {
            items[i] = sorted[i];
        }
    }

    private sealed class CachedStringKeyComparer : IComparer<int>
    {
        private readonly string?[] _keys;
        public CachedStringKeyComparer(string?[] keys) => _keys = keys;
        public int Compare(int a, int b)
        {
            var ka = _keys[a];
            var kb = _keys[b];
            // undefined sorts to the end (spec: SortCompare returns 1 if x is undefined, -1 if y is)
            if (ka is null)
            {
                if (kb is null)
                {
                    return a - b; // tiebreak by original index for stability
                }
                return 1;
            }
            if (kb is null)
            {
                return -1;
            }
            var c = string.CompareOrdinal(ka, kb);
            return c != 0 ? c : a - b; // tiebreak by original index for stability
        }
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-array.prototype.slice
    /// </summary>
    [JsFunction(Length = 2, FastCall = true)]
    private JsValue Slice(JsValue thisObject, JsValue arg0, JsValue arg1)
    {
        var start = arg0;
        var end = arg1;

        var o = ArrayOperations.For(_realm, thisObject, forWrite: false);
        var len = o.GetLongLength();

        // Step 3, k = ? ToClampedIndex(start, len) (https://tc39.es/ecma262/#sec-toclampedindex): start is
        // converted once, and a non-negative start clamps the value already converted.
        var relativeStart = TypeConverter.ToInteger(start);
        ulong k;
        if (relativeStart < 0)
        {
            k = (ulong) System.Math.Max(len + relativeStart, 0);
        }
        else
        {
            k = (ulong) System.Math.Min(relativeStart, len);
        }

        ulong final;
        if (end.IsUndefined())
        {
            final = (ulong) TypeConverter.ToNumber(len);
        }
        else
        {
            double relativeEnd = TypeConverter.ToInteger(end);
            if (relativeEnd < 0)
            {
                final = (ulong) System.Math.Max(len + relativeEnd, 0);
            }
            else
            {
                final = (ulong) System.Math.Min(relativeEnd, len);
            }
        }

        // Step 9 hands count to ArraySpeciesCreate unchanged; see the note in Map for why the
        // RangeError of https://tc39.es/ecma262/#sec-arraycreate cannot be raised ahead of it.
        var length = final > k ? final - k : 0UL;
        var a = _realm.Intrinsics.Array.ArraySpeciesCreate(TypeConverter.ToObject(_realm, thisObject), length);
        // A JsArray source caps len -- and so both k and final -- at 2^32-1, so the copy's uint
        // arguments are in range on this lane whatever the generic one above had to allow for. A species
        // result that is not extensible takes the slower path, which refuses to add to it.
        if (thisObject is JsArray ai && a is JsArray { Extensible: true } a2)
        {
            a2.CopySlice(ai, (uint) k, (uint) length);
        }
        else
        {
            // slower path
            var operations = ArrayOperations.For(a, forWrite: true);
            ulong n = 0;
            for (; k < final; k++, n++)
            {
                if (n > 0 && n % ConstraintCheckInterval == 0)
                {
                    _engine.Constraints.Check();
                }

                if (o.TryGetValue(k, out var kValue))
                {
                    operations.CreateDataPropertyOrThrow(n, kValue);
                }
            }

            // Step 12: Perform ? Set(A, "length", n, true). Only CreateDataPropertyOrThrow grows an
            // array's length, so a trailing hole -- and any species result that is not an array at all --
            // is left with the wrong length without this.
            operations.SetLength(n);
        }
        return a;
    }

    [JsFunction(FastCall = true)]
    private JsValue Shift(JsValue thisObject)
    {
        var o = ArrayOperations.For(_realm, thisObject, forWrite: true);
        var len = o.GetLongLength();
        if (len == 0)
        {
            o.SetLength(0);
            return Undefined;
        }

        // Fast path: dense JsArray with default prototype — single Array.Copy left by 1
        // replaces O(n) per-element Set/HasProperty calls. Extensible, because moving an element
        // into a hole creates a property.
        if (o.Target is JsArray { Extensible: true } jsArr && jsArr._dense is { } dense && jsArr.CanUseFastAccess)
        {
            // An array exotic object caps its own "length" at 2^32-1, so LengthOfArrayLike of one is
            // always an index. The narrowing is safe inside this guard and nowhere outside it.
            var indexLen = (uint) len;
            var first = (indexLen <= (uint) dense.Length ? dense[0] : null) ?? Undefined;
            jsArr.TryMoveDenseRange(sourceIndex: 1, destIndex: 0, count: indexLen - 1);
            jsArr.ClearDenseRange(indexLen - 1, 1);
            jsArr.SetLength((ulong) (indexLen - 1));
            return first;
        }

        var firstSlow = o.Get(0);
        for (ulong k = 1; k < len; k++)
        {
            if (k % ConstraintCheckInterval == 0)
            {
                _engine.Constraints.Check();
            }

            var to = k - 1;
            if (o.TryGetValue(k, out var fromVal))
            {
                // https://tc39.es/ecma262/#sec-array.prototype.shift step 6.d.ii is
                // Perform ? Set(O, to, fromValue, true) -- a non-writable element, or a Proxy set trap
                // answering false, has to surface as a TypeError in both modes rather than be dropped.
                o.Set(to, fromVal, throwOnError: true);
            }
            else
            {
                o.DeletePropertyOrThrow(to);
            }
        }

        o.DeletePropertyOrThrow(len - 1);
        o.SetLength(len - 1);

        return firstSlow;
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-array.prototype.reverse
    /// </summary>
    [JsFunction(FastCall = true)]
    private JsValue Reverse(JsValue thisObject)
    {
        var o = ArrayOperations.For(_realm, thisObject, forWrite: true);
        var len = o.GetLongLength();

        // Fast path: reverse the dense backing store in place instead of paying two HasProperty and
        // up to two Set/Delete calls per swapped pair. Only a fully populated range qualifies — a
        // hole makes the spec create and delete properties, which the swap below cannot express — so
        // a single missing element falls through to the generic path. Span.Reverse is vectorized
        // where the runtime supports it.
        if (o.Target is JsArray { CanUseFastAccess: true } fast
            && fast._dense is { } dense
            && len <= (ulong) dense.Length)
        {
            var count = (int) len;
            if (System.Array.IndexOf(dense, null, 0, count) < 0)
            {
                dense.AsSpan(0, count).Reverse();
                return fast;
            }
        }

        var middle = (ulong) System.Math.Floor(len / 2.0);
        uint lower = 0;
        while (lower != middle)
        {
            var upper = len - lower - 1;

            var lowerExists = o.HasProperty(lower);
            var lowerValue = lowerExists ? o.Get(lower) : null;

            var upperExists = o.HasProperty(upper);
            var upperValue = upperExists ? o.Get(upper) : null;

            if (lowerExists && upperExists)
            {
                o.Set(lower, upperValue!, throwOnError: true);
                o.Set(upper, lowerValue!, throwOnError: true);
            }

            if (!lowerExists && upperExists)
            {
                o.Set(lower, upperValue!, throwOnError: true);
                o.DeletePropertyOrThrow(upper);
            }

            if (lowerExists && !upperExists)
            {
                o.DeletePropertyOrThrow(lower);
                o.Set(upper, lowerValue!, throwOnError: true);
            }

            lower++;

            // Check constraints periodically to prevent long-running operations
            if (lower > 0 && lower % ConstraintCheckInterval == 0)
            {
                _engine.Constraints.Check();
            }
        }

        return o.Target;
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-array.prototype.join
    /// </summary>
    [JsFunction(Length = 1, FastCall = true)]
    private JsValue Join(JsValue thisObject, JsValue arg0)
    {
        _engine._stackGuard.EnsureNativeStackHeadroom();

        var separator = arg0;
        var o = ArrayOperations.For(_realm, thisObject, forWrite: false);
        var len = o.GetLongLength();

        var sep = TypeConverter.ToString(separator.IsUndefined() ? JsString.CommaString : separator);

        // as per the spec, this has to be called after ToString(separator)
        if (len == 0)
        {
            return JsString.Empty;
        }

        if (!_joinStack.TryEnter(thisObject))
        {
            return JsString.Empty;
        }

        static string StringFromJsValue(JsValue value)
        {
            return value.IsNullOrUndefined()
                ? ""
                : TypeConverter.ToString(value);
        }

        // try/finally so a Constraints.Check() throw inside the loop cannot leak the entry on the
        // long-lived join stack (which would corrupt cyclic-join detection for later calls).
        try
        {
            var s = StringFromJsValue(o.Get(0));
            if (len == 1)
            {
                return s;
            }

            using var sb = new ValueStringBuilder();
            sb.Append(s);

            // Hoisted out of the loop: the separator is fixed for the whole join, so its emptiness was
            // being re-decided with a string comparison once per element. A single-character separator
            // — the default "," and by far the most common — then appends as a char, which keeps it in
            // a register instead of re-loading the string's length and first character every element.
            var separatorLength = sep.Length;
            var singleCharSeparator = separatorLength == 1 ? sep[0] : '\0';

            for (ulong k = 1; k < len; k++)
            {
                if (k % ConstraintCheckInterval == 0)
                {
                    _engine.Constraints.Check();
                }

                // The element is read (and coerced, which can run user code) before the separator is
                // appended so a single check covers both, and covers them before either is written:
                // appending the separator is not observable, so the reordering is not either.
                var element = StringFromJsValue(o.Get(k));
                JsString.ThrowIfLengthExceeded(_realm, (long) sb.Length + separatorLength + element.Length);

                if (separatorLength == 1)
                {
                    sb.Append(singleCharSeparator);
                }
                else if (separatorLength != 0)
                {
                    sb.Append(sep);
                }

                sb.Append(element);
            }

            return sb.ToString();
        }
        finally
        {
            _joinStack.Exit();
        }
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-array.prototype.tolocalestring
    /// </summary>
    [JsFunction]
    private JsValue ToLocaleString(JsValue thisObject, JsCallArguments arguments)
    {
        _engine._stackGuard.EnsureNativeStackHeadroom();

        const string Separator = ",";

        var array = ArrayOperations.For(_realm, thisObject, forWrite: false);
        var len = array.GetLongLength();
        if (len == 0)
        {
            return JsString.Empty;
        }

        if (!_joinStack.TryEnter(thisObject))
        {
            return JsString.Empty;
        }

        // Per ECMA-402, always pass locales and options to element's toLocaleString
        var locales = arguments.At(0);
        var options = arguments.At(1);
        var invokeArgs = new[] { locales, options };

        // try/finally so a Constraints.Check() throw inside the loop cannot leak the entry on the
        // long-lived join stack (which would corrupt cyclic-join detection for later calls).
        try
        {
            using var r = new ValueStringBuilder();
            for (ulong k = 0; k < len; k++)
            {
                if (k > 0)
                {
                    if (k % ConstraintCheckInterval == 0)
                    {
                        _engine.Constraints.Check();
                    }

                    JsString.ThrowIfLengthExceeded(_realm, (long) r.Length + Separator.Length);
                    r.Append(Separator);
                }
                // The algorithm reads every index with Get ("Let nextElement be ? Get(array, ...)"), a hole
                // included, so no HasProperty first (https://tc39.es/ecma262/#sec-array.prototype.tolocalestring).
                var nextElement = array.Get(k);
                if (!nextElement.IsNullOrUndefined())
                {
                    var s = TypeConverter.ToString(Invoke(nextElement, "toLocaleString", invokeArgs));
                    JsString.ThrowIfLengthExceeded(_realm, (long) r.Length + s.Length);
                    r.Append(s);
                }
            }

            return r.ToString();
        }
        finally
        {
            _joinStack.Exit();
        }
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-array.prototype.concat
    /// </summary>
    [JsFunction(Length = 1)]
    private JsValue Concat(JsValue thisObject, JsCallArguments arguments)
    {
        // Fast path: thisObject and every spreadable arg are CanUseFastAccess JsArrays.
        // Pre-sum total length so the output is allocated once at exact size and each source
        // can be copied via Array.Copy instead of element-by-element CreateDataPropertyOrThrow.
        if (thisObject is JsArray { CanUseFastAccess: true } thisArr
            && !thisArr.HasOwnProperty(CommonProperties.Constructor))
        {
            if (TryConcatAllJsArrayFast(thisArr, arguments, out var fastResult))
            {
                return fastResult;
            }

            // The result is still provably a plain array (same gate as the Map/Filter fast
            // paths); accumulate into a pooled buffer instead of per-element virtual writes.
            if (CanConcatWithBuilder(thisArr, arguments, out var sizeHint))
            {
                return ConcatPlainTarget(thisArr, arguments, sizeHint);
            }
        }

        var o = TypeConverter.ToObject(_realm, thisObject);
        var items = new List<JsValue>(arguments.Length + 1) { o };
        items.AddRange(arguments);

        ulong n = 0;
        var a = _realm.Intrinsics.Array.ArraySpeciesCreate(TypeConverter.ToObject(_realm, thisObject), 0);
        var aOperations = ArrayOperations.For(a, forWrite: true);
        for (var i = 0; i < items.Count; i++)
        {
            var e = items[i];
            if (e is ObjectInstance { IsConcatSpreadable: true } oi)
            {
                if (e is JsArray eArray && a is JsArray { Extensible: true } a2)
                {
                    // the length is read once, before any element: an inherited getter the copy runs can change it
                    var length = eArray.GetLength();
                    // past the last index of an array nothing has to be copied: step 6 refuses the length
                    if (n + length <= ArrayOperations.MaxArrayLength)
                    {
                        a2.CopyValues(eArray, 0, (uint) n, length);
                    }

                    n += length;
                }
                else
                {
                    var operations = ArrayOperations.For(oi, forWrite: false);
                    var len = operations.GetLongLength();

                    if (n + len > ArrayOperations.MaxArrayLikeLength)
                    {
                        Throw.TypeError(_realm, "Invalid array length");
                    }

                    for (ulong k = 0; k < len; k++)
                    {
                        if (k > 0 && k % ConstraintCheckInterval == 0)
                        {
                            _engine.Constraints.Check();
                        }

                        // Step 5.b.iv.2-3: a hole contributes no property to A, it only advances n. The
                        // existence question is asked afresh per element because the CreateDataPropertyOrThrow
                        // of an earlier one can have deleted a later one (a Proxy defineProperty trap, an
                        // array with a setter species).
                        if (operations.TryGetValue(k, out var subElement))
                        {
                            aOperations.CreateDataPropertyOrThrow(n, subElement);
                        }

                        n++;
                    }
                }
            }
            else
            {
                aOperations.CreateDataPropertyOrThrow(n, e);
                n++;
            }
        }

        // Step 6: Perform ? Set(A, "length", n, true). A plain [[DefineOwnProperty]] with the array
        // length attributes is not the same operation: it bypasses a species result's own [[Set]] and,
        // on a Proxy whose target has a configurable "length", trips the defineProperty invariant.
        aOperations.SetLength(n);

        return a;
    }

    /// <summary>
    /// JsArray sources are appended from their dense backing, so sparse-mode arrays (no
    /// backing at all) and arrays whose declared length grossly exceeds the physical
    /// backing (lazy <c>new Array(N)</c>, truncated-backing holey arrays) must stay on the
    /// CopyValues slow path, which keeps such results compact instead of materializing
    /// every hole. The +50 slack mirrors the engine's looks-sparse write heuristic.
    /// All inspected state is engine-internal, so bailing here is unobservable; the same
    /// pass sums the known JsArray lengths into a rent-size hint for the builder.
    /// Non-array spreadables read their length observably during processing, so they only
    /// count one slot here and the builder grows if they spread larger.
    /// </summary>
    private static bool CanConcatWithBuilder(JsArray thisArr, JsCallArguments arguments, out ulong sizeHint)
    {
        sizeHint = 0;

        if (thisArr._dense is null || thisArr.GetLength() > (ulong) thisArr._dense.Length + 50)
        {
            return false;
        }

        sizeHint = thisArr.GetLength();
        for (var i = 0; i < arguments.Length; i++)
        {
            if (arguments[i] is JsArray ja)
            {
                // CanUseFastAccess too: AppendConcatItem copies a null slot as a hole, which is right only while
                // nothing inherited can fill it (HasProperty in https://tc39.es/ecma262/#sec-array.prototype.concat
                // asks the prototype chain). The receiver passed that test at the call site.
                if (ja._dense is null || ja.GetLength() > (ulong) ja._dense.Length + 50 || !ja.CanUseFastAccess)
                {
                    return false;
                }

                sizeHint += ja.GetLength();
            }
            else
            {
                sizeHint++;
            }
        }

        return true;
    }

    private JsArray ConcatPlainTarget(JsArray thisArr, JsCallArguments arguments, ulong sizeHint)
    {
        var builder = new JsValueListBuilder((int) System.Math.Min(sizeHint, 1024 * 1024));
        try
        {
            AppendConcatItem(ref builder, thisArr);
            for (var i = 0; i < arguments.Length; i++)
            {
                AppendConcatItem(ref builder, arguments[i]);
            }

            return _realm.Intrinsics.Array.ConstructFromBuilder(ref builder);
        }
        finally
        {
            builder.Dispose();
        }
    }

    private void AppendConcatItem(ref JsValueListBuilder builder, JsValue e)
    {
        if (e is ObjectInstance { IsConcatSpreadable: true } oi)
        {
            if (oi is JsArray eArray)
            {
                // CanConcatWithBuilder guarantees a dense backing with at most +50 logical
                // tail; raw null entries flow through AddRange as holes, like CopyValues.
                var len = eArray.GetLength();
                var dense = eArray._dense!;
                var copyLen = (int) System.Math.Min((uint) dense.Length, len);
                builder.AddRange(dense.AsSpan(0, copyLen));
                for (var k = (uint) copyLen; k < len; k++)
                {
                    builder.AddHole();
                }
            }
            else
            {
                var operations = ArrayOperations.For(oi, forWrite: false);
                var len = operations.GetLongLength();

                if ((ulong) builder.Length + len > ArrayOperations.MaxArrayLikeLength)
                {
                    Throw.TypeError(_realm, "Invalid array length");
                }

                for (ulong k = 0; k < len; k++)
                {
                    if (k > 0 && k % ConstraintCheckInterval == 0)
                    {
                        _engine.Constraints.Check();
                    }

                    if (operations.TryGetValue(k, out var subElement))
                    {
                        builder.Add(subElement);
                    }
                    else
                    {
                        builder.AddHole();
                    }
                }
            }
        }
        else
        {
            builder.Add(e);
        }
    }

    private bool TryConcatAllJsArrayFast(JsArray thisArr, JsCallArguments arguments, out JsArray result)
    {
        result = null!;

        // CanUseFastAccess does not catch a custom @@isConcatSpreadable symbol, so we still
        // have to consult IsConcatSpreadable for each input. A sparse-mode receiver can also
        // still be fast-access; it has no dense backing to bulk-copy from.
        if (thisArr._dense is null || !thisArr.IsConcatSpreadable)
        {
            return false;
        }

        // Pre-classify each arg as spreadable-array / scalar / bail-to-slow-path so we don't
        // call IsConcatSpreadable twice (once during sizing, once during copy).
        var argInfo = arguments.Length == 0 ? null : new bool[arguments.Length];

        ulong totalLen = thisArr.GetLength();
        for (var i = 0; i < arguments.Length; i++)
        {
            var e = arguments[i];
            if (e is JsArray { CanUseFastAccess: true } ja && ja._dense is not null && ja.IsConcatSpreadable)
            {
                argInfo![i] = true;
                totalLen += ja.GetLength();
            }
            else if (e is ObjectInstance)
            {
                // Either a non-fast array, a non-array object, or a custom-symbol object.
                // Defer to slow path which handles all spreadability cases correctly.
                return false;
            }
            else
            {
                totalLen++;
            }

            if (totalLen > ArrayOperations.MaxArrayLikeLength)
            {
                Throw.TypeError(_realm, "Invalid array length");
            }
        }

        if (totalLen > int.MaxValue)
        {
            return false;
        }

        var a = _realm.Intrinsics.Array.ArrayCreate(totalLen);
        var dest = a._dense;
        if (dest is null)
        {
            return false;
        }

        uint pos = 0;

        var thisLen = thisArr.GetLength();
        if (thisLen > 0)
        {
            var src = thisArr._dense!;
            var copyLen = (int) System.Math.Min((uint) src.Length, thisLen);
            System.Array.Copy(src, 0, dest, (int) pos, copyLen);
            pos = thisLen;
        }

        for (var i = 0; i < arguments.Length; i++)
        {
            var e = arguments[i];
            if (argInfo is not null && argInfo[i])
            {
                var ja = (JsArray) e;
                var len = ja.GetLength();
                if (len > 0)
                {
                    var src = ja._dense!;
                    var copyLen = (int) System.Math.Min((uint) src.Length, len);
                    System.Array.Copy(src, 0, dest, (int) pos, copyLen);
                    pos += len;
                }
            }
            else
            {
                dest[pos++] = e;
            }
        }

        result = a;
        return true;
    }

    [JsFunction]
    internal JsValue ToString(JsValue thisObject, JsCallArguments arguments)
    {
        var array = TypeConverter.ToObject(_realm, thisObject);

        JsCallDelegate func;
        if (array.Get("join") is ICallable joinFunc)
        {
            func = joinFunc.Call;
        }
        else
        {
            var prototype = _realm.Intrinsics.Object.PrototypeObject;
            func = (thisArg, _) => prototype.ToObjectString(thisArg);
        }

        return func(array, Arguments.Empty);
    }

    [JsFunction(FastCall = true)]
    private JsValue ToReversed(JsValue thisObject)
    {
        var o = ArrayOperations.For(_realm, thisObject, forWrite: false);

        var len = o.GetLongLength();

        if (len == 0)
        {
            return new JsArray(_constructor);
        }

        var a = CreateBackingArray(len);

        // Fast path: a hole-free dense source is copied wholesale and reversed in place, instead of
        // paying a virtual Get per element. Same lane conditions as `with` — CanUseFastAccess proves no
        // index property is inherited and none of the own ones is exotic, and the hole scan proves every
        // index answers from the backing store rather than from a [[Get]] up the prototype chain. Unlike
        // `with` there is no coercion window to guard against: toReversed takes no arguments, so nothing
        // between the length read and here can run user code. Span.Reverse is vectorized where the
        // runtime supports it.
        if (o.Target is JsArray { CanUseFastAccess: true } fast
            && fast._dense is { } dense
            && len <= (ulong) dense.Length
            && len <= fast.GetLongLength())
        {
            var count = (int) len;
            if (System.Array.IndexOf(dense, null, 0, count) < 0)
            {
                System.Array.Copy(dense, a, count);
                a.AsSpan(0, count).Reverse();
                return new JsArray(_constructor, a);
            }
        }

        ulong k = 0;
        while (k < len)
        {
            var from = len - k - 1;
            a[k++] = o.Get(from);

            // Check constraints periodically to prevent long-running operations
            if (k > 0 && k % ConstraintCheckInterval == 0)
            {
                _engine.Constraints.Check();
            }
        }
        return new JsArray(_constructor, a);
    }

    [JsFunction(Length = 1, FastCall = true)]
    private JsValue ToSorted(JsValue thisObject, JsValue arg0)
    {
        var o = ArrayOperations.For(_realm, thisObject, forWrite: false);
        var compareFn = GetCompareFunction(arg0);

        var len = o.GetLongLength();
        ValidateArrayLength(len);

        // Step 5 (ArrayCreate(len)) sizes the result before SortIndexedProperties reads anything; the list that sort
        // builds is as long (sebastienros/jint#4520).
        if (_engine._hasMaxArraySize)
        {
            ArrayInstance.ValidateListLength(_engine, len);
        }

        if (len == 0)
        {
            return new JsArray(_constructor);
        }

        // SortIndexedProperties with read-through-holes (https://tc39.es/ecma262/#sec-sortindexedproperties):
        // Get for every index below the length already read above, so a hole reads as undefined and "length"
        // is not read a second time.
        var array = o.GetAllOfLength(len, ArrayOperations.AllElementTypes, _realm);

        array = SortArray(array, compareFn);

        return new JsArray(_constructor, array);
    }

    [JsFunction(Length = 2)]
    private JsValue ToSpliced(JsValue thisObject, JsCallArguments arguments)
    {
        var start = arguments.At(0);
        var deleteCount = arguments.At(1);

        var o = ArrayOperations.For(_realm, TypeConverter.ToObject(_realm, thisObject), forWrite: false);
        var len = o.GetLongLength();
        var relativeStart = TypeConverter.ToIntegerOrInfinity(start);

        ulong actualStart;
        if (double.IsNegativeInfinity(relativeStart))
        {
            actualStart = 0;
        }
        else if (relativeStart < 0)
        {
            actualStart = (ulong) System.Math.Max(len + relativeStart, 0);
        }
        else
        {
            actualStart = (ulong) System.Math.Min(relativeStart, len);
        }

        var items = System.Array.Empty<JsValue>();
        ulong insertCount;
        ulong actualDeleteCount;
        if (arguments.Length == 0)
        {
            insertCount = 0;
            actualDeleteCount = 0;
        }
        else if (arguments.Length == 1)
        {
            insertCount = 0;
            actualDeleteCount = len - actualStart;
        }
        else
        {
            insertCount = (ulong) (arguments.Length - 2);
            var dc = TypeConverter.ToIntegerOrInfinity(deleteCount);
            actualDeleteCount = (ulong) System.Math.Min(System.Math.Max(dc, 0), len - actualStart);

            items = [];
            if (arguments.Length > 2)
            {
                items = new JsValue[arguments.Length - 2];
                System.Array.Copy(arguments, 2, items, 0, items.Length);
            }
        }

        var newLen = len + insertCount - actualDeleteCount;
        if (newLen > ArrayOperations.MaxArrayLikeLength)
        {
            Throw.TypeError(_realm, "Invalid array length");
        }

        ValidateArrayLength(newLen);

        var r = actualStart + actualDeleteCount;
        var a = new JsArray(_constructor, (uint) newLen);
        uint i = 0;

        while (i < actualStart)
        {
            if (i > 0 && i % ConstraintCheckInterval == 0)
            {
                _engine.Constraints.Check();
            }

            a.SetIndexValue(i, o.Get(i), updateLength: false);
            i++;
        }
        a.SetLength((uint) actualStart);

        foreach (var item in items)
        {
            a.SetIndexValue(i++, item, updateLength: false);
        }

        while (i < newLen)
        {
            if (i % ConstraintCheckInterval == 0)
            {
                _engine.Constraints.Check();
            }

            var fromValue = o.Get(r);
            a.SetIndexValue(i, fromValue, updateLength: false);

            i++;
            r++;
        }

        a.SetLength(i);
        return a;
    }

    private JsValue[] SortArray(IEnumerable<JsValue> array, ICallable? compareFn)
    {
        var comparer = ArrayComparer.WithFunction(_engine, compareFn);

        try
        {
            // StableOrder, not a BCL sort: the sort must be stable (spec, since ES2019) and must
            // terminate even when the script's comparison function is inconsistent. See
            // SortExtensions.StableOrder.
            return array.StableOrder(comparer);
        }
        catch (InvalidOperationException e)
        {
            throw e.InnerException ?? e;
        }
    }

    private ICallable? GetCompareFunction(JsValue compareArg)
    {
        ICallable? compareFn = null;
        if (!compareArg.IsUndefined())
        {
            if (compareArg is not ICallable callable)
            {
                Throw.TypeError(_realm, "The comparison function must be either a function or undefined");
                return null;
            }
            compareFn = callable;
        }

        return compareFn;
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-array.prototype.reduceright
    /// </summary>
    [JsFunction(Length = 1)]
    private JsValue ReduceRight(JsValue thisObject, JsCallArguments arguments)
    {
        var callbackfn = arguments.At(0);
        var initialValue = arguments.At(1);

        var o = ArrayOperations.For(_realm, thisObject, forWrite: true);
        var len = o.GetLongLength();

        var callable = GetCallable(callbackfn);

        if (len == 0 && arguments.Length < 2)
        {
            Throw.TypeError(_realm, "Reduce of empty array with no initial value");
        }

        long k = (long) (len - 1);
        JsValue accumulator = Undefined;
        if (arguments.Length > 1)
        {
            accumulator = initialValue;
        }
        else
        {
            var kPresent = false;
            while (kPresent == false && k >= 0)
            {
                if (k % ConstraintCheckInterval == 0)
                {
                    _engine.Constraints.Check();
                }

                if ((kPresent = o.TryGetValue((ulong) k, out var temp)))
                {
                    accumulator = temp;
                }

                k--;
            }

            if (kPresent == false)
            {
                Throw.TypeError(_realm, "Reduce of empty array with no initial value");
            }
        }

        var invoker = CallbackInvoker.Create(_engine, callable, 4, o.Target);
        for (; k >= 0; k--)
        {
            if (k % ConstraintCheckInterval == 0)
            {
                _engine.Constraints.Check();
            }

            if (o.TryGetValue((ulong) k, out var kvalue))
            {
                accumulator = invoker.Call(Undefined, accumulator, kvalue, k);
            }
        }

        return accumulator;
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-array.prototype.push
    /// </summary>
    public JsValue Push(JsValue thisObject, JsCallArguments arguments) => Push(thisObject, new ReadOnlySpan<JsValue>(arguments));

    // FastCall only: the generic path runs [[Set]] on an arbitrary array-like, so proxies, setters
    // and the length TypeError all need the frame. The [Rest] tail is what makes the lane reachable
    // at all — `arr.push(x)` has a statically known arity of one, which the variadic entry point
    // carries as a one-element span. Declared separately from the public array-taking overload above,
    // whose signature is a shipped contract and stays as it is.
    [JsFunction(Length = 1, FastCall = true)]
    private JsValue Push(JsValue thisObject, [Rest] ReadOnlySpan<JsValue> arguments)
    {
        // Every push creates a property, so a non-extensible array takes the generic path, whose [[Set]] refuses it.
        if (thisObject is JsArray { CanUseFastAccess: true, Extensible: true } arrayInstance)
        {
            return arrayInstance.Push(arguments);
        }

        var o = ArrayOperations.For(_realm, thisObject, forWrite: true);
        var n = o.GetLongLength();

        if (n + (ulong) arguments.Length > ArrayOperations.MaxArrayLikeLength)
        {
            Throw.TypeError(_realm, "Invalid array length");
        }

        foreach (var a in arguments)
        {
            o.Set(n, a, true);
            n++;
        }

        o.SetLength(n);
        return n;
    }

    [JsFunction(FastCall = true)]
    public JsValue Pop(JsValue thisObject)
    {
        if (thisObject is JsArray { CanUseFastAccess: true } array)
        {
            return array.Pop();
        }

        var o = ArrayOperations.For(_realm, thisObject, forWrite: true);
        ulong len = o.GetLongLength();
        if (len == 0)
        {
            o.SetLength(0);
            return Undefined;
        }

        len -= 1;
        JsValue element = o.Get(len);
        o.DeletePropertyOrThrow(len);
        o.SetLength(len);
        return element;
    }

    private JsValue[] CreateBackingArray(ulong length)
    {
        ValidateArrayLength(length);

        // The result is handed to the ownership-taking array constructor, which makes no MaxArraySize check of its own
        // (sebastienros/jint#4520): ArrayCreate(len) is where the specification sizes it, so this is where it is held
        // to the limit, before the store is allocated. A default engine pays one byte test.
        if (_engine._hasMaxArraySize)
        {
            ArrayInstance.ValidateListLength(_engine, length);
        }

        return new JsValue[length];
    }

    private void ValidateArrayLength(ulong length)
    {
        if (length > ArrayOperations.MaxArrayLength)
        {
            Throw.RangeError(_realm, "Invalid array length " + length);
        }
    }

    internal sealed class ArrayComparer : IComparer<JsValue>
    {
        /// <summary>
        /// Default instance without any compare function.
        /// </summary>
        public static readonly ArrayComparer Default = new(null, null);

        public static ArrayComparer WithFunction(Engine engine, ICallable? compare)
        {
            return compare is null ? Default : new ArrayComparer(engine, compare);
        }

        private readonly Engine? _engine;
        private readonly ICallable? _compare;
        // Deliberately a plain JsValue[2] and not a CallbackInvoker: this comparer is dereferenced
        // on every comparison of an n log n sort, and embedding the invoker struct by value grew the
        // object enough to cost ~4% on SortWithComparer_1K and ~2% on the default-comparison rows,
        // which never touch it at all. Measured, both A/B orderings.
        private readonly JsValue[] _comparableArray = new JsValue[2];

        private ArrayComparer(Engine? engine, ICallable? compare)
        {
            _engine = engine;
            _compare = compare;
        }

        public int Compare(JsValue? x, JsValue? y)
        {
            var xIsNull = x is null;
            var yIsNull = y is null;

            if (xIsNull)
            {
                if (yIsNull)
                {
                    return 0;
                }

                return 1;
            }
            else
            {
                if (yIsNull)
                {
                    return -1;
                }
            }

            var xUndefined = x!.IsUndefined();
            var yUndefined = y!.IsUndefined();
            if (xUndefined && yUndefined)
            {
                return 0;
            }

            if (xUndefined)
            {
                return 1;
            }

            if (yUndefined)
            {
                return -1;
            }

            if (_compare != null)
            {
                _engine!.RunBeforeExecuteStatementChecks(null);

                // _comparableArray is an exact JsValue[2]; bypass the per-comparison covariance check
                // (stelem.ref -> CastHelpers.StelemRef) a plain store pays because JsValue is not sealed.
                Arguments.WriteNoTypeCheck(_comparableArray, 0, x!);
                Arguments.WriteNoTypeCheck(_comparableArray, 1, y!);

                var s = TypeConverter.ToNumber(_compare.Call(Undefined, _comparableArray));
                if (s < 0)
                {
                    return -1;
                }

                if (s > 0)
                {
                    return 1;
                }

                return 0;
            }

            var xString = TypeConverter.ToString(x!);
            var yString = TypeConverter.ToString(y!);

            return string.CompareOrdinal(xString, yString);
        }
    }
}
