using System.Runtime.CompilerServices;
using Jint.Native.Object;
using Jint.Runtime;

namespace Jint.Native;

public abstract class Prototype : ObjectInstance
{
    internal readonly Realm _realm;

    private protected Prototype(Engine engine, Realm realm) : base(engine, type: InternalTypes.Object | InternalTypes.PlainObject)
    {
        _realm = realm;
    }

    /// <summary>
    /// Coerces a built-in's callback argument, raising the TypeError from this prototype's own realm.
    /// Deliberately declared here rather than on <see cref="ObjectInstance"/>: the callee realm is what
    /// the spec attributes such an error to, and only a type that knows its realm can supply it. A
    /// built-in whose receiver is an arbitrary object has no callee realm to reach for and must say
    /// <c>_engine.Realm</c> at the call site instead, so that the gap stays visible.
    /// </summary>
    private protected ICallable GetCallable(JsValue source) => source.GetCallable(_realm);

    /// <summary>
    /// https://tc39.es/ecma262/#sec-SetterThatIgnoresPrototypeProperties
    /// </summary>
    /// <param name="realm">The realm of the setter.</param>
    /// <param name="thisValue">What the setter was called on.</param>
    /// <param name="home">The prototype that has the setter.</param>
    /// <param name="p">The property.</param>
    /// <param name="v">The value to set.</param>
    /// <param name="notAnObject">The message when <paramref name="thisValue"/> is not an object.</param>
    /// <param name="isHome">The message when <paramref name="thisValue"/> is <paramref name="home"/>.</param>
    internal static void SetterThatIgnoresPrototypeProperties(Realm realm, JsValue thisValue, ObjectInstance home, JsValue p, JsValue v, string notAnObject, string isHome)
    {
        // 1. If this is not an Object, throw a TypeError exception.
        if (thisValue is not ObjectInstance objectInstance)
        {
            Throw.TypeError(realm, notAnObject);
            return;
        }

        // 2. If SameValue(this, home) is true, throw a TypeError exception.
        if (SameValue(thisValue, home))
        {
            Throw.TypeError(realm, isHome);
            return;
        }

        // 3. Let desc be ? this.[[GetOwnProperty]](p).
        // 4. If desc is undefined, perform ? CreateDataPropertyOrThrow(this, p, v).
        // Whether the descriptor exists is all steps 3-5 ask of it, so probe instead of materializing.
        if (!objectInstance.HasOwnProperty(p))
        {
            objectInstance.CreateDataPropertyOrThrow(p, v);
        }
        else
        {
            // 5. Else, perform ? Set(this, p, v, true).
            objectInstance.Set(p, v, throwOnError: true);
        }
    }

    private protected ObjectInstance AssertThisIsObjectInstance(JsValue value, string methodName)
    {
        var instance = value as ObjectInstance;
        if (instance is null)
        {
            ThrowIncompatibleReceiver(value, methodName);
        }
        return instance!;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void ThrowIncompatibleReceiver(JsValue value, string methodName)
    {
        Throw.TypeError(_realm, $"Method {methodName} called on incompatible receiver {value}");
    }
}
