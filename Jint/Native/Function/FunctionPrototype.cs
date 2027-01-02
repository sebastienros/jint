#pragma warning disable CA1859 // Use concrete types when possible for improved performance -- most of prototype methods return JsValue

using System.Runtime.CompilerServices;
using Jint.Native.Array;
using Jint.Native.Object;
using Jint.Native.Symbol;
using Jint.Runtime;
using Jint.Runtime.Descriptors;
using Jint.Runtime.Interpreter;

namespace Jint.Native.Function;

/// <summary>
/// https://tc39.es/ecma262/#sec-properties-of-the-function-prototype-object
/// </summary>
[JsObject(UseShape = true)]
[JsThrowerAccessor("arguments")]
[JsThrowerAccessor("caller")]
internal sealed partial class FunctionPrototype : Function
{
    internal FunctionPrototype(
        Engine engine,
        Realm realm,
        ObjectPrototype objectPrototype)
        : base(engine, realm, JsString.Empty)
    {
        _prototype = objectPrototype;
        _length = new PropertyDescriptor(JsNumber.PositiveZero, PropertyFlag.Configurable);
    }

    [JsProperty(Name = "constructor", Flags = PropertyFlag.NonEnumerable)]
    private FunctionConstructor Constructor => _realm.Intrinsics.Function;

    protected override void Initialize()
    {
        CreateProperties_Generated();
        CreateSymbols_Generated();
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-function.prototype-@@hasinstance
    /// </summary>
    [JsSymbolFunction("HasInstance", Length = 1, Flags = PropertyFlag.AllForbidden)]
    private static JsValue HasInstance(JsValue thisObject, JsValue v)
    {
        return thisObject.OrdinaryHasInstance(v);
    }

    // The function object behind HasInstance above, read back from this object's own property the first time
    // IsHasInstanceFunction is asked rather than captured when the symbols are created, so the descriptor stays lazy
    // for every engine that never asks. The property is non-writable and non-configurable, so the value read once is
    // the value for the realm's lifetime.
    private JsValue? _hasInstanceFunction;

    /// <summary>
    /// Whether <paramref name="method"/> is this realm's <c>%Function.prototype[@@hasInstance]%</c>, whose whole
    /// behaviour is <c>OrdinaryHasInstance(this, V)</c> — which is what lets <see cref="BindFunction"/> walk a chain of
    /// binds instead of calling it once per link.
    /// </summary>
    internal bool IsHasInstanceFunction(ICallable method)
    {
        var hasInstance = _hasInstanceFunction ??= GetOwnProperty(GlobalSymbolRegistry.HasInstance).Value;
        return ReferenceEquals(method, hasInstance);
    }

    /// <summary>
    /// Whether <paramref name="method"/> is <c>%Function.prototype[@@hasInstance]%</c> of the realm it belongs to: the one
    /// method both implementations of https://tc39.es/ecma262/#sec-instanceofoperator step 3 — <see cref="JsValue.InstanceofOperator"/>
    /// and <see cref="BindFunction"/>'s walk over a bound target — call without probing the native stack first, because its
    /// whole behaviour is <c>OrdinaryHasInstance(this, V)</c>, a walk with no call of its own for script to recurse through.
    /// </summary>
    /// <remarks>
    /// Asked of the method's own realm rather than the caller's: a bound function's prototype is its target's, so a chain
    /// built by one realm's <c>bind</c> over another realm's function inherits the other realm's intrinsic, which is the
    /// same algorithm.
    /// </remarks>
    internal static bool IsIntrinsicHasInstance(ICallable method)
    {
        return method is Function { _realm: { } realm } && realm.Intrinsics.Function.PrototypeObject.IsHasInstanceFunction(method);
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-function.prototype.bind
    /// </summary>
    [JsFunction(Length = 1)]
    private JsValue Bind(ICallable thisObject, JsCallArguments arguments)
    {
        // BoundFunctionCreate needs ObjectInstance for the prototype walk — separate from the
        // generator-emitted HasCall check that already ran on entry.
        if (thisObject is not ObjectInstance oi)
        {
            Throw.TypeError(_realm, "Bind must be called on a function");
            return default;
        }

        var thisArg = arguments.At(0);
        var f = BoundFunctionCreate(oi, thisArg, Arguments.Slice(arguments, 1));

        JsNumber l;
        var targetHasLength = oi.HasOwnProperty(CommonProperties.Length);
        if (targetHasLength)
        {
            var targetLen = oi.Get(CommonProperties.Length);
            if (targetLen is not JsNumber number)
            {
                l = JsNumber.PositiveZero;
            }
            else
            {
                if (number.IsPositiveInfinity())
                {
                    l = number;
                }
                else if (number.IsNegativeInfinity())
                {
                    l = JsNumber.PositiveZero;
                }
                else
                {
                    var targetLenAsInt = (long) TypeConverter.ToIntegerOrInfinity(targetLen);
                    // first argument is target
                    var argumentsLength = System.Math.Max(0, arguments.Length - 1);
                    l = JsNumber.Create((ulong) System.Math.Max(targetLenAsInt - argumentsLength, 0));
                }
            }
        }
        else
        {
            l = JsNumber.PositiveZero;
        }

        f.DefinePropertyOrThrow(CommonProperties.Length, new PropertyDescriptor(l, PropertyFlag.Configurable));

        var targetName = oi.Get(CommonProperties.Name);
        if (!targetName.IsString())
        {
            targetName = JsString.Empty;
        }

        f.SetFunctionName(targetName, "bound");

        return f;
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-boundfunctioncreate
    /// </summary>
    private BindFunction BoundFunctionCreate(ObjectInstance targetFunction, JsValue boundThis, JsValue[] boundArgs)
    {
        var proto = targetFunction.GetPrototypeOf();
        var obj = new BindFunction(_engine, _realm, proto, targetFunction, boundThis, boundArgs);
        return obj;
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-function.prototype.tostring
    /// </summary>
    [JsFunction]
    private JsValue ToString(JsValue thisObject)
    {
        if (thisObject.IsObject() && thisObject.HasCall)
        {
            return thisObject.ToString();
        }

        Throw.TypeError(_realm, "Function.prototype.toString requires that 'this' be a Function");
        return null;
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-function.prototype.apply
    /// </summary>
    [JsFunction]
    private JsValue Apply(ICallable thisObject, JsValue thisArg, JsValue argArray)
    {
        if (argArray.IsNullOrUndefined())
        {
            return thisObject.Call(thisArg, Arguments.Empty);
        }

        return CallWithArrayLike(_engine, _realm, thisObject, thisArg, argArray);
    }

    /// <summary>
    /// The steps that <c>apply</c> and <c>Reflect.apply</c> (https://tc39.es/ecma262/#sec-reflect.apply) share: makes a
    /// list of <paramref name="argArray"/> and calls <paramref name="target"/> with it.
    /// </summary>
    internal static JsValue CallWithArrayLike(Engine engine, Realm realm, ICallable target, JsValue thisArg, JsValue argArray)
    {
        var limited = engine._hasMaxArraySize;
        if (!limited
            && target is ScriptFunction function
            && TryReadFewArguments(argArray, out var arguments)
            && GetRegisterCallState(function) is { } state)
        {
            return function.CallFromRegisters(thisArg, arguments.At(0), arguments.At(1), arguments.At(2), arguments.At(3), arguments.Count, state, ownsFrame: false);
        }

        var argList = limited
            ? CreateListFromArrayLikeWithinLimit(realm, argArray, AnyElementType)
            : CreateListFromArrayLike(realm, argArray);

        return target.Call(thisArg, argList);
    }

    /// <summary>
    /// <see cref="ScriptFunction.GetRegisterCallState"/>, or <see langword="null"/> where the call has to continue on
    /// another stack. <see cref="ScriptFunction.Call"/> does that; <see cref="ScriptFunction.CallFromRegisters"/> can only
    /// throw, and a coercion or a getter gets here without a call expression that would have asked.
    /// </summary>
    private static JintFunctionDefinition.State? GetRegisterCallState(ScriptFunction function)
        => function.GetRegisterCallState() is { } state && function.Engine._stackGuard.TryEnterOnCurrentStack() ? state : null;

    /// <summary>
    /// The list of an array without holes, or of an arguments object that script has not changed, when it fits in the
    /// registers. Nothing can see these reads, so the caller may still go the general way afterwards.
    /// </summary>
    private static bool TryReadFewArguments(JsValue argArray, out RegisterArguments arguments)
    {
        arguments = default;
        var array = argArray as JsArray;
        var argumentsObject = array is null ? argArray as JsArguments : null;
        uint length;
        if (array is not null)
        {
            if (!array.CanUseFastAccess)
            {
                return false;
            }

            length = array.GetLength();
        }
        else if (argumentsObject is null || !argumentsObject.TryGetVirtualLength(out length))
        {
            return false;
        }

        if (length > RegisterArguments.Capacity
            || !TryRead(0, out var a0)
            || !TryRead(1, out var a1)
            || !TryRead(2, out var a2)
            || !TryRead(3, out var a3))
        {
            return false;
        }

        arguments = new RegisterArguments(a0, a1, a2, a3, (int) length);
        return true;

        bool TryRead(uint index, out JsValue value)
        {
            if (index >= length)
            {
                value = Undefined;
                return true;
            }

            return array is not null
                ? array.TryGetValueFast(index, out value)
                : argumentsObject!.TryGetVirtualElement(index, out value);
        }
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-createlistfromarraylike
    /// </summary>
    internal static JsValue[] CreateListFromArrayLike(Realm realm, JsValue argArray, Types? elementTypes = null)
    {
        var argArrayObj = argArray as ObjectInstance;
        if (argArrayObj is null)
        {
            Throw.TypeError(realm, "CreateListFromArrayLike called on non-object");
        }
        var operations = ArrayOperations.For(argArrayObj, forWrite: false);
        var argList = elementTypes is null
            ? operations.GetAll(errorRealm: realm)
            : operations.GetAll(elementTypes.Value, errorRealm: realm);
        return argList;
    }

    /// <summary>
    /// Every element type, the list <see cref="CreateListFromArrayLike"/> builds when it is given none.
    /// </summary>
    internal const Types AnyElementType = Types.Undefined | Types.Null | Types.Boolean | Types.String | Types.Symbol | Types.Number | Types.BigInt | Types.Object;

    /// <summary>
    /// <see cref="CreateListFromArrayLike"/> on an engine with a <c>MaxArraySize</c> (sebastienros/jint#4505): the list is
    /// as long as the array-like's <c>"length"</c> says, which a script can make anything, so the length is checked
    /// against the limit after its one read and before the list is allocated or any element is read. A default engine
    /// never calls this; <c>apply</c>, <c>Reflect.apply</c>, <c>Reflect.construct</c> and a script <c>ownKeys</c> trap
    /// test <see cref="Engine._hasMaxArraySize"/> and take the original. It is a separate method so that the original,
    /// which <c>JsProxy.ValidateOwnKeysTrapResult</c> inlines, compiles exactly as it did.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static JsValue[] CreateListFromArrayLikeWithinLimit(Realm realm, JsValue argArray, Types elementTypes)
    {
        var argArrayObj = argArray as ObjectInstance;
        if (argArrayObj is null)
        {
            Throw.TypeError(realm, "CreateListFromArrayLike called on non-object");
        }

        return ArrayOperations.For(argArrayObj, forWrite: false)
            .GetAllWithinLimit(argArrayObj.Engine.Options.Constraints.MaxArraySize, elementTypes, realm);
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-function.prototype.call
    /// </summary>
    [JsFunction(Length = 1, Name = "call")]
    private static JsValue CallImpl(ICallable thisObject, JsCallArguments arguments)
    {
        if (arguments.Length <= RegisterArguments.Capacity + 1
            && thisObject is ScriptFunction function
            && GetRegisterCallState(function) is { } state)
        {
            return function.CallFromRegisters(
                arguments.At(0),
                arguments.At(1),
                arguments.At(2),
                arguments.At(3),
                arguments.At(4),
                System.Math.Max(0, arguments.Length - 1),
                state,
                ownsFrame: false);
        }

        JsValue[] values = [];
        if (arguments.Length > 1)
        {
            values = new JsValue[arguments.Length - 1];
            System.Array.Copy(arguments, 1, values, 0, arguments.Length - 1);
        }

        var result = thisObject.Call(arguments.At(0), values);

        return result;
    }

    protected internal override JsValue Call(JsValue thisObject, JsCallArguments arguments)
    {
        return Undefined;
    }
}
