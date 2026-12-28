using Jint.Native.Promise;
using Jint.Runtime;
using Jint.Runtime.Descriptors;
using Jint.Runtime.Interop;
using Environment = Jint.Runtime.Environments.Environment;

namespace Jint.Native.Disposable;

/// <summary>
/// Drives <see cref="DisposeCapability"/>'s state machine for call sites where the
/// async function/generator/module body has already finished — so we don't need to
/// suspend the function itself, only defer settlement of its return promise. Each
/// state-machine Suspend is chained via <c>Promise.then</c>, and the caller-provided
/// <c>continueWith</c> callback fires when the full dispose chain has completed.
/// <para>
/// The <c>realm</c> a caller passes is that of the function, generator, module or stack whose resources are disposed:
/// each Await resolves against its <c>%Promise%</c>. Only the first step can run inside that body's execution
/// context; every later one runs in the reaction job of the await before it, where the running realm is whatever
/// that job found. The same realm is the one a <c>SuppressedError</c> built along the way belongs to
/// (https://tc39.es/ecma262/#sec-disposeresources, "a newly created SuppressedError object"), so it is handed to the
/// state machine at the start and kept there for the steps that follow.
/// </para>
/// </summary>
internal static class DisposeResourcesHelper
{
    /// <param name="engine">The engine.</param>
    /// <param name="realm">The realm of the body, see above.</param>
    /// <param name="env">The environment that holds the resources.</param>
    /// <param name="initial">The completion of the body.</param>
    /// <param name="continueWith">Gets the completion of the whole chain.</param>
    /// <param name="onInterrupted">
    /// Told of an exception that is no throw completion, such as a limit, before it goes on to the host. It ends the chain,
    /// so <paramref name="continueWith"/> is never called then.
    /// </param>
    public static void DisposeAndThen(
        Engine engine,
        Realm realm,
        Environment env,
        Completion initial,
        Action<Completion> continueWith,
        Action<Exception>? onInterrupted = null)
    {
        DisposeStepResult first;
        try
        {
            first = env.BeginDisposeResources(initial, realm);
        }
        catch (Exception e) when (onInterrupted is not null)
        {
            onInterrupted(e);
            throw;
        }

        Drive(engine, realm.Intrinsics.Promise, first, continueWith, env.ContinueDisposeResources, onInterrupted);
    }

    public static void DisposeAndThen(
        Engine engine,
        Realm realm,
        DisposeCapability capability,
        Completion initial,
        Action<Completion> continueWith)
    {
        Drive(engine, realm.Intrinsics.Promise, capability.BeginDispose(initial, realm), continueWith, capability.ContinueDispose);
    }

    private static void Drive(
        Engine engine,
        PromiseConstructor promiseConstructor,
        DisposeStepResult step,
        Action<Completion> continueWith,
        Func<JsValue, bool, DisposeStepResult> continueDispose,
        Action<Exception>? onInterrupted = null)
    {
        while (!step.IsDone)
        {
            // Await, step 2: PromiseResolve(%Promise%, value) reads a promise's constructor, which may throw. That is an
            // abrupt await, whose throw completion is the dispose result's (DisposeResources, step 4.e.iii).
            JsPromise promise;
            try
            {
                promise = promiseConstructor.ResolveForAwaitToPromise(step.PendingPromise!);
            }
            catch (Exception e) when (ThrowCompletion.Is(e))
            {
                step = continueDispose(ThrowCompletion.ValueOf(e, promiseConstructor._realm), true);
                continue;
            }

            PromiseOperations.PerformPromiseThen(engine, promise, ContinueOn(rejected: false), ContinueOn(rejected: true), null!);
            return; // suspended — one of the two will continue the drive
        }

        continueWith(step.CompletedResult);

        ClrFunction ContinueOn(bool rejected) => ClrFunction.CreateBuiltIn(engine, "", (_, args) =>
        {
            DisposeStepResult next;
            try
            {
                next = continueDispose(args.At(0), rejected);
            }
            catch (Exception e) when (onInterrupted is not null)
            {
                onInterrupted(e);
                throw;
            }

            Drive(engine, promiseConstructor, next, continueWith, continueDispose, onInterrupted);
            return JsValue.Undefined;
        }, 1, PropertyFlag.Configurable);
    }
}
