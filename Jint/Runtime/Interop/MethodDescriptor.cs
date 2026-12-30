using Jint.Native;
using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using Jint.Extensions;

namespace Jint.Runtime.Interop;

internal sealed class MethodDescriptor
{
    internal MethodDescriptor(MethodBase method)
    {
        Method = method;
        Parameters = method.GetParameters();
        IsExtensionMethod = method.IsDefined(typeof(ExtensionAttribute), true);
        // MethodBase.IsGenericMethod ends up in RuntimeMethodHandle::HasMethodInstantiation, a
        // non-trivial reflection call; cache it so the per-call binding path never pays for it.
        IsGenericMethod = method.IsGenericMethod;
        IsGenericMethodDefinition = method is MethodInfo { IsGenericMethodDefinition: true };
        IsStatic = method.IsStatic;
        DeclaringType = method.DeclaringType;
        ReturnType = (method as MethodInfo)?.ReturnType;

        foreach (var parameter in Parameters)
        {
            if (Attribute.IsDefined(parameter, typeof(ParamArrayAttribute)))
            {
                HasParams = true;
                break;
            }

            if (parameter.HasDefaultValue)
            {
                ParameterDefaultValuesCount++;
            }
        }

        ParameterFlags = Parameters.Length == 0 ? [] : new InteropParameterFlags[Parameters.Length];
        for (var i = 0; i < Parameters.Length; i++)
        {
            ParameterFlags[i] = ComputeParameterFlags(Parameters[i].ParameterType);
        }

        if (ParameterDefaultValuesCount > 0)
        {
            _parameterDefaultValues = ResolveDefaultValues(Parameters);
        }
    }

    /// <summary>
    /// The value the reflection binder would substitute for each elided optional argument, resolved once so that a call
    /// can supply it itself, which keeps the fast invoker where there is one, and so that the compiled invoker can bake it
    /// into its thunk. <see cref="DBNull"/> marks a parameter whose default only the binder can produce.
    /// </summary>
    private readonly object?[]? _parameterDefaultValues;

    /// <summary>
    /// The declared default for parameter <paramref name="index"/>, or <see cref="DBNull.Value"/> when this
    /// descriptor cannot supply one itself.
    /// </summary>
    internal object? GetDefaultValue(int index)
    {
        var defaults = _parameterDefaultValues;
        return defaults is not null && (uint) index < (uint) defaults.Length ? defaults[index] : DBNull.Value;
    }

    private static object?[] ResolveDefaultValues(ParameterInfo[] parameters)
    {
        var defaults = new object?[parameters.Length];
        for (var i = 0; i < parameters.Length; i++)
        {
            defaults[i] = ResolveDefaultValue(parameters[i]);
        }

        return defaults;
    }

    /// <summary>
    /// The value that <paramref name="parameter"/> declares for a call that leaves it out, or <see cref="DBNull.Value"/> when
    /// there is none that this can supply.
    /// </summary>
    internal static object? ResolveDefaultValue(ParameterInfo parameter)
    {
        object? declared;
        try
        {
            if (!parameter.HasDefaultValue)
            {
                return DBNull.Value;
            }

            declared = parameter.DefaultValue;
            var type = parameter.ParameterType;
            type = type.IsByRef ? type.GetElementType()! : type;
            if (declared is not null && !type.IsInstanceOfType(declared))
            {
                // The metadata has only a number for these, which is no value of the parameter's type. What else does not fit
                // is left to the binder.
                type = Nullable.GetUnderlyingType(type) ?? type;
                declared = declared switch
                {
                    int number when type == typeof(IntPtr) => (IntPtr) number,
                    uint number when type == typeof(UIntPtr) => (UIntPtr) number,
                    _ when type.IsEnum => Enum.ToObject(type, declared),
                    _ => DBNull.Value,
                };
            }
        }
        catch (Exception)
        {
            // malformed or otherwise unreadable constant metadata, or the default of a DateTime on the .NET Framework: leave
            // it to the binder
            return DBNull.Value;
        }

        // Missing.Value is what an [Optional] parameter carrying no constant reports, and it is the very
        // sentinel being substituted - hand those back to the binder rather than looping on them. DBNull is
        // the binder's own "no default" marker and cannot be a C# parameter default, so it is a safe sentinel.
        if (ReferenceEquals(declared, System.Type.Missing) || declared is DBNull)
        {
            return DBNull.Value;
        }

        return declared;
    }

    public MethodBase Method { get; }
    public ParameterInfo[] Parameters { get; }
    public bool HasParams { get; }
    public int ParameterDefaultValuesCount { get; }
    public bool IsExtensionMethod { get; }

    /// <summary>
    /// Cached <see cref="MethodBase.IsGenericMethod"/> — the reflection property is a per-call
    /// hotspot in argument binding, so it is computed once in the constructor.
    /// </summary>
    public bool IsGenericMethod { get; }

    /// <summary>
    /// Cached "<see cref="Method"/> is a <see cref="MethodInfo"/> whose
    /// <see cref="MethodBase.IsGenericMethodDefinition"/> is true" — same rationale as
    /// <see cref="IsGenericMethod"/>, it is read per call while resolving a generic method.
    /// </summary>
    public bool IsGenericMethodDefinition { get; }

    /// <summary>
    /// Cached <see cref="MethodBase.IsStatic"/> — read on every call to decide whether the receiver
    /// has to be type-checked, and the virtual reflection property shows up in interop call profiles.
    /// </summary>
    public bool IsStatic { get; }

    /// <summary>
    /// Cached <see cref="MemberInfo.DeclaringType"/> — read on every call to validate the receiver.
    /// </summary>
    public Type? DeclaringType { get; }

    /// <summary>
    /// Cached <see cref="MethodInfo.ReturnType"/>, or <see langword="null"/> when <see cref="Method"/>
    /// is a <see cref="ConstructorInfo"/> — read on every call to map the CLR result back to a
    /// <see cref="JsValue"/>.
    /// </summary>
    public Type? ReturnType { get; }

    /// <summary>
    /// Facts about each parameter type that argument binding consults on every call — computed
    /// once so the per-call loop avoids reflection checks (and the boxing ToObject detour that
    /// only generic-shaped parameters need). Valid for <see cref="Parameters"/> only; a resolved
    /// generic method's parameters must be re-classified with <see cref="ComputeParameterFlags"/>.
    /// </summary>
    public InteropParameterFlags[] ParameterFlags { get; }

    /// <summary>
    /// Whether the parameter at <paramref name="index"/> takes <paramref name="value"/> as far as its kind goes: only
    /// one typed as a kind of <see cref="JsValue"/> refuses any, because nothing converts for it.
    /// </summary>
    internal bool AcceptsJsValue(int index, JsValue value)
        => (ParameterFlags[index] & InteropParameterFlags.JsValueAssignable) == InteropParameterFlags.None
           || InteropHelper.AcceptsJsValue(Parameters[index].ParameterType, value);

    public static InteropParameterFlags ComputeParameterFlags(Type parameterType)
    {
        var flags = InteropParameterFlags.None;
        if (typeof(JsValue).IsAssignableFrom(parameterType))
        {
            flags |= InteropParameterFlags.JsValueAssignable;
        }
        if (parameterType.IsGenericParameter || parameterType.IsGenericType)
        {
            flags |= InteropParameterFlags.GenericLike;
        }
        if (parameterType == typeof(JsValue[]))
        {
            flags |= InteropParameterFlags.JsValueArray;
        }
        return flags;
    }

#if NET8_0_OR_GREATER
    // Process-wide L2 caches for the invoker machinery, keyed by the reflected member.
    //
    // MethodDescriptor instances live on the ReflectionAccessor that TypeResolver.GetAccessor caches,
    // so they are only shared as far as the resolver is. With a purely per-instance cache every Engine
    // configured with a resolver of its own would re-emit an invoke stub and re-compile the whole
    // expression tree for every host method it called, which dominates the common
    // fresh-Engine-per-operation embedding pattern.
    //
    // Keying on the MethodBase is sound because every input the builders consume is derived purely
    // from that MethodBase - CompiledMethodInvoker.TryBuild reads Method, Parameters
    // (== method.GetParameters()), HasParams / ParameterDefaultValuesCount (parameter attributes),
    // IsGenericMethod and IsExtensionMethod, all computed from the MethodBase in the constructor -
    // and the delegate it produces closes over nothing Engine-specific: only the open invocation
    // delegate created from the same MethodBase, the JsValue.Undefined / JsValue.Null process-wide
    // singletons, the public JsValue implicit operators and JsValueExtensions accessors. The
    // Engine-affine policy decisions (custom object converters, a custom ClrTypeConverter, receiver
    // type checks) live at the call site in MethodInfoFunction.Call and gate *use* of the invoker,
    // never its construction, so one Engine's policy can never leak into another through this cache.
    //
    // Trade-off: a static cache keyed by MethodBase pins that MethodBase - and therefore its
    // declaring assembly - for the lifetime of the process. That matches the precedent already set
    // by this codebase's other process-wide reflection caches (TypeDescriptor._cache,
    // CompiledMemberAccessor's four delegate tables, ReflectionExtensions._operatorOverloadMethodCache,
    // DefaultTypeConverter._knownCastOperators).
    //
    // A concurrent duplicate build for the same key is benign (both produce equivalent invokers and
    // one is discarded), matching the existing lazy-init contract; the dictionaries themselves are
    // thread-safe.
    private static readonly ConcurrentDictionary<MethodInfo, MethodInvoker> _sharedMethodInvokers = new();
    private static readonly ConcurrentDictionary<ConstructorInfo, ConstructorInvoker> _sharedConstructorInvokers = new();

    // A null value is the "known ineligible" sentinel so an ineligible method is never re-probed.
    private static readonly ConcurrentDictionary<MethodBase, CompiledMethodInvoker.Invoker?> _sharedCompiledInvokers = new();

    // Per-instance L1 caches over the shared dictionaries, so the steady-state per-call path stays a
    // plain field read with no dictionary probe - only a descriptor's first miss consults L2.
    // Benign race - last writer wins.
    private MethodInvoker? _methodInvoker;
    private ConstructorInvoker? _constructorInvoker;

    // lazily built strongly-typed invoker for the exact-type numeric/string/bool fast lane.
    // Once _compiledInvokerUnavailable is set the method is permanently ineligible (or the runtime
    // cannot JIT the lambda) and we never retry.
    private CompiledMethodInvoker.Invoker? _compiledInvoker;
    private bool _compiledInvokerUnavailable;

    // Lazily resolved, like the invoker itself: the answer is a pure function of ReturnType, so a
    // duplicate resolve is harmless and only engines that actually registered an object converter
    // ever ask (see the gate in MethodInfoFunction.Call).
    private bool _returnValueVisibilityResolved;
    private bool _returnValueIsInvisibleToObjectConverters;

    // The last converter-type filter that answered "does not claim ReturnType", or null if none
    // has. The method-invoker twin of CompilableMemberAccessor's memo, with the same safety
    // argument: descriptors are shared across engines whose filters differ, so the filter
    // reference is the memo key; only the negative verdict is stored, written after that filter
    // answered and compared only by reference, so an unsynchronized stale read can at worst
    // recompute — never wrongly bypass a converter. The affirmative verdict takes the call off
    // the compiled lane entirely, a path far more expensive than the probe this memo saves.
    private ObjectConverterTypeFilter? _returnTypeUnclaimedBy;

    // The argument-binding twin of the memo above. The compiled invoker binds every argument itself, so the
    // question is asked of the whole parameter list rather than of one type - and the answer is a pure
    // function of (Parameters, filter), so the same negative-only memo applies for the same reason.
    private TypeConverterTargetFilter? _parameterTypesUnclaimedBy;

    /// <summary>
    /// Whether <paramref name="filter"/> claims this method's return type, with the negative
    /// answer — the one every call on the compiled lane has to have — memoized per filter.
    /// </summary>
    internal bool ReturnTypeClaimedBy(ObjectConverterTypeFilter filter)
    {
        if (ReferenceEquals(_returnTypeUnclaimedBy, filter))
        {
            return false;
        }

        if (filter.Claims(ReturnType))
        {
            return true;
        }

        _returnTypeUnclaimedBy = filter;
        return false;
    }

    /// <summary>
    /// Whether <paramref name="filter"/> claims any of this method's parameter types as a conversion target,
    /// which is what the reflection path would consult the converter with when binding the argument.
    /// </summary>
    internal bool ParameterTypesClaimedBy(TypeConverterTargetFilter filter)
    {
        if (ReferenceEquals(_parameterTypesUnclaimedBy, filter))
        {
            return false;
        }

        foreach (var parameter in Parameters)
        {
            if (filter.Claims(parameter.ParameterType))
            {
                return true;
            }
        }

        _parameterTypesUnclaimedBy = filter;
        return false;
    }

    /// <summary>
    /// Whether this method's return value is one that registered <see cref="ObjectConverter"/>s
    /// could never observe, so the compiled invoker may produce the <see cref="JsValue"/> itself
    /// even when converters are registered. See
    /// <see cref="CompiledMethodInvoker.ReturnValueIsInvisibleToObjectConverters"/>.
    /// </summary>
    internal bool ReturnValueIsInvisibleToObjectConverters
    {
        get
        {
            if (!_returnValueVisibilityResolved)
            {
                _returnValueIsInvisibleToObjectConverters = CompiledMethodInvoker.ReturnValueIsInvisibleToObjectConverters(ReturnType);
                _returnValueVisibilityResolved = true;
            }

            return _returnValueIsInvisibleToObjectConverters;
        }
    }

    /// <summary>
    /// Returns a compiled delegate that binds and invokes this method without the per-call
    /// <c>object?[]</c> parameter array, argument boxing, boxed return, and return-mapper lookup —
    /// or <see langword="null"/> when the method is ineligible or the runtime cannot compile the
    /// delegate to native code. Only usable for single-candidate call sites.
    /// </summary>
    internal CompiledMethodInvoker.Invoker? GetCompiledInvoker()
    {
        if (_compiledInvoker is { } invoker)
        {
            return invoker;
        }

        if (_compiledInvokerUnavailable)
        {
            return null;
        }

        var built = _sharedCompiledInvokers.GetOrAdd(
            Method,
            static (_, descriptor) =>
            {
                // Build the delegate ONLY when the runtime will JIT it to native code. Under AOT and
                // under an interpreted-only Expression.Compile (e.g. Mono interpreter)
                // IsDynamicCodeCompiled is false, and an interpreted lambda is slower than the
                // cached MethodInvoker reflection path, so we decline and keep that path.
                if (!RuntimeFeature.IsDynamicCodeCompiled
                    || !CompiledMethodInvoker.TryBuild(descriptor, out var compiled))
                {
                    return null;
                }

                return compiled;
            },
            this);

        if (built is null)
        {
            _compiledInvokerUnavailable = true;
            return null;
        }

        _compiledInvoker = built;
        return built;
    }
#endif

    /// <summary>
    /// Invokes the method using a cached fast invoker when available. Target exceptions are wrapped in
    /// <see cref="TargetInvocationException"/> as <see cref="HostException.NeedsWrapper(Engine, Exception)"/> says.
    /// </summary>
    public object? Invoke(Engine engine, object? instance, object?[] parameters)
    {
#if NET8_0_OR_GREATER
        return Invoke(engine, instance, parameters.AsSpan());
#else
        return HostException.Invoke(engine, Method, instance, parameters);
#endif
    }

#if NET8_0_OR_GREATER
    /// <summary>
    /// Invokes the method using a cached fast invoker; the span may be a slice of a pooled,
    /// oversized buffer. Target exceptions are wrapped in <see cref="TargetInvocationException"/> as
    /// <see cref="HostException.NeedsWrapper(Engine, Exception)"/> says.
    /// </summary>
    private object? Invoke(Engine engine, object? instance, Span<object?> parameters)
    {
        // MethodInvoker/ConstructorInvoker don't perform Type.Missing default-value substitution. Doing it
        // here - with the very value the binder would have picked - keeps the fast invoker for the common
        // "host method with one optional argument" shape; only a parameter whose default the binder alone
        // can produce still falls back to MethodBase.Invoke, where its ArgumentException is unchanged.
        if (ParameterDefaultValuesCount > 0)
        {
            for (var i = 0; i < parameters.Length; i++)
            {
                if (ReferenceEquals(parameters[i], System.Type.Missing))
                {
                    if (!TrySubstituteDefaultValues(parameters))
                    {
                        return HostException.Invoke(engine, Method, instance, parameters.ToArray());
                    }

                    break;
                }
            }
        }

        Exception? thrown = null;
        try
        {
            if (Method is MethodInfo methodInfo)
            {
                // MethodInvoker is thread-safe and designed for reuse (the BCL itself keeps one per
                // MethodInfo), so the emitted invoke stub is shared process-wide instead of being
                // re-emitted for every Engine that happens to call this method.
                var invoker = _methodInvoker ??= _sharedMethodInvokers.GetOrAdd(methodInfo, static m => MethodInvoker.Create(m));
                return invoker.Invoke(instance, parameters);
            }

            if (Method is ConstructorInfo constructorInfo)
            {
                var invoker = _constructorInvoker ??= _sharedConstructorInvokers.GetOrAdd(constructorInfo, static c => ConstructorInvoker.Create(c));
                return invoker.Invoke(parameters);
            }
        }
        catch (Exception e) when (HostException.NeedsWrapper(engine, e) && ExceptionFilter.Keep(e, ref thrown))
        {
            // MethodBase.Invoke wraps exceptions thrown by the invoked member, the fast
            // invokers rethrow them as-is - normalize so callers see the legacy shape
            throw new TargetInvocationException(thrown);
        }

        throw new NotSupportedException("Method is unknown type");
    }

    /// <summary>
    /// Replaces every <see cref="System.Type.Missing"/> in <paramref name="parameters"/> with the declared
    /// default the reflection binder would have used, returning <see langword="false"/> when some parameter
    /// has none this can supply. A partial substitution before that <see langword="false"/> is harmless: the
    /// values written are exactly the ones the binder would have picked for those slots anyway.
    /// </summary>
    private bool TrySubstituteDefaultValues(Span<object?> parameters)
    {
        var defaults = _parameterDefaultValues;
        if (defaults is null || parameters.Length != defaults.Length)
        {
            return false;
        }

        for (var i = 0; i < parameters.Length; i++)
        {
            if (!ReferenceEquals(parameters[i], System.Type.Missing))
            {
                continue;
            }

            var value = defaults[i];
            if (value is DBNull)
            {
                return false;
            }

            parameters[i] = value;
        }

        return true;
    }
#endif

    public static MethodDescriptor[] Build<T>(List<T> source) where T : MethodBase
    {
        var descriptors = new MethodDescriptor[source.Count];
        for (var i = 0; i < source.Count; i++)
        {
            descriptors[i] = new MethodDescriptor(source[i]);
        }

        return Prioritize(descriptors);
    }

    public static MethodDescriptor[] Build<T>(T[] source) where T : MethodBase
    {
        var descriptors = new MethodDescriptor[source.Length];
        for (var i = 0; i < source.Length; i++)
        {
            descriptors[i] = new MethodDescriptor(source[i]);
        }

        return Prioritize(descriptors);
    }

    private static MethodDescriptor[] Prioritize(MethodDescriptor[] descriptors)
    {
        static int CreateComparison(MethodDescriptor d1, MethodDescriptor d2)
        {
            // if its a generic method, put it on the end
            if (d1.IsGenericMethod && !d2.IsGenericMethod)
            {
                return 1;
            }

            if (d2.IsGenericMethod && !d1.IsGenericMethod)
            {
                return -1;
            }

            // put params versions to end, they can be tricky to match and can cause trouble / extra overhead
            if (d1.HasParams && !d2.HasParams)
            {
                return 1;
            }

            if (d2.HasParams && !d1.HasParams)
            {
                return -1;
            }

            // then favor less parameters
            if (d1.Parameters.Length > d2.Parameters.Length)
            {
                return 1;
            }

            if (d2.Parameters.Length > d1.Parameters.Length)
            {
                return -1;
            }

            return 0;
        }

        Array.Sort(descriptors, CreateComparison);

        return descriptors;
    }

    /// <summary>
    /// Renders a C#-like signature for error messages, e.g. "Say(String message)" or
    /// "PersonExtensions.FizzBuzz(this Person person)". Cold path only.
    /// </summary>
    public override string ToString()
    {
        var sb = new StringBuilder();
        if (Method is ConstructorInfo)
        {
            sb.Append(GetTypeName(Method.DeclaringType!));
        }
        else
        {
            if (IsExtensionMethod)
            {
                sb.Append(GetTypeName(Method.DeclaringType!)).Append('.');
            }

            sb.Append(Method.Name);

            if (Method.IsGenericMethodDefinition)
            {
                sb.Append('<');
                var genericArguments = Method.GetGenericArguments();
                for (var i = 0; i < genericArguments.Length; i++)
                {
                    if (i > 0)
                    {
                        sb.Append(", ");
                    }
                    sb.Append(genericArguments[i].Name);
                }
                sb.Append('>');
            }
        }

        sb.Append('(');
        for (var i = 0; i < Parameters.Length; i++)
        {
            if (i > 0)
            {
                sb.Append(", ");
            }

            var parameter = Parameters[i];
            if (i == 0 && IsExtensionMethod)
            {
                sb.Append("this ");
            }
            else if (HasParams && i == Parameters.Length - 1 && parameter.ParameterType.IsArray)
            {
                sb.Append("params ");
            }

            sb.Append(GetTypeName(parameter.ParameterType)).Append(' ').Append(parameter.Name);

            if (parameter.HasDefaultValue)
            {
                sb.Append(" = ").Append(parameter.DefaultValue ?? "null");
            }
        }
        sb.Append(')');

        return sb.ToString();
    }

    private static string GetTypeName(Type type)
    {
        if (type.IsArray)
        {
            return GetTypeName(type.GetElementType()!) + "[]";
        }

        if (Nullable.GetUnderlyingType(type) is { } underlyingType)
        {
            return GetTypeName(underlyingType) + "?";
        }

        if (type.IsGenericType)
        {
            var name = type.Name;
            var tickIndex = name.IndexOf('`');
            var sb = new StringBuilder(tickIndex > 0 ? name.Substring(0, tickIndex) : name);
            sb.Append('<');
            var genericArguments = type.GetGenericArguments();
            for (var i = 0; i < genericArguments.Length; i++)
            {
                if (i > 0)
                {
                    sb.Append(", ");
                }
                sb.Append(GetTypeName(genericArguments[i]));
            }
            sb.Append('>');
            return sb.ToString();
        }

        return type.Name;
    }

    /// <summary>
    /// Calls the method, or answers <see langword="false"/> without calling it when an argument does not convert.
    /// Scoring reads only the first elements of an array, so the best candidate can still refuse the call, and the
    /// caller goes on with the next one.
    /// </summary>
    public bool TryCall(Engine engine, object? instance, JsCallArguments arguments, [NotNullWhen(true)] out JsValue? result)
    {
        result = null;
        object?[] parameters = arguments.Length == 0 ? [] : new object?[arguments.Length];
        var methodParameters = Parameters;
        var parameterFlags = ParameterFlags;
        var valueCoercionType = engine.Options.Interop.ValueCoercion;

        try
        {
            for (var i = 0; i < arguments.Length; i++)
            {
                var methodParameter = methodParameters[i];
                var parameterType = methodParameter.ParameterType;
                var value = arguments[i];
                object? converted;

                if ((parameterFlags[i] & InteropParameterFlags.JsValueAssignable) != InteropParameterFlags.None)
                {
                    converted = value;
                }
                else if (value.IsUndefined() && methodParameter.IsOptional)
                {
                    // undefined is considered missing, null is considered explicit value. The binder of the .NET Framework
                    // would refuse the number that the metadata has for some types, so it gets only what is left to it.
                    var declared = GetDefaultValue(i);
                    if (declared is DBNull)
                    {
                        // The binder has nothing for an [Optional] parameter that declares no value: null gives it the one of its type.
                        declared = methodParameter.HasDefaultValue ? System.Type.Missing : null;
                    }

                    converted = declared;
                }
                else if (value is JsNumber jsNumber && InteropHelper.TryConvertNumberFast(jsNumber._value, parameterType, out converted))
                {
                    // common numeric argument converted without the generic converter
                }
                else if (!ReflectionExtensions.TryConvertViaTypeCoercion(parameterType, valueCoercionType, value, out converted)
                         && !engine._typeConverter.TryConvert(value.ToObject(), parameterType, System.Globalization.CultureInfo.InvariantCulture, out converted))
                {
                    return false;
                }

                parameters[i] = converted;
            }

            var retVal = Invoke(engine, instance, parameters);
            result = JsValue.FromObject(engine, retVal);
            return true;
        }
        catch (TargetInvocationException exception)
        {
            HostException.EndCall(engine, exception);
            return false;
        }
    }
}

/// <summary>
/// Per-parameter-type facts consulted by interop argument binding on every call.
/// </summary>
[Flags]
internal enum InteropParameterFlags : byte
{
    None = 0,

    /// <summary>
    /// The parameter is a JsValue or one kind of it: the argument is passed as it is, when
    /// <see cref="InteropHelper.AcceptsJsValue"/> says that it fits.
    /// </summary>
    JsValueAssignable = 1,

    /// <summary>Generic parameter or generic type — the only shapes the generic-binding probe can match.</summary>
    GenericLike = 2,

    /// <summary>The parameter is exactly JsValue[] (the params JsValue[] host signature).</summary>
    JsValueArray = 4,
}
