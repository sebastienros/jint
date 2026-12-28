using System.Runtime.CompilerServices;
using Jint.Native.Function;
using Jint.Native.Iterator;
using Jint.Native.Object;
using Jint.Runtime;
using Jint.Runtime.Descriptors;
using Jint.Runtime.Interop;

namespace Jint.Native.Promise;

[JsObject(UseShape = true)]
internal sealed partial class PromiseConstructor : Constructor
{
    private static readonly JsString _functionName = new JsString("Promise");

    internal PromiseConstructor(
        Engine engine,
        Realm realm,
        FunctionPrototype functionPrototype,
        ObjectPrototype objectPrototype)
        : base(engine, realm, _functionName)
    {
        _prototype = functionPrototype;
        PrototypeObject = new PromisePrototype(engine, realm, this, objectPrototype);
        _length = new PropertyDescriptor(1, PropertyFlag.Configurable);
        _prototypeDescriptor = new PropertyDescriptor(PrototypeObject, PropertyFlag.AllForbidden);
    }

    internal PromisePrototype PrototypeObject { get; }

    protected override void Initialize()
    {
        CreateProperties_Generated();
        CreateSymbols_Generated();
    }

    [JsSymbolAccessor("Species")]
    private static JsValue Species(JsValue thisObject) => thisObject;

    /// <summary>
    /// https://tc39.es/ecma262/#sec-promise-executor
    /// </summary>
    public override ObjectInstance Construct(JsCallArguments arguments, JsValue newTarget)
    {
        if (newTarget.IsUndefined())
        {
            Throw.TypeError(_realm, "Promise constructor cannot be invoked without 'new'");
        }

        if (arguments.At(0) is not ICallable executor)
        {
            Throw.TypeError(_realm, "Promise resolver is not a function");
            return null;
        }

        JsPromise promise;
        if (ReferenceEquals(newTarget, this))
        {
            promise = new JsPromise(_engine)
            {
                _prototype = PrototypeObject
            };
        }
        else
        {
            promise = OrdinaryCreateFromConstructor(
                newTarget,
                static intrinsics => intrinsics.Promise.PrototypeObject,
                static (Engine engine, Realm _, object? _) => new JsPromise(engine));
        }

        var (resolve, reject) = promise.CreateResolvingFunctions();
        try
        {
            executor.Call(Undefined, resolve, reject);
        }
        catch (Exception e) when (ThrowCompletion.Is(e))
        {
            reject.Call(JsValue.Undefined, [ThrowCompletion.ValueOf(e, _realm)]);
        }

        return promise;
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-promise.resolve
    /// </summary>
    [JsFunction(Length = 1, Name = "resolve")]
    internal JsValue Resolve(JsValue thisObject, JsCallArguments arguments)
    {
        if (!thisObject.IsObject())
        {
            Throw.TypeError(_realm, "PromiseResolve called on non-object");
        }

        if (thisObject is not IConstructor)
        {
            Throw.TypeError(_realm, "Promise.resolve invoked on a non-constructor value");
        }

        var x = arguments.At(0);
        return PromiseResolve(thisObject, x);
    }

    [JsFunction]
    private JsObject WithResolvers(JsValue thisObject)
    {
        var promiseCapability = NewPromiseCapability(_engine, thisObject);
        var obj = OrdinaryObjectCreate(_engine, _engine.Realm.Intrinsics.Object.PrototypeObject);
        obj.CreateDataPropertyOrThrow("promise", promiseCapability.PromiseInstance);
        obj.CreateDataPropertyOrThrow("resolve", promiseCapability.ResolveObj);
        obj.CreateDataPropertyOrThrow("reject", promiseCapability.RejectObj);
        return obj;
    }

    internal JsValue PromiseResolve(JsValue x) => PromiseResolve(this, x);

    /// <summary>
    /// https://tc39.es/ecma262/#sec-promise-resolve
    /// </summary>
    private JsValue PromiseResolve(JsValue thisObject, JsValue x)
    {
        if (x is JsPromise promise)
        {
            if (ReferenceEquals(thisObject, this) && IsUntouchedPromise(promise))
            {
                return x;
            }

            var xConstructor = x.Get(CommonProperties.Constructor);
            if (SameValue(xConstructor, thisObject))
            {
                return x;
            }
        }

        var capability = NewPromiseCapability(_engine, thisObject);

        capability.Resolve(x);

        return capability.PromiseInstance;
    }

    /// <summary>
    /// Whether reading <c>constructor</c> off <paramref name="promise"/> would answer this <c>%Promise%</c> and run no
    /// code: it has no own string-keyed property, its prototype is this constructor's <c>prototype</c>, and that
    /// prototype's own <c>constructor</c> is still this constructor
    /// (<see cref="PromisePrototype.HasIntrinsicConstructor"/>). For such a promise
    /// <see href="https://tc39.es/ecma262/#sec-promise-resolve">PromiseResolve</see>'s read is unobservable, so it
    /// answers without performing it; any other promise takes the read.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private bool IsUntouchedPromise(JsPromise promise)
        => promise._properties is null
           && ReferenceEquals(promise._prototype, PrototypeObject)
           && PrototypeObject.HasIntrinsicConstructor;

    /// <summary>
    /// <c>? PromiseResolve(%Promise%, value)</c>, the step <see href="https://tc39.es/ecma262/#await">Await</see> starts
    /// with, for the engine's own await sites, in the running realm. <see langword="null"/> for a primitive, which can
    /// never be a thenable and is handed to the await's continuation as it is.
    /// </summary>
    /// <remarks>
    /// A promise is answered as it is only when its <c>constructor</c> is <c>%Promise%</c>: one whose
    /// <c>constructor</c> is anything else, a subclass's or another realm's, is wrapped in a new <c>%Promise%</c>, and a
    /// <c>constructor</c> getter that throws throws here, which is the await's throw completion before anything has
    /// suspended. An untouched promise skips the read (<see cref="IsUntouchedPromise"/>). What is inlined into the caller
    /// is the two type tests and <see cref="IsKnownUntouched"/>: a primitive costs what it did and reads no realm, an
    /// untouched promise costs four comparisons, and any other object costs one call.
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static JsPromise? ResolveForAwait(Engine engine, JsValue value)
    {
        if (value is JsPromise promise)
        {
            return IsKnownUntouched(engine, promise) ? promise : ResolvePromiseInRunningRealm(engine, promise);
        }

        if (value is ObjectInstance)
        {
            return ResolveObjectInRunningRealm(engine, value);
        }

        return null;
    }

    /// <summary>
    /// <see cref="ResolveForAwait"/> for an await site that needs a promise for a primitive too, which PromiseResolve
    /// resolves into a new <c>%Promise%</c> as it does any other value that is not a promise. Never inlined: every
    /// caller is about to suspend, and several are large handlers whose inlining budget is spoken for.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static JsPromise ResolveForAwaitToPromise(Engine engine, JsValue value)
        => ResolveForAwait(engine, value) ?? (JsPromise) engine.Realm.Intrinsics.Promise.PromiseResolve(value);

    /// <summary>
    /// Whether <paramref name="promise"/> is certain to be untouched (<see cref="IsUntouchedPromise"/>) in the running
    /// realm, which is not looked up: the engine has one, and its <c>Promise.prototype</c> is as an earlier await found it
    /// (<see cref="Engine._untouchedPromisePrototype"/>). <see langword="false"/> says nothing;
    /// <see cref="ResolvePromiseInRunningRealm"/> then finds out.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsKnownUntouched(Engine engine, JsPromise promise)
    {
        var prototype = engine._untouchedPromisePrototype;
        return prototype is not null
               && ReferenceEquals(promise._prototype, prototype)
               && promise._properties is null
               && prototype.IsAsLastFoundUntouched;
    }

    /// <summary>
    /// <see cref="ResolveForAwaitToPromise(Engine, JsValue)"/> against this <c>%Promise%</c> rather than the running
    /// realm's, for an await whose realm is not the one running when it is performed: the later steps of a disposal
    /// run in a reaction job, after the function or module they belong to has left the execution context stack.
    /// </summary>
    internal JsPromise ResolveForAwaitToPromise(JsValue value)
        => value is JsPromise promise ? ResolvePromiseForAwait(promise) : (JsPromise) PromiseResolve(this, value);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static JsPromise ResolvePromiseInRunningRealm(Engine engine, JsPromise promise)
    {
        var intrinsic = engine.Realm.Intrinsics.Promise;
        if (!engine._hasSecondRealm && intrinsic.PrototypeObject.TryRememberUntouched())
        {
            engine._untouchedPromisePrototype = intrinsic.PrototypeObject;
        }

        return intrinsic.ResolvePromiseForAwait(promise);
    }

    /// <summary>
    /// An object that is not a promise: IsPromise is false, so nothing is read before a new <c>%Promise%</c> is
    /// resolved with it, which is the capability <see cref="NewPromiseCapability"/> would make for this constructor.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static JsPromise ResolveObjectInRunningRealm(Engine engine, JsValue value)
    {
        var intrinsic = engine.Realm.Intrinsics.Promise;
        var promise = new JsPromise(engine)
        {
            _prototype = intrinsic.PrototypeObject
        };
        promise.Resolve(value);
        return promise;
    }

    private JsPromise ResolvePromiseForAwait(JsPromise promise)
        => IsUntouchedPromise(promise) ? promise : ResolveReadingConstructor(promise);

    /// <summary>
    /// A promise whose <c>constructor</c> has to be read: one with own properties, another prototype, or a
    /// <c>Promise.prototype</c> whose <c>constructor</c> was changed.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private JsPromise ResolveReadingConstructor(JsPromise promise) => (JsPromise) PromiseResolve(this, promise);

    /// <summary>
    /// https://tc39.es/ecma262/#sec-promise.reject
    /// </summary>
    [JsFunction(Length = 1)]
    private JsValue Reject(JsValue thisObject, JsCallArguments arguments)
    {
        if (!thisObject.IsObject())
        {
            Throw.TypeError(_realm, "Promise.reject called on non-object");
        }

        if (thisObject is not IConstructor)
        {
            Throw.TypeError(_realm, "Promise.reject invoked on a non-constructor value");
        }

        var r = arguments.At(0);

        var capability = NewPromiseCapability(_engine, thisObject);

        capability.Reject(r);

        return capability.PromiseInstance;
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-promise.try
    /// </summary>
    /// <remarks>
    /// Implements the normative change of https://github.com/tc39/ecma262/pull/3883 ("make Promise.try use
    /// PromiseResolve in non-error case"), which reached consensus and whose test262 coverage is in the pinned
    /// suite (built-ins/Promise/try/avoids-wrap*.js). On the normal path the callback's result is handed to
    /// PromiseResolve, so an already-matching promise is returned as-is instead of being wrapped in a fresh one,
    /// and the capability is created only on the abrupt path.
    /// </remarks>
    [JsFunction(Length = 1, Name = "try")]
    private JsValue Try(JsValue thisObject, JsCallArguments arguments)
    {
        if (!thisObject.IsObject())
        {
            Throw.TypeError(_realm, "Promise.try called on non-object");
        }

        var callbackfn = arguments.At(0);

        JsValue status;
        try
        {
            // The spec's Call() throws a TypeError for a non-callable callback, and that throw sits inside
            // the Completion, so it has to become a rejection rather than escape to the caller.
            status = GetCallable(callbackfn).Call(Undefined, arguments.Skip(1));
        }
        catch (Exception e) when (ThrowCompletion.Is(e))
        {
            var promiseCapability = NewPromiseCapability(_engine, thisObject);
            promiseCapability.Reject(ThrowCompletion.ValueOf(e, _realm));
            return promiseCapability.PromiseInstance;
        }

        return PromiseResolve(thisObject, status);
    }

    // https://tc39.es/proposal-await-dictionary/#sec-promise.allkeyed
    [JsFunction(Length = 1)]
    private JsValue AllKeyed(JsValue thisObject, JsCallArguments arguments)
    {
        if (!thisObject.IsObject())
        {
            Throw.TypeError(_realm, "Promise.allKeyed called on non-object");
        }

        var capability = NewPromiseCapability(_engine, thisObject);

        ICallable promiseResolve;
        try
        {
            promiseResolve = GetPromiseResolve(thisObject);
        }
        catch (Exception e) when (ThrowCompletion.Is(e))
        {
            capability.Reject(ThrowCompletion.ValueOf(e, _realm));
            return capability.PromiseInstance;
        }

        try
        {
            var promises = arguments.At(0);
            if (!promises.IsObject())
            {
                Throw.TypeError(_realm, "Promise.allKeyed requires an object argument");
            }

            PerformPromiseAllKeyed(allSettled: false, (ObjectInstance) promises, thisObject, capability, promiseResolve);
        }
        catch (Exception e) when (ThrowCompletion.Is(e))
        {
            capability.Reject(ThrowCompletion.ValueOf(e, _realm));
        }

        return capability.PromiseInstance;
    }

    // https://tc39.es/proposal-await-dictionary/#sec-promise.allsettledkeyed
    [JsFunction(Length = 1)]
    private JsValue AllSettledKeyed(JsValue thisObject, JsCallArguments arguments)
    {
        if (!thisObject.IsObject())
        {
            Throw.TypeError(_realm, "Promise.allSettledKeyed called on non-object");
        }

        var capability = NewPromiseCapability(_engine, thisObject);

        ICallable promiseResolve;
        try
        {
            promiseResolve = GetPromiseResolve(thisObject);
        }
        catch (Exception e) when (ThrowCompletion.Is(e))
        {
            capability.Reject(ThrowCompletion.ValueOf(e, _realm));
            return capability.PromiseInstance;
        }

        try
        {
            var promises = arguments.At(0);
            if (!promises.IsObject())
            {
                Throw.TypeError(_realm, "Promise.allSettledKeyed requires an object argument");
            }

            PerformPromiseAllKeyed(allSettled: true, (ObjectInstance) promises, thisObject, capability, promiseResolve);
        }
        catch (Exception e) when (ThrowCompletion.Is(e))
        {
            capability.Reject(ThrowCompletion.ValueOf(e, _realm));
        }

        return capability.PromiseInstance;
    }

    // https://tc39.es/proposal-await-dictionary/#sec-performpromiseallkeyed
    private void PerformPromiseAllKeyed(
        bool allSettled,
        ObjectInstance promises,
        JsValue constructor,
        PromiseCapability resultCapability,
        ICallable promiseResolve)
    {
        var allKeys = promises.GetOwnPropertyKeys();
        var keys = new List<JsValue>();
        var values = new List<JsValue>();
        var remainingElementsCount = 1;
        var index = 0;

        foreach (var key in allKeys)
        {
            // existence + enumerability is the whole question; the descriptor was discarded either way
            if (promises.ProbeOwnPropertyChecked(key) != OwnPropertyProbe.Enumerable)
            {
                continue;
            }

            keys.Add(key);
            values.Add(null!);

            var value = promises.Get(key);
            var nextPromise = promiseResolve.Call(constructor, value);

            var capturedIndex = index;
            var alreadyCalled = false;

            if (allSettled)
            {
                var onFulfilled = new ClrFunction(_engine, "", (_, args) =>
                {
                    if (!alreadyCalled)
                    {
                        alreadyCalled = true;
                        var res = _engine.Realm.Intrinsics.Object.Construct(2);
                        res.FastSetDataProperty("status", "fulfilled");
                        res.FastSetDataProperty("value", args.At(0));
                        values[capturedIndex] = res;
                        remainingElementsCount--;
                        if (remainingElementsCount == 0)
                        {
                            var resultObj = CreateKeyedPromiseCombinatorResultObject(keys, values);
                            resultCapability.Resolve(resultObj);
                        }
                    }
                    return Undefined;
                }, 1, PropertyFlag.Configurable);

                var onRejected = new ClrFunction(_engine, "", (_, args) =>
                {
                    if (!alreadyCalled)
                    {
                        alreadyCalled = true;
                        var res = _engine.Realm.Intrinsics.Object.Construct(2);
                        res.FastSetDataProperty("status", "rejected");
                        res.FastSetDataProperty("reason", args.At(0));
                        values[capturedIndex] = res;
                        remainingElementsCount--;
                        if (remainingElementsCount == 0)
                        {
                            var resultObj = CreateKeyedPromiseCombinatorResultObject(keys, values);
                            resultCapability.Resolve(resultObj);
                        }
                    }
                    return Undefined;
                }, 1, PropertyFlag.Configurable);

                remainingElementsCount++;

                // Perform ? Invoke(nextPromise, "then", « onFulfilled, onRejected »)
                // Abrupt completions must reject the result capability (IfAbruptRejectPromise in the caller),
                // so throw a catchable JavaScriptException instead of going through Engine.Invoke.
                var then = nextPromise.GetV(_realm, "then");
                if (then is not ICallable thenFunc)
                {
                    Throw.TypeError(_realm, "then is not a function");
                    return;
                }

                thenFunc.Call(nextPromise, onFulfilled, onRejected);
            }
            else
            {
                var onFulfilled = new ClrFunction(_engine, "", (_, args) =>
                {
                    if (!alreadyCalled)
                    {
                        alreadyCalled = true;
                        values[capturedIndex] = args.At(0);
                        remainingElementsCount--;
                        if (remainingElementsCount == 0)
                        {
                            var resultObj = CreateKeyedPromiseCombinatorResultObject(keys, values);
                            resultCapability.Resolve(resultObj);
                        }
                    }
                    return Undefined;
                }, 1, PropertyFlag.Configurable);

                remainingElementsCount++;

                // Perform ? Invoke(nextPromise, "then", « onFulfilled, resultCapability.[[Reject]] »)
                // Abrupt completions must reject the result capability (IfAbruptRejectPromise in the caller),
                // so throw a catchable JavaScriptException instead of going through Engine.Invoke.
                var then = nextPromise.GetV(_realm, "then");
                if (then is not ICallable thenFunc)
                {
                    Throw.TypeError(_realm, "then is not a function");
                    return;
                }

                thenFunc.Call(nextPromise, onFulfilled, resultCapability.RejectObj);
            }

            index++;
        }

        remainingElementsCount--;
        if (remainingElementsCount == 0)
        {
            var resultObj = CreateKeyedPromiseCombinatorResultObject(keys, values);
            resultCapability.Resolve(resultObj);
        }
    }

    private JsObject CreateKeyedPromiseCombinatorResultObject(List<JsValue> keys, List<JsValue> values)
    {
        var obj = OrdinaryObjectCreate(_engine, null);
        for (var i = 0; i < keys.Count; i++)
        {
            obj.CreateDataPropertyOrThrow(keys[i], values[i]);
        }
        return obj;
    }

    // This helper methods executes the first 6 steps in the specs belonging to static Promise methods like all, any etc.
    // If it returns false, that means it has an error and it is already rejected
    // If it returns true, the logic specific to the calling function should continue executing
    private bool TryGetPromiseCapabilityAndIterator(JsValue thisObject, JsCallArguments arguments, string callerName, out PromiseCapability capability, out ICallable promiseResolve, out IteratorInstance iterator)
    {
        if (!thisObject.IsObject())
        {
            Throw.TypeError(_realm, $"{callerName} called on non-object");
        }

        //2. Let promiseCapability be ? NewPromiseCapability(C).
        capability = NewPromiseCapability(_engine, thisObject);

        //3. Let promiseResolve be GetPromiseResolve(C).
        // 4. IfAbruptRejectPromise(promiseResolve, promiseCapability).
        try
        {
            promiseResolve = GetPromiseResolve(thisObject);
        }
        catch (Exception e) when (ThrowCompletion.Is(e))
        {
            capability.Reject(ThrowCompletion.ValueOf(e, _realm));
            promiseResolve = null!;
            iterator = null!;
            return false;
        }


        // 5. Let iteratorRecord be GetIterator(iterable).
        // 6. IfAbruptRejectPromise(iteratorRecord, promiseCapability).

        try
        {
            if (arguments.Length == 0)
            {
                Throw.TypeError(_realm, $"no arguments were passed to {callerName}");
            }

            var iterable = arguments.At(0);

            iterator = iterable.GetIterator(_realm).Iterator;
        }
        catch (Exception e) when (ThrowCompletion.Is(e))
        {
            capability.Reject(ThrowCompletion.ValueOf(e, _realm));
            iterator = null!;
            return false;
        }

        return true;
    }

    // https://tc39.es/ecma262/#sec-promise.all
    [JsFunction(Length = 1)]
    private JsValue All(JsValue thisObject, JsCallArguments arguments)
    {
        if (!TryGetPromiseCapabilityAndIterator(thisObject, arguments, "Promise.all", out var capability, out var promiseResolve, out var iterator))
            return capability.PromiseInstance;

        var results = new List<JsValue>();

        // The spec's remainingElementsCount: 1 for the iteration itself, plus one per element whose "then" has
        // been called, minus one each time an element settles or the iteration finishes. It reaches 0 exactly
        // once, when every element has settled and iteration is done, so a synchronous "then" settling an
        // element before the next step cannot resolve early. Each settle used to scan the whole result list
        // for an unsettled slot instead, which made n elements cost O(n^2) (issue #4459).
        var remainingElementsCount = 1;

        void ResolveIfFinished()
        {
            remainingElementsCount--;
            if (remainingElementsCount == 0)
            {
                var array = _realm.Intrinsics.Array.ConstructFast(results);
                capability.Resolve(array);
            }
        }

        // 27.2.4.1.2 PerformPromiseAll ( iteratorRecord, constructor, resultCapability, promiseResolve )
        // https://tc39.es/ecma262/#sec-performpromiseall
        try
        {
            int index = 0;

            do
            {
                JsValue value;
                try
                {
                    if (!iterator.TryIteratorStep(out var nextItem))
                    {
                        ResolveIfFinished();
                        break;
                    }

                    value = nextItem.Get(CommonProperties.Value);
                }
                catch (Exception e) when (ThrowCompletion.Is(e))
                {
                    capability.Reject(ThrowCompletion.ValueOf(e, _realm));
                    return capability.PromiseInstance;
                }

                // A placeholder until the element settles; counted until then.
                results.Add(null!);
                remainingElementsCount++;

                var item = promiseResolve.Call(thisObject, value);
                var thenProps = item.Get("then");
                if (thenProps is ICallable thenFunc)
                {
                    var capturedIndex = index;

                    var alreadyCalled = false;
                    var onSuccess =
                        new ClrFunction(_engine, "", (_, args) =>
                        {
                            if (!alreadyCalled)
                            {
                                alreadyCalled = true;
                                results[capturedIndex] = args.At(0);
                                ResolveIfFinished();
                            }

                            return Undefined;
                        }, 1, PropertyFlag.Configurable);

                    thenFunc.Call(item, onSuccess, capability.RejectObj);
                }
                else
                {
                    Throw.TypeError(_realm, "Passed non Promise-like value");
                }

                index += 1;
            } while (true);
        }
        catch (Exception e) when (ThrowCompletion.Is(e))
        {
            try
            {
                iterator.Close(CompletionType.Throw);
            }
            catch (JavaScriptException)
            {
                // ignore any errors from closing the iterator
            }
            capability.Reject(ThrowCompletion.ValueOf(e, _realm));
            return capability.PromiseInstance;
        }

        return capability.PromiseInstance;
    }

    // https://tc39.es/ecma262/#sec-promise.allsettled
    [JsFunction(Length = 1)]
    private JsValue AllSettled(JsValue thisObject, JsCallArguments arguments)
    {
        if (!TryGetPromiseCapabilityAndIterator(thisObject, arguments, "Promise.allSettled", out var capability, out var promiseResolve, out var iterator))
            return capability.PromiseInstance;

        var results = new List<JsValue>();

        // The spec's remainingElementsCount: 1 for the iteration itself, plus one per element whose "then" has
        // been called, minus one each time an element settles or the iteration finishes. It reaches 0 exactly
        // once, when every element has settled and iteration is done, so a synchronous "then" settling an
        // element before the next step cannot resolve early. Each settle used to scan the whole result list
        // for an unsettled slot instead, which made n elements cost O(n^2) (issue #4459).
        var remainingElementsCount = 1;

        void ResolveIfFinished()
        {
            remainingElementsCount--;
            if (remainingElementsCount == 0)
            {
                var array = _realm.Intrinsics.Array.ConstructFast(results);
                capability.Resolve(array);
            }
        }

        // 27.2.4.1.2 PerformPromiseAll ( iteratorRecord, constructor, resultCapability, promiseResolve )
        // https://tc39.es/ecma262/#sec-performpromiseall
        try
        {
            int index = 0;

            do
            {
                JsValue value;
                try
                {
                    if (!iterator.TryIteratorStep(out var nextItem))
                    {
                        ResolveIfFinished();
                        break;
                    }

                    value = nextItem.Get(CommonProperties.Value);
                }
                catch (Exception e) when (ThrowCompletion.Is(e))
                {
                    capability.Reject(ThrowCompletion.ValueOf(e, _realm));
                    return capability.PromiseInstance;
                }

                // A placeholder until the element settles; counted until then.
                results.Add(null!);
                remainingElementsCount++;

                var item = promiseResolve.Call(thisObject, value);
                var thenProps = item.Get("then");
                if (thenProps is ICallable thenFunc)
                {
                    var capturedIndex = index;

                    var alreadyCalled = false;
                    var onSuccess =
                        new ClrFunction(_engine, "", (_, args) =>
                        {
                            if (!alreadyCalled)
                            {
                                alreadyCalled = true;

                                var res = Engine.Realm.Intrinsics.Object.Construct(2);
                                res.FastSetDataProperty("status", "fulfilled");
                                res.FastSetDataProperty("value", args.At(0));
                                results[capturedIndex] = res;

                                ResolveIfFinished();
                            }

                            return Undefined;
                        }, 1, PropertyFlag.Configurable);
                    var onFailure =
                        new ClrFunction(_engine, "", (_, args) =>
                        {
                            if (!alreadyCalled)
                            {
                                alreadyCalled = true;

                                var res = Engine.Realm.Intrinsics.Object.Construct(2);
                                res.FastSetDataProperty("status", "rejected");
                                res.FastSetDataProperty("reason", args.At(0));
                                results[capturedIndex] = res;

                                ResolveIfFinished();
                            }

                            return Undefined;
                        }, 1, PropertyFlag.Configurable);

                    thenFunc.Call(item, onSuccess, onFailure);
                }
                else
                {
                    Throw.TypeError(_realm, "Passed non Promise-like value");
                }

                index += 1;
            } while (true);
        }
        catch (Exception e) when (ThrowCompletion.Is(e))
        {
            try
            {
                iterator.Close(CompletionType.Throw);
            }
            catch (JavaScriptException)
            {
                // ignore any errors from closing the iterator
            }
            capability.Reject(ThrowCompletion.ValueOf(e, _realm));
            return capability.PromiseInstance;
        }

        return capability.PromiseInstance;
    }

    // https://tc39.es/ecma262/#sec-promise.any
    [JsFunction(Length = 1)]
    private JsValue Any(JsValue thisObject, JsCallArguments arguments)
    {
        if (!TryGetPromiseCapabilityAndIterator(thisObject, arguments, "Promise.any", out var capability, out var promiseResolve, out var iterator))
        {
            return capability.PromiseInstance;
        }

        var errors = new List<JsValue>();
        var doneIterating = false;

        // The spec's remainingElementsCount, as in Promise.all: 1 for the iteration itself, plus one per element,
        // minus one per rejection and once when iteration finishes; the AggregateError is raised when it reaches
        // 0. A scan of the errors list on every rejection made n rejections cost O(n^2) (issue #4459).
        // doneIterating stays: it is the iteratorRecord.[[Done]] that decides whether an abrupt completion closes
        // the iterator.
        var remainingElementsCount = 1;

        void RejectIfAllRejected()
        {
            remainingElementsCount--;
            if (remainingElementsCount == 0)
            {
                capability.Reject(_realm.Intrinsics.AggregateError.CreateFromList(errors));
            }
        }

        // https://tc39.es/ecma262/#sec-performpromiseany
        try
        {
            var index = 0;

            do
            {
                JsValue value;
                try
                {
                    if (!iterator.TryIteratorStep(out var nextItem))
                    {
                        doneIterating = true;
                        RejectIfAllRejected();
                        break;
                    }

                    value = nextItem.Get(CommonProperties.Value);
                }
                catch (Exception e) when (ThrowCompletion.Is(e))
                {
                    // Per spec steps 8.b-c and 8.f-g: set iteratorRecord.[[Done]] to true
                    // then propagate the error. This prevents IteratorClose in the outer catch.
                    doneIterating = true;
                    throw;
                }

                // A placeholder until the element rejects; counted until then.
                errors.Add(null!);
                remainingElementsCount++;

                var item = promiseResolve.Call(thisObject, value);
                var thenProps = item.Get("then");
                if (thenProps is ICallable thenFunc)
                {
                    var capturedIndex = index;

                    var alreadyCalled = false;

                    var onError =
                        new ClrFunction(_engine, "", (_, args) =>
                        {
                            if (!alreadyCalled)
                            {
                                alreadyCalled = true;
                                errors[capturedIndex] = args.At(0);
                                RejectIfAllRejected();
                            }

                            return Undefined;
                        }, 1, PropertyFlag.Configurable);

                    thenFunc.Call(item, capability.ResolveObj, onError);
                }
                else
                {
                    Throw.TypeError(_realm, "Passed non Promise-like value");
                }

                index += 1;
            } while (true);
        }
        catch (Exception e) when (ThrowCompletion.Is(e))
        {
            // Per spec step 6: only close if iteratorRecord.[[Done]] is false
            if (!doneIterating)
            {
                try
                {
                    iterator.Close(CompletionType.Throw);
                }
                catch (JavaScriptException)
                {
                    // ignore any errors from closing the iterator
                }
            }
            capability.Reject(ThrowCompletion.ValueOf(e, _realm));
            return capability.PromiseInstance;
        }

        return capability.PromiseInstance;
    }

    // https://tc39.es/ecma262/#sec-promise.race
    [JsFunction(Length = 1)]
    private JsValue Race(JsValue thisObject, JsCallArguments arguments)
    {
        if (!TryGetPromiseCapabilityAndIterator(thisObject, arguments, "Promise.race", out var capability, out var promiseResolve, out var iterator))
            return capability.PromiseInstance;

        // 7. Let result be PerformPromiseRace(iteratorRecord, C, promiseCapability, promiseResolve).
        // https://tc39.es/ecma262/#sec-performpromiserace
        try
        {
            do
            {
                JsValue nextValue;
                try
                {
                    if (!iterator.TryIteratorStep(out var nextItem))
                    {
                        break;
                    }

                    nextValue = nextItem.Get(CommonProperties.Value);
                }
                catch (Exception e) when (ThrowCompletion.Is(e))
                {
                    capability.Reject(ThrowCompletion.ValueOf(e, _realm));
                    return capability.PromiseInstance;
                }

                // h. Let nextPromise be ? Call(promiseResolve, constructor, « nextValue »).
                var nextPromise = promiseResolve.Call(thisObject, nextValue);

                // i. Perform ? Invoke(nextPromise, "then", « resultCapability.[[Resolve]], resultCapability.[[Reject]] »).
                // Abrupt completions must reject the result capability (IfAbruptRejectPromise in the caller),
                // so throw a catchable JavaScriptException instead of going through Engine.Invoke.
                var then = nextPromise.GetV(_realm, "then");
                if (then is not ICallable thenFunc)
                {
                    Throw.TypeError(_realm, "then is not a function");
                    return capability.PromiseInstance;
                }

                thenFunc.Call(nextPromise, capability.ResolveObj, capability.RejectObj);
            } while (true);
        }
        catch (Exception e) when (ThrowCompletion.Is(e))
        {
            try
            {
                iterator.Close(CompletionType.Throw);
            }
            catch (JavaScriptException)
            {
                // ignore any errors from closing the iterator
            }
            capability.Reject(ThrowCompletion.ValueOf(e, _realm));
            return capability.PromiseInstance;
        }

        // 9. Return Completion(result).
        // Note that PerformPromiseRace returns a Promise instance in success case
        return capability.PromiseInstance;
    }


    // https://tc39.es/ecma262/#sec-getpromiseresolve
    // 27.2.4.1.1 GetPromiseResolve ( promiseConstructor )
    // The abstract operation GetPromiseResolve takes argument promiseConstructor. It performs the following steps when called:
    //
    // 1. Assert: IsConstructor(promiseConstructor) is true.
    //     2. Let promiseResolve be ? Get(promiseConstructor, "resolve").
    //     3. If IsCallable(promiseResolve) is false, throw a TypeError exception.
    // 4. Return promiseResolve.
    private ICallable GetPromiseResolve(JsValue promiseConstructor)
    {
        AssertConstructor(_engine, promiseConstructor);

        var resolveProp = promiseConstructor.Get("resolve");
        if (resolveProp is ICallable resolve)
        {
            return resolve;
        }

        Throw.TypeError(_realm, "resolve is not a function");
        // Note: throws right before return
        return null;
    }

    // https://tc39.es/ecma262/#sec-newpromisecapability
    // The abstract operation NewPromiseCapability takes argument C.
    // It attempts to use C as a constructor in the fashion of the built-in Promise constructor to create a Promise
    // object and extract its resolve and reject functions.
    // The Promise object plus the resolve and reject functions are used to initialize a new PromiseCapability Record.
    // It performs the following steps when called:
    //
    // 1. If IsConstructor(C) is false, throw a TypeError exception.
    // 2. NOTE: C is assumed to be a constructor function that supports the parameter conventions of the Promise constructor (see 27.2.3.1).
    //     3. Let promiseCapability be the PromiseCapability Record { [[Promise]]: undefined, [[Resolve]]: undefined, [[Reject]]: undefined }.
    // 4. Let steps be the algorithm steps defined in GetCapabilitiesExecutor Functions.
    // 5. Let length be the number of non-optional parameters of the function definition in GetCapabilitiesExecutor Functions.
    // 6. Let executor be ! CreateBuiltinFunction(steps, length, "", « [[Capability]] »).
    // 7. Set executor.[[Capability]] to promiseCapability.
    // 8. Let promise be ? Construct(C, « executor »).
    // 9. If IsCallable(promiseCapability.[[Resolve]]) is false, throw a TypeError exception.
    // 10. If IsCallable(promiseCapability.[[Reject]]) is false, throw a TypeError exception.
    // 11. Set promiseCapability.[[Promise]] to promise.
    // 12. Return promiseCapability.
    internal static PromiseCapability NewPromiseCapability(Engine engine, JsValue c)
    {
        // Fast path for a realm's %Promise% intrinsic: its [[Construct]] is exactly the
        // built-in algorithm (an ordinary promise using c's own Promise.prototype, the executor
        // invoked synchronously with fresh resolving functions), and both the executor and the
        // resolving functions are engine-created — user code cannot observe any part of the
        // GetCapabilitiesExecutor dance. Create the promise directly and let the capability
        // settle it without materializing any function objects.
        if (c is PromiseConstructor promiseConstructor)
        {
            var promise = new JsPromise(engine)
            {
                _prototype = promiseConstructor.PrototypeObject,
            };
            return new PromiseCapability(engine, promise);
        }

        var ctor = AssertConstructor(engine, c);

        JsValue? resolveArg = null;
        JsValue? rejectArg = null;

        JsValue Executor(JsValue thisObject, JsCallArguments arguments)
        {
            // 25.4.1.5.1 GetCapabilitiesExecutor Functions
            // 3. If promiseCapability.[[Resolve]] is not undefined, throw a TypeError exception.
            // 4. If promiseCapability.[[Reject]] is not undefined, throw a TypeError exception.
            // 5. Set promiseCapability.[[Resolve]] to resolve.
            // 6. Set promiseCapability.[[Reject]] to reject.
            if (resolveArg is not null && resolveArg != Undefined ||
                rejectArg is not null && rejectArg != Undefined)
            {
                Throw.TypeError(engine.Realm, "executor was already called with not undefined args");
            }

            resolveArg = arguments.At(0);
            rejectArg = arguments.At(1);

            return Undefined;
        }

        var executor = new ClrFunction(engine, "", Executor, 2, PropertyFlag.Configurable);

        var instance = ctor.Construct([executor], c);

        ICallable? resolve = null;
        ICallable? reject = null;

        if (resolveArg is ICallable resFunc)
        {
            resolve = resFunc;
        }
        else
        {
            Throw.TypeError(engine.Realm, "resolve is not a function");
        }

        if (rejectArg is ICallable rejFunc)
        {
            reject = rejFunc;
        }
        else
        {
            Throw.TypeError(engine.Realm, "reject is not a function");
        }

        return new PromiseCapability(
            engine,
            promiseInstance: instance,
            resolve: resolve,
            reject: reject,
            resolveObj: resolveArg,
            rejectObj: rejectArg);
    }
}
