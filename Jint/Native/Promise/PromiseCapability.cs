using Jint.Runtime;
using Jint.Runtime.Descriptors;
using Jint.Runtime.Interop;

namespace Jint.Native.Promise;

/// <summary>
/// https://tc39.es/ecma262/#sec-promisecapability-records
/// </summary>
/// <remarks>
/// Operates in one of two modes:
/// <para>
/// Intrinsic fast mode (<see cref="_promise"/> is not null): the capability was created by
/// <see cref="PromiseConstructor.NewPromiseCapability"/> for a realm's %Promise% intrinsic.
/// The spec's GetCapabilitiesExecutor dance is unobservable there (the executor and both
/// resolving functions are engine-created and handed only to engine code), so the promise is
/// created directly and <see cref="Resolve"/>/<see cref="Reject"/> settle it without
/// materializing JS-callable resolving functions. The function objects are created lazily by
/// <see cref="ResolveObj"/>/<see cref="RejectObj"/> only when they must escape to user code
/// (e.g. Promise.withResolvers or a combinator invoking a user-visible then).
/// </para>
/// <para>
/// Spec mode: for any other constructor the executor dance ran and the captured resolve/reject
/// callables are invoked, exactly as before.
/// </para>
/// <para>
/// The steps of both functions of the fast mode are methods of the capability, so that the capability is the target of
/// their delegate, and <see cref="Of"/> gets from such a function to the promise it settles.
/// </para>
/// </remarks>
internal sealed class PromiseCapability : IInterruptedWaiter
{
    private readonly Engine _engine;
    internal readonly JsValue PromiseInstance;

    // Intrinsic fast mode: settle the promise directly, guarded by [[AlreadyResolved]].
    private readonly JsPromise? _promise;
    private bool _alreadyResolved;

    // Spec mode: the resolve/reject functions captured from the executor, which are callable.
    // Intrinsic fast mode: null until script gets to see them.
    private JsValue? _resolveObj;
    private JsValue? _rejectObj;

    /// <summary>
    /// The intrinsic fast mode. For a promise that exists already these are its resolving functions, a new pair with an
    /// [[AlreadyResolved]] of its own (https://tc39.es/ecma262/#sec-createresolvingfunctions).
    /// </summary>
    internal PromiseCapability(Engine engine, JsPromise promise)
    {
        _engine = engine;
        _promise = promise;
        PromiseInstance = promise;
    }

    /// <summary>
    /// The resolving functions of a promise that exists already, for a caller that hands both to script: they are made at
    /// once, in <paramref name="realm"/>, the one that runs. It need not be the promise's, which is that of
    /// <c>new.target</c> or, in the job of a thenable, of another function altogether.
    /// </summary>
    internal PromiseCapability(Engine engine, JsPromise promise, Realm realm) : this(engine, promise)
    {
        _resolveObj = CreateResolvingFunction(realm, rejecting: false);
        _rejectObj = CreateResolvingFunction(realm, rejecting: true);
    }

    internal PromiseCapability(
        Engine engine,
        JsValue promiseInstance,
        JsValue resolveObj,
        JsValue rejectObj)
    {
        _engine = engine;
        PromiseInstance = promiseInstance;
        _resolveObj = resolveObj;
        _rejectObj = rejectObj;
    }

    /// <summary>
    /// The JS-visible resolve function object, materialized on demand in intrinsic fast mode.
    /// </summary>
    internal JsValue ResolveObj => _resolveObj ??= CreateResolvingFunction(_promise!.Realm, rejecting: false);

    /// <summary>
    /// The JS-visible reject function object, materialized on demand in intrinsic fast mode.
    /// </summary>
    internal JsValue RejectObj => _rejectObj ??= CreateResolvingFunction(_promise!.Realm, rejecting: true);

    // https://tc39.es/ecma262/#sec-createresolvingfunctions: an anonymous built-in with length 1 sharing this capability's
    // [[AlreadyResolved]] state (Resolve/Reject below carry the guard).
    private ClrFunction CreateResolvingFunction(Realm realm, bool rejecting)
        => ClrFunction.CreateBuiltIn(_engine, realm, "", rejecting ? RejectSteps : ResolveSteps, 1, PropertyFlag.Configurable);

    private JsValue ResolveSteps(JsValue thisObject, JsCallArguments arguments)
    {
        Resolve(arguments.At(0));
        return JsValue.Undefined;
    }

    private JsValue RejectSteps(JsValue thisObject, JsCallArguments arguments)
    {
        Reject(arguments.At(0));
        return JsValue.Undefined;
    }

    /// <summary>
    /// Call(promiseCapability.[[Resolve]], undefined, « value »).
    /// </summary>
    internal void Resolve(JsValue value)
    {
        if (_promise is not null)
        {
            if (!_alreadyResolved)
            {
                _alreadyResolved = true;
                _promise.Resolve(value);
            }

            return;
        }

        ((ICallable) _resolveObj!).Call(JsValue.Undefined, value);
    }

    /// <summary>
    /// Call(promiseCapability.[[Reject]], undefined, « reason »).
    /// </summary>
    internal void Reject(JsValue reason)
    {
        if (_promise is not null)
        {
            if (!_alreadyResolved)
            {
                _alreadyResolved = true;
                _promise.Reject(reason);
            }

            return;
        }

        ((ICallable) _rejectObj!).Call(JsValue.Undefined, reason);
    }

    /// <summary>
    /// <see cref="Reject"/> with the error of an <see cref="Interruption"/>, while <paramref name="exception"/> is on its
    /// way to the host. The functions of another constructor than <c>%Promise%</c> can be script, so they are called in a
    /// job of their own.
    /// </summary>
    internal void RejectInterrupted(Exception exception, Realm realm, string message)
    {
        if (_alreadyResolved)
        {
            return;
        }

        var interruption = Interruption.Of(_engine, exception);
        interruption.MarkWaiting(this);

        var error = interruption.ErrorOf(realm, message);
        if (_promise is not null)
        {
            Reject(error);
        }
        else
        {
            interruption.HoldBack(() => Reject(error), _engine.CaptureEventLoopRegistration());
        }
    }

    void IInterruptedWaiter.EndInterrupted(Exception exception)
        => RejectInterrupted(exception, _promise?.Realm ?? _engine.Realm, Interruption.OfJob);

    public void AddWaiting(List<JsPromise> waiting)
    {
        if (!_alreadyResolved && PromiseInstance is JsPromise promise)
        {
            waiting.Add(promise);
        }
    }

    /// <summary>
    /// What waits behind <paramref name="handler"/>, the handler of a promise, or <see langword="null"/> when that is a
    /// function which does not tell.
    /// </summary>
    internal static IPromiseWaiter? Of(JsValue handler) => (handler as ClrFunction)?._func.Target as IPromiseWaiter;
}
