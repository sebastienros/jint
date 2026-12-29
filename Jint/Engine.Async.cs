using System.Threading;
using Jint.Native;
using Jint.Native.Promise;
using Jint.Runtime;

namespace Jint;

#pragma warning disable MA0042 // The async methods intentionally call sync variants then wrap the result

public partial class Engine
{
    /// <summary>
    /// Evaluates JavaScript code asynchronously, properly awaiting any promises.
    /// This is the non-blocking alternative to Evaluate() + UnwrapIfPromise().
    /// During IO-bound operations (e.g., .NET Tasks awaited from JS), the calling
    /// thread is released and zero threads are consumed until work is available.
    /// </summary>
    /// <remarks>
    /// <para>
    /// While the returned task is pending, a thread of the thread pool runs the rest of the script as soon as what
    /// the script awaits is there. Until the task has completed, do not call into the engine and do not read or
    /// change its values: the two would use the engine at the same time, and the task may not notice a promise that
    /// such a call settles before <see cref="Options.ConstraintOptions.PromiseTimeout"/> ends it. The functions of
    /// <see cref="AdvancedOperations.RegisterPromise"/> may be called.
    /// </para>
    /// <para>
    /// <paramref name="cancellationToken"/> does <b>not</b> preempt the synchronous evaluation loop. The
    /// script is evaluated to completion first and the token is only observed afterwards, while awaiting
    /// promise settlement — that is, at event-loop continuation boundaries. A script that never yields
    /// (<c>while (true) { }</c>) is therefore not cancellable through this parameter. To bound the
    /// interpreter itself, register an execution constraint on the engine's <see cref="Options"/>:
    /// <see cref="ConstraintsOptionsExtensions.CancellationToken"/> for token-driven cancellation or
    /// <see cref="ConstraintsOptionsExtensions.TimeoutInterval"/> for a wall-clock bound. Both are
    /// amortizable, so neither disarms the interpreter's tight-loop lane.
    /// </para>
    /// </remarks>
    /// <param name="code">The JavaScript code to evaluate.</param>
    /// <param name="source">Optional source identifier for debugging.</param>
    /// <param name="cancellationToken">Cancellation token to observe while awaiting promise settlement; see the remarks.</param>
    /// <returns>The resolved value if the result is a promise, otherwise the direct result.</returns>
    public Task<JsValue> EvaluateAsync(string code, string? source = null, CancellationToken cancellationToken = default)
    {
        var result = Evaluate(code, source);
        return UnwrapResultAsync(result, cancellationToken);
    }

    /// <summary>
    /// Evaluates a prepared script asynchronously, properly awaiting any promises.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Do not use the engine until the returned task has completed; see
    /// <see cref="EvaluateAsync(string, string?, CancellationToken)"/>.
    /// </para>
    /// <para>
    /// <paramref name="cancellationToken"/> does <b>not</b> preempt the synchronous evaluation loop. The
    /// script is evaluated to completion first and the token is only observed afterwards, while awaiting
    /// promise settlement — that is, at event-loop continuation boundaries. A script that never yields
    /// (<c>while (true) { }</c>) is therefore not cancellable through this parameter. To bound the
    /// interpreter itself, register an execution constraint on the engine's <see cref="Options"/>:
    /// <see cref="ConstraintsOptionsExtensions.CancellationToken"/> for token-driven cancellation or
    /// <see cref="ConstraintsOptionsExtensions.TimeoutInterval"/> for a wall-clock bound. Both are
    /// amortizable, so neither disarms the interpreter's tight-loop lane.
    /// </para>
    /// </remarks>
    /// <param name="preparedScript">The pre-parsed script to evaluate.</param>
    /// <param name="cancellationToken">Cancellation token to observe while awaiting promise settlement; see the remarks.</param>
    /// <returns>The resolved value if the result is a promise, otherwise the direct result.</returns>
    public Task<JsValue> EvaluateAsync(in Prepared<Script> preparedScript, CancellationToken cancellationToken = default)
    {
        var result = Evaluate(in preparedScript);
        return UnwrapResultAsync(result, cancellationToken);
    }

    /// <summary>
    /// Executes JavaScript code asynchronously, properly awaiting completion of any promises.
    /// This is the non-blocking alternative to Execute() when the code may contain async operations.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Do not use the engine until the returned task has completed; see
    /// <see cref="EvaluateAsync(string, string?, CancellationToken)"/>.
    /// </para>
    /// <para>
    /// <paramref name="cancellationToken"/> does <b>not</b> preempt the synchronous evaluation loop. The
    /// code runs to completion first and the token is only observed afterwards, while awaiting promise
    /// settlement — that is, at event-loop continuation boundaries. To bound the interpreter itself,
    /// register an execution constraint on the engine's <see cref="Options"/>:
    /// <see cref="ConstraintsOptionsExtensions.CancellationToken"/> or
    /// <see cref="ConstraintsOptionsExtensions.TimeoutInterval"/>.
    /// </para>
    /// </remarks>
    /// <param name="code">The JavaScript code to execute.</param>
    /// <param name="source">Optional source identifier for debugging.</param>
    /// <param name="cancellationToken">Cancellation token to observe while awaiting promise settlement; see the remarks.</param>
    /// <returns>The engine instance for chaining, after all async work completes.</returns>
    public async Task<Engine> ExecuteAsync(string code, string? source = null, CancellationToken cancellationToken = default)
    {
        var result = Evaluate(code, source);
        if (result is JsPromise)
        {
            await UnwrapResultAsync(result, cancellationToken).ConfigureAwait(false);
        }

        return this;
    }

    /// <summary>
    /// Invokes a JavaScript function asynchronously, properly awaiting any returned promise.
    /// </summary>
    /// <remarks>
    /// Do not use the engine until the returned task has completed; see
    /// <see cref="EvaluateAsync(string, string?, CancellationToken)"/>.
    /// </remarks>
    /// <param name="propertyName">The name of the function to invoke.</param>
    /// <param name="arguments">Arguments to pass to the function.</param>
    /// <returns>The resolved value if the function returns a promise, otherwise the direct result.</returns>
    public Task<JsValue> InvokeAsync(string propertyName, params object?[] arguments)
    {
        return InvokeAsync(propertyName, CancellationToken.None, arguments);
    }

    /// <summary>
    /// Invokes a JavaScript function asynchronously, properly awaiting any returned promise.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Do not use the engine until the returned task has completed; see
    /// <see cref="EvaluateAsync(string, string?, CancellationToken)"/>.
    /// </para>
    /// <para>
    /// <paramref name="cancellationToken"/> does <b>not</b> preempt the synchronous call. The function runs
    /// to completion first and the token is only observed afterwards, while awaiting promise settlement —
    /// that is, at event-loop continuation boundaries. To bound the interpreter itself, register an
    /// execution constraint on the engine's <see cref="Options"/>:
    /// <see cref="ConstraintsOptionsExtensions.CancellationToken"/> or
    /// <see cref="ConstraintsOptionsExtensions.TimeoutInterval"/>.
    /// </para>
    /// </remarks>
    /// <param name="propertyName">The name of the function to invoke.</param>
    /// <param name="cancellationToken">Cancellation token to observe while awaiting promise settlement; see the remarks.</param>
    /// <param name="arguments">Arguments to pass to the function.</param>
    /// <returns>The resolved value if the function returns a promise, otherwise the direct result.</returns>
    public Task<JsValue> InvokeAsync(string propertyName, CancellationToken cancellationToken, params object?[] arguments)
    {
        var result = Invoke(propertyName, arguments);
        return UnwrapResultAsync(result, cancellationToken);
    }

    /// <summary>
    /// Core async unwrap: if the result is a JsPromise, awaits its settlement
    /// without blocking any thread. For non-promise values, returns synchronously.
    /// </summary>
    internal Task<JsValue> UnwrapResultAsync(JsValue result, CancellationToken cancellationToken)
    {
        if (result is not JsPromise promise)
        {
            return Task.FromResult(result);
        }

        // Fast path: process any queued microtasks and check if already settled. The call itself has returned, and an async
        // entry is always the outermost one, so no exception is on its way any more.
        RunAvailableContinuationsSince(interruptions: 0);

        if (promise.State == PromiseState.Fulfilled)
        {
            return Task.FromResult(promise.Value);
        }

        if (promise.State == PromiseState.Rejected)
        {
            return Task.FromException<JsValue>(new PromiseRejectedException(promise.Value));
        }

        // Slow path: promise is pending, use truly async waiting.
        // No thread is consumed during the wait — the event loop wake signal
        // will resume execution when new work arrives (e.g., from Task.ContinueWith).
        return AwaitPromiseSettlementAsync(promise, cancellationToken);
    }

    /// <summary>
    /// Truly async promise settlement loop. Releases the thread between event loop
    /// processing cycles. When a .NET Task completes (e.g., gRPC IO), its ContinueWith
    /// callback enqueues work on the event loop and signals the wake, causing this method
    /// to resume on a thread pool thread, process the JS continuation, and either complete
    /// or go back to sleep if another await is hit.
    /// </summary>
    private async Task<JsValue> AwaitPromiseSettlementAsync(JsPromise promise, CancellationToken cancellationToken)
    {
        var eventLoop = _eventLoop;
        var timeout = Options.Constraints.PromiseTimeout;
        var hasTimeout = timeout > TimeSpan.Zero;

        // Build an effective CancellationToken that respects both user cancellation
        // and the PromiseTimeout constraint. This ensures WaitForEventAsync wakes up
        // when the timeout expires, even if no events have been enqueued.
        CancellationTokenSource? ownedCts = null;
        CancellationToken effectiveCt;

        if (hasTimeout && cancellationToken.CanBeCanceled)
        {
            ownedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            ownedCts.CancelAfter(timeout);
            effectiveCt = ownedCts.Token;
        }
        else if (hasTimeout)
        {
            ownedCts = new CancellationTokenSource(timeout);
            effectiveCt = ownedCts.Token;
        }
        else
        {
            effectiveCt = cancellationToken;
        }

        // Taken here rather than at the top of the method so that a throw while building the token source
        // cannot leak the count. Everything from this point on is inside the try whose finally releases it,
        // and all of it runs synchronously up to the first await, so the count is already raised by the time
        // the caller holds the Task.
        Interlocked.Increment(ref _pendingAsyncOperations);
        try
        {
            while (promise.State == PromiseState.Pending)
            {
                effectiveCt.ThrowIfCancellationRequested();

                // Truly async wait — releases the thread back to the pool.
                // Zero threads consumed while waiting for IO to complete.
                // A pending Atomics.waitAsync timeout is the one thing that can make this loop's condition
                // advance without anything being enqueued, so the wait has to be bounded by its due time.
                // One Task.Delay per idle wait, and only while such work pends; an engine with none takes
                // the first branch and is byte-for-byte what it was.
                var untilNextWork = TimeUntilNextPumpScheduledWork();
                var wake = Task.CompletedTask;
                if (untilNextWork is not { } untilDue)
                {
                    wake = eventLoop.WaitForEventAsync(effectiveCt);
                }
                else if (untilDue > TimeSpan.Zero)
                {
                    wake = eventLoop.WaitForEventAsync(untilDue, effectiveCt);
                }
                else if (eventLoop.IsRunningJob)
                {
                    // Due now, but nested inside a job this thread cannot run the queue at all, so waiting is
                    // what keeps the loop from spinning hot on work nobody present can promote.
                    wake = eventLoop.WaitForEventAsync(effectiveCt);
                }

                // Otherwise something is due and can be promoted: fall straight through to the pump.

                // Read again now that the wait is registered. A promise can be settled by a drain on another
                // thread, and the wake at the end of that drain reaches only the waits registered before it.
                if (promise.State == PromiseState.Pending)
                {
                    await wake.ConfigureAwait(false);
                }

                // Not between BeginWait and EndWait: the loop lets only one thread run jobs as it is, and a job
                // another thread queues as this ends would be refused in between and then left.
                RunAvailableContinuations();
            }
        }
        catch (OperationCanceledException) when (hasTimeout && ownedCts!.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            // The timeout CTS fired, not the user's cancellation token.
            // Translate to PromiseRejectedException to match sync API behavior.
            throw new PromiseRejectedException($"Timeout of {timeout} reached");
        }
        finally
        {
            Interlocked.Decrement(ref _pendingAsyncOperations);
            ownedCts?.Dispose();
        }

        return promise.State switch
        {
            PromiseState.Fulfilled => promise.Value,
            PromiseState.Rejected => throw new PromiseRejectedException(promise.Value),
            _ => throw new InvalidOperationException("Promise is still pending after async loop completed")
        };
    }
}
