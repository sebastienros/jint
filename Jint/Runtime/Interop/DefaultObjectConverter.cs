using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Threading;
using Jint.Native;
using Jint.Native.Object;
using Jint.Runtime;
using Jint.Runtime.Interop;

namespace Jint;

internal static class DefaultObjectConverter
{
    private static Dictionary<Type, Func<Engine, object, JsValue>> _typeMappers = new()
    {
        { typeof(bool), (engine, v) => (bool)v ? JsBoolean.True : JsBoolean.False },
        { typeof(byte), (engine, v) => JsNumber.Create((byte)v) },
        { typeof(char), (engine, v) => JsString.Create((char)v) },
        { typeof(DateTime), (engine, v) => engine.Realm.Intrinsics.Date.Construct((DateTime)v) },
        { typeof(DateTimeOffset), (engine, v) => engine.Realm.Intrinsics.Date.Construct((DateTimeOffset)v) },
        { typeof(decimal), (engine, v) => (JsValue)(double)(decimal)v },
        { typeof(double), (engine, v) => (JsValue)(double)v },
        { typeof(short), (engine, v) => JsNumber.Create((short)v) },
        { typeof(int), (engine, v) => JsNumber.Create((int)v) },
        { typeof(long), (engine, v) => (JsValue)(long)v },
        { typeof(sbyte), (engine, v) => JsNumber.Create((sbyte)v) },
        { typeof(float), (engine, v) => (JsValue)(float)v },
        { typeof(string), (engine, v) => JsString.Create((string)v) },
        { typeof(ushort), (engine, v) => JsNumber.Create((ushort)v) },
        { typeof(uint), (engine, v) => JsNumber.Create((uint)v) },
        { typeof(ulong), (engine, v) => JsNumber.Create((ulong)v) },
        {
            typeof(System.Text.RegularExpressions.Regex),
            (engine, v) => engine.Realm.Intrinsics.RegExp.Construct((System.Text.RegularExpressions.Regex)v)
        }
    };

    public static bool TryConvert(Engine engine, object value, Type? type, [NotNullWhen(true)] out JsValue? result)
    {
        result = null;
        Type valueType = ObjectWrapper.GetClrType(value, type);

        var typeMappers = _typeMappers;

        if (typeMappers.TryGetValue(valueType, out var typeMapper))
        {
            result = typeMapper(engine, value);
        }
        else
        {
            if (value is Array a)
            {
                if (valueType.IsArray)
                {
                    // memoization is only valid when the exposed type itself is an array type: every
                    // future value crossing under it is an Array. A non-array exposed type (IEnumerable<T>,
                    // IReadOnlyList<T>, ...) can later carry a List<T> or other non-array value, and
                    // _typeMappers is a static cross-engine map — baking ConvertArray under such a type
                    // would poison every engine in the process.
                    // racy, we don't care, worst case we'll catch up later
                    Interlocked.CompareExchange(ref _typeMappers,
                        new Dictionary<Type, Func<Engine, object, JsValue>>(typeMappers)
                        {
                            [valueType] = ConvertArray
                        }, typeMappers);

                    result = ConvertArray(engine, a);
                    return result is not null;
                }

                if (engine.Options.Interop.ArrayConversion == ArrayConversionMode.Copy)
                {
                    result = ConvertArray(engine, a);
                    return result is not null;
                }

                // LiveView with a non-array exposed type: fall through to the wrapper lane below so the
                // view honors the declared contract the same way other collections do — an array exposed
                // as IReadOnlyList<T> must produce a read-only view, not a writable one keyed off the
                // runtime type.
            }

            // An enum is IConvertible and reports its underlying type code, so the convertible lane just
            // below is what turns it into a number — there is no enum-specific handling left to reach.
            // The string form is Enum.ToString(): the member name, the comma separated names of a matching
            // Flags combination, or the number for a nameless value.
            if (engine._enumsAsStrings && value is Enum enumValue)
            {
                result = JsString.Create(enumValue.ToString());
                return true;
            }

            if (value is IConvertible convertible && TryConvertConvertible(engine, convertible, out result))
            {
                return true;
            }

            if (value is Delegate d)
            {
                if (d is JsCallDelegate jsCallDelegate
                    && jsCallDelegate.Target is JsValue jsFunction
                    && jsFunction is ICallable)
                {
                    result = jsFunction;
                    return true;
                }

                result = new DelegateWrapper(engine, d);
                return result is not null;
            }

            if ((engine.Options.ExperimentalFeatures & ExperimentalFeature.TaskInterop) != ExperimentalFeature.None)
            {
                if (value is Task task)
                {
                    result = JsValue.ConvertAwaitableToPromise(engine, task);
                    return result is not null;
                }

#if !NETFRAMEWORK && !NETSTANDARD2_0
                if (value is ValueTask valueTask)
                {
                    result = JsValue.ConvertAwaitableToPromise(engine, valueTask);
                    return result is not null;
                }

                // ValueTask<T> is not derived from ValueTask, so we need to check for it explicitly
                var valueType2 = value.GetType();
                if (valueType2.IsGenericType && valueType2.GetGenericTypeDefinition() == typeof(ValueTask<>))
                {
                    result = JsValue.ConvertAwaitableToPromise(engine, value);
                    return result is not null;
                }
#endif
            }

#if NET8_0_OR_GREATER
            // a value holding an object or an array is no primitive, and falls through to be wrapped like any object
            if (value is System.Text.Json.Nodes.JsonValue jsonValue
                && ConvertSystemTextJsonValue(jsonValue) is { } jsonPrimitive)
            {
                result = jsonPrimitive;
                return true;
            }
#endif

            var t = value.GetType();

            if (!engine.Options.Interop.AllowSystemReflection && IsReflectionValueType(t))
            {
                // a TypeError, so script's own try/catch and a host's catch (JavaScriptException) both see it
                const string Message = "Cannot access System.Reflection namespace, check Engine's interop options";
                Throw.TypeError(engine.Realm, Message);
            }

            // NOTE: enums never reach this point. Every enum is an IConvertible whose GetTypeCode()
            // reports its underlying type, so the convertible lane above already converted it to the
            // JsNumber for its underlying value and returned. Any enum-specific handling therefore
            // belongs in TryConvertConvertible (or ahead of the convertible check), never here.

            // check global cache, have we already wrapped the value? A cached wrapper is only
            // valid for the same exposed CLR type — the same object may also cross as an
            // explicit interface/superclass view, which resolves a different member set.
            if (engine._objectWrapperCache?.TryGetValue(value, out var cached) == true
                && (cached is not ObjectWrapper cachedWrapper
                    || cachedWrapper.ClrType == valueType
                    || ObjectWrapper.IsDeferredExposureOf(cachedWrapper, valueType)))
            {
                result = cached;
            }
            else if (engine._recentObjectWrapperCache?.TryGet(value, valueType) is { } recentlyWrapped)
            {
                result = recentlyWrapped;
            }
            else
            {
#if !NET8_0_OR_GREATER
                // Without a reference to System.Text.Json a JsonValue is known by its type, asked here rather than
                // beside the typed lane above so that a value the caches answer for pays nothing: a JsonValue is never
                // cached, being converted rather than wrapped, and every other value reaching this point is about to
                // be wrapped, which costs far more than one lookup per runtime type.
                if (SystemTextJsonNodes.TryConvertValue(value, t, out var jsonPrimitive))
                {
                    result = jsonPrimitive;
                    return true;
                }
#endif

                var wrapped = engine.Options.Interop.WrapObjectHandler.Invoke(engine, value, type);

                if (ReferenceEquals(wrapped?.GetPrototypeOf(), engine.Realm.Intrinsics.Object.PrototypeObject)
                    && engine._typeReferences?.TryGetValue(t, out var typeReference) == true)
                {
                    wrapped.SetPrototypeOf(typeReference);
                }

                result = wrapped;

                if (wrapped is not null)
                {
                    if (engine.Options.Interop.TrackObjectWrapperIdentity)
                    {
                        engine._objectWrapperCache ??= new ConditionalWeakTable<object, ObjectInstance>();
                        // the table may hold a wrapper for a different exposed view of the same
                        // object (the type-guarded lookup above missed it) — last view wins
                        engine._objectWrapperCache.Remove(value);
                        engine._objectWrapperCache.Add(value, wrapped);
                    }
                    else if (engine.Options.Interop.CacheRecentObjectWrappers)
                    {
                        engine._recentObjectWrapperCache ??= new RecentObjectWrapperCache();
                        engine._recentObjectWrapperCache.Add(value, wrapped);
                    }
                }
            }

            // if no known type could be guessed, use the default of wrapping using ObjectWrapper
        }

        return result is not null;
    }

    /// <summary>
    /// Whether a value of runtime type <paramref name="t"/> is part of the reflection API, and so may not cross into
    /// script while <see cref="Options.InteropOptions.AllowSystemReflection"/> is off: anything in a
    /// <c>System.Reflection</c> namespace, and the runtime handles, which live in <c>System</c> yet resolve to and
    /// from <see cref="System.Reflection.MethodBase"/>, <see cref="System.Reflection.FieldInfo"/> and
    /// <see cref="System.Reflection.Module"/>. <see cref="RuntimeArgumentHandle"/> is not listed: it is
    /// byref-like on every runtime, so no value of it is ever boxed into here.
    /// </summary>
    private static bool IsReflectionValueType(Type t)
    {
        // identity compares, which the JIT folds to pointer tests, ahead of the namespace string test
        return t == typeof(RuntimeTypeHandle)
               || t == typeof(RuntimeMethodHandle)
               || t == typeof(RuntimeFieldHandle)
               || t == typeof(ModuleHandle)
               || t.Namespace?.StartsWith("System.Reflection", StringComparison.Ordinal) == true;
    }

#if NET8_0_OR_GREATER
    /// <summary>
    /// The primitive a <c>JsonValue</c> holds, or <see langword="null"/> when it holds an object or an array (a CLR
    /// object or collection the value was created around), which the caller wraps.
    /// </summary>
    /// <remarks>
    /// Never convert such a value with <see cref="JsValue.FromObject"/>: that comes straight back here, and recurses
    /// until the process dies of a stack overflow.
    /// </remarks>
    private static JsValue? ConvertSystemTextJsonValue(System.Text.Json.Nodes.JsonValue value)
    {
        return value.GetValueKind() switch
        {
            System.Text.Json.JsonValueKind.String => JsString.Create(value.ToString()),
            System.Text.Json.JsonValueKind.Number => ConvertSystemTextJsonNumber(value),
            System.Text.Json.JsonValueKind.True => JsBoolean.True,
            System.Text.Json.JsonValueKind.False => JsBoolean.False,
            System.Text.Json.JsonValueKind.Undefined => JsValue.Undefined,
            System.Text.Json.JsonValueKind.Null => JsValue.Null,
            _ => null,
        };
    }

    /// <summary>
    /// A JSON number as the nearest JavaScript number, asked of the node itself rather than of the
    /// serializer.
    /// </summary>
    /// <remarks>
    /// This used to fall through to <c>JsonSerializer.Deserialize&lt;double&gt;</c>, which is both
    /// <c>[RequiresUnreferencedCode]</c> and <c>[RequiresDynamicCode]</c> - it goes through the whole
    /// converter machinery, and reported so in every embedder's trimming and Native AOT build - to read a
    /// number out of a node that is already parsed and already answers the question directly. The
    /// <see cref="int"/> attempt above it always did.
    /// </remarks>
    private static JsNumber ConvertSystemTextJsonNumber(System.Text.Json.Nodes.JsonValue value)
    {
        if (value.TryGetValue<int>(out var intValue))
        {
            return JsNumber.Create(intValue);
        }

        if (value.TryGetValue<double>(out var doubleValue))
        {
            return JsNumber.Create(doubleValue);
        }

        // The JSON text below has no spelling for a float's NaN or infinities: the writer refuses them.
        if (value.TryGetValue<float>(out var floatValue) && !float.IsFinite(floatValue))
        {
            return JsNumber.Create(floatValue);
        }

        // A JsonValue built around a CLR number the double conversion declines (a decimal, say) still
        // renders as its JSON text, which is what a number literal in a script would have been read from.
        if (double.TryParse(value.ToString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out doubleValue))
        {
            return JsNumber.Create(doubleValue);
        }

        return JsNumber.DoubleNaN;
    }
#endif

    private static bool TryConvertConvertible(Engine engine, IConvertible convertible, [NotNullWhen(true)] out JsValue? result)
    {
        result = convertible.GetTypeCode() switch
        {
            TypeCode.Boolean => convertible.ToBoolean(engine.Options.Culture) ? JsBoolean.True : JsBoolean.False,
            TypeCode.Byte => JsNumber.Create(convertible.ToByte(engine.Options.Culture)),
            TypeCode.Char => JsString.Create(convertible.ToChar(engine.Options.Culture)),
            TypeCode.Double => JsNumber.Create(convertible.ToDouble(engine.Options.Culture)),
            TypeCode.SByte => JsNumber.Create(convertible.ToSByte(engine.Options.Culture)),
            TypeCode.Int16 => JsNumber.Create(convertible.ToInt16(engine.Options.Culture)),
            TypeCode.Int32 => JsNumber.Create(convertible.ToInt32(engine.Options.Culture)),
            TypeCode.UInt16 => JsNumber.Create(convertible.ToUInt16(engine.Options.Culture)),
            TypeCode.Int64 => JsNumber.Create(convertible.ToInt64(engine.Options.Culture)),
            TypeCode.Single => JsNumber.Create(convertible.ToSingle(engine.Options.Culture)),
            TypeCode.String => JsString.Create(convertible.ToString(engine.Options.Culture)),
            TypeCode.UInt32 => JsNumber.Create(convertible.ToUInt32(engine.Options.Culture)),
            TypeCode.UInt64 => JsNumber.Create(convertible.ToUInt64(engine.Options.Culture)),
            TypeCode.DateTime => engine.Realm.Intrinsics.Date.Construct(convertible.ToDateTime(engine.Options.Culture)),
            TypeCode.Decimal => JsNumber.Create(convertible.ToDecimal(engine.Options.Culture)),
            TypeCode.DBNull => JsValue.Null,
            TypeCode.Empty => JsValue.Null,
            _ => null
        };

        return result is not null;
    }

    private static JsValue ConvertArray(Engine e, object v)
    {
        // The identity caches (CacheRecentObjectWrappers default on since 4.14, the identity map
        // opt-in) also cover arrays: repeated conversions of the same CLR array instance return the
        // same result (JsArray snapshot under Copy, wrapper view under LiveView) instead of
        // re-converting on every property read. With caching disabled each conversion still produces
        // a fresh copy/wrapper. All option checks must stay inside this method — _typeMappers is a
        // static cross-engine memoization, so per-engine option state can never be baked into the
        // memoized mapper.
        var arrayType = v.GetType();
        if (e._objectWrapperCache?.TryGetValue(v, out var cached) == true
            && (cached is not ObjectWrapper cachedWrapper || cachedWrapper.ClrType == arrayType))
        {
            return cached;
        }

        if (e._recentObjectWrapperCache?.TryGet(v, arrayType) is { } recentlyConverted)
        {
            return recentlyConverted;
        }

        if (e.Options.Interop.ArrayConversion == ArrayConversionMode.LiveView
            && TryConvertArrayLiveView(e, v, arrayType, out var liveView))
        {
            return liveView;
        }

        var array = (Array) v;
        var arrayLength = (uint) array.Length;

        var values = new JsValue[arrayLength];
        for (uint i = 0; i < arrayLength; ++i)
        {
            values[i] = JsValue.FromObject(e, array.GetValue(i));
        }

        var result = new JsArray(e, values);
        e._arrayCopyConversions++;

        if (e.Options.Interop.TrackObjectWrapperIdentity)
        {
            e._objectWrapperCache ??= new ConditionalWeakTable<object, ObjectInstance>();
            // the table may hold a wrapper for a different exposed view of the same
            // object (the type-guarded lookup above missed it) — last view wins
            e._objectWrapperCache.Remove(v);
            e._objectWrapperCache.Add(v, result);
        }
        else if (e.Options.Interop.CacheRecentObjectWrappers)
        {
            e._recentObjectWrapperCache ??= new RecentObjectWrapperCache();
            e._recentObjectWrapperCache.Add(v, result);
        }

        return result;
    }

    /// <summary>
    /// LiveView lane of <see cref="ConvertArray"/>: routes a single-rank zero-based array (T[])
    /// through the same wrapper machinery as any other CLR object (<see cref="Options.InteropOptions.WrapObjectHandler"/>,
    /// which by default builds an <see cref="ArrayWrapper{T}"/> via <see cref="ObjectWrapper.Create"/>,
    /// plus the flag-gated identity caches — already consulted by the caller). Multi-rank (T[,]) and
    /// non-zero-based (T[*]) arrays return false so they keep the Copy-mode failure behavior.
    /// </summary>
    private static bool TryConvertArrayLiveView(Engine e, object v, Type arrayType, [NotNullWhen(true)] out JsValue? result)
    {
        if (arrayType.GetElementType() is not { } elementType
            || arrayType != elementType.MakeArrayType())
        {
            result = null;
            return false;
        }

        var wrapped = e.Options.Interop.WrapObjectHandler.Invoke(e, v, arrayType);
        if (wrapped is null)
        {
            // custom handler opted out, fall back to the Copy lane
            result = null;
            return false;
        }

        e._arrayLiveViewConversions++;

        if (e.Options.Interop.TrackObjectWrapperIdentity)
        {
            e._objectWrapperCache ??= new ConditionalWeakTable<object, ObjectInstance>();
            // the table may hold a wrapper for a different exposed view of the same
            // object (the type-guarded lookup above missed it) — last view wins
            e._objectWrapperCache.Remove(v);
            e._objectWrapperCache.Add(v, wrapped);
        }
        else if (e.Options.Interop.CacheRecentObjectWrappers)
        {
            e._recentObjectWrapperCache ??= new RecentObjectWrapperCache();
            e._recentObjectWrapperCache.Add(v, wrapped);
        }

        result = wrapped;
        return true;
    }
}

/// <summary>
/// Bounded ring of most recently wrapped CLR objects, looked up by reference identity.
/// Strongly roots at most <see cref="Capacity"/> targets and their wrappers, so unlike
/// the ConditionalWeakTable identity map it cannot grow without bound.
/// </summary>
internal sealed class RecentObjectWrapperCache
{
    private const int Capacity = 8;

    private readonly object?[] _targets = new object?[Capacity];
    private readonly ObjectInstance[] _wrappers = new ObjectInstance[Capacity];
    private int _next;

    public ObjectInstance? TryGet(object target, Type clrType)
    {
        var targets = _targets;
        for (var i = 0; i < targets.Length; i++)
        {
            if (ReferenceEquals(targets[i], target))
            {
                // the same object can cross under different exposed CLR types (explicit interface /
                // superclass views resolve different members), so a wrapper is only reusable for the
                // same exposed type. A mismatched slot is skipped rather than a terminal miss —
                // wrappers for both views can coexist in the ring. A list crossing under a declared type that
                // defers to its runtime type is wrapped as the latter, which only the slower check recognizes.
                var wrapper = _wrappers[i];
                if (wrapper is not ObjectWrapper objectWrapper
                    || objectWrapper.ClrType == clrType
                    || ObjectWrapper.IsDeferredExposureOf(objectWrapper, clrType))
                {
                    return wrapper;
                }
            }
        }

        return null;
    }

    public void Add(object target, ObjectInstance wrapper)
    {
        var index = _next;
        _targets[index] = target;
        _wrappers[index] = wrapper;
        _next = (index + 1) & (Capacity - 1);
    }

    public void Clear()
    {
        Array.Clear(_targets, 0, _targets.Length);
        Array.Clear(_wrappers, 0, _wrappers.Length);
        _next = 0;
    }
}
