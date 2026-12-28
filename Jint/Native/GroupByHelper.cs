using Jint.Native.Array;
using Jint.Native.Iterator;
using Jint.Runtime;

namespace Jint.Native;

internal static class GroupByHelper
{
    internal static Dictionary<JsValue, JsArray> GroupBy(
        Engine engine,
        Realm realm,
        JsValue items,
        JsValue callbackfn,
        bool mapMode)
    {
        var callable = callbackfn.GetCallable(realm);
        var groups = new Dictionary<JsValue, JsArray>(SameValueZeroComparer.Instance);
        var iteratorRecord = items.GetIterator(realm);
        new GroupByProtocol(engine, realm, groups, iteratorRecord, callable, mapMode).Execute();
        return groups;
    }

    private sealed class GroupByProtocol : IteratorProtocol
    {
        private readonly Realm _realm;
        private readonly Dictionary<JsValue, JsArray> _result;
        private readonly bool _mapMode;
        private ulong _k;
        private readonly CallbackInvoker _invoker;

        public GroupByProtocol(
            Engine engine,
            Realm realm,
            Dictionary<JsValue, JsArray> result,
            IteratorInstance iterator,
            ICallable callable,
            bool mapMode) : base(engine, iterator, 0)
        {
            _realm = realm;
            _result = result;
            _mapMode = mapMode;
            _invoker = CallbackInvoker.Create(engine, callable, 2);
        }

        protected override void ProcessItem(JsValue[] arguments, JsValue currentValue)
        {
            if (_k >= ArrayOperations.MaxArrayLength)
            {
                Throw.TypeError(_realm);
            }

            var value = _invoker.Call(JsValue.Undefined, currentValue, _k);
            JsValue key;
            if (_mapMode)
            {
                key = (value as JsNumber)?.IsNegativeZero() == true ? JsNumber.PositiveZero : value;
            }
            else
            {
                key = TypeConverter.ToPropertyKey(value);
            }

            if (!_result.TryGetValue(key, out var list))
            {
                _result[key] = list = new JsArray(_realm.Intrinsics.Array);
            }

            list.Push(currentValue);
            _k++;
        }
    }
}
