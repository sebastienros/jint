using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using Jint.Native.Error;
using Jint.Runtime;
using Jint.Runtime.Interop;

namespace Jint.Native.Promise;

/// <summary>
/// An exception that is no throw completion, on its way to the host: a limit, a cancellation, or an exception of a host
/// function that script may not catch. There is one of these for each such exception, from the first promise it ends until
/// the call of the host is over (<see cref="Of"/>).
/// </summary>
/// <remarks>
/// <para>
/// The specification has no such end. What the exception ended is settled as after a <c>throw</c>, because otherwise the
/// next one to wait for it would wait for ever. Script can catch the error only in a later job. Such a job runs with or
/// without it, and with new limits when it belongs to a new call.
/// </para>
/// <para>
/// The host gets the exception itself, and must not hear of one failure twice. So each promise that waited at that moment
/// is marked (<see cref="MarkWaiting(JsPromise)"/>), and counts as handled when it is rejected with the error of the
/// interruption. Nothing else is: a promise that did not wait can fail with an error that script has kept, and nothing but
/// a report tells the host.
/// </para>
/// </remarks>
internal sealed class Interruption
{
    /// <summary>The message for a promise that a job of its own had to settle.</summary>
    internal const string OfJob = "The promise job was interrupted.";

    private readonly Engine _engine;
    private readonly Exception _exception;

    /// <summary>1 for the first interruption of the engine, and one more for each later one.</summary>
    private readonly int _number;

    private readonly Dictionary<(Realm Realm, string Message), ErrorInstance> _errors = [];
    private readonly List<JsPromise> _waiting = [];
    private Dictionary<JsPromise, List<JsPromise>>? _adoptions;

    private Interruption(Engine engine, Exception exception, int number)
    {
        _engine = engine;
        _exception = exception;
        _number = number;
    }

    /// <summary>
    /// The exception filter for code that has to settle something before an interruption goes on. It is always
    /// <see langword="false"/>, so the exception goes on by itself, and a <c>finally</c> settles what
    /// <paramref name="interruption"/> is set for.
    /// </summary>
    /// <remarks>
    /// Script can nest such code as deep as it likes, and both other ways do not survive that. A <c>throw;</c> in the
    /// handler keeps the frames of every level below on the stack, until it overflows. An
    /// <see cref="ExceptionDispatchInfo"/> copies the stack trace at every level.
    /// </remarks>
    internal static bool Note(Exception exception, out Exception? interruption)
    {
        interruption = ThrowCompletion.Is(exception) ? null : exception;
        return false;
    }

    /// <summary>
    /// The interruption that <paramref name="exception"/> is. An exception that comes through nested jobs is one and the
    /// same, so that a deep recursion does not make an error, with a stack trace, for each of its levels.
    /// </summary>
    internal static Interruption Of(Engine engine, Exception exception)
    {
        var current = engine._interruption;
        if (current is null || !ReferenceEquals(current._exception, exception))
        {
            current = new Interruption(engine, exception, ++engine._interruptionCount);
            engine._interruption = current;
        }

        return current;
    }

    /// <summary>
    /// What a promise that the interruption ended is rejected with. <see cref="JintException.TryGetClrException"/> maps it
    /// to the exception.
    /// </summary>
    internal ErrorInstance ErrorOf(Realm realm, string message)
    {
        if (!_errors.TryGetValue((realm, message), out var error))
        {
            // Not Throw.CreateClrError: it runs the decorator of the host, whose own exception would replace this one.
            error = (ErrorInstance) realm.Intrinsics.Error.Construct(message + DetailsOf(_exception));
            error.SetInterruption(_exception, _number);
            _errors.Add((realm, message), error);
        }

        return error;
    }

    /// <summary>
    /// What script may know of the exception. That is nothing as well when a class of the host throws instead of giving its
    /// message, because that must not replace <paramref name="exception"/>.
    /// </summary>
    private string DetailsOf(Exception exception)
    {
        if (!_engine.Options.Interop.ExposeDetailedExceptionMessages)
        {
            return "";
        }

        try
        {
            return " " + exception.Message;
        }
        catch (Exception)
        {
            return "";
        }
    }

    /// <summary>
    /// Marks <paramref name="promise"/>, which the interruption ends, and every promise that waits for it now, directly or
    /// through others.
    /// </summary>
    /// <remarks>
    /// Who waits is read from the reactions of a promise and from the queue. A function of script among the reactions does
    /// not tell what it settles, so that promise is not marked, and its rejection is reported.
    /// </remarks>
    internal void MarkWaiting(JsPromise promise)
    {
        _waiting.Add(promise);
        MarkWaiting();
    }

    /// <inheritdoc cref="MarkWaiting(JsPromise)"/>
    internal void MarkWaiting(IPromiseWaiter waiter)
    {
        waiter.AddWaiting(_waiting);
        MarkWaiting();
    }

    private void MarkWaiting()
    {
        // A list and no recursion: script decides how long a chain is.
        while (_waiting.Count > 0)
        {
            var promise = _waiting[_waiting.Count - 1];
            _waiting.RemoveAt(_waiting.Count - 1);
            if (!promise.MarkWaitingFor(_number))
            {
                continue;
            }

            promise.AddWaiting(_waiting);

            // The queue is read once. No script runs on the way of the exception that could add to it.
            _adoptions ??= _engine.EventLoop.CollectAdoptions();
            if (_adoptions.TryGetValue(promise, out var adopting))
            {
                _waiting.AddRange(adopting);
            }
        }
    }
}

/// <summary>
/// The <see cref="Interruption">interruptions</see> that an error stands for, by their numbers. The default stands for none.
/// </summary>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct InterruptionRange(int First, int Last)
{
    internal bool IsEmpty => First == 0;
}

/// <summary>
/// Something of the engine that a promise has among its reactions, and that settles other promises once it has run.
/// </summary>
internal interface IPromiseWaiter
{
    /// <summary>Adds the promises to <paramref name="waiting"/> that wait here and are not resolved yet.</summary>
    void AddWaiting(List<JsPromise> waiting);
}

/// <summary>
/// Two functions of the engine as the handlers of a promise, for steps that settle <paramref name="waiter"/> in the end.
/// </summary>
internal sealed class StepFunctionsContinuation(
    ClrFunction onFulfilled,
    ClrFunction onRejected,
    IPromiseWaiter? waiter) : IPromiseContinuation
{
    private readonly ClrFunction _onFulfilled = onFulfilled;
    private readonly ClrFunction _onRejected = onRejected;
    private readonly IPromiseWaiter? _waiter = waiter;

    public void Invoke(Engine engine, JsValue value, ReactionType type)
        => PromiseOperations.RunReactionJob(
            engine,
            promiseCapability: null,
            type == ReactionType.Fulfill ? _onFulfilled : _onRejected,
            type,
            value);

    public void AddWaiting(List<JsPromise> waiting) => _waiter?.AddWaiting(waiting);
}
