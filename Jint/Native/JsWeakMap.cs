using Jint.Collections;
using Jint.Native.Object;
using Jint.Runtime;

namespace Jint.Native;

internal sealed class JsWeakMap : ObjectInstance
{
    private readonly InvertedWeakTable<JsValue> _table = new();

    public JsWeakMap(Engine engine) : base(engine)
    {
    }

    internal bool WeakMapHas(JsValue key)
    {
        return _table.TryGetValue(key, out _);
    }

    internal bool WeakMapDelete(JsValue key)
    {
        return _table.Remove(key);
    }

    internal void WeakMapSet(JsValue key, JsValue value)
    {
        if (!key.CanBeHeldWeakly())
        {
            Throw.TypeError(_engine.Realm, "WeakMap key must be an object, got " + key);
        }

        _table.Set(key, value);
    }

    internal JsValue WeakMapGet(JsValue key)
    {
        if (!_table.TryGetValue(key, out var value))
        {
            return Undefined;
        }

        return value;
    }

    internal JsValue GetOrInsert(JsValue key, JsValue value)
    {
        if (_table.TryGetValue(key, out var temp))
        {
            return temp;
        }

        _table.Set(key, value);
        return value;
    }

    internal JsValue GetOrInsertComputed(JsValue key, ICallable callbackfn)
    {
        if (_table.TryGetValue(key, out var temp))
        {
            return temp;
        }

        var value = callbackfn.Call(Undefined, key);

        // NOTE: The Map may have been modified during execution of callback.
        _table.Set(key, value);
        return value;
    }
}
