using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Jint.Constraints;
using Jint.Native;
using Jint.Runtime;

namespace Jint;

// How a wait of the host's and a host callback meet when neither has the engine yet.
//
// An ordinary public entry refuses every other thread while it runs, and is refused by whatever has the engine.
// A drain - JsValue.UnwrapIfPromise, Tasks.WaitForScheduledWork and their asynchronous twins - exists to let
// outside work in, so the work it waits for must not be what refuses it. Two moments need that said, because no
// admission window is open in either (see OpenHostCallbackAdmissionWindow):
//
// - A callback turn holds the engine when the drain arrives. The drain waits for it, within its own bound.
// - The drain has the engine, or is waiting for it, and its window is not open yet or closing already. A
//   callback arriving then waits for the window, or for the drain to end.
//
// Tasks.ProcessTasks has only the first half: it waits for the turn it finds, but it opens no window and runs
// jobs that may block on anything, so a callback arriving meanwhile is refused as by an ordinary entry.
//
// Nobody ever waits for an ordinary entry, which has undertaken nothing and may never let go.
public partial class Engine
{
    /// <summary>
    /// Turns a host thread took on an engine nobody had claimed or reserved, because the engine had invited it:
    /// an authorized callback, or the inline drain of a promise settled from another thread. Nothing else tells
    /// such an owner from an ordinary entry.
    /// </summary>
    private PhaseCounter _callbackTurns;

    /// <summary>
    /// Top-level drains, from before they claim the engine until they have let go of it. A nested one is part
    /// of the entry around it, which refuses callbacks on its own terms, and is not counted.
    /// </summary>
    private PhaseCounter _drains;

    /// <summary>
    /// Completed when a callback turn ends, and when a drain opens its window or ends. Created by whoever has
    /// to wait, so an engine where nobody does never allocates it.
    /// </summary>
    private TaskCompletionSource<bool>? _turnSignal;

    /// <summary>
    /// The signal to wait on after one more failed attempt. Taking it before that attempt is what makes the wait
    /// safe: a change the attempt did not see happens after it, and completes this very signal.
    /// </summary>
    private Task TurnSignal
    {
        get
        {
            var signal = Volatile.Read(ref _turnSignal);
            if (signal is null)
            {
                var created = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                signal = Interlocked.CompareExchange(ref _turnSignal, created, null) ?? created;
            }

            return signal.Task;
        }
    }

    /// <summary>
    /// Wakes everyone waiting on <see cref="TurnSignal"/>. The caller has just published its change with an
    /// interlocked operation, so either this read finds the signal or the waiter's attempt finds the change.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void SignalTurnWaiters()
    {
        if (Volatile.Read(ref _turnSignal) is not null)
        {
            Interlocked.Exchange(ref _turnSignal, null)?.TrySetResult(true);
        }
    }

    /// <summary>
    /// The turn of an authorized callback no open admission window let in: on an idle engine, or once the drain
    /// it arrived beside has opened its window or ended.
    /// </summary>
    /// <exception cref="InvalidOperationException">Something other than a drain has the engine.</exception>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private HostCallScope EnterUnadmittedCallback(HostCallbackAuthorization authorization)
    {
        // Most of what is waited for here is over in microseconds, so spin before blocking, as AcquireHostCall does.
        var spinWait = new SpinWait();
        Task? signal = null;
        while (true)
        {
            if (IsInsideEngine())
            {
                return EnterHostCall();
            }

            var drainsEnded = _drains.Ended;
            var owner = Volatile.Read(ref _asyncOwner);
            if (TryEnterCallbackTurn(out var turn) || TryEnterAdmittedCallback(authorization, owner, out turn))
            {
                return turn;
            }

            if (_drains.InProgressSince(drainsEnded))
            {
                if (!spinWait.NextSpinWillYield)
                {
                    spinWait.SpinOnce();
                }
                else if (signal is null)
                {
                    signal = TurnSignal;
                }
                else
                {
                    signal.Wait();
                    signal = null;
                }
            }
            else if (ReferenceEquals(Volatile.Read(ref _asyncOwner), owner))
            {
                Throw.InvalidOperationException(ConcurrentUseMessage);
            }
        }
    }

    /// <summary>
    /// Claims an idle engine for a callback turn. On the thread that has the engine already it nests instead,
    /// and is part of whatever that thread is running.
    /// </summary>
    private bool TryEnterCallbackTurn(out HostCallScope scope)
    {
        var ownerThreadId = Volatile.Read(ref _ownerThreadId);
        if (ownerThreadId == System.Environment.CurrentManagedThreadId)
        {
            return TryEnterHostCall(out scope);
        }

        // Looked at before the turn is counted, so that a callback which is only going to be refused does not
        // pass for a turn in progress.
        if (ownerThreadId != 0 || Volatile.Read(ref _asyncOwner) is not null)
        {
            scope = default;
            return false;
        }

        _callbackTurns.Begin();
        if (TryEnterHostCall(out _))
        {
            scope = new HostCallScope(this, callbackOwner: null, isEntryRoot: true, isCallbackTurn: true);
            return true;
        }

        EndCallbackTurn();
        scope = default;
        return false;
    }

    private void EndCallbackTurn()
    {
        _callbackTurns.End();
        SignalTurnWaiters();
    }

    private void EndDrain()
    {
        _drains.End();
        SignalTurnWaiters();
    }

    /// <summary>
    /// Whether this thread is inside the engine: it has it, or it is the thread of a host call that yielded it.
    /// </summary>
    private bool IsInsideEngine()
    {
        var threadId = System.Environment.CurrentManagedThreadId;
        return Volatile.Read(ref _ownerThreadId) == threadId
               || (Volatile.Read(ref _hostReentryThreadId) == threadId && Volatile.Read(ref _asyncOwner) is not null);
    }

    /// <summary>
    /// Claims the engine for a blocking drain and opens its callback-admission window, unless what the drain is
    /// for has settled already and nothing will be waited for.
    /// </summary>
    /// <param name="isSettled">The drain's condition.</param>
    /// <param name="state">Passed to <paramref name="isSettled"/>.</param>
    /// <param name="deadline">When the drain gives up, on <see cref="GetWaitTimestamp"/>'s clock, or <see langword="null"/>.</param>
    /// <param name="cancellationToken">The caller's token, which ends the wait for a callback turn too.</param>
    /// <param name="scope">The claim, released when disposed.</param>
    /// <returns><see langword="false"/> when the deadline passed while a callback had the engine.</returns>
    /// <exception cref="InvalidOperationException">An ordinary entry has the engine.</exception>
    private bool TryEnterDrain(
        Func<object, bool> isSettled,
        object state,
        long? deadline,
        CancellationToken cancellationToken,
        out DrainScope scope)
    {
        if (IsInsideEngine())
        {
            var nested = EnterHostCall();
            scope = new DrainScope(this, nested, isSettled(state) ? default : OpenHostCallbackAdmissionWindow(), isTopLevel: false);
            return true;
        }

        return TryEnterTopLevelDrain(isSettled, state, deadline, cancellationToken, out scope);
    }

    /// <summary>
    /// The part of <see cref="TryEnterDrain"/> for a drain no entry is around, which is also how a park on
    /// <see cref="TaskOperations.WaitForScheduledWork"/> begins.
    /// </summary>
    private bool TryEnterTopLevelDrain(
        Func<object, bool> isSettled,
        object state,
        long? deadline,
        CancellationToken cancellationToken,
        out DrainScope scope)
    {
        _drains.Begin();
        var entered = false;
        try
        {
            var turnsEnded = _callbackTurns.Ended;
            if (TryEnterHostCall(out var ownership)
                || TryEnterAfterCallbackTurn(turnsEnded, deadline, cancellationToken, out ownership))
            {
                scope = new DrainScope(this, ownership, isSettled(state) ? default : OpenHostCallbackAdmissionWindow(), isTopLevel: true);
                entered = true;
                SignalTurnWaiters();
                return true;
            }

            scope = default;
            return false;
        }
        finally
        {
            if (!entered)
            {
                EndDrain();
            }
        }
    }

    /// <summary>
    /// Claims the engine to run what it has queued, letting a callback that has it finish first.
    /// </summary>
    /// <remarks>
    /// The caller named no bound, so this wait has the one every wait for outside work has by default,
    /// <c>Options.Constraints.PromiseTimeout</c>: the callback may be blocked on this very thread.
    /// </remarks>
    /// <exception cref="InvalidOperationException">
    /// An ordinary entry has the engine, or a callback kept it for longer than that.
    /// </exception>
    internal HostCallScope EnterPumpTurn()
    {
        if (IsInsideEngine())
        {
            return EnterHostCall();
        }

        var turnsEnded = _callbackTurns.Ended;
        if (TryEnterHostCall(out var ownership))
        {
            return ownership;
        }

        var timeout = Options.Constraints.PromiseTimeout;
        long? deadline = timeout > TimeSpan.Zero ? GetWaitTimestampAfter(timeout) : null;
        if (!TryEnterAfterCallbackTurn(turnsEnded, deadline, CancellationToken.None, out ownership))
        {
            Throw.InvalidOperationException(ConcurrentUseMessage);
        }

        return ownership;
    }

    /// <summary>
    /// The part of an entry above that waits, once a first attempt has failed.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private bool TryEnterAfterCallbackTurn(
        int turnsEnded,
        long? deadline,
        CancellationToken cancellationToken,
        out HostCallScope ownership)
    {
        var waitToken = LinkTurnWaitToken(cancellationToken, out var cancellation, out var linkedTokenSource);
        try
        {
            // As in EnterUnadmittedCallback.
            var spinWait = new SpinWait();
            Task? signal = null;

            // Whatever lets this wait in completes the signal, so there is nothing to poll for but a deadline on a
            // clock of the host's, which may jump and wakes nobody when it does.
            var longestWait = WaitsOnHostClock ? DrainPollInterval : MaxSingleWaitInterval;
            while (true)
            {
                if (!_callbackTurns.InProgressSince(turnsEnded))
                {
                    Throw.InvalidOperationException(ConcurrentUseMessage);
                }

                // Task.Wait below does not promise to look at the token: it returns once its own spinning has used
                // up the interval, which on a loaded machine can be every time.
                if (waitToken.IsCancellationRequested)
                {
                    ThrowWaitCancellation(cancellationToken, in cancellation);
                }

                if (!TryGetDrainWaitInterval(deadline, longestWait, out var interval))
                {
                    ownership = default;
                    return false;
                }

                if (!spinWait.NextSpinWillYield)
                {
                    spinWait.SpinOnce();
                }
                else if (signal is null)
                {
                    signal = TurnSignal;
                }
                else
                {
                    try
                    {
                        if (signal.Wait((int) Math.Ceiling(interval.TotalMilliseconds), waitToken))
                        {
                            signal = null;
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        ThrowWaitCancellation(cancellationToken, in cancellation);
                    }
                }

                turnsEnded = _callbackTurns.Ended;
                if (TryEnterHostCall(out ownership))
                {
                    return true;
                }
            }
        }
        finally
        {
            linkedTokenSource?.Dispose();
        }
    }

    /// <summary>
    /// What can end a wait for a callback turn early: the caller's token and a registered constraint's.
    /// </summary>
    /// <remarks>
    /// Not <see cref="BuildPumpWaitToken"/>, which claims the engine to look the constraint up. There is no
    /// <c>*Async</c> entry whose token could matter here: one would hold a reservation, and no callback turn
    /// begins under one.
    /// </remarks>
    private CancellationToken LinkTurnWaitToken(
        CancellationToken cancellationToken,
        out EngineCancellation cancellation,
        out CancellationTokenSource? linkedTokenSource)
    {
        cancellation = new EngineCancellation(FindConstraint<CancellationConstraint>()?.Token ?? default, EntryToken: default);
        return cancellation.Link(cancellationToken, out linkedTokenSource);
    }

    /// <summary>
    /// Core async unwrap: if the result is a <see cref="JsPromise"/>, awaits its settlement without blocking any
    /// thread. For non-promise values, returns synchronously.
    /// </summary>
    internal Task<JsValue> UnwrapResultAsync(JsValue result, CancellationToken cancellationToken)
    {
        ThrowIfRetired();
        var timeout = Options.Constraints.PromiseTimeout;
        return StartDrainAsync(
            // The cycle of this call and not of the drain: a callback turn it waits for may be what ends the cycle.
            (result, generation: EventLoopGeneration),
            static (engine, reservation, state, waited, cancellationToken) =>
            {
                engine.InstallAsyncEntryToken(cancellationToken);
                return engine.RunOnReservationAsync(
                    reservation,
                    state.result,
                    static (e, value) =>
                    {
                        // Again, for an engine retired by the time a callback turn was over.
                        e.ThrowIfRetired();
                        return value;
                    },
                    cancellationToken,
                    waited,
                    state.generation);
            },
            timeout > TimeSpan.Zero ? timeout : Timeout.InfiniteTimeSpan,
            static timeout =>
            {
                Throw.PromiseRejectedException($"Timeout of {timeout} reached");
                return JsValue.Undefined;
            },
            cancellationToken);
    }

    /// <summary>
    /// What an asynchronous drain does once the engine is reserved for it. It is started by the thread that has
    /// just claimed the engine, before that claim is let go, and it releases the reservation when it is done.
    /// It is told how much of its timeout a callback turn has used up already.
    /// </summary>
    private delegate Task<TResult> AsyncDrainBody<TState, TResult>(
        Engine engine,
        object reservation,
        TState state,
        TimeSpan waited,
        CancellationToken cancellationToken);

    /// <summary>
    /// The asynchronous drain, entered as <see cref="TryEnterDrain"/> enters the blocking one, except that it
    /// awaits a callback turn.
    /// </summary>
    /// <remarks>
    /// An engine an ordinary entry has is a usage error and thrown out of the call, as every <c>*Async</c> entry
    /// reports it; found only after such an await, it can only go to the task.
    /// </remarks>
    /// <param name="state">Passed to <paramref name="body"/>.</param>
    /// <param name="body">The drain.</param>
    /// <param name="timeout">How long to wait for a callback turn; <see cref="Timeout.InfiniteTimeSpan"/> for ever.</param>
    /// <param name="timedOut">The outcome when a callback had the engine for all of <paramref name="timeout"/>.</param>
    /// <param name="cancellationToken">The caller's token, which ends the wait for a callback turn too.</param>
    private Task<TResult> StartDrainAsync<TState, TResult>(
        TState state,
        AsyncDrainBody<TState, TResult> body,
        TimeSpan timeout,
        Func<TimeSpan, TResult> timedOut,
        CancellationToken cancellationToken)
    {
        if (IsInsideEngine())
        {
            Throw.InvalidOperationException(ConcurrentUseMessage);
        }

        _drains.Begin();
        try
        {
            var turnsEnded = _callbackTurns.Ended;
            if (TryEnterHostCall(out var ownership))
            {
                return StartOnOwnReservation(ownership, state, body, waited: TimeSpan.Zero, cancellationToken);
            }

            if (!_callbackTurns.InProgressSince(turnsEnded))
            {
                Throw.InvalidOperationException(ConcurrentUseMessage);
            }

            return StartAfterCallbackTurnAsync(state, body, timeout, timedOut, cancellationToken);
        }
        finally
        {
            EndDrain();
        }
    }

    private async Task<TResult> StartAfterCallbackTurnAsync<TState, TResult>(
        TState state,
        AsyncDrainBody<TState, TResult> body,
        TimeSpan timeout,
        Func<TimeSpan, TResult> timedOut,
        CancellationToken cancellationToken)
    {
        var start = System.Diagnostics.Stopwatch.GetTimestamp();
        CancellationTokenSource? linkedTokenSource = null;
        Task<TResult> drain;

        _drains.Begin();
        try
        {
            var waitToken = LinkTurnWaitToken(cancellationToken, out var cancellation, out linkedTokenSource);
            Task? signal = null;
            while (true)
            {
                if (waitToken.IsCancellationRequested)
                {
                    ThrowWaitCancellation(cancellationToken, in cancellation);
                }

                var turnsEnded = _callbackTurns.Ended;
                if (TryEnterHostCall(out var ownership))
                {
                    drain = StartOnOwnReservation(ownership, state, body, ElapsedSince(start), cancellationToken);
                    break;
                }

                if (!_callbackTurns.InProgressSince(turnsEnded))
                {
                    Throw.InvalidOperationException(ConcurrentUseMessage);
                }

                var remaining = timeout == Timeout.InfiniteTimeSpan ? (TimeSpan?) null : timeout - ElapsedSince(start);
                if (NextPumpWaitInterval(remaining, untilDue: null) is not { } interval)
                {
                    return timedOut(timeout);
                }

                if (signal is null)
                {
                    signal = TurnSignal;
                    continue;
                }

                using var delay = CancellationTokenSource.CreateLinkedTokenSource(waitToken);
                await Task.WhenAny(signal, Task.Delay(interval, delay.Token)).ConfigureAwait(false);
#pragma warning disable CA1849, MA0042 // CancelAsync does not exist on every target, and nothing here has a callback to wait for
                delay.Cancel();
#pragma warning restore CA1849, MA0042
                if (signal.IsCompleted)
                {
                    signal = null;
                }
            }
        }
        finally
        {
            linkedTokenSource?.Dispose();
            EndDrain();
        }

        return await drain.ConfigureAwait(false);
    }

    /// <summary>
    /// Turns the claim of an asynchronous drain into the reservation that outlives this thread, and starts the
    /// drain on it.
    /// </summary>
    /// <remarks>
    /// The reservation is the anonymous one a blocking drain opens its window with
    /// (<see cref="OpenHostCallbackAdmissionWindow"/>), not a token of this operation's own as the
    /// <c>*Async</c> entries that start new work have: the callback a drain waits for was handed out by an
    /// operation that has ended, so it can only carry that operation's token.
    /// </remarks>
    private Task<TResult> StartOnOwnReservation<TState, TResult>(
        HostCallScope ownership,
        TState state,
        AsyncDrainBody<TState, TResult> body,
        TimeSpan waited,
        CancellationToken cancellationToken)
    {
        Task<TResult> drain;
        using (ownership)
        {
            object reservation = OwnershipReleasedEvent;
            if (Interlocked.CompareExchange(ref _asyncOwner, reservation, null) is not null)
            {
                Throw.InvalidOperationException(ConcurrentUseMessage);
            }

            drain = body(this, reservation, state, waited, cancellationToken);
        }

        return drain;
    }

    /// <summary>
    /// Counts phases as they begin and end, from any thread. Whoever failed to enter compares the two to learn
    /// whether one was in progress at any moment of the attempt; a single count of the current ones could not
    /// say, because the phase that caused the failure may have ended before the count was read.
    /// </summary>
    [StructLayout(LayoutKind.Auto)]
    private struct PhaseCounter
    {
        private int _begun;
        private int _ended;

        /// <summary>
        /// Read before the attempt, for <see cref="InProgressSince"/> after it.
        /// </summary>
        internal int Ended => Volatile.Read(ref _ended);

        internal void Begin() => Interlocked.Increment(ref _begun);

        internal void End() => Interlocked.Increment(ref _ended);

        internal bool InProgressSince(int ended) => Volatile.Read(ref _begun) != ended;
    }

    /// <summary>
    /// A drain's claim: the engine, and the window it admits callbacks through.
    /// </summary>
    [StructLayout(LayoutKind.Auto)]
    private readonly struct DrainScope : IDisposable
    {
        private readonly Engine _engine;
        private readonly HostCallScope _ownership;
        private readonly HostCallbackAdmissionWindow _admission;
        private readonly bool _isTopLevel;

        internal DrainScope(Engine engine, HostCallScope ownership, HostCallbackAdmissionWindow admission, bool isTopLevel)
        {
            _engine = engine;
            _ownership = ownership;
            _admission = admission;
            _isTopLevel = isTopLevel;
        }

        public void Dispose()
        {
            try
            {
                _admission.Dispose();
            }
            finally
            {
                try
                {
                    _ownership.Dispose();
                }
                finally
                {
                    if (_isTopLevel)
                    {
                        _engine.EndDrain();
                    }
                }
            }
        }
    }
}
