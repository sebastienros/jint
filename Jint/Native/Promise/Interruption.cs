using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using Jint.Native.Error;
using Jint.Runtime;
using Jint.Runtime.Interop;

namespace Jint.Native.Promise;

/// <summary>
/// An exception that is no throw completion, on its way to the host: a limit, a cancellation, or an exception of a host
/// function that script may not catch. There is one of these for each such exception (<see cref="Of"/>), from the first
/// promise it ends until it cannot be on its way any more (<see cref="Engine.EndInterruptions"/>).
/// </summary>
/// <remarks>
/// <para>
/// The specification has no such end. What the exception ended is settled as after a <c>throw</c>, because otherwise the
/// next one to wait for it would wait for ever.
/// </para>
/// <para>
/// Script gets the error only after the call that the exception ends. Script can still run on the way out: an iterator is
/// closed, and a host function can run a script in a <c>finally</c>, and either can run the queue. So the jobs that an
/// interruption sets in motion are held back from it (<see cref="HoldBack(Action, EventLoopRegistration)"/>).
/// </para>
/// <para>
/// The call fails with the exception itself, and the host must not hear of one failure twice. So each promise that waited
/// at that moment is marked (<see cref="MarkWaiting(JsPromise)"/>), and counts as handled when it is rejected with the
/// error of the interruption. Nothing else is: a promise that did not wait can fail with an error that script has kept,
/// and nothing but a report tells the host.
/// </para>
/// <para>
/// A marked promise is not reported either when no call fails with the exception. A function of the host can catch it,
/// another exception on the way can take its place, and the engine drops one that <c>return</c> throws while an earlier
/// one closes the iterator, unless it is a limit and the earlier one is not
/// (<see cref="Iterator.IteratorInstance.CloseDiscards"/>).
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
    private List<EventLoopJob>? _heldBack;

    private Interruption(Engine engine, Exception exception, int number)
    {
        _engine = engine;
        _exception = exception;
        _number = number;
    }

    /// <summary>
    /// The exception filter for code that has to settle something before an interruption goes on. It is always
    /// <see langword="false"/>, so the exception goes on by itself, and a <c>finally</c> settles what
    /// <paramref name="interruption"/> is set for. <see cref="ThrowCompletion.Is(Exception, out Exception, ref Exception)"/> is the filter
    /// for code that catches a throw completion as well.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A filter runs before the <c>finally</c> blocks further in, and one of a host function can throw an exception that
    /// takes the place of this one. If script catches that, the <c>try</c> ends as if nothing had happened. So set
    /// <paramref name="interruption"/> to <see langword="null"/> on every way out of the <c>try</c> without an exception.
    /// When an error of script was leaving before, it goes on after that, and <paramref name="interruption"/> still holds the
    /// exception that was replaced: nothing here can tell.
    /// </para>
    /// <para>
    /// Script can nest such code as deep as it likes, and both other ways do not survive that. A <c>throw;</c> in the
    /// handler keeps the frames of every level below on the stack, until it overflows. An
    /// <see cref="ExceptionDispatchInfo"/> copies the stack trace at every level.
    /// </para>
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
        var interruptions = engine._interruptions ??= [];
        for (var i = interruptions.Count - 1; i >= 0; i--)
        {
            if (ReferenceEquals(interruptions[i]._exception, exception))
            {
                return interruptions[i];
            }
        }

        var interruption = new Interruption(engine, exception, ++engine._interruptionCount);
        interruptions.Add(interruption);
        return interruption;
    }

    /// <summary>
    /// Keeps <paramref name="steps"/>, which go on after this interruption and can run script, out of the queue until its
    /// exception cannot be on its way any more.
    /// </summary>
    internal void HoldBack(Action steps, EventLoopRegistration registration)
        => HoldBack(new EventLoopJob(steps, registration.Generation, registration.MemoryState, EventLoopJobKind.Microtask));

    private void HoldBack(in EventLoopJob job) => (_heldBack ??= []).Add(job);

    /// <summary>
    /// Holds back <paramref name="job"/>, a reaction to a promise that is rejected with <paramref name="reason"/>, if that is
    /// the error of one of <paramref name="interruptions"/>. It can be a reaction that script adds only now.
    /// </summary>
    internal static bool TryHoldBack(List<Interruption> interruptions, JsValue reason, in EventLoopJob job)
    {
        if (reason is ErrorInstance { Interruptions: { IsEmpty: false } range })
        {
            for (var i = interruptions.Count - 1; i >= 0; i--)
            {
                var interruption = interruptions[i];
                if (interruption._number >= range.First && interruption._number <= range.Last)
                {
                    interruption.HoldBack(in job);
                    return true;
                }
            }
        }

        return false;
    }

    /// <inheritdoc cref="Engine.EndInterruptions"/>
    internal static bool EndSince(Engine engine, int since)
    {
        var interruptions = engine._interruptions!;
        var first = interruptions.FindIndex(x => x._number > since);
        if (first < 0)
        {
            return false;
        }

        var queued = false;
        for (var i = first; i < interruptions.Count; i++)
        {
            if (interruptions[i]._heldBack is { } heldBack && !engine.IsRetired)
            {
                queued = true;
                foreach (var job in heldBack)
                {
                    engine.EventLoop.Enqueue(in job);
                }
            }
        }

        interruptions.RemoveRange(first, interruptions.Count - first);
        return queued;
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

            // The queue is read once: what starts to wait later did not wait when the exception came.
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
/// An <see cref="IPromiseWaiter"/> that leaves it to <see cref="StepsContinuation"/> to notice that an interruption has ended
/// the steps it waits for. One without this notices by itself.
/// </summary>
internal interface IInterruptedWaiter : IPromiseWaiter
{
    /// <summary>
    /// Settles what waits here as after a <c>throw</c>, unless that has happened. <paramref name="exception"/> is on its way to
    /// the host, so this may run no script and must not probe the native stack.
    /// </summary>
    void EndInterrupted(Exception exception);
}

/// <summary>
/// The steps of a built-in once a promise it awaits has settled. The reaction has no result, but the steps settle
/// <paramref name="waiter"/> in the end.
/// </summary>
/// <remarks>
/// For the specification such steps are the rest of an async function, as in
/// <see href="https://tc39.es/ecma262/#sec-array.fromasync">Array.fromAsync</see>, and its abrupt completion always rejects its
/// promise. The steps themselves do that for a throw completion. An <see cref="Interruption"/> ends them wherever they are, so
/// it is noticed here, for all of them.
/// </remarks>
internal abstract class StepsContinuation(IPromiseWaiter? waiter) : IPromiseContinuation
{
    private readonly IPromiseWaiter? _waiter = waiter;

    public void Invoke(Engine engine, JsValue value, ReactionType type)
    {
        Exception? interruption = null;
        try
        {
            Run(engine, value, type);
            interruption = null;
        }
        catch (Exception e) when (_waiter is IInterruptedWaiter && Interruption.Note(e, out interruption))
        {
            throw;
        }
        finally
        {
            if (interruption is not null)
            {
                ((IInterruptedWaiter) _waiter!).EndInterrupted(interruption);
            }
        }
    }

    protected abstract void Run(Engine engine, JsValue value, ReactionType type);

    public void AddWaiting(List<JsPromise> waiting) => _waiter?.AddWaiting(waiting);
}

/// <summary>Two functions of the engine as the handlers of a promise.</summary>
internal sealed class StepFunctionsContinuation(
    ClrFunction onFulfilled,
    ClrFunction onRejected,
    IPromiseWaiter? waiter) : StepsContinuation(waiter)
{
    private readonly ClrFunction _onFulfilled = onFulfilled;
    private readonly ClrFunction _onRejected = onRejected;

    protected override void Run(Engine engine, JsValue value, ReactionType type)
        => PromiseOperations.RunReactionJob(
            engine,
            promiseCapability: null,
            type == ReactionType.Fulfill ? _onFulfilled : _onRejected,
            type,
            value);
}
