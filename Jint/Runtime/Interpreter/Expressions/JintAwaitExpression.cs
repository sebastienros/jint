using Jint.Native;
using Jint.Native.AsyncFunction;
using Jint.Native.AsyncGenerator;
using Jint.Native.Disposable;
using Jint.Native.Promise;
using Environment = Jint.Runtime.Environments.Environment;

namespace Jint.Runtime.Interpreter.Expressions;

internal sealed class JintAwaitExpression : JintExpression
{
    private readonly JintExpression _awaitExpression;

    public JintAwaitExpression(AwaitExpression expression) : base(expression)
    {
        _awaitExpression = Build(expression.Argument);
    }

    protected override object EvaluateInternal(EvaluationContext context)
    {
        var engine = context.Engine;
        var asyncInstance = engine.ExecutionContext.AsyncFunction;
        var asyncGenerator = engine.ExecutionContext.AsyncGenerator;

        // === Async generator: return cached completed await value ===
        if (asyncGenerator?._completedAwaits?.TryGetValue(_expression, out var agCached) == true)
        {
            return agCached;
        }

        // === Async generator: check if resuming from THIS await point ===
        if (asyncGenerator is not null && asyncGenerator._isResuming
            && asyncGenerator._lastYieldNode is JintAwaitExpression lastAg
            && lastAg._expression == _expression)
        {
            var returnValue = asyncGenerator._nextValue ?? JsValue.Undefined;
            asyncGenerator._isResuming = false;
            asyncGenerator._lastYieldNode = null;

            if (asyncGenerator._resumeWithThrow)
            {
                asyncGenerator._resumeWithThrow = false;
                Throw.JavaScriptException(engine, returnValue, _expression.Location);
            }

            asyncGenerator._completedAwaits ??= new Dictionary<object, JsValue>();
            asyncGenerator._completedAwaits[_expression] = returnValue;
            return returnValue;
        }

        // === Async function: return cached completed await value ===
        if (asyncInstance?._completedAwaits?.TryGetValue(_expression, out var completedValue) == true)
        {
            return completedValue;
        }

        // === Async function: check if resuming from THIS await point ===
        if (asyncInstance is not null && asyncInstance._isResuming
            && asyncInstance._lastAwaitNode is JintExpression lastAwait
            && lastAwait._expression == _expression)
        {
            var returnValue = asyncInstance._resumeValue ?? JsValue.Undefined;

            asyncInstance._isResuming = false;
            asyncInstance._lastAwaitNode = null;

            if (asyncInstance._resumeWithThrow)
            {
                asyncInstance._resumeWithThrow = false;
                Throw.JavaScriptException(engine, returnValue, _expression.Location);
            }

            asyncInstance._completedAwaits ??= new Dictionary<object, JsValue>();
            asyncInstance._completedAwaits[_expression] = returnValue;

            return returnValue;
        }

        // === Evaluate the awaited expression ===
        var value = _awaitExpression.GetValue(context);

        // If the argument evaluation itself caused suspension (e.g., yield inside await argument)
        if (context.IsSuspended())
        {
            return value;
        }

        // Await, step 2: ? PromiseResolve(%Promise%, value). It reads a promise's constructor, which may throw: that is
        // this expression's throw, before anything suspends. Primitives can never be thenables, so their wrapper,
        // which would fulfill immediately and only ever feed the single reaction job, is skipped entirely;
        // Suspend* enqueues that job directly (promise stays null). The spec's microtask count is preserved:
        // exactly one tick either way.
        var promise = PromiseConstructor.ResolveForAwait(engine, value);

        // === Async generator: suspend for await ===
        if (asyncGenerator is not null)
        {
            // The suspension point is this handler, the same convention as AsyncFunctionInstance._lastAwaitNode;
            // a yield stores its AST YieldExpression node in _lastYieldNode, so the two never collide.
            return SuspendAsyncGenerator(engine, asyncGenerator, this, promise, value);
        }

        // === Async function: suspend for await ===
        if (asyncInstance is not null)
        {
            return SuspendForAwait(context, asyncInstance, promise, value);
        }

        // Fallback for non-async contexts - use blocking behavior, on the promise PromiseResolve answered: the value
        // itself, or the %Promise% that wraps a thenable or a promise whose constructor is not %Promise%.
        try
        {
            return (promise ?? value).UnwrapIfPromise(engine.Options.Constraints.PromiseTimeout);
        }
        catch (PromiseRejectedException e)
        {
            Throw.JavaScriptException(engine, e.RejectedValue, _expression.Location);
            return null;
        }
    }

    /// <summary>
    /// Suspends the async generator at an await, wiring an engine-internal continuation that resumes execution when
    /// the awaited promise settles. Follows the same pattern as SuspendForAsyncIteration in JintForInForOfStatement.
    /// <para>
    /// The suspension point is the handler that awaits: an await expression, the <c>return expr;</c> of an async
    /// generator (<see cref="Statements.JintAsyncGeneratorReturnStatement"/>), or a block, a <c>for</c> loop or a
    /// <c>for</c>-<c>of</c> iteration awaiting the disposal of its <c>await using</c> resources
    /// (<see cref="Statements.StatementDisposal"/>). It is what the replayed body finds in
    /// <c>_lastYieldNode</c>, and what the statements around it read through
    /// <see cref="Statements.JintStatement.GetSuspensionNode"/>. The promise is <see langword="null"/> for a
    /// primitive value, which can never be a thenable.
    /// </para>
    /// </summary>
    internal static JsValue SuspendAsyncGenerator(
        Engine engine,
        AsyncGeneratorInstance asyncGenerator,
        object suspensionPoint,
        JsPromise? promise,
        JsValue value)
    {
        asyncGenerator._lastYieldNode = suspensionPoint;
        asyncGenerator._awaitSuspended = true;

        if (HostContractVerification.Enabled)
        {
            SuspensionPoints.Verify(engine, (suspensionPoint as JintExpression)?._expression as Node ?? ((Statements.JintStatement) suspensionPoint)._statement);
        }

        // Capture the current promise capability. The request was already dequeued by
        // AsyncGeneratorResumeNext(), so we must continue THIS request's execution on resume.
        // Resume directly in the reaction job (like async functions), not via an extra
        // AddToEventLoop hop, so await consumes exactly 1 microtask tick for correct interleaving.
        var continuation = new AsyncGeneratorAwaitContinuation(asyncGenerator, asyncGenerator._currentPromiseCapability!);

        if (promise is null)
        {
            // Awaited a non-thenable primitive: the wrapper promise would fulfill immediately
            // and PerformPromiseThen would enqueue exactly this one reaction job — including its
            // HostMakeJobCallback, which skipping PerformPromiseThen must not skip.
            engine.AddToEventLoop(
                new ContinuationReaction(PromiseOperations.MakeJobCallback(engine, continuation), engine.CaptureEventLoopRegistration()),
                ReactionType.Fulfill,
                value);
        }
        else
        {
            PromiseOperations.PerformPromiseThen(engine, promise, continuation);
        }

        // Return undefined - the body will unwind because IsSuspended is now true
        return JsValue.Undefined;
    }

    private sealed class AsyncGeneratorAwaitContinuation : IPromiseContinuation
    {
        private readonly AsyncGeneratorInstance _asyncGenerator;
        private readonly PromiseCapability _capability;

        public AsyncGeneratorAwaitContinuation(AsyncGeneratorInstance asyncGenerator, PromiseCapability capability)
        {
            _asyncGenerator = asyncGenerator;
            _capability = capability;
        }

        public void Invoke(Engine engine, JsValue value, ReactionType type)
        {
            _asyncGenerator._nextValue = value;
            _asyncGenerator._resumeWithThrow = type == ReactionType.Reject;
            _asyncGenerator._awaitSuspended = false;
            _asyncGenerator.AsyncGeneratorContinueForAwait(_capability);
        }

        public void AddWaiting(List<JsPromise> waiting) => _capability.AddWaiting(waiting);
    }

    private JsValue SuspendForAwait(EvaluationContext context, AsyncFunctionInstance asyncInstance, JsPromise? promise, JsValue value)
    {
        var engine = context.Engine;

        asyncInstance._lastAwaitNode = this;
        asyncInstance._state = AsyncFunctionState.SuspendedAwait;
        asyncInstance._savedContext = engine.ExecutionContext;

        if (HostContractVerification.Enabled)
        {
            SuspensionPoints.Verify(engine, _expression);
        }

        // The async instance itself is the reaction's continuation — no JS-callable handler
        // pair, no closure, no per-await function objects.
        if (promise is null)
        {
            // Awaited a non-thenable primitive: the wrapper promise would fulfill immediately
            // and PerformPromiseThen would enqueue exactly this one reaction job — including its
            // HostMakeJobCallback, which skipping PerformPromiseThen must not skip.
            engine.AddToEventLoop(
                new ContinuationReaction(PromiseOperations.MakeJobCallback(engine, asyncInstance), engine.CaptureEventLoopRegistration()),
                ReactionType.Fulfill,
                value);
        }
        else
        {
            PromiseOperations.PerformPromiseThen(engine, promise, asyncInstance);
        }

        return JsValue.Undefined;
    }

    /// <summary>
    /// Resumes execution of a suspended async function.
    /// Called from promise reaction jobs when the awaited promise settles.
    /// </summary>
    internal static void AsyncFunctionResume(Engine engine, AsyncFunctionInstance asyncInstance)
    {
        if (asyncInstance._state == AsyncFunctionState.Completed)
        {
            return;
        }

        asyncInstance._state = AsyncFunctionState.Executing;
        asyncInstance._isResuming = true;

        engine.EnterExecutionContext(in asyncInstance._savedContext);

        var context = engine._evaluationContext;

        // Same boundary as AsyncBlockStart: a throw in the resumed body becomes a rejection, so whatever try
        // blocks the drain happens to be running under do not catch it. See Engine._tryCatchDepth.
        var previousTryCatchDepth = engine._tryCatchDepth;
        engine._tryCatchDepth = 0;

        Completion result;
        Exception? interruption = null;
        Exception? thrown = null;
        try
        {
            if (asyncInstance._body is not null)
            {
                result = asyncInstance._body.Execute(context);
            }
            else if (asyncInstance._bodyFunction is not null)
            {
                result = asyncInstance._bodyFunction(context);
            }
            else
            {
                result = new Completion(CompletionType.Normal, JsValue.Undefined, null!);
            }

            interruption = null;
        }
        catch (Exception e) when (ThrowCompletion.Is(e, out interruption, ref thrown))
        {
            interruption = null;
            var error = ThrowCompletion.ValueOf(thrown, engine.Realm);
            var env = engine.ExecutionContext.LexicalEnvironment;
            if (!env.HasDisposeResources)
            {
                engine.LeaveExecutionContext();
                asyncInstance._state = AsyncFunctionState.Completed;
                asyncInstance._capability.Reject(error);
                return;
            }
            DisposeAndSettle(engine, asyncInstance, env, new Completion(CompletionType.Throw, error, null!));
            return;
        }
        finally
        {
            engine._tryCatchDepth = previousTryCatchDepth;
            if (interruption is not null)
            {
                // a raw constraint exception (TimeoutException, ExecutionCanceledException) must not leak
                // the entered frame: the execution-context depth gates the host-boundary constraint
                // checks, and a leaked frame would satisfy the gate forever
                engine.LeaveExecutionContext();
                asyncInstance.EndInterrupted(interruption);
            }
        }

        if (asyncInstance._state == AsyncFunctionState.SuspendedAwait)
        {
            engine.LeaveExecutionContext();
            return;
        }

        var lexEnv = engine.ExecutionContext.LexicalEnvironment;
        if (!lexEnv.HasDisposeResources)
        {
            engine.LeaveExecutionContext();
            SettleAsyncResumeCompletion(asyncInstance, result);
            return;
        }
        DisposeAndSettle(engine, asyncInstance, lexEnv, result);
    }

    /// <summary>
    /// The end of a resumed body that has resources: https://tc39.es/ecma262/#sec-asyncblockstart disposes them in the
    /// context of the body, and leaves it before the promise is settled. The disposal can await or end with an exception.
    /// The context is then left with this job, or the engine would count as busy from here on.
    /// </summary>
    private static void DisposeAndSettle(Engine engine, AsyncFunctionInstance asyncInstance, Environment env, Completion completion)
    {
        var entered = true;
        try
        {
            DisposeResourcesHelper.DisposeAndThen(
                engine,
                asyncInstance._savedContext.Realm,
                env,
                completion,
                final =>
                {
                    Leave();
                    SettleAsyncResumeCompletion(asyncInstance, final);
                },
                asyncInstance.EndInterrupted,
                asyncInstance);
        }
        finally
        {
            Leave();
        }

        void Leave()
        {
            if (entered)
            {
                entered = false;
                engine.LeaveExecutionContext();
            }
        }
    }

    private static void SettleAsyncResumeCompletion(AsyncFunctionInstance asyncInstance, Completion final)
    {
        asyncInstance._state = AsyncFunctionState.Completed;

        if (final.Type == CompletionType.Throw)
        {
            asyncInstance._capability.Reject(final.Value);
        }
        else if (final.Type == CompletionType.Return)
        {
            asyncInstance._capability.Resolve(final.Value);
        }
        else
        {
            asyncInstance._capability.Resolve(JsValue.Undefined);
        }
    }
}
