using System.Collections;
using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.CompilerServices;
using Jint.Runtime.Interop.Reflection;

namespace Jint.Runtime.Interop;

internal sealed class TypeDescriptor
{
    private static readonly ConcurrentDictionary<Type, TypeDescriptor> _cache = new();

    private static readonly Type _listType = typeof(IList);
    private static readonly PropertyInfo _listIndexer = typeof(IList).GetProperty("Item")!;

    private static readonly Type _genericDictionaryType = typeof(IDictionary<,>);
    private static readonly Type _readOnlyGenericDictionaryType = typeof(IReadOnlyDictionary<,>);
    private static readonly Type _stringType = typeof(string);

    private readonly MethodInfo? _tryGetValueMethod;
    private readonly PropertyInfo? _keysAccessor;
    private readonly Type? _keyType;
    private readonly Type? _valueType;
    private readonly MethodInfo? _toJsonMethod;
    private readonly MethodInfo? _genericContainsKeyMethod;
    private readonly MethodInfo? _genericIndexerSetMethod;
    private readonly MethodInfo? _genericRemoveMethod;
    private readonly PropertyInfo? _entriesIsReadOnlyProperty;

    // per-descriptor L1 caches over the process-wide compiled delegates, so a dictionary operation is a
    // field read. Resolved lazily and racily - the delegates are pure, so a duplicate resolve is harmless.
    private CompiledKeyedAccessor.KeyedValueGetter? _compiledValueGetter;
    private bool _compiledValueGetterResolved;

    private CompiledKeyedAccessor.KeyedPredicate? _compiledContainsKey;
    private bool _compiledContainsKeyResolved;

    private CompiledKeyedAccessor.KeyedValueSetter? _compiledValueSetter;
    private bool _compiledValueSetterResolved;

    private CompiledKeyedAccessor.KeyedPredicate? _compiledRemove;
    private bool _compiledRemoveResolved;

    // the answer of IsStructWithoutPlaceForAnEntry, resolved in the same way
    private bool _isStructWithoutPlaceForAnEntry;
    private volatile bool _isStructWithoutPlaceForAnEntryResolved;

    private TypeDescriptor(
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicMethods | DynamicallyAccessedMemberTypes.PublicProperties | DynamicallyAccessedMemberTypes.Interfaces)]
        Type type)
    {
        Analyze(
            type,
            out var isCollection,
            out var isEnumerable,
            out var isDictionary,
            out _tryGetValueMethod,
            out _keysAccessor,
            out _keyType,
            out _valueType,
            out var lengthProperty,
            out var integerIndexer,
            out _toJsonMethod,
            out _genericContainsKeyMethod,
            out _genericIndexerSetMethod,
            out _genericRemoveMethod,
            out var entriesIsReadOnlyProperty);

        // ICollection<KeyValuePair<TKey, TValue>>.IsReadOnly, kept only when it is the collection of this dictionary's
        // own entries
        if (entriesIsReadOnlyProperty?.DeclaringType?.GenericTypeArguments is [{ GenericTypeArguments: [var entryKeyType, var entryValueType] }]
            && entryKeyType == _keyType
            && entryValueType == _valueType)
        {
            _entriesIsReadOnlyProperty = entriesIsReadOnlyProperty;
        }

        IsDictionary = _tryGetValueMethod is not null || isDictionary;
        IsGenericDictionary = _tryGetValueMethod is not null;
        IsStringKeyedGenericDictionary = IsGenericDictionary && _keyType == _stringType;
        IsNonStringKeyedGenericDictionary = IsGenericDictionary && _keyType != _stringType;
        IsAddressedByKeyOnly = IsGenericDictionary && ListsEntriesRatherThanValues(type, _keyType!, _valueType);

        // a type addressed by its keys alone has no position script can name, so it has no integer indexer
        // either. That is also what turns x[0] into x["0"] before the wrapper sees it: Reference keeps an
        // integer key as a number only for an integer-indexed base.
        IntegerIndexerProperty = IsAddressedByKeyOnly ? null : integerIndexer;

        // dictionaries are considered normal-object-like
        IsArrayLike = !IsDictionary && isCollection;

        IsEnumerable = isEnumerable;

        IsDisposable = type.GetInterface(nameof(IDisposable)) is not null;

#if SUPPORTS_ASYNC_DISPOSE
        IsAsyncDisposable = type.GetInterface(nameof(IAsyncDisposable)) is not null;
#endif

        if (IsArrayLike)
        {
            LengthProperty = lengthProperty;
        }
    }

    public bool IsArrayLike { get; }

    /// <summary>
    /// Is this read-write indexed.
    /// </summary>
    public bool IsIntegerIndexed => IntegerIndexerProperty is not null;

    /// <summary>
    /// The integer indexer script reaches the target's elements through, or <see langword="null"/> when it has
    /// none: not a list, or a list <see cref="IsAddressedByKeyOnly"/> says script does not index.
    /// </summary>
    public PropertyInfo? IntegerIndexerProperty { get; }

    public bool IsDictionary { get; }

    /// <summary>
    /// Whether script addresses this type by its keys alone, although it also implements a list contract.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Newtonsoft's <c>JObject</c>, System.Text.Json's <c>JsonObject</c> from System.Text.Json 9 on (on any target
    /// framework), and <c>OrderedDictionary&lt;TKey, TValue&gt;</c> are dictionaries that also implement
    /// <see cref="IList{T}"/>, and what each list holds is an entry rather than a value: a <c>JProperty</c> node, a
    /// <see cref="KeyValuePair{TKey,TValue}"/>. Reading position 0 of that list hands script an entry, writing it is a
    /// CLR exception from the collection, and both contradict the key set every other lane reports. So such a type
    /// gets no array-like view and no <see cref="IntegerIndexerProperty"/>, and an index-shaped key is one more key it
    /// may or may not have (#4501). A key that is not a string makes no difference (#4527): an
    /// <c>OrderedDictionary&lt;int, TValue&gt;</c> is the keyed object a <c>Dictionary&lt;int, TValue&gt;</c> is.
    /// </para>
    /// <para>
    /// The test reads the type alone. The list holds something other than the dictionary's value type, or the type
    /// declares no integer indexer of its own (<c>JContainer</c> implements <c>IList&lt;JToken&gt;</c> explicitly).
    /// A non-generic <see cref="IList"/> says nothing about what it holds, so for one the indexer alone decides.
    /// An integer indexer whose parameter is the key type is the dictionary's own indexer, not the list's.
    /// A type whose list holds its values and which declares an integer indexer keeps its positions, as before.
    /// </para>
    /// </remarks>
    public bool IsAddressedByKeyOnly { get; }

    /// <summary>
    /// Whether <see cref="ContainsDictionaryKey"/> can actually answer. <c>ContainsKey</c> is declared on
    /// both <see cref="IDictionary{TKey,TValue}"/> and <see cref="IReadOnlyDictionary{TKey,TValue}"/>, so it
    /// is found whenever <c>TryGetValue</c> is — but a caller that reads a <see langword="false"/> as
    /// "the key is absent" has to know the difference between that and "there was nothing to ask".
    /// </summary>
    public bool CanTestDictionaryKey => _genericContainsKeyMethod is not null;

    public bool IsStringKeyedGenericDictionary { get; }
    public bool IsGenericDictionary { get; }
    public bool IsNonStringKeyedGenericDictionary { get; }
    public Type? GenericDictionaryKeyType => _keyType;
    public Type? GenericDictionaryValueType => _valueType;
    public bool IsEnumerable { get; }
    public bool IsDisposable { get; }
    public bool IsAsyncDisposable { get; }
    public PropertyInfo? LengthProperty { get; }

    public bool Iterable => IsArrayLike || IsDictionary || IsEnumerable;

    public PropertyInfo? KeysAccessor => _keysAccessor;

    public MethodInfo? ToJsonMethod => _toJsonMethod;

    public static TypeDescriptor Get(
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicMethods | DynamicallyAccessedMemberTypes.PublicProperties | DynamicallyAccessedMemberTypes.Interfaces)]
        Type type)
    {
        // Built here rather than in a GetOrAdd lambda: a lambda parameter carries no
        // [DynamicallyAccessedMembers], so the caller's promise about `type` was dropped at the closure
        // boundary and the whole analysis below read as unannotated in every trimming build.
        if (_cache.TryGetValue(type, out var cached))
        {
            return cached;
        }

        // GetOrAdd's value overload rather than TryAdd, so that a race still hands every caller the same
        // descriptor instance the dictionary holds - which is what the factory overload guaranteed.
        return _cache.GetOrAdd(type, new TypeDescriptor(type));
    }

    /// <summary>
    /// Whether the type is a struct with no public member that can be set, such as a number, an enum,
    /// <c>OSPlatform</c> or <c>JsonElement</c>, or a tuple. Building one from the entries of an object would give its
    /// default for every object, a value that the script never passed. An empty class is different: it is what
    /// <c>{}</c> asks for.
    /// </summary>
    /// <remarks>
    /// Overload scoring asks this for every candidate, so the answer is kept. It is not part of the constructor, as it
    /// reads the fields too, which <see cref="Get"/> does not ask of its callers.
    /// </remarks>
    public static bool IsStructWithoutPlaceForAnEntry(
        [DynamicallyAccessedMembers(InteropHelper.DefaultDynamicallyAccessedMemberTypes)] Type type)
    {
        if (!type.IsValueType)
        {
            return false;
        }

        var descriptor = Get(type);
        if (!descriptor._isStructWithoutPlaceForAnEntryResolved)
        {
            descriptor._isStructWithoutPlaceForAnEntry = !HasPlaceForAnEntry(type, descriptor);
            descriptor._isStructWithoutPlaceForAnEntryResolved = true;
        }

        return descriptor._isStructWithoutPlaceForAnEntry;
    }

    private static bool HasPlaceForAnEntry(
        [DynamicallyAccessedMembers(InteropHelper.DefaultDynamicallyAccessedMemberTypes)] Type type,
        TypeDescriptor descriptor)
    {
        if (type.IsPrimitive || type.IsEnum || type.IsByRefLike)
        {
            // Answered without a look at the members: a primitive has none to set, the value of an enum is a public
            // field, and a ref struct cannot be boxed, so no argument can carry one.
            return false;
        }

        if (IsValueTuple(type))
        {
            // Only the C# compiler knows the names of (int Width, int Height). The fields are Item1 and Item2, so no
            // entry of { width: 2, height: 3 } would fit, and the script would get (0, 0).
            return false;
        }

        const BindingFlags Members = BindingFlags.Public | BindingFlags.Instance;
        if (type.GetFields(Members).Length > 0)
        {
            return true;
        }

        foreach (var property in type.GetProperties(Members))
        {
            if (property.CanWrite && property.GetIndexParameters().Length == 0)
            {
                return true;
            }
        }

        // a dictionary takes the entries themselves
        return typeof(IDictionary).IsAssignableFrom(type) && descriptor.IsStringKeyedGenericDictionary;
    }

    /// <summary>
    /// Whether the type is a tuple of C#. <c>ITuple</c> would say it, but netstandard2.0 does not have it.
    /// </summary>
    public static bool IsValueTuple(Type type)
        => type.IsGenericType && type.FullName?.StartsWith("System.ValueTuple`", StringComparison.Ordinal) == true;

#if !NETFRAMEWORK && !NETSTANDARD2_0
    // An object of script is an ExpandoObject for the converter. Nothing else keeps what its interface declares, and without
    // that a trimmed program sees no dictionary in it and makes no host object of it.
    [DynamicDependency(DynamicallyAccessedMemberTypes.PublicMethods | DynamicallyAccessedMemberTypes.PublicProperties, typeof(IDictionary<string, object>))]
#endif
    private static void Analyze(
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicMethods | DynamicallyAccessedMemberTypes.PublicProperties | DynamicallyAccessedMemberTypes.Interfaces)]
        Type type,
        out bool isCollection,
        out bool isEnumerable,
        out bool isDictionary,
        out MethodInfo? tryGetValueMethod,
        out PropertyInfo? keysAccessor,
        out Type? keyType,
        out Type? valueType,
        out PropertyInfo? lengthProperty,
        out PropertyInfo? integerIndexer,
        out MethodInfo? toJsonMethod,
        out MethodInfo? genericContainsKeyMethod,
        out MethodInfo? genericIndexerSetMethod,
        out MethodInfo? genericRemoveMethod,
        out PropertyInfo? entriesIsReadOnlyProperty)
    {
        AnalyzeType(
            type,
            out isCollection,
            out isEnumerable,
            out isDictionary,
            out tryGetValueMethod,
            out keysAccessor,
            out keyType,
            out valueType,
            out lengthProperty,
            out integerIndexer,
            out toJsonMethod,
            out genericContainsKeyMethod,
            out genericIndexerSetMethod,
            out genericRemoveMethod,
            out entriesIsReadOnlyProperty);

        foreach (var t in type.GetInterfaces())
        {
            AnalyzeType(
                t,
                out var isCollectionForSubType,
                out var isEnumerableForSubType,
                out var isDictionaryForSubType,
                out var tryGetValueMethodForSubType,
                out var keysAccessorForSubType,
                out var keyTypeForSubType,
                out var valueTypeForSubType,
                out var lengthPropertyForSubType,
                out var integerIndexerForSubType,
                out var toJsonMethodForSubType,
                out var genericContainsKeyMethodForSubType,
                out var genericIndexerSetMethodForSubType,
                out var genericRemoveMethodForSubType,
                out var entriesIsReadOnlyPropertyForSubType);

            isCollection |= isCollectionForSubType;
            isEnumerable |= isEnumerableForSubType;
            isDictionary |= isDictionaryForSubType;

            tryGetValueMethod ??= tryGetValueMethodForSubType;
            keysAccessor ??= keysAccessorForSubType;
            keyType ??= keyTypeForSubType;
            valueType ??= valueTypeForSubType;
            lengthProperty ??= lengthPropertyForSubType;
            integerIndexer ??= integerIndexerForSubType;
            toJsonMethod ??= toJsonMethodForSubType;
            genericContainsKeyMethod ??= genericContainsKeyMethodForSubType;
            genericIndexerSetMethod ??= genericIndexerSetMethodForSubType;
            genericRemoveMethod ??= genericRemoveMethodForSubType;
            entriesIsReadOnlyProperty ??= entriesIsReadOnlyPropertyForSubType;
        }
    }

    private static void AnalyzeType(
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicMethods | DynamicallyAccessedMemberTypes.PublicProperties)]
        Type type,
        out bool isCollection,
        out bool isEnumerable,
        out bool isDictionary,
        out MethodInfo? tryGetValueMethod,
        out PropertyInfo? keysAccessor,
        out Type? keyType,
        out Type? valueType,
        out PropertyInfo? lengthProperty,
        out PropertyInfo? integerIndexer,
        out MethodInfo? toJsonMethod,
        out MethodInfo? genericContainsKeyMethod,
        out MethodInfo? genericIndexerSetMethod,
        out MethodInfo? genericRemoveMethod,
        out PropertyInfo? entriesIsReadOnlyProperty)
    {
        isCollection = typeof(ICollection).IsAssignableFrom(type);
        isEnumerable = typeof(IEnumerable).IsAssignableFrom(type);
        integerIndexer = _listType.IsAssignableFrom(type) ? _listIndexer : null;

        isDictionary = typeof(IDictionary).IsAssignableFrom(type);
        lengthProperty = type.GetProperty("Count") ?? type.GetProperty("Length");

        tryGetValueMethod = null;
        keysAccessor = null;
        keyType = null;
        valueType = null;
        genericContainsKeyMethod = null;
        genericIndexerSetMethod = null;
        genericRemoveMethod = null;
        entriesIsReadOnlyProperty = null;
        // Find parameterless toJSON method to match JSON.stringify's expected signature
        // Note: The method name uses camelCase (toJSON) to match the JavaScript specification
        toJsonMethod = type.GetMethod("toJSON", BindingFlags.Public | BindingFlags.Instance, null, Type.EmptyTypes, null);

        if (type.IsGenericType)
        {
            var genericTypeDefinition = type.GetGenericTypeDefinition();

            // capture metadata for any IDictionary<TKey,TValue> / IReadOnlyDictionary<TKey,TValue>
            var isGenericDictionary = genericTypeDefinition == _genericDictionaryType;
            var isReadOnlyGenericDictionary = genericTypeDefinition == _readOnlyGenericDictionaryType;
            if (isGenericDictionary || isReadOnlyGenericDictionary)
            {
                var genericKeyType = type.GenericTypeArguments[0];
                tryGetValueMethod ??= type.GetMethod("TryGetValue");
                keysAccessor ??= type.GetProperty("Keys");
                keyType ??= genericKeyType;
                valueType ??= type.GenericTypeArguments[1];

                // ContainsKey is declared on both IDictionary<,> and IReadOnlyDictionary<,>
                genericContainsKeyMethod ??= type.GetMethod("ContainsKey", [genericKeyType]);

                if (isGenericDictionary)
                {
                    genericRemoveMethod ??= type.GetMethod("Remove", [genericKeyType]);
                    var indexerProperty = type.GetProperty("Item", [genericKeyType]);
                    genericIndexerSetMethod ??= indexerProperty?.GetSetMethod();
                }
            }

            isCollection |= genericTypeDefinition == typeof(IReadOnlyCollection<>) || genericTypeDefinition == typeof(ICollection<>);
            if (genericTypeDefinition == typeof(ICollection<>)
                && type.GenericTypeArguments[0] is { IsGenericType: true } element
                && element.GetGenericTypeDefinition() == typeof(KeyValuePair<,>))
            {
                entriesIsReadOnlyProperty = type.GetProperty(nameof(ICollection<int>.IsReadOnly));
            }

            if (genericTypeDefinition == typeof(IList<>))
            {
                integerIndexer ??= type.GetProperty("Item");
            }
            isDictionary |= isGenericDictionary || isReadOnlyGenericDictionary;
        }
    }

    /// <summary>
    /// The half of <see cref="IsAddressedByKeyOnly"/> that is not about the dictionary: whether
    /// <paramref name="type"/>'s list contract, if it has one, lists its entries rather than its values.
    /// </summary>
    private static bool ListsEntriesRatherThanValues(
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties | DynamicallyAccessedMemberTypes.Interfaces)]
        Type type,
        Type keyType,
        Type? valueType)
    {
        var elementType = ListElementType(type);
        if (elementType is not null)
        {
            return elementType != valueType || !DeclaresListIndexer(type, keyType);
        }

        if (_listType.IsAssignableFrom(type))
        {
            // a non-generic IList says nothing about what it holds, so only the indexer can tell: one the type
            // declares itself is a list of its values, as for a generic list
            return !DeclaresListIndexer(type, keyType);
        }

        // not a list at all: an ordinary dictionary
        return false;
    }

    /// <summary>
    /// Whether <paramref name="type"/> declares an integer indexer of its own that is its list's rather than its
    /// dictionary's: one taking <paramref name="keyType"/> is the dictionary's indexer, as on an int-keyed dictionary.
    /// </summary>
    private static bool DeclaresListIndexer(
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties)] Type type,
        Type keyType)
    {
        if (keyType == _stringType)
        {
            // no integer indexer can be a string-keyed dictionary's
            return TypeResolver.DeclaredIntegerIndexer(type) is not null;
        }

        foreach (var candidate in type.GetProperties())
        {
            var indexParameters = candidate.GetIndexParameters();
            if (indexParameters.Length == 1
                && indexParameters[0].ParameterType != keyType
                && ObjectWrapper.IsIntegerIndexParameter(indexParameters[0].ParameterType))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// The element type of the generic list contract <paramref name="type"/> implements, <see cref="IList{T}"/> or
    /// <see cref="IReadOnlyList{T}"/>, the exposed type ahead of its interfaces as the wrapper factory resolves them.
    /// <see langword="null"/> for none, which a non-generic <see cref="IList"/> may still be.
    /// </summary>
    private static Type? ListElementType(
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.Interfaces)] Type type)
    {
        var elementType = GenericListElementType(type);
        if (elementType is not null)
        {
            return elementType;
        }

        foreach (var contract in type.GetInterfaces())
        {
            elementType = GenericListElementType(contract);
            if (elementType is not null)
            {
                return elementType;
            }
        }

        return null;
    }

    private static Type? GenericListElementType(Type contract)
    {
        if (!contract.IsGenericType)
        {
            return null;
        }

        var definition = contract.GetGenericTypeDefinition();
        return definition == typeof(IList<>) || definition == typeof(IReadOnlyList<>)
            ? contract.GenericTypeArguments[0]
            : null;
    }

    /// <summary>
    /// Whether the compiled lanes may cast <paramref name="key"/> straight to the dictionary's key type.
    /// A key that is not already an instance of it keeps the reflection path, whose
    /// <see cref="ArgumentException"/> for a mismatched key is the established behaviour.
    /// </summary>
    private bool KeyFitsCompiledLane(object key)
    {
        return IsStringKeyedGenericDictionary ? key is string : _keyType!.IsInstanceOfType(key);
    }

    /// <summary>
    /// Whether <paramref name="method"/>'s first parameter is exactly the key type
    /// <see cref="KeyFitsCompiledLane"/> guards with. The member and the key type are read off the same
    /// interface in <see cref="AnalyzeType"/>, so they agree in practice; verifying it keeps a type whose
    /// interface map surprises us on the reflection path rather than emitting a cast that could fail.
    /// </summary>
    private bool KeyParameterMatchesGuard(MethodInfo? method)
    {
        return method is not null
               && method.GetParameters() is [{ ParameterType: var keyParameterType }, ..]
               && keyParameterType == _keyType;
    }

    public bool TryGetDictionaryValue(object target, object key, out object? o)
    {
        if (!_compiledValueGetterResolved)
        {
            _compiledValueGetter = KeyParameterMatchesGuard(_tryGetValueMethod)
                ? CompiledKeyedAccessor.GetValueGetter(_tryGetValueMethod)
                : null;
            _compiledValueGetterResolved = true;
        }

        var getter = _compiledValueGetter;
        if (getter is not null && KeyFitsCompiledLane(key))
        {
            return TryGetDictionaryValueCompiled(getter, target, key, out o);
        }

        return TryGetDictionaryValueReflection(target, key, out o);
    }

    private static bool TryGetDictionaryValueCompiled(
        CompiledKeyedAccessor.KeyedValueGetter getter,
        object target,
        object key,
        out object? o)
    {
        Exception? thrown = null;
        try
        {
            return getter(target, key, out o);
        }
        catch (KeyNotFoundException)
        {
            o = null;
            return false;
        }
        catch (Exception exception) when (HostException.NeedsWrapper(exception) && ExceptionFilter.Keep(exception, ref thrown))
        {
            // reflection wraps whatever the dictionary throws, the compiled delegate rethrows it as-is:
            // normalize so the callers' TargetInvocationException handling stays identical
            throw new TargetInvocationException(thrown);
        }
    }

    private bool TryGetDictionaryValueReflection(object target, object key, out object? o)
    {
        // IDictionary<,>.TryGetValue / IReadOnlyDictionary<,>.TryGetValue do not throw KeyNotFoundException,
        // but a custom implementation of either interface might — keep the catch defensively.
        try
        {
            object?[] parameters = [key, _valueType!.IsValueType ? Activator.CreateInstance(_valueType) : null];
            var result = HostException.InvokeEntryMember(_tryGetValueMethod!, target, parameters) is true;
            o = parameters[1];
            return result;
        }
        catch (TargetInvocationException tie) when (tie.InnerException is KeyNotFoundException)
        {
            o = null;
            return false;
        }
    }

    public bool ContainsDictionaryKey(object target, object key)
    {
        if (_genericContainsKeyMethod is null)
        {
            return false;
        }

        if (!_compiledContainsKeyResolved)
        {
            _compiledContainsKey = KeyParameterMatchesGuard(_genericContainsKeyMethod)
                ? CompiledKeyedAccessor.GetKeyPredicate(_genericContainsKeyMethod)
                : null;
            _compiledContainsKeyResolved = true;
        }

        var containsKey = _compiledContainsKey;
        if (containsKey is not null && KeyFitsCompiledLane(key))
        {
            return InvokeKeyPredicateCompiled(containsKey, target, key);
        }

        return HostException.InvokeEntryMember(_genericContainsKeyMethod, target, key) is true;
    }

    /// <summary>
    /// Whether <paramref name="target"/>, a generic dictionary of this type, lets script change its entries: the type
    /// carries the <see cref="IDictionary{TKey,TValue}"/> write contract and the instance does not report itself
    /// read-only, as a <c>ReadOnlyDictionary</c>, an <c>ImmutableDictionary</c> or a <c>FrozenDictionary</c> does.
    /// </summary>
    /// <remarks>
    /// Asked of the instance every time rather than remembered, since <c>IsReadOnly</c> is the instance's answer. The
    /// non-generic <see cref="IDictionary"/> every dictionary of the base class library implements answers it with an
    /// interface call; any other one is asked through its entry collection, out of line.
    /// </remarks>
    public bool AcceptsEntryWrites(object target)
    {
        if (_genericIndexerSetMethod is null)
        {
            // IReadOnlyDictionary<,> alone: there is no write to accept
            return false;
        }

        if (target is IDictionary dictionary)
        {
            return !dictionary.IsReadOnly;
        }

        return _entriesIsReadOnlyProperty is null || !EntriesAreReadOnly(target);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private bool EntriesAreReadOnly(object target)
        => HostException.InvokeEntryMember(_entriesIsReadOnlyProperty!.GetMethod!, target) is true;

    public bool TrySetDictionaryValue(object target, object key, object? value)
    {
        if (_genericIndexerSetMethod is null)
        {
            return false;
        }

        if (!_compiledValueSetterResolved)
        {
            _compiledValueSetter = KeyParameterMatchesGuard(_genericIndexerSetMethod)
                                  && _genericIndexerSetMethod.GetParameters() is [_, { ParameterType: var valueParameterType }]
                                  && valueParameterType == _valueType
                ? CompiledKeyedAccessor.GetValueSetter(_genericIndexerSetMethod)
                : null;
            _compiledValueSetterResolved = true;
        }

        try
        {
            var setter = _compiledValueSetter;
            if (setter is not null && KeyFitsCompiledLane(key) && ValueFitsCompiledLane(value))
            {
                InvokeSetterCompiled(setter, target, key, value);
            }
            else
            {
                HostException.InvokeEntryMember(_genericIndexerSetMethod, target, key, value);
            }

            return true;
        }
        catch (TargetInvocationException tie) when (tie.InnerException is ArgumentException or InvalidCastException or NotSupportedException
                                                    && !Throw.MustPropagateHostException(tie.InnerException))
        {
            // NotSupportedException is the collection contracts' answer for a read-only dictionary
            // (ReadOnlyDictionary, ImmutableDictionary, FrozenDictionary): a refused write, not a failure. Its
            // PlatformNotSupportedException is one the engine always lets through, so the shared list decides.
            return false;
        }
    }

    /// <summary>
    /// Removes <paramref name="key"/>, answering <see langword="false"/> when the dictionary refuses to remove
    /// anything: it has no <c>Remove</c>, or it is read-only and says so with
    /// <see cref="NotSupportedException"/>. A key it did not hold is not a refusal.
    /// </summary>
    public bool TryRemoveDictionaryValue(object target, object key)
    {
        if (_genericRemoveMethod is null)
        {
            return false;
        }

        if (!_compiledRemoveResolved)
        {
            _compiledRemove = KeyParameterMatchesGuard(_genericRemoveMethod)
                ? CompiledKeyedAccessor.GetKeyPredicate(_genericRemoveMethod)
                : null;
            _compiledRemoveResolved = true;
        }

        try
        {
            var remove = _compiledRemove;
            if (remove is not null && KeyFitsCompiledLane(key))
            {
                InvokeKeyPredicateCompiled(remove, target, key);
            }
            else
            {
                HostException.InvokeEntryMember(_genericRemoveMethod, target, key);
            }

            return true;
        }
        catch (TargetInvocationException tie) when (tie.InnerException is NotSupportedException
                                                    && !Throw.MustPropagateHostException(tie.InnerException))
        {
            return false;
        }
    }

    /// <summary>
    /// Whether the compiled setter may cast <paramref name="value"/> straight to the dictionary's value
    /// type. Reflection additionally performs widening conversions, which an <c>unbox.any</c> cannot do, so
    /// anything not already an instance keeps the reflection path — as does a <see langword="null"/> for a
    /// non-nullable value type, whose <see cref="ArgumentException"/> is the established behaviour.
    /// </summary>
    private bool ValueFitsCompiledLane(object? value)
    {
        var valueType = _valueType;
        if (valueType is null)
        {
            return false;
        }

        var underlyingType = Nullable.GetUnderlyingType(valueType);

        if (value is null)
        {
            // unbox.any of a null reference yields the empty Nullable<T>, which is what reflection stores too
            return !valueType.IsValueType || underlyingType is not null;
        }

        // a Nullable<T> never has a boxed form of its own: the value arrives boxed as T, and unbox.any
        // Nullable<T> accepts exactly that
        return valueType.IsInstanceOfType(value) || underlyingType?.IsInstanceOfType(value) == true;
    }

    private static bool InvokeKeyPredicateCompiled(
        CompiledKeyedAccessor.KeyedPredicate predicate,
        object target,
        object key)
    {
        Exception? thrown = null;
        try
        {
            return predicate(target, key);
        }
        catch (Exception exception) when (HostException.NeedsWrapper(exception) && ExceptionFilter.Keep(exception, ref thrown))
        {
            // reflection wraps whatever the dictionary throws, the compiled delegate rethrows it as-is:
            // normalize so the callers' TargetInvocationException handling stays identical
            throw new TargetInvocationException(thrown);
        }
    }

    private static void InvokeSetterCompiled(
        CompiledKeyedAccessor.KeyedValueSetter setter,
        object target,
        object key,
        object? value)
    {
        Exception? thrown = null;
        try
        {
            setter(target, key, value);
        }
        catch (Exception exception) when (HostException.NeedsWrapper(exception) && ExceptionFilter.Keep(exception, ref thrown))
        {
            throw new TargetInvocationException(thrown);
        }
    }
}
