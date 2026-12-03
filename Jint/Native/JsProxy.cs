using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using Jint.Native.Array;
using Jint.Native.Function;
using Jint.Native.Object;
using Jint.Runtime;
using Jint.Runtime.Descriptors;
using Jint.Runtime.Interop;

namespace Jint.Native;

/// <summary>
/// A Proxy exotic object, https://tc39.es/ecma262/#sec-proxy-object-internal-methods-and-internal-slots.
/// </summary>
/// <remarks>
/// ProxyCreate (https://tc39.es/ecma262/#sec-proxycreate) gives a proxy [[Call]] only if its target is callable, so
/// there are two runtime types: <see cref="JsProxy"/> itself implements neither <see cref="ICallable"/> nor
/// <see cref="IConstructor"/>, and <see cref="Callable"/>, which <c>Create</c> picks for a callable target, implements
/// both. <c>is ICallable</c> and <see cref="InternalTypes.Callable"/> therefore answer IsCallable
/// (https://tc39.es/ecma262/#sec-iscallable) for a proxy too, wherever a call site asks. The class is unsealed for that
/// one subclass only: every override here is <c>sealed</c>, and a hot path tests <see cref="TryAs"/>, not <c>is JsProxy</c>.
/// </remarks>
internal class JsProxy : ObjectInstance
{
    internal ObjectInstance _target;
    internal ObjectInstance? _handler;
    private ProxyHandler? _clrHandler;

    // https://tc39.es/ecma262/#sec-proxycreate
    // A proxy has [[Construct]] iff its target is a constructor at creation time;
    // a handler "construct" trap cannot confer constructability. Captured here so
    // IsConstructor probes are side-effect free (no handler getter invocation) and
    // remain correct after revocation nulls the target.
    private readonly bool _isConstructor;

    // mirrors ClrFunction: with the default (bubbling) exception handler, CLR trap
    // exceptions propagate untouched; otherwise they are routed through the handler
    private readonly bool _bubbleExceptions;

    private static readonly JsString TrapApply = new JsString("apply");
    private static readonly JsString TrapGet = new JsString("get");
    private static readonly JsString TrapSet = new JsString("set");
    private static readonly JsString TrapPreventExtensions = new JsString("preventExtensions");
    private static readonly JsString TrapIsExtensible = new JsString("isExtensible");
    private static readonly JsString TrapDefineProperty = new JsString("defineProperty");
    private static readonly JsString TrapDeleteProperty = new JsString("deleteProperty");
    private static readonly JsString TrapGetOwnPropertyDescriptor = new JsString("getOwnPropertyDescriptor");
    private static readonly JsString TrapHas = new JsString("has");
    private static readonly JsString TrapGetProtoTypeOf = new JsString("getPrototypeOf");
    private static readonly JsString TrapSetProtoTypeOf = new JsString("setPrototypeOf");
    private static readonly JsString TrapOwnKeys = new JsString("ownKeys");
    private static readonly JsString TrapConstruct = new JsString("construct");

    private static readonly JsString KeyIsArray = new JsString("isArray");
    private static readonly JsString KeyToObject = new JsString("ToObject");

    /// <summary>
    /// https://tc39.es/ecma262/#sec-proxycreate steps 5-7: the proxy is callable, and a constructor, as its target is.
    /// </summary>
    internal static JsProxy Create(Engine engine, ObjectInstance target, ObjectInstance handler)
    {
        return target.IsCallable
            ? new Callable(engine, target, handler, clrHandler: null)
            : new JsProxy(engine, target, handler, clrHandler: null);
    }

    /// <inheritdoc cref="Create(Engine, ObjectInstance, ObjectInstance)" />
    internal static JsProxy Create(Engine engine, ObjectInstance target, ProxyHandler clrHandler)
    {
        return target.IsCallable
            ? new Callable(engine, target, handler: null, clrHandler)
            : new JsProxy(engine, target, handler: null, clrHandler);
    }

    /// <summary>
    /// <c>value is JsProxy</c> as two exact-type compares, which is what that test cost while the class was sealed:
    /// against a non-sealed class a miss walks the whole class hierarchy.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool TryAs(JsValue? value, [NotNullWhen(true)] out JsProxy? proxy)
    {
        if (value is not null)
        {
            var type = value.GetType();
            if (type == typeof(JsProxy) || type == typeof(Callable))
            {
                proxy = Unsafe.As<JsProxy>(value);
                return true;
            }
        }

        proxy = null;
        return false;
    }

    private JsProxy(
        Engine engine,
        ObjectInstance target,
        ObjectInstance? handler,
        ProxyHandler? clrHandler)
        : base(engine, target.Class)
    {
        // InternalTypes.Callable is set by Callable alone: a proxy over a non-callable target is not callable
        _type |= InternalTypes.ExoticGet;
        _target = target;
        _handler = handler;
        _clrHandler = clrHandler;
        IsCallable = target.IsCallable;
        _isConstructor = target.IsConstructor;
        _bubbleExceptions = engine.Options.Interop.ExceptionHandler == Options.InteropOptions._defaultExceptionHandler;
    }

    /// <summary>
    /// A proxy whose target is callable: it has [[Call]], and [[Construct]] when the target is also a constructor
    /// (https://tc39.es/ecma262/#sec-proxycreate steps 5-7). Revocation does not take either away.
    /// </summary>
    private sealed class Callable : JsProxy, ICallable, IConstructor
    {
        internal Callable(Engine engine, ObjectInstance target, ObjectInstance? handler, ProxyHandler? clrHandler)
            : base(engine, target, handler, clrHandler)
        {
            _type |= InternalTypes.Callable;
        }

        /// <summary>
        /// https://tc39.es/ecma262/#sec-proxy-object-internal-methods-and-internal-slots-call-thisargument-argumentslist
        /// </summary>
        JsValue ICallable.Call(JsValue thisObject, params JsCallArguments arguments)
        {
            _engine._stackGuard.EnsureNativeStackHeadroom();

            AssertNotRevoked(TrapApply);

            var target = _target;

            var clrHandler = _clrHandler;
            if (clrHandler is not null)
            {
                var clrResult = InvokeClrApply(clrHandler, target, thisObject, CopyArgumentsForClrTrap(arguments));
                if (clrResult is not null)
                {
                    // the spec has no apply-result invariant, no validation needed
                    return clrResult;
                }
            }
            else
            {
                var handler = _handler!;
                var trap = GetTrap(handler, TrapApply);
                if (trap is not null)
                {
                    // step 7: CreateArrayFromList(argumentsList) is only observable by the trap, built lazily
                    var argArray = _engine.Realm.Intrinsics.Array.ConstructFastChecked(arguments);
                    return CallTrap(handler, trap, target, thisObject, argArray);
                }
            }

            var callable = target as ICallable;
            if (callable is null)
            {
                Throw.TypeError(_engine.Realm, "Proxy target is not a function");
            }

            return callable.Call(thisObject, arguments);
        }

        /// <summary>
        /// https://tc39.es/ecma262/#sec-proxy-object-internal-methods-and-internal-slots-construct-argumentslist-newtarget
        /// </summary>
        ObjectInstance IConstructor.Construct(JsCallArguments arguments, JsValue newTarget)
        {
            _engine._stackGuard.EnsureNativeStackHeadroom();

            AssertNotRevoked(TrapConstruct);

            if (!_isConstructor)
            {
                Throw.TypeError(_engine.Realm, "Proxy target is not a constructor");
            }

            var target = _target;

            var clrHandler = _clrHandler;
            if (clrHandler is not null)
            {
                // the typed ObjectInstance? return enforces the object invariant at compile time
                var clrResult = InvokeClrConstruct(clrHandler, target, CopyArgumentsForClrTrap(arguments), newTarget);
                if (clrResult is not null)
                {
                    return clrResult;
                }
            }
            else
            {
                var handler = _handler!;
                var trap = GetTrap(handler, TrapConstruct);
                if (trap is not null)
                {
                    // step 7: CreateArrayFromList(argumentsList) - must not use Array constructor semantics,
                    // a single numeric argument would create a hole-filled array of that length
                    var argArray = _engine.Realm.Intrinsics.Array.ConstructFastChecked(arguments);
                    var result = CallTrap(handler, trap, target, argArray, newTarget);

                    var oi = result as ObjectInstance;
                    if (oi is null)
                    {
                        Throw.TypeError(_engine.Realm, $"'construct' on proxy: trap returned non-object ('{result}')");
                    }

                    return oi;
                }
            }

            var constructor = target as IConstructor;
            if (constructor is null)
            {
                Throw.TypeError(_engine.Realm, "Proxy target is not a constructor");
            }

            return constructor.Construct(arguments, newTarget);
        }
    }

    internal sealed override bool IsArray()
    {
        AssertNotRevoked(KeyIsArray);
        return ForwardToTarget(_target).IsArray();
    }

    public sealed override object ToObject()
    {
        AssertNotRevoked(KeyToObject);
        return ForwardToTarget(_target).ToObject();
    }

    internal sealed override bool IsConstructor => _isConstructor;

    /// <summary>
    /// https://tc39.es/ecma262/#sec-proxy-object-internal-methods-and-internal-slots-get-p-receiver
    /// </summary>
    public sealed override JsValue Get(JsValue property, JsValue receiver)
    {
        AssertNotRevoked(TrapGet);
        var target = _target;

        JsValue result;
        var clrHandler = _clrHandler;
        if (clrHandler is not null)
        {
            var clrResult = InvokeClrGet(clrHandler, target, TypeConverter.ToPropertyKey(property), receiver);
            if (clrResult is null)
            {
                return ForwardToTarget(target).Get(property, receiver);
            }

            result = clrResult;
        }
        else
        {
            var handler = _handler!;
            var trap = GetTrap(handler, TrapGet);
            if (trap is null)
            {
                return ForwardToTarget(target).Get(property, receiver);
            }

            result = CallTrap(handler, trap, target, TypeConverter.ToPropertyKey(property), receiver);
        }

        ValidateGetTrapResult(target, property, result);
        return result;
    }

    private void ValidateGetTrapResult(ObjectInstance target, JsValue property, JsValue result)
    {
        var targetDesc = target.GetOwnProperty(property);
        if (targetDesc != PropertyDescriptor.Undefined)
        {
            if (targetDesc.IsDataDescriptor())
            {
                var targetValue = targetDesc.Value;
                if (!targetDesc.Configurable && !targetDesc.Writable && !SameValue(result, targetValue))
                {
                    Throw.TypeError(_engine.Realm, $"'get' on proxy: property '{property}' is a read-only and non-configurable data property on the proxy target but the proxy did not return its actual value");
                }
            }

            if (targetDesc.IsAccessorDescriptor())
            {
                if (!targetDesc.Configurable && (targetDesc.Get ?? Undefined).IsUndefined() && !result.IsUndefined())
                {
                    Throw.TypeError(_engine.Realm, $"'get' on proxy: property '{property}' is a non-configurable accessor property on the proxy target and does not have a getter function, but the trap did not return 'undefined'");
                }
            }
        }
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-proxy-object-internal-methods-and-internal-slots-ownpropertykeys
    /// </summary>
    public sealed override List<JsValue> GetOwnPropertyKeys(Types types = Types.Empty | Types.String | Types.Symbol)
    {
        AssertNotRevoked(TrapOwnKeys);
        var target = _target;

        JsValue result;
        var clrHandler = _clrHandler;
        if (clrHandler is not null)
        {
            var clrResult = InvokeClrOwnKeys(clrHandler, target);
            if (clrResult is null)
            {
                return ForwardToTarget(target).GetOwnPropertyKeys(types);
            }

            result = CreateOwnKeysArray(clrResult);
        }
        else
        {
            var handler = _handler!;
            var trap = GetTrap(handler, TrapOwnKeys);
            if (trap is null)
            {
                return ForwardToTarget(target).GetOwnPropertyKeys(types);
            }

            result = CallTrap(handler, trap, target);
            if (_engine._hasMaxArraySize)
            {
                result = BoundOwnKeysTrapResult(result);
            }
        }

        // the invariants are checked against the whole trap result, and only then is it narrowed to the requested type
        var keys = ValidateOwnKeysTrapResult(target, result);
        return (types & (Types.String | Types.Symbol)) == (Types.String | Types.Symbol) ? keys : FilterOwnKeysByType(keys, types);
    }

    /// <summary>
    /// GetOwnPropertyKeys(O, type) keeps only the keys of the requested type
    /// (https://tc39.es/ecma262/#sec-getownpropertykeys). The list is the validated trap result, which this proxy owns,
    /// so it is narrowed in place.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static List<JsValue> FilterOwnKeysByType(List<JsValue> keys, Types types)
    {
        var wantStrings = (types & Types.String) != Types.Empty;
        var wantSymbols = (types & Types.Symbol) != Types.Empty;
        var kept = 0;
        for (var i = 0; i < keys.Count; i++)
        {
            var key = keys[i];
            if (key.IsSymbol() ? wantSymbols : wantStrings)
            {
                keys[kept++] = key;
            }
        }

        keys.RemoveRange(kept, keys.Count - kept);
        return keys;
    }

    /// <summary>
    /// A script trap's result is an array-like whose <c>"length"</c> the script chose, so on an engine with a
    /// <c>MaxArraySize</c> it is held to the limit before <see cref="ValidateOwnKeysTrapResult"/> reads it
    /// (sebastienros/jint#4505). An array's length is an own data property, so checking it observes nothing. Any other
    /// array-like is read here, once and under the limit, and handed on as an array, whose second read observes
    /// nothing either. <see cref="ValidateOwnKeysTrapResult"/> is left as it was: it inlines
    /// <c>CreateListFromArrayLike</c>, and any change there moved the inliner's other decisions in it. A CLR handler's
    /// keys are a list the host already built, which the limit would bound no memory of, and do not come here.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private JsValue BoundOwnKeysTrapResult(JsValue result)
    {
        if (result is JsArray array)
        {
            var length = array.GetLength();
            if (length > _engine.Options.Constraints.MaxArraySize)
            {
                ArrayInstance.ThrowMaximumArraySizeReachedException(_engine, length);
            }

            return result;
        }

        return new JsArray(_engine, FunctionPrototype.CreateListFromArrayLikeWithinLimit(_engine.Realm, result, Types.String | Types.Symbol));
    }

    private JsArray CreateOwnKeysArray(IReadOnlyList<JsValue> keys)
    {
        // element-wise copy: the handler may hand out a list it mutates later, and null
        // elements must be rejected before the validator dereferences them
        var copy = new JsValue[keys.Count];
        for (var i = 0; i < copy.Length; i++)
        {
            var key = keys[i];
            if (key is null)
            {
                Throw.TypeError(_engine.Realm, "'ownKeys' on proxy: CLR trap returned a null element");
            }

            copy[i] = key;
        }

        return new JsArray(_engine, copy);
    }

    private List<JsValue> ValidateOwnKeysTrapResult(ObjectInstance target, JsValue result)
    {
        var keys = FunctionPrototype.CreateListFromArrayLike(_engine.Realm, result, Types.String | Types.Symbol);

        // one set serves both duplicate detection and the spec's uncheckedResultKeys below
        var uncheckedResultKeys = new HashSet<JsValue>();
        var trapResult = new List<JsValue>(keys.Length);
        foreach (var key in keys)
        {
            if (!uncheckedResultKeys.Add(key))
            {
                Throw.TypeError(_engine.Realm, $"'ownKeys' on proxy: trap returned duplicate entries ('{key}')");
            }
            trapResult.Add(key);
        }

        var extensibleTarget = target.Extensible;
        var targetKeys = target.GetOwnPropertyKeys();
        List<JsValue>? targetConfigurableKeys = null;
        List<JsValue>? targetNonconfigurableKeys = null;

        // every target key must be probed with [[GetOwnProperty]] before any invariant throw,
        // the probe is observable when the target is itself exotic
        foreach (var property in targetKeys)
        {
            var desc = target.GetOwnProperty(property);
            if (desc != PropertyDescriptor.Undefined && !desc.Configurable)
            {
                (targetNonconfigurableKeys ??= new List<JsValue>()).Add(property);
            }
            else if (!extensibleTarget)
            {
                // the configurable partition is only consulted when the target is non-extensible
                (targetConfigurableKeys ??= new List<JsValue>()).Add(property);
            }
        }

        if (targetNonconfigurableKeys is not null)
        {
            for (var i = 0; i < targetNonconfigurableKeys.Count; i++)
            {
                var key = targetNonconfigurableKeys[i];
                if (!uncheckedResultKeys.Remove(key))
                {
                    Throw.TypeError(_engine.Realm, $"'ownKeys' on proxy: trap result did not include non-configurable property '{key}' of the proxy target");
                }
            }
        }

        if (extensibleTarget)
        {
            return trapResult;
        }

        if (targetConfigurableKeys is not null)
        {
            for (var i = 0; i < targetConfigurableKeys.Count; i++)
            {
                var key = targetConfigurableKeys[i];
                if (!uncheckedResultKeys.Remove(key))
                {
                    Throw.TypeError(_engine.Realm, $"'ownKeys' on proxy: trap result did not include property '{key}' of the non-extensible proxy target");
                }
            }
        }

        if (uncheckedResultKeys.Count > 0)
        {
            Throw.TypeError(_engine.Realm, "'ownKeys' on proxy: trap returned extra keys but proxy target is non-extensible");
        }

        return trapResult;
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-proxy-object-internal-methods-and-internal-slots-getownproperty-p
    /// </summary>
    public sealed override PropertyDescriptor GetOwnProperty(JsValue property)
    {
        AssertNotRevoked(TrapGetOwnPropertyDescriptor);
        var target = _target;

        JsValue trapResultObj;
        var clrHandler = _clrHandler;
        if (clrHandler is not null)
        {
            var clrResult = InvokeClrGetOwnPropertyDescriptor(clrHandler, target, TypeConverter.ToPropertyKey(property));
            if (clrResult is null)
            {
                return ForwardToTarget(target).GetOwnProperty(property);
            }

            // PropertyDescriptor.Undefined round-trips as JsValue.Undefined ("no such property")
            trapResultObj = PropertyDescriptor.FromPropertyDescriptor(_engine, clrResult, strictUndefined: true);
        }
        else
        {
            var handler = _handler!;
            var trap = GetTrap(handler, TrapGetOwnPropertyDescriptor);
            if (trap is null)
            {
                return ForwardToTarget(target).GetOwnProperty(property);
            }

            trapResultObj = CallTrap(handler, trap, target, TypeConverter.ToPropertyKey(property));
        }

        return ValidateGetOwnPropertyTrapResult(target, property, trapResultObj);
    }

    private PropertyDescriptor ValidateGetOwnPropertyTrapResult(ObjectInstance target, JsValue property, JsValue trapResultObj)
    {
        if (!trapResultObj.IsObject() && !trapResultObj.IsUndefined())
        {
            Throw.TypeError(_engine.Realm, $"'getOwnPropertyDescriptor' on proxy: trap returned neither object nor undefined for property '{property}'");
        }

        var targetDesc = target.GetOwnProperty(property);

        if (trapResultObj.IsUndefined())
        {
            if (targetDesc == PropertyDescriptor.Undefined)
            {
                return targetDesc;
            }

            if (!targetDesc.Configurable)
            {
                Throw.TypeError(_engine.Realm, $"'getOwnPropertyDescriptor' on proxy: trap returned undefined for property '{property}' which is non-configurable in the proxy target");
            }

            if (!target.Extensible)
            {
                Throw.TypeError(_engine.Realm, $"'getOwnPropertyDescriptor' on proxy: trap returned undefined for property '{property}' which exists in the non-extensible proxy target");
            }

            return PropertyDescriptor.Undefined;
        }

        var extensibleTarget = target.Extensible;
        var resultDesc = PropertyDescriptor.ToPropertyDescriptor(_engine.Realm, trapResultObj);
        CompletePropertyDescriptor(resultDesc);

        var valid = IsCompatiblePropertyDescriptor(extensibleTarget, resultDesc, targetDesc);
        if (!valid)
        {
            Throw.TypeError(_engine.Realm, $"'getOwnPropertyDescriptor' on proxy: trap returned descriptor for property '{property}' that is incompatible with the existing property in the proxy target");
        }

        if (!resultDesc.Configurable)
        {
            if (targetDesc == PropertyDescriptor.Undefined || targetDesc.Configurable)
            {
                Throw.TypeError(_engine.Realm, $"'getOwnPropertyDescriptor' on proxy: trap reported non-configurability for property '{property}' which is either non-existent or configurable in the proxy target");
            }

            if (resultDesc.WritableSet && !resultDesc.Writable)
            {
                if (targetDesc.Writable)
                {
                    Throw.TypeError(_engine.Realm, $"'getOwnPropertyDescriptor' on proxy: trap reported non-configurable and writable: false for property '{property}' which is non-configurable and writable in the proxy target");
                }
            }
        }

        return resultDesc;
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-completepropertydescriptor
    /// </summary>
    private static void CompletePropertyDescriptor(PropertyDescriptor desc)
    {
        if (desc.IsGenericDescriptor() || desc.IsDataDescriptor())
        {
            desc.Value ??= Undefined;
            if (!desc.WritableSet)
            {
                desc.Writable = false;
            }
        }
        else
        {
            var getSet = (GetSetPropertyDescriptor) desc;
            getSet.SetGet(getSet.Get ?? Undefined);
            getSet.SetSet(getSet.Set ?? Undefined);
        }

        if (!desc.EnumerableSet)
        {
            desc.Enumerable = false;
        }
        if (!desc.ConfigurableSet)
        {
            desc.Configurable = false;
        }
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-proxy-object-internal-methods-and-internal-slots-set-p-v-receiver
    /// </summary>
    public sealed override bool Set(JsValue property, JsValue value, JsValue receiver)
    {
        AssertNotRevoked(TrapSet);
        var target = _target;

        var clrHandler = _clrHandler;
        if (clrHandler is not null)
        {
            var clrResult = InvokeClrSet(clrHandler, target, TypeConverter.ToPropertyKey(property), value, receiver);
            if (clrResult is null)
            {
                return ForwardToTarget(target).Set(property, value, receiver);
            }

            if (!clrResult.Value)
            {
                return false;
            }
        }
        else
        {
            var handler = _handler!;
            var trap = GetTrap(handler, TrapSet);
            if (trap is null)
            {
                return ForwardToTarget(target).Set(property, value, receiver);
            }

            var trapResult = CallTrap(handler, trap, target, TypeConverter.ToPropertyKey(property), value, receiver);
            if (!TypeConverter.ToBoolean(trapResult))
            {
                return false;
            }
        }

        ValidateSetTrapResult(target, property, value);
        return true;
    }

    private void ValidateSetTrapResult(ObjectInstance target, JsValue property, JsValue value)
    {
        var targetDesc = target.GetOwnProperty(property);
        if (targetDesc != PropertyDescriptor.Undefined)
        {
            if (targetDesc.IsDataDescriptor() && !targetDesc.Configurable && !targetDesc.Writable)
            {
                var targetValue = targetDesc.Value;
                if (!SameValue(targetValue, value))
                {
                    Throw.TypeError(_engine.Realm, $"'set' on proxy: trap returned truish for property '{property}' which exists in the proxy target as a non-configurable and non-writable data property with a different value");
                }
            }

            if (targetDesc.IsAccessorDescriptor() && !targetDesc.Configurable)
            {
                if ((targetDesc.Set ?? Undefined).IsUndefined())
                {
                    Throw.TypeError(_engine.Realm, $"'set' on proxy: trap returned truish for property '{property}' which exists in the proxy target as a non-configurable and non-writable accessor property without a setter");
                }
            }
        }
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-proxy-object-internal-methods-and-internal-slots-defineownproperty-p-desc
    /// </summary>
    public sealed override bool DefineOwnProperty(JsValue property, PropertyDescriptor desc)
    {
        AssertNotRevoked(TrapDefineProperty);
        var target = _target;

        var clrHandler = _clrHandler;
        if (clrHandler is not null)
        {
            var clrResult = InvokeClrDefineProperty(clrHandler, target, TypeConverter.ToPropertyKey(property), desc);
            if (clrResult is null)
            {
                return ForwardToTarget(target).DefineOwnProperty(property, desc);
            }

            if (!clrResult.Value)
            {
                return false;
            }
        }
        else
        {
            var handler = _handler!;
            var trap = GetTrap(handler, TrapDefineProperty);
            if (trap is null)
            {
                return ForwardToTarget(target).DefineOwnProperty(property, desc);
            }

            var descObj = PropertyDescriptor.FromPropertyDescriptor(_engine, desc, strictUndefined: true);
            var result = CallTrap(handler, trap, target, TypeConverter.ToPropertyKey(property), descObj);
            if (!TypeConverter.ToBoolean(result))
            {
                return false;
            }
        }

        ValidateDefinePropertyTrapResult(target, property, desc);
        return true;
    }

    private void ValidateDefinePropertyTrapResult(ObjectInstance target, JsValue property, PropertyDescriptor desc)
    {
        var targetDesc = target.GetOwnProperty(property);
        var extensibleTarget = target.Extensible;
        var settingConfigFalse = desc.ConfigurableSet && !desc.Configurable;

        if (targetDesc == PropertyDescriptor.Undefined)
        {
            if (!extensibleTarget)
            {
                Throw.TypeError(_engine.Realm, $"'defineProperty' on proxy: trap returned truish for adding property '{property}' to the non-extensible proxy target");
            }
            if (settingConfigFalse)
            {
                Throw.TypeError(_engine.Realm, $"'defineProperty' on proxy: trap returned truish for defining non-configurable property '{property}' which is non-existent in the proxy target");
            }
        }
        else
        {
            if (!IsCompatiblePropertyDescriptor(extensibleTarget, desc, targetDesc))
            {
                Throw.TypeError(_engine.Realm, $"'defineProperty' on proxy: trap returned truish for adding property '{property}' that is incompatible with the existing property in the proxy target");
            }
            if (targetDesc.Configurable && settingConfigFalse)
            {
                Throw.TypeError(_engine.Realm, $"'defineProperty' on proxy: trap returned truish for defining non-configurable property '{property}' which is configurable in the proxy target");
            }

            if (targetDesc.IsDataDescriptor() && !targetDesc.Configurable && targetDesc.Writable)
            {
                if (desc.WritableSet && !desc.Writable)
                {
                    Throw.TypeError(_engine.Realm, $"'defineProperty' on proxy: trap returned truish for defining non-writable property '{property}' which is writable in the proxy target");
                }
            }
        }
    }

    private static bool IsCompatiblePropertyDescriptor(bool extensible, PropertyDescriptor desc, PropertyDescriptor current)
    {
        return ValidateAndApplyPropertyDescriptor(null, JsString.Empty, extensible, desc, current);
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-proxy-object-internal-methods-and-internal-slots-hasproperty-p
    /// </summary>
    public sealed override bool HasProperty(JsValue property)
    {
        AssertNotRevoked(TrapHas);
        var target = _target;

        bool trapResult;
        var clrHandler = _clrHandler;
        if (clrHandler is not null)
        {
            var clrResult = InvokeClrHas(clrHandler, target, TypeConverter.ToPropertyKey(property));
            if (clrResult is null)
            {
                return ForwardToTarget(target).HasProperty(property);
            }

            trapResult = clrResult.Value;
        }
        else
        {
            var handler = _handler!;
            var trap = GetTrap(handler, TrapHas);
            if (trap is null)
            {
                return ForwardToTarget(target).HasProperty(property);
            }

            trapResult = TypeConverter.ToBoolean(CallTrap(handler, trap, target, TypeConverter.ToPropertyKey(property)));
        }

        if (!trapResult)
        {
            ValidateHasTrapResult(target, property);
        }

        return trapResult;
    }

    private void ValidateHasTrapResult(ObjectInstance target, JsValue property)
    {
        var targetDesc = target.GetOwnProperty(property);
        if (targetDesc != PropertyDescriptor.Undefined)
        {
            if (!targetDesc.Configurable)
            {
                Throw.TypeError(_engine.Realm, $"'has' on proxy: trap returned falsish for property '{property}' which exists in the proxy target as non-configurable");
            }

            if (!target.Extensible)
            {
                Throw.TypeError(_engine.Realm, $"'has' on proxy: trap returned falsish for property '{property}' but the proxy target is not extensible");
            }
        }
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-proxy-object-internal-methods-and-internal-slots-delete-p
    /// </summary>
    public sealed override bool Delete(JsValue property)
    {
        AssertNotRevoked(TrapDeleteProperty);
        var target = _target;

        var clrHandler = _clrHandler;
        if (clrHandler is not null)
        {
            var clrResult = InvokeClrDeleteProperty(clrHandler, target, TypeConverter.ToPropertyKey(property));
            if (clrResult is null)
            {
                return ForwardToTarget(target).Delete(property);
            }

            if (!clrResult.Value)
            {
                return false;
            }
        }
        else
        {
            var handler = _handler!;
            var trap = GetTrap(handler, TrapDeleteProperty);
            if (trap is null)
            {
                return ForwardToTarget(target).Delete(property);
            }

            if (!TypeConverter.ToBoolean(CallTrap(handler, trap, target, TypeConverter.ToPropertyKey(property))))
            {
                return false;
            }
        }

        ValidateDeleteTrapResult(target, property);
        return true;
    }

    private void ValidateDeleteTrapResult(ObjectInstance target, JsValue property)
    {
        var targetDesc = target.GetOwnProperty(property);

        if (targetDesc == PropertyDescriptor.Undefined)
        {
            return;
        }

        if (!targetDesc.Configurable)
        {
            Throw.TypeError(_engine.Realm, $"'deleteProperty' on proxy: trap returned truish for property '{property}' which is non-configurable in the proxy target");
        }

        if (!target.Extensible)
        {
            Throw.TypeError(_engine.Realm, $"'deleteProperty' on proxy: trap returned truish for property '{property}' but the proxy target is non-extensible");
        }
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-proxy-object-internal-methods-and-internal-slots-preventextensions
    /// </summary>
    public sealed override bool PreventExtensions()
    {
        AssertNotRevoked(TrapPreventExtensions);
        var target = _target;

        bool success;
        var clrHandler = _clrHandler;
        if (clrHandler is not null)
        {
            var clrResult = InvokeClrPreventExtensions(clrHandler, target);
            if (clrResult is null)
            {
                return ForwardToTarget(target).PreventExtensions();
            }

            success = clrResult.Value;
        }
        else
        {
            var handler = _handler!;
            var trap = GetTrap(handler, TrapPreventExtensions);
            if (trap is null)
            {
                return ForwardToTarget(target).PreventExtensions();
            }

            success = TypeConverter.ToBoolean(CallTrap(handler, trap, target));
        }

        if (success && target.Extensible)
        {
            Throw.TypeError(_engine.Realm, "'preventExtensions' on proxy: trap returned truish but the proxy target is extensible");
        }

        return success;
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-proxy-object-internal-methods-and-internal-slots-isextensible
    /// </summary>
    public sealed override bool Extensible
    {
        get
        {
            AssertNotRevoked(TrapIsExtensible);
            var target = _target;

            bool booleanTrapResult;
            var clrHandler = _clrHandler;
            if (clrHandler is not null)
            {
                var clrResult = InvokeClrIsExtensible(clrHandler, target);
                if (clrResult is null)
                {
                    return ForwardToTarget(target).Extensible;
                }

                booleanTrapResult = clrResult.Value;
            }
            else
            {
                var handler = _handler!;
                var trap = GetTrap(handler, TrapIsExtensible);
                if (trap is null)
                {
                    return ForwardToTarget(target).Extensible;
                }

                booleanTrapResult = TypeConverter.ToBoolean(CallTrap(handler, trap, target));
            }

            var targetResult = target.Extensible;
            if (booleanTrapResult != targetResult)
            {
                Throw.TypeError(_engine.Realm, $"'isExtensible' on proxy: trap result does not reflect extensibility of proxy target (which is '{(targetResult ? "true" : "false")}')");
            }

            return booleanTrapResult;
        }
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-proxy-object-internal-methods-and-internal-slots-getprototypeof
    /// </summary>
    protected internal sealed override ObjectInstance? GetPrototypeOf()
    {
        AssertNotRevoked(TrapGetProtoTypeOf);
        var target = _target;

        JsValue handlerProto;
        var clrHandler = _clrHandler;
        if (clrHandler is not null)
        {
            var clrResult = InvokeClrGetPrototypeOf(clrHandler, target);
            if (clrResult is null)
            {
                return ForwardToTarget(target).Prototype;
            }

            handlerProto = clrResult;
        }
        else
        {
            var handler = _handler!;
            var trap = GetTrap(handler, TrapGetProtoTypeOf);
            if (trap is null)
            {
                return ForwardToTarget(target).Prototype;
            }

            handlerProto = CallTrap(handler, trap, target);
        }

        if (!handlerProto.IsObject() && !handlerProto.IsNull())
        {
            Throw.TypeError(_engine.Realm, "'getPrototypeOf' on proxy: trap returned neither object nor null");
        }

        var proto = handlerProto.IsNull() ? null : (ObjectInstance) handlerProto;

        if (target.Extensible)
        {
            return proto;
        }

        if (!ReferenceEquals(proto, target.Prototype))
        {
            Throw.TypeError(_engine.Realm, "'getPrototypeOf' on proxy: proxy target is non-extensible but the trap did not return its actual prototype");
        }

        return proto;
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-proxy-object-internal-methods-and-internal-slots-setprototypeof-v
    /// </summary>
    internal sealed override bool SetPrototypeOf(JsValue value)
    {
        AssertNotRevoked(TrapSetProtoTypeOf);
        var target = _target;

        bool success;
        var clrHandler = _clrHandler;
        if (clrHandler is not null)
        {
            var clrResult = InvokeClrSetPrototypeOf(clrHandler, target, value);
            if (clrResult is null)
            {
                return ForwardToTarget(target).SetPrototypeOf(value);
            }

            success = clrResult.Value;
        }
        else
        {
            var handler = _handler!;
            var trap = GetTrap(handler, TrapSetProtoTypeOf);
            if (trap is null)
            {
                return ForwardToTarget(target).SetPrototypeOf(value);
            }

            success = TypeConverter.ToBoolean(CallTrap(handler, trap, target, value));
        }

        if (!success)
        {
            return false;
        }

        if (target.Extensible)
        {
            return true;
        }

        // callers have validated that value is either an object or null
        var proto = value.IsNull() ? null : value as ObjectInstance;
        if (!ReferenceEquals(proto, target.Prototype))
        {
            Throw.TypeError(_engine.Realm, "'setPrototypeOf' on proxy: trap returned truish for setting a new prototype on the non-extensible proxy target");
        }

        return true;
    }

    internal sealed override bool IsCallable { get; }

    /// <summary>
    /// Shared trap fetch: GetMethod(handler, trapName). Returns null when the trap is absent
    /// (caller forwards to the target). Callers must have called AssertNotRevoked first and only
    /// call this when the proxy uses a JavaScript handler object. The fetch is spec-observable and
    /// must happen fresh on every operation - the handler may be a proxy itself or use getters,
    /// and traps may be added or removed between operations, so the result must never be cached.
    /// The handler is passed in (captured by the caller before this lookup) so that a revoke
    /// triggered by the lookup itself - e.g. an accessor "get" trap that calls revoke() - cannot
    /// null the field mid-dispatch: the spec captures handler and target before GetMethod.
    /// https://tc39.es/ecma262/#sec-getmethod
    /// </summary>
    private ICallable? GetTrap(ObjectInstance handler, JsString trapName)
    {
        var handlerFunction = handler.Get(trapName);
        if (handlerFunction.IsNullOrUndefined())
        {
            return null;
        }

        var callable = handlerFunction as ICallable;
        if (callable is null)
        {
            Throw.TypeError(_engine.Realm, $"'{trapName}' trap of proxy handler is not a function");
        }

        return callable;
    }

    // trap argument arrays are rented and returned after the call completes, following the
    // interpreter call-site pattern (no finally: an exception lets the array fall to the GC,
    // and JsArguments.Materialize protects arrays captured by the callee)

    private JsValue CallTrap(ObjectInstance handler, ICallable trap, JsValue arg0)
    {
        var pool = _engine._jsValueArrayPool;
        var args = pool.RentArray(1);
        args[0] = arg0;
        var result = trap.Call(handler, args);
        pool.ReturnArray(args);
        return result;
    }

    private JsValue CallTrap(ObjectInstance handler, ICallable trap, JsValue arg0, JsValue arg1)
    {
        var pool = _engine._jsValueArrayPool;
        var args = pool.RentArray(2);
        args[0] = arg0;
        args[1] = arg1;
        var result = trap.Call(handler, args);
        pool.ReturnArray(args);
        return result;
    }

    private JsValue CallTrap(ObjectInstance handler, ICallable trap, JsValue arg0, JsValue arg1, JsValue arg2)
    {
        var pool = _engine._jsValueArrayPool;
        var args = pool.RentArray(3);
        args[0] = arg0;
        args[1] = arg1;
        args[2] = arg2;
        var result = trap.Call(handler, args);
        pool.ReturnArray(args);
        return result;
    }

    private JsValue CallTrap(ObjectInstance handler, ICallable trap, JsValue arg0, JsValue arg1, JsValue arg2, JsValue arg3)
    {
        var pool = _engine._jsValueArrayPool;
        var args = pool.RentArray(4);
        args[0] = arg0;
        args[1] = arg1;
        args[2] = arg2;
        args[3] = arg3;
        var result = trap.Call(handler, args);
        pool.ReturnArray(args);
        return result;
    }

    /// <summary>
    /// The gate every proxy internal method passes through first: the proxy has not been revoked.
    /// </summary>
    private void AssertNotRevoked(JsValue key)
    {
        if (_target is null)
        {
            Throw.TypeError(_engine.Realm, $"Cannot perform '{key}' on a proxy that has been revoked");
        }
    }

    /// <summary>
    /// The target an internal method is about to forward its <em>whole algorithm</em> to, having found no
    /// trap for what it was asked (or a CLR <see cref="ProxyHandler"/> that declined it), with a native-stack
    /// probe on the way past. It returns the target rather than merely probing so that every such site reads
    /// as the one thing it is — <c>return ForwardToTarget(target).Get(property, receiver)</c> — and so that a
    /// forward added later without a probe stands out beside its siblings.
    /// <para>
    /// A trapless proxy forwards to its target, so <c>new Proxy(new Proxy(new Proxy(…)))</c> is a native
    /// recursion as deep as script cares to build it, and it used to end the process with a stack overflow no
    /// <c>catch</c> could see (sebastienros/jint#4076). Unlike an ordinary prototype chain this one cannot be
    /// flattened into a loop — each hop runs trap lookup and the result invariants on the way back out — so it
    /// is probed. Every internal method here recurses on its trapless path, the three that forward through a
    /// property included: <c>Prototype</c> is <c>GetPrototypeOf()</c> and <c>Extensible</c> is
    /// <c>IsExtensible()</c>, both virtual and both overridden here.
    /// </para>
    /// <para>
    /// <b>The probe is here and not at the entry of each operation, deliberately.</b> A <em>trapped</em> proxy
    /// reaches its trap through <c>CallTrap</c> → <c>ICallable.Call</c>, and the callee probes for itself:
    /// <see cref="Function.ScriptFunction"/>'s four entry points carry the backstop, the interop and
    /// forwarding leaves carry theirs, and a callable proxy carries <c>[[Call]]</c>'s. So a trapped chain
    /// already raised a catchable <c>RangeError</c> before any of this, and an entry probe would only add a
    /// redundant third probe to the shape real code actually ships — a reactivity library puts a <c>get</c>
    /// trap on every object it proxies. That is the redundancy <c>main</c>'s <c>Jint/Constraints/AGENTS.md</c> records as a
    /// measured NO-GO for the dispatcher probes, and <c>ProbeStackHeadroom</c> is not free. <c>[[Call]]</c>
    /// and <c>[[Construct]]</c> keep their own entry probes, unchanged, because they are the dispatcher for
    /// everything reached through them.
    /// </para>
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private ObjectInstance ForwardToTarget(ObjectInstance target)
    {
        _engine._stackGuard.EnsureNativeStackHeadroom();
        return target;
    }

    internal bool IsRevoked => _target is null;

    /// <summary>
    /// https://tc39.es/ecma262/#sec-proxy-revocation-functions
    /// Revokes the proxy: subsequent trap operations throw a TypeError. Idempotent.
    /// </summary>
    internal void Revoke()
    {
        _target = null!;
        _handler = null;
        _clrHandler = null;
    }

    /// <summary>
    /// Interpreter call sites hand us pooled argument arrays that may also be object[] instances
    /// reinterpreted via Unsafe.As; a CLR trap is user code that may legitimately hold on to (or
    /// reflect over) its arguments, so it must receive a private, genuine JsValue[] copy built
    /// element-wise.
    /// </summary>
    private static JsValue[] CopyArgumentsForClrTrap(JsCallArguments arguments)
    {
        if (arguments.Length == 0)
        {
            return [];
        }

        var copy = new JsValue[arguments.Length];
        for (var i = 0; i < arguments.Length; i++)
        {
            copy[i] = arguments[i];
        }

        return copy;
    }

    // CLR trap invocation wrappers. Exception routing mirrors ClrFunction: with the default
    // (bubbling) exception handler the catch filter never engages and user exceptions propagate
    // untouched; otherwise Options.Interop.ExceptionHandler decides whether the exception becomes
    // a catchable JavaScript error. The try/catch is free on the non-throwing path.

    private JsValue? InvokeClrGet(ProxyHandler clrHandler, ObjectInstance target, JsValue property, JsValue receiver)
    {
        try
        {
            return clrHandler.Get(target, property, receiver);
        }
        catch (Exception e) when (e is not JavaScriptException && !_bubbleExceptions)
        {
            RethrowClrTrapException(e);
            return null;
        }
    }

    private bool? InvokeClrSet(ProxyHandler clrHandler, ObjectInstance target, JsValue property, JsValue value, JsValue receiver)
    {
        try
        {
            return clrHandler.Set(target, property, value, receiver);
        }
        catch (Exception e) when (e is not JavaScriptException && !_bubbleExceptions)
        {
            RethrowClrTrapException(e);
            return null;
        }
    }

    private bool? InvokeClrHas(ProxyHandler clrHandler, ObjectInstance target, JsValue property)
    {
        try
        {
            return clrHandler.Has(target, property);
        }
        catch (Exception e) when (e is not JavaScriptException && !_bubbleExceptions)
        {
            RethrowClrTrapException(e);
            return null;
        }
    }

    private bool? InvokeClrDeleteProperty(ProxyHandler clrHandler, ObjectInstance target, JsValue property)
    {
        try
        {
            return clrHandler.DeleteProperty(target, property);
        }
        catch (Exception e) when (e is not JavaScriptException && !_bubbleExceptions)
        {
            RethrowClrTrapException(e);
            return null;
        }
    }

    private PropertyDescriptor? InvokeClrGetOwnPropertyDescriptor(ProxyHandler clrHandler, ObjectInstance target, JsValue property)
    {
        try
        {
            return clrHandler.GetOwnPropertyDescriptor(target, property);
        }
        catch (Exception e) when (e is not JavaScriptException && !_bubbleExceptions)
        {
            RethrowClrTrapException(e);
            return null;
        }
    }

    private bool? InvokeClrDefineProperty(ProxyHandler clrHandler, ObjectInstance target, JsValue property, PropertyDescriptor descriptor)
    {
        try
        {
            return clrHandler.DefineProperty(target, property, descriptor);
        }
        catch (Exception e) when (e is not JavaScriptException && !_bubbleExceptions)
        {
            RethrowClrTrapException(e);
            return null;
        }
    }

    private IReadOnlyList<JsValue>? InvokeClrOwnKeys(ProxyHandler clrHandler, ObjectInstance target)
    {
        try
        {
            return clrHandler.OwnKeys(target);
        }
        catch (Exception e) when (e is not JavaScriptException && !_bubbleExceptions)
        {
            RethrowClrTrapException(e);
            return null;
        }
    }

    private JsValue? InvokeClrApply(ProxyHandler clrHandler, ObjectInstance target, JsValue thisObject, JsCallArguments arguments)
    {
        try
        {
            return clrHandler.Apply(target, thisObject, arguments);
        }
        catch (Exception e) when (e is not JavaScriptException && !_bubbleExceptions)
        {
            RethrowClrTrapException(e);
            return null;
        }
    }

    private ObjectInstance? InvokeClrConstruct(ProxyHandler clrHandler, ObjectInstance target, JsCallArguments arguments, JsValue newTarget)
    {
        try
        {
            return clrHandler.Construct(target, arguments, newTarget);
        }
        catch (Exception e) when (e is not JavaScriptException && !_bubbleExceptions)
        {
            RethrowClrTrapException(e);
            return null;
        }
    }

    private JsValue? InvokeClrGetPrototypeOf(ProxyHandler clrHandler, ObjectInstance target)
    {
        try
        {
            return clrHandler.GetPrototypeOf(target);
        }
        catch (Exception e) when (e is not JavaScriptException && !_bubbleExceptions)
        {
            RethrowClrTrapException(e);
            return null;
        }
    }

    private bool? InvokeClrSetPrototypeOf(ProxyHandler clrHandler, ObjectInstance target, JsValue prototype)
    {
        try
        {
            return clrHandler.SetPrototypeOf(target, prototype);
        }
        catch (Exception e) when (e is not JavaScriptException && !_bubbleExceptions)
        {
            RethrowClrTrapException(e);
            return null;
        }
    }

    private bool? InvokeClrIsExtensible(ProxyHandler clrHandler, ObjectInstance target)
    {
        try
        {
            return clrHandler.IsExtensible(target);
        }
        catch (Exception e) when (e is not JavaScriptException && !_bubbleExceptions)
        {
            RethrowClrTrapException(e);
            return null;
        }
    }

    private bool? InvokeClrPreventExtensions(ProxyHandler clrHandler, ObjectInstance target)
    {
        try
        {
            return clrHandler.PreventExtensions(target);
        }
        catch (Exception e) when (e is not JavaScriptException && !_bubbleExceptions)
        {
            RethrowClrTrapException(e);
            return null;
        }
    }

    [DoesNotReturn]
    private void RethrowClrTrapException(Exception exception)
    {
        if (_engine.Options.Interop.ExceptionHandler(exception))
        {
            Throw.FromClrException(_engine, exception);
        }

        ExceptionDispatchInfo.Capture(exception).Throw();
#pragma warning disable CS8763
    }
#pragma warning restore CS8763

    public sealed override string ToString() => IsCallable ? "function () { [native code] }" : base.ToString();
}
