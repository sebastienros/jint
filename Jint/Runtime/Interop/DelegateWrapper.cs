using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Jint.Extensions;
using Jint.Native;
using Jint.Native.Function;

namespace Jint.Runtime.Interop;

/// <summary>
/// Represents a FunctionInstance wrapper around a CLR method. This is used by user to pass
/// custom methods to the engine.
/// </summary>
internal sealed class DelegateWrapper : Function
{
    private static readonly JsString _name = new JsString("delegate");

    private readonly Delegate _d;

    // Signature metadata is resolved once per target method and delegate type and then read straight off the wrapper,
    // so neither construction nor invocation re-reflects. Hosts routinely register tens of delegates
    // per engine, and the previous shape paid GetParameters() (a defensive ParameterInfo[] clone)
    // once per construction plus once per *call*.
    private readonly DelegateMetadata _metadata;

#if NET8_0_OR_GREATER
    // Strongly-typed invocation lane; null when the runtime cannot compile one, in which case the
    // reflection-based DynamicInvoke path is kept.
    private readonly CompiledDelegateInvoker.Invoker? _invoker;

    // The same lane for a delegate of exactly one or two parameters, taking its arguments in registers
    // so the arity-specialized call lane needs no argument array at all. At most one is ever non-null,
    // and only when _invoker is too.
    private readonly CompiledDelegateInvoker.Invoker1? _invoker1;
    private readonly CompiledDelegateInvoker.Invoker2? _invoker2;
#endif

    public DelegateWrapper(
        Engine engine, Delegate d)
        : base(engine, engine.Realm, _name, FunctionThisMode.Global)
    {
        _d = d;
        _prototype = engine.Realm.Intrinsics.Function.PrototypeObject;
        _metadata = DelegateMetadata.For(d);

#if NET8_0_OR_GREATER
        var compiled = CompiledDelegateInvoker.For(d.GetType());
        if (ThunkBindsTheArguments(in compiled, d.Method))
        {
            _invoker = compiled.Invoke;
            _invoker1 = compiled.Invoke1;
            _invoker2 = compiled.Invoke2;
        }
#endif
    }

#if NET8_0_OR_GREATER
    /// <summary>
    /// Whether the thunk built for the delegate <em>type</em> takes the argument list this wrapper builds.
    /// </summary>
    /// <remarks>
    /// Where the arity agrees, <see cref="DelegateMetadata"/> holds the very parameter types the thunk casts to. It
    /// does not for an open-instance delegate, which declares the receiver as an <c>Invoke</c> parameter while the
    /// <see cref="MethodInfo"/> behind it does not. Such a delegate cannot be bound by this wrapper at all, and
    /// keeping it on the reflection path preserves the exception it already produced.
    /// </remarks>
    private bool ThunkBindsTheArguments(in CompiledDelegateInvoker.CompiledInvoker compiled, MethodInfo target)
        => compiled.Invoke is not null
           && compiled.ParameterTypes!.Length == _metadata.Parameters.Length
           && compiled.ReturnType == target.ReturnType;
#endif

    protected internal override JsValue Call(JsValue thisObject, JsCallArguments arguments)
    {
        _engine._stackGuard.EnsureNativeStackHeadroom();

        return Invoke(BindArguments(arguments));
    }

    /// <summary>
    /// A host delegate runs arbitrary embedder code, so the frameless lane is never available: it can
    /// raise a JavaScript error and it can re-enter the interpreter, both of which observe the
    /// call-stack frame through <c>error.stack</c>. Only the arity-specialized lane is offered, and
    /// only for the shapes where an argument list of <paramref name="argumentCount"/> binds exactly
    /// like the positional form.
    /// </summary>
    /// <remarks>
    /// <see cref="CallFast"/> receives a fixed pair of argument slots and no count, so eligibility has
    /// to be decided from <paramref name="argumentCount"/> alone. With no params array and at least as
    /// many JavaScript arguments as the delegate has parameters, binding consumes exactly the declared
    /// parameters and ignores the rest, which is precisely what the two slots supply. Fewer arguments
    /// than parameters would substitute CLR defaults for the missing ones, which is observably
    /// different from converting the <c>undefined</c> that <see cref="CallFast"/> passes, so those
    /// arities decline.
    /// </remarks>
    internal override FastCallShape GetFastCallShape(int argumentCount)
    {
        var metadata = _metadata;
        if (metadata.HasParamsArray
            || metadata.Parameters.Length > 2
            || argumentCount < metadata.Parameters.Length)
        {
            return default;
        }

        return new FastCallShape(Supported: true, Leaf: false, Variadic: false, FastCallGuard.Any, FastCallGuard.Any, FastCallGuard.Any);
    }

    /// <remarks>
    /// The arity is fixed per delegate type, so on this lane the argument array exists only to satisfy the
    /// thunk's own signature. Where a register-passing thunk was built for that arity, the converted values
    /// go straight into it and no array is allocated. Everything else — the conversions, the exact-type
    /// check that decides between the compiled and the reflection lane, and the exceptions either produces —
    /// is unchanged; only the shapes that stay on <see cref="Delegate.DynamicInvoke"/>, which takes the
    /// array, still build one.
    /// </remarks>
    internal override JsValue CallFast(JsValue thisObject, JsValue arg0, JsValue arg1)
    {
        _engine._stackGuard.EnsureNativeStackHeadroom();

        var parameterMetadata = _metadata.Parameters;
        var count = parameterMetadata.Length;
        if (count == 0)
        {
            return Invoke([]);
        }

        var converter = Engine._typeConverter;
        var valueCoercionType = Engine.Options.Interop.ValueCoercion;

        // GetFastCallShape only offers this lane for one or two parameters, so element 0 always exists:
        // take a bounds-check-free reference to it (MA0212) and reach element 1 through Unsafe.Add.
        ref var parameter0 = ref MemoryMarshal.GetReference(parameterMetadata.AsSpan());

        if (!TryConvert(in parameter0, arg0, converter, valueCoercionType, out var converted0))
        {
            ThrowArgumentNotConvertible(arg0, arg1);
        }

        if (count == 1)
        {
#if NET8_0_OR_GREATER
            var invoker1 = _invoker1;
            if (invoker1 is not null && DelegateMetadata.CanBind(in parameter0, converted0))
            {
                return InvokeInRegisters(invoker1, converted0);
            }
#endif
            return Invoke([converted0]);
        }

        ref var parameter1 = ref Unsafe.Add(ref parameter0, 1);
        if (!TryConvert(in parameter1, arg1, converter, valueCoercionType, out var converted1))
        {
            ThrowArgumentNotConvertible(arg0, arg1);
        }

#if NET8_0_OR_GREATER
        var invoker2 = _invoker2;
        if (invoker2 is not null
            && DelegateMetadata.CanBind(in parameter0, converted0)
            && DelegateMetadata.CanBind(in parameter1, converted1))
        {
            return InvokeInRegisters(invoker2, converted0, converted1);
        }
#endif
        return Invoke([converted0, converted1]);
    }

    private object?[] BindArguments(JsCallArguments arguments)
    {
        var metadata = _metadata;
        var parameterMetadata = metadata.Parameters;

        var delegateArgumentsCount = parameterMetadata.Length;
        if (delegateArgumentsCount == 0)
        {
            return [];
        }

        var delegateNonParamsArgumentsCount = metadata.HasParamsArray ? delegateArgumentsCount - 1 : delegateArgumentsCount;

        var jsArgumentsCount = arguments.Length;
        var jsArgumentsWithoutParamsCount = Math.Min(jsArgumentsCount, delegateNonParamsArgumentsCount);

        var converter = Engine._typeConverter;
        var valueCoercionType = Engine.Options.Interop.ValueCoercion;
        var parameters = new object?[delegateArgumentsCount];

        // convert non params parameter to expected types
        for (var i = 0; i < jsArgumentsWithoutParamsCount; i++)
        {
            if (!TryConvert(in parameterMetadata[i], arguments[i], converter, valueCoercionType, out parameters[i]))
            {
                ThrowArgumentNotConvertible(arguments);
            }
        }

        // assign null to parameters not provided
        for (var i = jsArgumentsWithoutParamsCount; i < delegateNonParamsArgumentsCount; i++)
        {
            var parameter = parameterMetadata[i];
            parameters[i] = parameter.IsValueType ? Activator.CreateInstance(parameter.ParameterType) : null;
        }

        // assign params to array and converts each object to expected type
        if (metadata.HasParamsArray)
        {
            var paramsArgumentIndex = delegateArgumentsCount - 1;
            var paramsCount = Math.Max(0, jsArgumentsCount - delegateNonParamsArgumentsCount);

            var paramsParameterType = metadata.ParamsElementType!;

            // A `params JsValue[]` tail takes its arguments straight through, so it can be built and
            // filled as the typed array it is. Array.CreateInstance goes through the runtime's general
            // array factory to produce the very same JsValue[], and Array.SetValue then re-derives the
            // element type and re-checks assignability once per element - both to store a value the
            // C# type system already proved fits. Every other element type keeps the general path,
            // where SetValue's widening conversions are part of the behaviour.
            if (metadata.ParamsElementIsJsValue)
            {
                var typedParams = new JsValue[paramsCount];
                for (var i = paramsArgumentIndex; i < jsArgumentsCount; i++)
                {
                    // typedParams is exactly JsValue[] by construction, so the covariant store check
                    // the CLR would otherwise emit is provably redundant
                    Arguments.WriteNoTypeCheck(typedParams, i - paramsArgumentIndex, arguments[i]);
                }

                parameters[paramsArgumentIndex] = typedParams;
                return parameters;
            }

            var paramsParameter = Array.CreateInstance(paramsParameterType, paramsCount);

            for (var i = paramsArgumentIndex; i < jsArgumentsCount; i++)
            {
                if (!TryConvert(paramsParameterType, arguments[i], converter, valueCoercionType, out var converted))
                {
                    ThrowArgumentNotConvertible(arguments);
                }

                paramsParameter.SetValue(converted, i - paramsArgumentIndex);
            }

            parameters[paramsArgumentIndex] = paramsParameter;
        }

        return parameters;
    }

    private static bool TryConvert(
        in ParameterMetadata parameter,
        JsValue value,
        ClrTypeConverter converter,
        ValueCoercionType valueCoercionType,
        out object? converted)
    {
        if (parameter.IsJsValue)
        {
            converted = value;
            return InteropHelper.AcceptsJsValue(parameter.ParameterType, value);
        }

        return TryConvert(parameter.ParameterType, value, converter, valueCoercionType, out converted);
    }

    /// <summary>
    /// Asks what <see cref="MethodInfoFunction"/> asks for a method's argument, so that the two accept the same
    /// values: <see cref="ClrTypeConverter.TryConvert"/>, and not <see cref="ClrTypeConverter.Convert"/>, whose CLR
    /// exception script could not catch.
    /// </summary>
    private static bool TryConvert(
        Type type,
        JsValue value,
        ClrTypeConverter converter,
        ValueCoercionType valueCoercionType,
        out object? converted)
        => ReflectionExtensions.TryConvertViaTypeCoercion(type, valueCoercionType, value, out converted)
           || converter.TryConvert(value.ToObject(), type, CultureInfo.InvariantCulture, out converted);

    /// <remarks>
    /// The arity-specialized lane is not told how many arguments the call had, so the error describes the ones the
    /// delegate has parameters for.
    /// </remarks>
    [DoesNotReturn]
    private void ThrowArgumentNotConvertible(JsValue arg0, JsValue arg1)
        => ThrowArgumentNotConvertible(_metadata.Parameters.Length == 1 ? [arg0] : [arg0, arg1]);

    /// <summary>
    /// A delegate is a single candidate, so an argument that does not convert is the TypeError of a method none of
    /// whose overloads bind.
    /// </summary>
    [DoesNotReturn]
    private void ThrowArgumentNotConvertible(JsCallArguments arguments)
    {
        Engine.CheckAmortizedConstraintsAtHostBoundary();

        if (Engine._typeConverter is ReflectionFreeTypeConverter)
        {
            // the publication has no conversions at all, which is for the host to know and not for the script
            Throw.NotSupportedException(NativeHostInterop.ConversionMessage);
        }

        var method = _d.Method;
        // a method compiled at run time has no declaring type
        Throw.NoMatchingMethod(Engine, method.DeclaringType ?? _d.GetType(), method.Name, arguments, [new MethodDescriptor(method)]);
    }

    private JsValue Invoke(object?[] parameters)
    {
        object? result;
#if NET8_0_OR_GREATER
        // The compiled thunk emits an unbox/castclass per argument, which - unlike the reflection
        // binder - coerces nothing, so it may only run for an exactly-typed argument list.
        var invoker = _invoker;
        var viaCompiledLane = invoker is not null && _metadata.CanBind(parameters);
        Exception? thrown = null;
#endif
        try
        {
            using var suspension = Engine.SuspendHostCallForCallbacks(
                _metadata.MayReceiveHostCallback && DefaultTypeConverter.ContainsHostCallback(parameters));
#if NET8_0_OR_GREATER
            result = viaCompiledLane ? invoker!(_d, parameters) : _metadata.InvokeByReflection(Engine, _d, parameters);
#else
            result = _d.DynamicInvoke(parameters);
#endif
        }
#if NET8_0_OR_GREATER
        // The compiled lane calls the delegate directly, so a host exception arrives unwrapped; the
        // reflection lane keeps its historical filter so only target exceptions (which it wraps)
        // are intercepted and a binder failure still surfaces as-is.
        catch (Exception exception) when (((viaCompiledLane && HostException.MayReachScript(Engine, exception)) || exception is TargetInvocationException)
                                           && ExceptionFilter.Keep(exception, ref thrown))
#else
        catch (TargetInvocationException thrown)
#endif
        {
            HostException.EndCall(Engine, thrown);
            throw;
        }

        return CompleteHostCall(result);
    }

#if NET8_0_OR_GREATER
    private JsValue InvokeInRegisters(CompiledDelegateInvoker.Invoker1 invoker, object? argument0)
    {
        object? result;
        Exception? thrown = null;
        try
        {
            using var suspension = Engine.SuspendHostCallForCallbacks(
                _metadata.MayReceiveHostCallback && DefaultTypeConverter.IsHostCallback(argument0));
            result = invoker(_d, argument0);
        }
        catch (Exception exception) when (HostException.MayReachScript(Engine, exception) && ExceptionFilter.Keep(exception, ref thrown))
        {
            HostException.EndCall(Engine, thrown);
            throw;
        }

        return CompleteHostCall(result);
    }

    private JsValue InvokeInRegisters(CompiledDelegateInvoker.Invoker2 invoker, object? argument0, object? argument1)
    {
        object? result;
        Exception? thrown = null;
        try
        {
            using var suspension = Engine.SuspendHostCallForCallbacks(
                _metadata.MayReceiveHostCallback
                && (DefaultTypeConverter.IsHostCallback(argument0) || DefaultTypeConverter.IsHostCallback(argument1)));
            result = invoker(_d, argument0, argument1);
        }
        catch (Exception exception) when (HostException.MayReachScript(Engine, exception) && ExceptionFilter.Keep(exception, ref thrown))
        {
            HostException.EndCall(Engine, thrown);
            throw;
        }

        return CompleteHostCall(result);
    }
#endif

    private JsValue CompleteHostCall(object? result)
    {
        // an awaitable result must reach promise conversion before a constraint can throw,
        // so that the in-flight Task gets a continuation attached and is never left unobserved
        var returnValue = IsAwaitable(result)
            ? ConvertAwaitableToPromise(Engine, result!)
            : FromObject(Engine, result);
        Engine.CheckAmortizedConstraintsAtHostBoundary();
        return returnValue;
    }

    private static bool IsAwaitable(object? obj)
    {
        if (obj is null)
        {
            return false;
        }
        if (obj is Task)
        {
            return true;
        }
#if !NETFRAMEWORK && !NETSTANDARD2_0
        if (obj is ValueTask)
        {
            return true;
        }

        // ValueTask<T> is not derived from ValueTask, so we need to check for it explicitly
        var type = obj.GetType();
        if (!type.IsGenericType)
        {
            return false;
        }

        return type.GetGenericTypeDefinition() == typeof(ValueTask<>);
#else
        return false;
#endif
    }
}

/// <summary>
/// One parameter of a wrapped delegate, with the per-call reflection questions
/// (<c>typeof(JsValue).IsAssignableFrom(...)</c>, <c>IsValueType</c>, the boxed representation of a
/// <see cref="Nullable{T}"/>) answered up front.
/// </summary>
/// <param name="ParameterType">The parameter type an argument has to become.</param>
/// <param name="BoxedType">
/// The runtime type an argument for this parameter is boxed as — <c>T</c> rather than
/// <c>Nullable&lt;T&gt;</c>, since a nullable never survives boxing.
/// </param>
/// <param name="IsJsValue">Whether the parameter is a <see cref="JsValue"/> or one kind of it, which nothing converts to.</param>
/// <param name="IsValueType">Whether the parameter is a value type, which an argument must match exactly.</param>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct ParameterMetadata(Type ParameterType, Type BoxedType, bool IsJsValue, bool IsValueType);

/// <summary>
/// Signature metadata for a wrapped delegate: everything <see cref="DelegateWrapper"/> needs in order to
/// bind JavaScript arguments, resolved once instead of on every construction and every call.
/// </summary>
/// <remarks>
/// The parameter types are those of the delegate type's <c>Invoke</c>, because that is what an argument is handed
/// to. The target method's may be base types of them: C# makes an <c>Action&lt;string&gt;</c> out of a
/// <c>void M(object)</c>, and a value converted to <see cref="object"/> need not be a string. Only the target method
/// says whether the last parameter is a <c>params</c> array.
/// </remarks>
internal sealed class DelegateMetadata
{
    // Keyed on the target MethodInfo and the delegate type rather than on the Delegate instance: a capturing
    // lambda produces a brand new Delegate for every registration but always reports the same compiler-generated
    // MethodInfo, so an instance-keyed cache would never hit. Everything stored here derives purely
    // from the key and holds no engine state, which is what makes one process-wide cache sound
    // across engines. The trade-off matches the other reflection caches in this namespace: an entry
    // pins the MethodInfo, and therefore its declaring assembly, for the process lifetime. A concurrent
    // duplicate build is benign — both produce equivalent metadata and one is discarded.
    private static readonly ConcurrentDictionary<Signature, DelegateMetadata> _cache = new();

    private readonly MethodInfo? _invokeMethod;

    [StructLayout(LayoutKind.Auto)]
    private readonly record struct Signature(MethodInfo Target, Type DelegateType);

    internal static DelegateMetadata For(Delegate d)
        => _cache.GetOrAdd(new Signature(d.Method, d.GetType()), static signature => new DelegateMetadata(in signature));

    private DelegateMetadata(in Signature signature)
    {
        var parameterInfos = signature.Target.GetParameters();

#if NETFRAMEWORK
        if (parameterInfos.Length > 0 && parameterInfos[0].ParameterType == typeof(System.Runtime.CompilerServices.Closure))
        {
            var reducedLength = parameterInfos.Length - 1;
            var reducedParameterInfos = new ParameterInfo[reducedLength];
            Array.Copy(parameterInfos, 1, reducedParameterInfos, 0, reducedLength);
            parameterInfos = reducedParameterInfos;
        }
#endif

        // an open-instance delegate has one more, see DelegateWrapper.ThunkBindsTheArguments
        _invokeMethod = GetInvokeMethod(signature.DelegateType);
        var invokeParameters = _invokeMethod?.GetParameters();
        if (invokeParameters?.Length != parameterInfos.Length)
        {
            invokeParameters = parameterInfos;
        }

        ParameterMetadata[] parameters = parameterInfos.Length == 0 ? [] : new ParameterMetadata[parameterInfos.Length];
        var hasParamsArray = false;
        var mayReceiveHostCallback = false;
        for (var i = 0; i < parameterInfos.Length; i++)
        {
            var parameterType = invokeParameters[i].ParameterType;
            parameters[i] = new ParameterMetadata(
                parameterType,
                BoxedType: Nullable.GetUnderlyingType(parameterType) ?? parameterType,
                IsJsValue: typeof(JsValue).IsAssignableFrom(parameterType),
                IsValueType: parameterType.IsValueType);

            hasParamsArray |= Attribute.IsDefined(parameterInfos[i], typeof(ParamArrayAttribute));
            mayReceiveHostCallback |= typeof(Delegate).IsAssignableFrom(parameterType)
                || (parameterType.IsArray && typeof(Delegate).IsAssignableFrom(parameterType.GetElementType()!));
        }

        Parameters = parameters;
        HasParamsArray = hasParamsArray;
        MayReceiveHostCallback = mayReceiveHostCallback;

        if (hasParamsArray)
        {
            ParamsElementType = parameters[parameters.Length - 1].ParameterType.GetElementType();
            ParamsElementIsJsValue = ParamsElementType == typeof(JsValue);
        }
    }

    [UnconditionalSuppressMessage("Trimming", "IL2070:UnrecognizedReflectionPattern",
        Justification = "The Invoke method of a delegate type is never trimmed.")]
    private static MethodInfo? GetInvokeMethod(Type delegateType) => delegateType.GetMethod("Invoke");

    internal ParameterMetadata[] Parameters { get; }

    internal bool HasParamsArray { get; }

    internal bool MayReceiveHostCallback { get; }

    /// <summary>Element type of the trailing params array; only meaningful when <see cref="HasParamsArray"/>.</summary>
    internal Type? ParamsElementType { get; }

    internal bool ParamsElementIsJsValue { get; }

#if NET8_0_OR_GREATER
    /// <summary>
    /// <see cref="Delegate.DynamicInvoke"/>, which has no way to leave an exception of the delegate unwrapped. The method
    /// it calls has one, see <see cref="HostException.Invoke"/>.
    /// </summary>
    internal object? InvokeByReflection(Engine engine, Delegate d, object?[] parameters)
        => _invokeMethod is not null && RuntimeFeature.IsDynamicCodeSupported
            ? HostException.Invoke(engine, _invokeMethod, d, parameters)
            : d.DynamicInvoke(parameters);

    /// <summary>
    /// Whether <paramref name="parameters"/> may be handed to a strongly-typed invoker, whose emitted
    /// unbox/castclass per argument is stricter than the reflection binder: the binder accepts any box
    /// it knows how to coerce to the parameter type, the emitted unbox demands the exact type.
    /// </summary>
    /// <remarks>
    /// Everything the built-in conversion path produces satisfies that — it boxes as the declared
    /// member type — but the path ends in an <see cref="ClrTypeConverter"/> a host may replace with one that
    /// returns whatever it likes. Such a value keeps the reflection path, whose <see cref="ArgumentException"/>
    /// tells the host; taking the compiled lane would instead surface a cast failure as an error of the delegate.
    /// </remarks>
    internal bool CanBind(object?[] parameters)
    {
        var parameterMetadata = Parameters;
        for (var i = 0; i < parameterMetadata.Length; i++)
        {
            if (!CanBind(in parameterMetadata[i], parameters[i]))
            {
                return false;
            }
        }

        return true;
    }

    /// <inheritdoc cref="CanBind(object?[])"/>
    /// <remarks>
    /// The single-parameter form, so a caller holding its converted arguments in locals can ask the same
    /// question without materializing an array to ask it through.
    /// </remarks>
    internal static bool CanBind(in ParameterMetadata parameter, object? value)
    {
        if (value is null)
        {
            // a castclass accepts null and so does a Nullable<T> conversion; a plain unbox does not
            return !parameter.IsValueType || !ReferenceEquals(parameter.BoxedType, parameter.ParameterType);
        }

        if (ReferenceEquals(value.GetType(), parameter.BoxedType))
        {
            return true;
        }

        return !parameter.IsValueType && parameter.ParameterType.IsInstanceOfType(value);
    }
#endif
}
