using System.Runtime.CompilerServices;
using System.Threading;
using Jint.Native;
using Jint.Native.Function;
using Jint.Native.AsyncFunction;
using Jint.Native.AsyncGenerator;
using Jint.Native.Disposable;
using Jint.Native.Generator;
using Jint.Native.Promise;
using Jint.Runtime.Environments;
using Jint.Runtime.Interpreter.Expressions;
using Jint.Runtime.Interpreter.Statements;

namespace Jint.Runtime.Interpreter;

/// <summary>
/// Works as memento for function execution. Optimization to cache things that don't change.
/// </summary>
internal sealed class JintFunctionDefinition
{
    // Upper bound on the bindings of a function, or of a module, that are stored in fixed slots. Above it they are
    // in a dictionary. A read site remembers its slot, so the bound is for what has no site or misses, such as an
    // import of the binding in another module: SlotIndexOf is a linear scan.
    internal const int MaxFixedSlots = 64;

    private JintExpression? _bodyExpression;
    private JintStatementList? _bodyStatementList;
    private ParameterListHandler? _parameterList;

    public readonly string? Name;
    public readonly IFunction Function;

    // The function's own name as a JsValue, cached here so that every instantiation of this
    // definition (nested function declarations re-instantiate on every call of their enclosing
    // function) shares one immutable JsString instead of allocating a fresh one per instance.
    public readonly JsString? JsName;

    // True for definitions created by the Function constructor (CreateDynamicFunction). Their
    // definition lives in the per-realm dynamic-function cache and every `new Function(...)`
    // produces a fresh ScriptFunction instance, which changes where call environments can be
    // safely and usefully cached — see State._dynamicCachedEnv.
    public bool IsDynamic;

    // Cleared fixed-slot Binding[] that the last call or construction returned, for the next one of any function instance
    // with this definition: closures that are created again and again pass one array on. It stays here, marked as taken,
    // while an activation has it, so one that starts meanwhile allocates its own, and the last one to return is the one
    // that stays. A definition belongs to one engine and an engine runs on one thread at a time, so taking and returning
    // it needs no synchronization, unlike anything on the State, which every engine that runs a prepared script shares.
    private Binding[]? _parkedSlots;
    private bool _parkedSlotsTaken;

    /// <summary>
    /// The array that the next activation takes, or <see langword="null"/> when that one has to allocate.
    /// </summary>
    internal Binding[]? ParkedSlots => _parkedSlotsTaken ? null : _parkedSlots;

    internal Binding[]? TakeParkedSlots()
    {
        var slots = ParkedSlots;
        _parkedSlotsTaken = true;
        return slots;
    }

    /// <summary>
    /// Keeps the array of an activation that has ended for the next one. The caller has cleared it.
    /// </summary>
    internal void ParkSlots(Binding[] slots)
    {
        ReferenceField.Set(ref _parkedSlots, slots);
        _parkedSlotsTaken = false;
    }

    // The activations of all functions with this definition, for Options.Constraints.MaxRecursionDepth. Only
    // RecursionCounts reads and writes them; like _parkedSlots they rely on a definition belonging to one engine.
    internal int _activationCount;
    internal int _recursionEpoch;

    // Stores the AST node needed for creating the source text.
    // (This might be different from the Function node, e.g., in the case of class methods.)
    public readonly INode SourceTextNode;

    // Source text for a definition whose text does not live on its function node. That is the shape of a
    // class with no explicit constructor: the engine borrows one synthesized constructor AST that every
    // such class shares, and with it one State, so the text has to come from the class node and be
    // memoized here — where the definition is per class — instead of in that shared State.
    private SourceText _ownSourceText;

    public JintFunctionDefinition(IFunction function, INode sourceTextNode)
    {
        Function = function;
        Name = !string.IsNullOrEmpty(function.Id?.Name) ? function.Id!.Name : null;
        JsName = Name is not null ? new JsString(Name) : null;
        SourceTextNode = sourceTextNode;

        if (!ReferenceEquals(sourceTextNode, function))
        {
            // Only a class node ever carries retained input of its own; for a method definition this is null
            // and the function node's own State answers, exactly as it did before.
            _ownSourceText = new SourceText(((Node) sourceTextNode).UserData as string);
        }
    }

    public JintFunctionDefinition(IFunction function)
        : this(function, function) { }

    /// <summary>
    /// Releases the handler trees of the body and the parameters, and with them every inline cache inside, so that the
    /// next call builds them afresh. Only for <see cref="Engine.DiscardInterpreterCaches"/>, which runs with no evaluation in
    /// progress: a generator or a suspended async body keeps the tree it started with, so neither notices.
    /// </summary>
    internal void DiscardBody()
    {
        _bodyExpression = null;
        _bodyStatementList = null;
        _parameterList = null;

        // A Function-constructor definition parks the last call environment on its State; see
        // State._dynamicCachedEnv. Read without Initialize, which would build a State nobody asked for.
        if (IsDynamic && ((Node) Function).UserData is State state)
        {
            Interlocked.Exchange(ref state._dynamicCachedEnv, null);
        }
    }

    /// <summary>
    /// The source text matched by the production this function was defined by, or <see langword="null"/>
    /// when the parse did not retain it. https://tc39.es/ecma262/#sec-function.prototype.tostring
    /// </summary>
    internal string? GetSourceText(Realm realm)
    {
        var sourceTextNode = (Node) SourceTextNode;
        var state = BuiltState ?? InitializeOrThrowRangeError(realm);
        return state.SourceText.GetValue(sourceTextNode) ?? _ownSourceText.GetValue(sourceTextNode);
    }

    public bool Strict => Function.IsStrict();

    public FunctionThisMode ThisMode => Function.IsStrict() ? FunctionThisMode.Strict : FunctionThisMode.Global;

    /// <summary>
    /// https://tc39.es/ecma262/#sec-ordinarycallevaluatebody
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining | (MethodImplOptions) 512)]
    internal Completion EvaluateBody(EvaluationContext context, Function functionObject, JsCallArguments argumentsList, State state)
    {
        Completion result;
        JsArguments? argumentsInstance = null;
        if (Function.Body is not FunctionBody)
        {
            // The async path captures locals into a closure; keeping it in a separate non-inlined
            // method ensures the C# compiler does not allocate that display class on the hot sync
            // call path (every function call goes through EvaluateBody).
            if (Function.Async)
            {
                return EvaluateConciseBodyAsync(context, functionObject, argumentsList);
            }

            // https://tc39.es/ecma262/#sec-runtime-semantics-evaluateconcisebody
            var bodyExpression = _bodyExpression ?? BuildBodyExpression(context);

            argumentsInstance = context.Engine.FunctionDeclarationInstantiation(context, functionObject, argumentsList, state);
            context.RunBeforeExecuteStatementChecks(Function.Body);
            var jsValue = bodyExpression.GetValue(context);
            result = new Completion(CompletionType.Return, jsValue, Function.Body);
        }
        else if (Function.Generator)
        {
            result = Function.Async
                ? EvaluateAsyncGeneratorBody(context, functionObject, argumentsList)
                : EvaluateGeneratorBody(context, functionObject, argumentsList);
        }
        else
        {
            // See note above: extracted so the closure's display class is not allocated per sync call.
            if (Function.Async)
            {
                return EvaluateFunctionBodyAsync(context, functionObject, argumentsList);
            }

            // https://tc39.es/ecma262/#sec-runtime-semantics-evaluatefunctionbody
            argumentsInstance = context.Engine.FunctionDeclarationInstantiation(context, functionObject, argumentsList, state);
            result = (_bodyStatementList ?? BuildBodyStatementList(context)).ExecuteFunctionBody(context);
        }

        // The argument is evaluated only when there is an arguments object to tell.
        argumentsInstance?.FunctionWasCalled(environmentOutlivesCall: !state.EnvironmentIsReusable(context.Engine));
        return result;
    }

    /// <summary>
    /// The value that the body of a synchronous function returns, for <c>ScriptFunction.CallCore</c>, which has bound the
    /// parameters and has the exception handler. A throw leaves as an exception.
    /// </summary>
    /// <param name="context">The context of the engine.</param>
    /// <param name="environment">The environment of the activation, or <see langword="null"/> when it has none of its own.</param>
    /// <param name="position">
    /// Receives the statement or expression that runs, where nothing but the caller can locate a throw in it.
    /// </param>
    [MethodImpl(MethodImplOptions.AggressiveInlining | (MethodImplOptions) 512)]
    internal JsValue EvaluateBodyFast(EvaluationContext context, FunctionEnvironment? environment, ref Node? position)
    {
        System.Diagnostics.Debug.Assert(!Function.Generator && !Function.Async);

        var list = _bodyStatementList;
        if (list is null)
        {
            if (Function.Body is not FunctionBody)
            {
                // https://tc39.es/ecma262/#sec-runtime-semantics-evaluateconcisebody
                position = Function.Body;
                var bodyExpression = _bodyExpression ?? BuildBodyExpression(context);
                // Not the node of the handler: an empty object literal shares one handler, whose node has no location.
                context.RunBeforeExecuteStatementChecks(Function.Body);
                return bodyExpression.GetValue(context);
            }

            list = BuildBodyStatementList(context);
        }

        // https://tc39.es/ecma262/#sec-runtime-semantics-evaluatefunctionbody
        if (list.CanExecuteDirect(context))
        {
            // No statement of such a body declares a resource, so nothing is to be disposed.
            var end = list.ExecuteDirect(context, ref position);
            if (end is ThrownValue thrown)
            {
                // It has its location and is the throw of this body, so the handler of the caller has nothing to add.
                position = null;
                Throw.JavaScriptException(context.Engine, thrown._completion.Value, in thrown._completion);
            }

            return end ?? JsValue.Undefined;
        }

        return ExecuteStatementList(list, context, environment);
    }

    /// <summary>
    /// The body of statements that do not run directly. A method of its own, because its completions would make the frame
    /// of every call larger.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static JsValue ExecuteStatementList(JintStatementList list, EvaluationContext context, FunctionEnvironment? environment)
    {
        var result = list.Execute(context);
        if (environment is not null)
        {
            // Without an environment of its own the function has no resources either, and those of the captured one are not
            // its to dispose.
            result = environment.DisposeResources(result);
        }

        return result.GetReturnValueOrThrow(context.Engine) ?? JsValue.Undefined;
    }

    /// <summary>
    /// Async concise-body (arrow expression body) evaluation. Kept out of <see cref="EvaluateBody"/>
    /// so the captured-locals closure's display class is not allocated on the hot sync call path.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private Completion EvaluateConciseBodyAsync(EvaluationContext context, Function functionObject, JsCallArguments argumentsList)
    {
        // local copies to prevent capturing the method parameters
        var function = functionObject;
        JsCallArguments? jsValues = argumentsList;

        // The resume re-runs the delegate below, so it holds the handler it started on rather than reading the
        // field again: DiscardBody may have released the field in between, and the suspended position is parked
        // on this handler's nodes anyway, the way a generator or an async body holds its statement list. The
        // handler's node is not always Function.Body: an empty object literal shares one handler, whose node has no
        // location. The delegate reaches the body through the function, which it captures anyway.
        var promiseCapability = PromiseConstructor.NewPromiseCapability(context.Engine, context.Engine.Realm.Intrinsics.Promise);
        var bodyExpression = _bodyExpression;
        if (bodyExpression is null)
        {
            bodyExpression = BuildAsyncBody(context, promiseCapability, static function => JintExpression.Build((Expression) function.Body));
            if (bodyExpression is null)
            {
                return new Completion(CompletionType.Return, promiseCapability.PromiseInstance, Function.Body);
            }

            _bodyExpression = bodyExpression;
        }

        // Expression bodies don't have a statement list (used only for resumption)
        AsyncFunctionStart(context, promiseCapability, body: null, context =>
        {
            // Instantiate only on the first, synchronous slice. The body delegate re-runs on every
            // resume after an await, but by then the (possibly pooled) arguments array has been
            // returned to its pool and the saved execution context already carries the environments
            // and parameter bindings from this first run.
            if (jsValues is not null)
            {
                context.Engine.FunctionDeclarationInstantiation(context, function, jsValues);
                jsValues = null;
            }

            return EvaluateAsyncExpressionBody(context, bodyExpression, function._functionDefinition!.Function.Body);
        });
        return new Completion(CompletionType.Return, promiseCapability.PromiseInstance, Function.Body);
    }

    /// <summary>
    /// Evaluates the expression body of an async arrow function, at its start and at each resume. A throw becomes a completion
    /// here, as the catches in <see cref="JintStatementList.Execute"/> make it one for a body in braces: what starts or
    /// resumes the function only rejects the promise, and would tell no debugger.
    /// </summary>
    private static Completion EvaluateAsyncExpressionBody(EvaluationContext context, JintExpression handler, StatementOrExpression body)
    {
        Exception? abrupt = null;
        try
        {
            context.RunBeforeExecuteStatementChecks(body);
            var value = handler.GetValue(context);

            // Check for async suspension - if suspended, return early to allow resumption
            return new Completion(context.IsSuspended() ? CompletionType.Normal : CompletionType.Return, value, body);
        }
        catch (Exception ex) when (JintStatementList.IsAbruptCompletion(ex, ref abrupt))
        {
            return JintStatementList.HandleException(context, abrupt, body);
        }
        catch (Exception ex) when (JintStatementList.LacksLocation(ex))
        {
            JintStatementList.AttachLocation(context.Engine, ex, body);
            throw;
        }
    }

    /// <summary>
    /// Async function-body evaluation. Kept out of <see cref="EvaluateBody"/> so the captured-locals
    /// closure's display class is not allocated on the hot sync call path.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private Completion EvaluateFunctionBodyAsync(EvaluationContext context, Function functionObject, JsCallArguments argumentsList)
    {
        // local copies to prevent capturing the method parameters
        var function = functionObject;
        var arguments = argumentsList;

        var promiseCapability = PromiseConstructor.NewPromiseCapability(context.Engine, context.Engine.Realm.Intrinsics.Promise);
        // The statement list is immutable and shareable across invocations: each invocation's
        // resume position lives on its AsyncFunctionInstance (SuspendDataDictionary).
        var bodyStatementList = _bodyStatementList;
        if (bodyStatementList is null)
        {
            bodyStatementList = BuildAsyncBody(context, promiseCapability, static function => new JintStatementList(function));
            if (bodyStatementList is null)
            {
                return new Completion(CompletionType.Return, promiseCapability.PromiseInstance, Function.Body);
            }

            _bodyStatementList = bodyStatementList;
        }

        // No delegate: the start step (instantiation, then the statement list) reads the function and the
        // arguments off the AsyncFunctionInstance, and a resume replays the statement list without either, so a
        // closure and a delegate per call would only carry what the instance already holds.
        AsyncFunctionStart(context, promiseCapability, bodyStatementList, asyncFunctionBody: null, function, arguments);
        return new Completion(CompletionType.Return, promiseCapability.PromiseInstance, Function.Body);
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-async-functions-abstract-operations-async-function-start
    /// </summary>
    private static void AsyncFunctionStart(
        EvaluationContext context,
        PromiseCapability promiseCapability,
        JintStatementList? body,
        Func<EvaluationContext, Completion>? asyncFunctionBody,
        Function? startFunction = null,
        JsCallArguments? startArguments = null)
    {
        var engine = context.Engine;
        var runningContext = engine.ExecutionContext;

        // Step 1-2: Create async function state tracking instance
        // This is an implementation detail not explicitly in spec, but needed for suspension/resumption
        var asyncInstance = new AsyncFunctionInstance
        {
            _state = AsyncFunctionState.Executing,
            _capability = promiseCapability,
            _body = body,
            _bodyFunction = asyncFunctionBody,
            _startFunction = startFunction,
            _startArguments = startArguments,
        };

        // Step 3: "Let asyncContext be a copy of runningContext"
        // Since ExecutionContext is a readonly struct, UpdateAsyncFunction creates a new copy
        // with the AsyncFunction field set, achieving the spec's "copy" semantics.
        var asyncContext = runningContext.UpdateAsyncFunction(asyncInstance);

        // Store the context for resumption when awaited promises settle
        asyncInstance._savedContext = asyncContext;

        // Step 5: "Push asyncContext onto the execution context stack"
        // We leave the old context and push the new one (equivalent to spec's push operation)
        engine.LeaveExecutionContext();
        engine.EnterExecutionContext(in asyncContext, runningContext.Calls);

        // Step 6: "Resume the suspended evaluation of asyncContext"
        // Perform AsyncBlockStart to begin executing the async function body
        AsyncBlockStart(context, asyncInstance, asyncFunctionBody);
    }

    /// <summary>
    /// The start step of an async function with a statement body: FunctionDeclarationInstantiation, then the
    /// statement list. The function and arguments are released once bound; a resume replays the statement list.
    /// </summary>
    private static Completion StartStatementBody(EvaluationContext context, AsyncFunctionInstance asyncInstance)
    {
        var function = asyncInstance._startFunction!;
        var arguments = asyncInstance._startArguments!;
        asyncInstance._startFunction = null;
        asyncInstance._startArguments = null;
        context.Engine.FunctionDeclarationInstantiation(context, function, arguments);
        return asyncInstance._body!.Execute(context);
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-asyncblockstart
    /// </summary>
    private static void AsyncBlockStart(
        EvaluationContext context,
        AsyncFunctionInstance asyncInstance,
        Func<EvaluationContext, Completion>? asyncBody)
    {
        var engine = context.Engine;

        // A throw in an async function body never reaches a `catch` outside it - it becomes a rejection of
        // the function's own promise - so the caller's try blocks are not on the way out for the debugger's
        // caught/uncaught answer either. See Engine._tryCatchDepth.
        var previousTryCatchDepth = engine._tryCatchDepth;
        engine._tryCatchDepth = 0;

        Completion result;
        Exception? thrown = null;
        try
        {
            result = asyncBody is not null ? asyncBody(context) : StartStatementBody(context, asyncInstance);
        }
        catch (Exception e) when (ThrowCompletion.Is(e, ref thrown))
        {
            var error = ThrowCompletion.ValueOf(thrown, engine.Realm);
            // Per spec: DisposeResources before rejecting. Use the helper so async-dispose
            // resources are awaited via the state machine instead of sync-blocking. Skip
            // the helper entirely if the env has no disposables — common-case hot path.
            var env = engine.ExecutionContext.LexicalEnvironment;
            if (!env.HasDisposeResources)
            {
                asyncInstance._state = AsyncFunctionState.Completed;
                asyncInstance._capability.Reject(error);
                return;
            }
            DisposeResourcesHelper.DisposeAndThen(
                engine,
                engine.ExecutionContext.Realm,
                env,
                new Completion(CompletionType.Throw, error, null!),
                final =>
                {
                    asyncInstance._state = AsyncFunctionState.Completed;
                    asyncInstance._capability.Reject(final.Value);
                },
                asyncInstance.EndInterrupted,
                asyncInstance);
            return;
        }
        finally
        {
            engine._tryCatchDepth = previousTryCatchDepth;
        }

        // Check if we suspended at an await
        if (asyncInstance._state == AsyncFunctionState.SuspendedAwait)
        {
            // Suspended - promise reaction will resume execution later
            // Do NOT dispose resources yet - body hasn't completed
            return;
        }

        // Per spec AsyncBlockStart step 3.f: DisposeResources after body completes.
        // Settlement of the function's return promise is deferred until the dispose chain
        // (which may itself await) finishes. Fast-path skip when no disposables registered.
        var lexEnv = engine.ExecutionContext.LexicalEnvironment;
        if (!lexEnv.HasDisposeResources)
        {
            SettleAsyncFunctionCompletion(asyncInstance, result);
            return;
        }
        DisposeResourcesHelper.DisposeAndThen(engine, engine.ExecutionContext.Realm, lexEnv, result,
            final => SettleAsyncFunctionCompletion(asyncInstance, final),
            asyncInstance.EndInterrupted,
            asyncInstance);
    }

    private static void SettleAsyncFunctionCompletion(AsyncFunctionInstance asyncInstance, Completion final)
    {
        asyncInstance._state = AsyncFunctionState.Completed;

        if (final.Type == CompletionType.Throw)
        {
            asyncInstance._capability.Reject(final.Value);
        }
        else if (final.Type == CompletionType.Normal)
        {
            asyncInstance._capability.Resolve(JsValue.Undefined);
        }
        else if (final.Type == CompletionType.Return)
        {
            asyncInstance._capability.Resolve(final.Value);
        }
        else
        {
            asyncInstance._capability.Reject(final.Value);
        }
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-runtime-semantics-evaluategeneratorbody
    /// </summary>
    private Completion EvaluateGeneratorBody(
        EvaluationContext context,
        Function functionObject,
        JsCallArguments argumentsList)
    {
        var engine = context.Engine;
        engine.FunctionDeclarationInstantiation(context, functionObject, argumentsList);
        var G = engine.Realm.Intrinsics.Function.OrdinaryCreateFromConstructor(
            functionObject,
            static intrinsics => intrinsics.GeneratorFunction.PrototypeObject.PrototypeObject,
            static (Engine engine, Realm _, object? _) => new GeneratorInstance(engine));

        // The statement list is immutable and shareable across generator instances:
        // each instance's resume position lives on the instance itself (SuspendDataDictionary).
        G.GeneratorStart(_bodyStatementList ?? BuildBodyStatementList(context));

        return new Completion(CompletionType.Return, G, Function.Body);
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-runtime-semantics-evaluateasyncgeneratorbody
    /// </summary>
    private Completion EvaluateAsyncGeneratorBody(
        EvaluationContext context,
        Function functionObject,
        JsCallArguments argumentsList)
    {
        var engine = context.Engine;
        engine.FunctionDeclarationInstantiation(context, functionObject, argumentsList);
        var G = engine.Realm.Intrinsics.Function.OrdinaryCreateFromConstructor(
            functionObject,
            static intrinsics => intrinsics.AsyncGeneratorFunction.PrototypeObject.PrototypeObject,
            static (Engine engine, Realm _, object? _) => new AsyncGeneratorInstance(engine));

        // See EvaluateGeneratorBody: the shared list is safe, positions are per instance.
        G.AsyncGeneratorStart(_bodyStatementList ?? BuildBodyStatementList(context));

        return new Completion(CompletionType.Return, G, Function.Body);
    }

    /// <summary>
    /// Builds the body's statement list. Building is part of the call, so a body too deep for the stack fails as a
    /// <c>RangeError</c> the script can catch, the way the statements' own lazy builds do; see <see cref="SyntaxNesting"/>.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private JintStatementList BuildBodyStatementList(EvaluationContext context)
        => _bodyStatementList = BuildBody(context, static function => new JintStatementList(function));

    /// <summary>
    /// <see cref="BuildBodyStatementList"/> for a concise body.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private JintExpression BuildBodyExpression(EvaluationContext context)
        => _bodyExpression = BuildBody(context, static function => JintExpression.Build((Expression) function.Body));

    /// <summary>
    /// The handler that binds the parameters of a list that is not simple, built by the first call like the body.
    /// </summary>
    internal ParameterListHandler GetParameterList(EvaluationContext context)
        => _parameterList ??= BuildBody(context, static function => new ParameterListHandler(function));

    private T BuildBody<T>(EvaluationContext context, Func<IFunction, T> build)
    {
        VerifyMarked();
        try
        {
            return build(Function);
        }
        catch (ScriptPreparationException exception) when (SyntaxNesting.IsTooDeep(exception))
        {
            // Nothing runs in here: a catch block runs on top of the frames of the build that threw, and only
            // leaving it gives their stack back.
        }

        Throw.RangeError(context.Engine.Realm, SyntaxNesting.RangeErrorMessage);
        return default!;
    }

    /// <summary>
    /// <see cref="BuildBody{T}"/> for an async function, which reports a body too deep for the stack by rejecting its
    /// promise, as it reports a throw from its body; <see langword="null"/> when it has.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private T? BuildAsyncBody<T>(EvaluationContext context, PromiseCapability promiseCapability, Func<IFunction, T> build) where T : class
    {
        VerifyMarked();
        try
        {
            return build(Function);
        }
        catch (ScriptPreparationException exception) when (SyntaxNesting.IsTooDeep(exception))
        {
            // See BuildBody: the rejection waits until the build's frames are gone.
        }

        promiseCapability.Reject(SyntaxNesting.CreateRangeError(context.Engine.Realm));
        return null;
    }

    /// <summary>
    /// Fails when the body's handlers are built before the State, whose build tells them what can suspend.
    /// </summary>
    private void VerifyMarked()
    {
        if (HostContractVerification.Enabled && (Function.Async || Function.Generator) && BuiltState is null)
        {
            HostContractVerification.Fail("The body of a function that can suspend is built before its suspension points are marked.");
        }
    }

    /// <summary>
    /// The State, when <see cref="Initialize"/> has built it.
    /// </summary>
    internal State? BuiltState => ((Node) Function).UserData as State;

    /// <summary>
    /// <see cref="Initialize"/> for a function being called, constructed, or having its <c>length</c> or source text
    /// read: a body too deep for the stack to analyse fails as the <c>RangeError</c> a call throws, whoever asked,
    /// script or host. See <see cref="SyntaxNesting"/>.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal State InitializeOrThrowRangeError(Realm realm)
    {
        try
        {
            return Initialize();
        }
        catch (ScriptPreparationException exception) when (SyntaxNesting.IsTooDeep(exception))
        {
            // Nothing runs in here: a catch block runs on top of the frames of the walk that threw, and only
            // leaving it gives their stack back.
        }

        Throw.RangeError(realm, SyntaxNesting.RangeErrorMessage);
        return null!;
    }

    internal State Initialize()
    {
        var node = (Node) Function;
        var stateOrFullSourceText = node.UserData;
        if (stateOrFullSourceText is not State state)
        {
            lock (node)
            {
                stateOrFullSourceText = node.UserData;
                if (stateOrFullSourceText is not State initializedState)
                {
                    initializedState = BuildState(Function, stateOrFullSourceText as string);
                    Thread.MemoryBarrier();
                    node.UserData = initializedState;
                }

                state = initializedState;
            }
        }

        return state;
    }

    internal sealed class State
    {
        public int Length;
        public Key[] ParameterNames = null!;
        public bool HasDuplicates;
        public bool IsSimpleParameterList;

        /// <summary>
        /// The specification's hasParameterExpressions
        /// (https://tc39.es/ecma262/#sec-functiondeclarationinstantiation), false also where no script could tell
        /// (<see cref="ParameterScopeAstVisitor"/>): then the parameters and the body's vars share one environment.
        /// </summary>
        public bool HasParameterExpressions;
        public bool ArgumentsObjectNeeded;

        /// <summary>
        /// The specification's argumentsObjectNeeded
        /// (https://tc39.es/ecma262/#sec-functiondeclarationinstantiation steps 15-18): whether the function has an
        /// arguments object of its own at all. <see cref="ArgumentsObjectNeeded"/> is this narrowed to the functions
        /// whose source can name it; a debugger can name it anywhere, so it asks this one.
        /// </summary>
        public bool ArgumentsObjectReachable;

        /// <summary>
        /// True when something a synchronous call creates can resolve this function's <c>arguments</c> binding
        /// after the call has returned: an arrow naming it, or a direct eval, whose code can leave such an arrow
        /// behind (<see cref="ArgumentsCaptureAstVisitor"/>). A read that late cannot mark the object as escaping in
        /// time, so instantiation takes the snapshot up front and the object never returns to the pool. Never set
        /// for a generator or an async function: neither releases its arguments object, and both already own the
        /// array behind it (<see cref="RequiresInputArgumentsOwnership"/>).
        /// </summary>
        public bool ArgumentsMayOutliveCall;

        public bool RequiresInputArgumentsOwnership;
        public List<Key>? VarNames;
        public FunctionToInitialize[]? FunctionsToInitialize;
        public readonly HashSet<Key> FunctionNames = new();
        public DeclarationCache? LexicalDeclarations;
        public HashSet<Key>? ParameterBindings;
        public List<VariableValuePair>? VarsToInitialize;
        public bool NeedsEvalContext;
        /// <summary>
        /// B.3.3.1: Names of block-level function declarations that need runtime var-scope copy.
        /// </summary>
        public HashSet<Key>? AnnexBFunctionNames;

        /// <summary>
        /// B.3.3.1: The specific function declaration AST nodes that are AnnexB-eligible.
        /// Used to distinguish same-named declarations at different block levels.
        /// </summary>
        public HashSet<FunctionDeclaration>? AnnexBFunctionDeclarations;

        // Fixed-slot optimization fields
        public bool UseFixedSlots;
        public Key[]? SlotNames;
        public int ParameterSlotCount;

        /// <summary>
        /// For a list of plain names of which some have an initializer, each a constant: the values of the initializers, by
        /// parameter, and null for a parameter without one. Null for every other list, and where <see cref="UseFixedSlots"/>
        /// does not hold. Constants belong to no engine, so the engines that share this State may share them.
        /// </summary>
        public JsValue?[]? ConstantDefaults;

        /// <summary>
        /// The initial <see cref="Binding"/> for every slot the fixed-slot instantiation arm fills —
        /// the whole region from <see cref="ParameterSlotCount"/> to the end of <see cref="SlotNames"/>,
        /// so <c>Length</c> is exactly <c>SlotNames.Length - ParameterSlotCount</c>. Non-null whenever
        /// <see cref="UseFixedSlots"/> holds (empty for a parameters-only function), which is what lets
        /// the arm be one unconditional copy with no arm selection of its own.
        /// <para>
        /// The hoisted-var region holds <c>undefined</c>, mutable, exactly as the general arm writes it.
        /// The top-level let/const region holds UNINITIALIZED entries — the temporal dead zone — each
        /// carrying its declaration kind's mutability, so a read before the declaration executes is a
        /// ReferenceError and a write to a <c>const</c> is a TypeError. Byte for byte what
        /// <see cref="Engine.FunctionDeclarationInstantiation"/>'s general arm writes into the same slots.
        /// </para>
        /// <para>
        /// Immutable once built, and the only <see cref="Jint.Native.JsValue"/> it can hold is the
        /// <see cref="Jint.Native.JsValue.Undefined"/> singleton, which is engine-independent — hence
        /// safe on this cross-engine shared State (same argument as
        /// <see cref="SlotLayout"/>).
        /// </para>
        /// </summary>
        public Binding[]? NonParameterSlotTemplate;

        /// <summary>
        /// True when <see cref="Engine.FunctionDeclarationInstantiation"/> can be served by its
        /// fixed-slot arm: <see cref="UseFixedSlots"/>, no function to instantiate, and parameters that take an argument or a
        /// constant (<see cref="ConstantDefaults"/>) without running anything. The arm can express
        /// every other binding kind the slot layout admits, including the temporal dead zone (see
        /// <see cref="NonParameterSlotTemplate"/>).
        /// </summary>
        public bool CanUseFastFDI;
        /// <summary>
        /// True when FunctionDeclarationInstantiation has nothing to do at all: no parameters,
        /// no vars, no lexical declarations, no inner function declarations, no arguments object
        /// and no eval context. Lets calls skip FDI entirely (common for tiny closure methods).
        /// </summary>
        public bool CanUseEmptyFDI;

        /// <summary>
        /// True when nothing in the function's own params/body can observe the call frame's
        /// this-binding, super base or new.target: no ThisExpression/Super/MetaProperty node
        /// anywhere in the subtree. The scan over-approximates into nested functions, which is
        /// the safe direction — and exact in practice, because the flag is only computed when
        /// <see cref="EnvironmentMayEscape"/> is false, which excludes nested functions entirely.
        /// Lets [[Call]] skip OrdinaryCallBindThis: the this-binding stays Uninitialized, and
        /// FunctionEnvironment.GetThisBinding throws loudly if a resolution route was missed,
        /// rather than silently observing a wrong value.
        /// </summary>
        public bool CanSkipThisBinding;

        /// <summary>
        /// True when a plain [[Call]] can run without a callee FunctionEnvironment at all: the
        /// ExecutionContext's lexical/variable environment is the function's captured environment
        /// directly. Requires <see cref="SupportsRegisterCall"/>, whose lane makes such calls, <see cref="CanUseEmptyFDI"/>
        /// (no bindings to create), !<see cref="EnvironmentMayEscape"/> (no closures/classes/with/direct-eval that could
        /// resolve through or capture the frame), and no this/super/new.target that the frame would answer:
        /// <see cref="CanSkipThisBinding"/>, or an arrow function, which asks the captured environment anyway.
        /// </summary>
        public bool SupportsLeafCall;

        /// <summary>
        /// The static half of the register-lane gate (<c>ScriptFunction.CallCore</c>): a plain
        /// synchronous call whose instantiation is the fixed-slot fast path or nothing at all. Requires
        /// <see cref="CanUseFastFDI"/> or <see cref="CanUseEmptyFDI"/> (so there is no arguments object and no
        /// parameter-default evaluation) plus non-generator and non-async (so there is no suspension machinery and
        /// no deferred DisposeResources). Precomputed rather than re-derived per call because
        /// <c>IFunction.Generator</c>/<c>.Async</c> are interface properties on a polymorphic AST
        /// node. Callers additionally gate on !Engine._isDebugMode and !_isClassConstructor at
        /// runtime (<c>ScriptFunction.GetRegisterCallState</c>).
        /// </summary>
        public bool SupportsRegisterCall;

        // Release/acquire publication for the tail markers stored on child AST nodes.
        public int TailCallMarkersInitialized;

        public bool EnvironmentMayEscape;

        /// <summary>
        /// Whether the environment of an activation can serve a later one once the body has completed: no closure of the
        /// script can hold it, and no debugger is there to take a scope or evaluate a closure while the function is paused.
        /// </summary>
        public bool EnvironmentIsReusable(Engine engine) => !EnvironmentMayEscape && !engine._isDebugMode;

        /// <summary>
        /// Whether an activation has its names in slots. With a debugger only a body without lexical names does: a debugger
        /// finds those in a scope of their own, and the scope of the function would list every name of its layout.
        /// </summary>
        public bool EnvironmentHasSlots(Engine engine) => UseFixedSlots && (LexicalDeclarations is null || !engine._isDebugMode);

        /// <summary>
        /// Whether this is one of the two constructors Jint synthesizes for a class that declares none, which
        /// <c>ScriptFunction.ConstructSynthesized</c> can run without executing its body.
        /// </summary>
        public bool IsSynthesizedConstructor;

        // True when the function body contains a direct call to itself by name. Tight recursion
        // (e.g. fib/ack/tak) keeps several frames live at once, which a single-slot per-call reuse cache
        // cannot serve — only the topmost frame would ever be reusable. Such functions use the bounded
        // RecursiveEnvPool on the function instance instead so each live frame reuses a distinct env.
        //
        // NOTE: call ENVIRONMENTS are cached on the ScriptFunction instance (_envReuse), not on this
        // State. A prepared script's State is shared across engines, and an environment roots its creating
        // engine, so pooling environments here kept the last engine that ran each function alive (issue
        // #2560). The cleared slot array is parked on the definition (ParkSlots), which belongs to one engine.
        public bool IsDirectRecursive;

        /// <summary>
        /// Static constructor-body shape eligibility (see <see cref="ComputeCtorBodyShapeEligibility"/>):
        /// 0 = not yet analyzed, 1 = eligible, 2 = ineligible. Computed lazily on first [[Construct]] —
        /// never in BuildState, so never-constructed functions pay nothing. A pure function of the
        /// immutable AST, so it is safe on this cross-engine shared State: racing recomputation is
        /// idempotent and the byte write is atomic.
        /// </summary>
        public byte CtorBodyShapeEligibility;

        /// <summary>
        /// What <see cref="GetParameterDifference"/> found, shared and filled in as <see cref="CtorBodyShapeEligibility"/> is.
        /// </summary>
        public ParameterDifference? ParameterDifference;

        // Exception to the "no environments on State" rule above, for Function-constructor
        // definitions only (JintFunctionDefinition.IsDynamic): their definition lives in the
        // per-realm dynamic-function cache and is never shared across engines, while every
        // `new Function(...)` call produces a fresh ScriptFunction whose per-instance cache can
        // never warm. Parking the call environment here keeps one stable environment identity
        // across those one-shot instances, which is what the shared statement tree's per-node
        // slot caches compare first. No other engine reaches such a State, so the exchanges on this field
        // guard against nothing: plain reads and writes would do, as for _parkedSlots.
        public FunctionEnvironment? _dynamicCachedEnv;

        public SourceText SourceText;

        internal readonly record struct VariableValuePair(Key Name, JsValue? InitialValue);

        /// <summary>
        /// A function declaration hoisted by FunctionDeclarationInstantiation, with its binding
        /// name pre-converted to a <see cref="Key"/> so the per-call FDI loop neither re-hashes
        /// the name nor walks a linked list.
        /// </summary>
        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Auto)]
        internal readonly record struct FunctionToInitialize(FunctionDeclaration Declaration, Key Name)
        {
            /// <summary>
            /// The slot of <see cref="Name"/>, or -1 when the function has no fixed slots.
            /// </summary>
            public int Slot { get; init; } = -1;
        }
    }

    /// <summary>
    /// Whether the function returns the difference of its two parameters, or of the same property of both, and does nothing
    /// else, as most comparison functions for numbers do. Looked up once per <paramref name="state"/>, which has to be that
    /// of this definition.
    /// </summary>
    internal ParameterDifference GetParameterDifference(State state)
        => state.ParameterDifference ??= FindParameterDifference(Function);

    private static ParameterDifference FindParameterDifference(IFunction function)
    {
        if (function.Async
            || function.Generator
            || function.Params.Count != 2
            || function.Params[0] is not Identifier first
            || function.Params[1] is not Identifier second
            || string.Equals(first.Name, second.Name, StringComparison.Ordinal))
        {
            return ParameterDifference.None;
        }

        Node? result = function.Body;
        if (result is FunctionBody body)
        {
            result = body.Body.Count == 1 && body.Body[0] is ReturnStatement statement ? statement.Argument : null;
        }

        if (result is not NonLogicalBinaryExpression { Operator: Operator.Subtraction } difference)
        {
            return ParameterDifference.None;
        }

        var (left, leftProperty) = ReadOperand(difference.Left);
        var (right, rightProperty) = ReadOperand(difference.Right);
        if (!string.Equals(leftProperty, rightProperty, StringComparison.Ordinal))
        {
            return ParameterDifference.None;
        }

        if (string.Equals(left, first.Name, StringComparison.Ordinal) && string.Equals(right, second.Name, StringComparison.Ordinal))
        {
            return new ParameterDifference(leftProperty, descending: false);
        }

        return string.Equals(left, second.Name, StringComparison.Ordinal) && string.Equals(right, first.Name, StringComparison.Ordinal)
            ? new ParameterDifference(leftProperty, descending: true)
            : ParameterDifference.None;

        // `a` is the variable alone, and `a.price` the variable with the name of the property
        static (string? Variable, string? Property) ReadOperand(Expression operand) => operand switch
        {
            Identifier variable => (variable.Name, null),
            MemberExpression { Computed: false, Optional: false, Object: Identifier variable, Property: Identifier property } => (variable.Name, property.Name),
            _ => (null, null),
        };
    }

    internal static State BuildState(IFunction function, string? fullSourceText = null)
    {
        var state = new State();

        ProcessParameters(function, state, out var containsExpression, out var hasArguments);

        var strict = function.IsStrict();
        var hoistingScope = HoistingScope.GetFunctionLevelDeclarations(strict, function);
        var functionDeclarations = hoistingScope._functionDeclarations;
        var lexicalNames = hoistingScope._lexicalNames;
        state.VarNames = hoistingScope._varNames;

        State.FunctionToInitialize[]? functionsToInitialize = null;

        if (functionDeclarations != null)
        {
            // The last declaration of a name wins, others keep source order: walk backwards
            // de-duplicating, then reverse the survivors.
            var survivors = new List<State.FunctionToInitialize>(functionDeclarations.Count);
            for (var i = functionDeclarations.Count - 1; i >= 0; i--)
            {
                var d = functionDeclarations[i];
                Key fn = d.Id!.Name;
                if (state.FunctionNames.Add(fn))
                {
                    survivors.Add(new State.FunctionToInitialize(d, fn));
                }
            }

            if (survivors.Count > 0)
            {
                survivors.Reverse();
                functionsToInitialize = survivors.ToArray();
            }
        }

        state.FunctionsToInitialize = functionsToInitialize;

        // What a sloppy direct eval declares lands in this function's scope, so the walk below runs before the
        // parameters are decided. A strict one declares nothing here and is only looked for further down.
        var evalUsage = strict ? EvalContextAstVisitor.Usage.None : EvalContextAstVisitor.Scan(function);

        // The specification's hasParameterExpressions is containsExpression. Only a list that can tell the body's
        // declarations from none gets the second environment: by what its expressions do or name, or because a
        // sloppy direct eval can redeclare a parameter in the body's scope.
        if (containsExpression)
        {
            state.HasParameterExpressions = (evalUsage & EvalContextAstVisitor.Usage.ArgumentsReachingEval) != EvalContextAstVisitor.Usage.None
                || ParameterScopeAstVisitor.MayObserveBodyScope(function, hoistingScope, state.FunctionNames);
        }

        state.ArgumentsObjectNeeded = true;
        var thisMode = strict ? FunctionThisMode.Strict : FunctionThisMode.Global;
        if (function.Type == NodeType.ArrowFunctionExpression)
        {
            thisMode = FunctionThisMode.Lexical;
        }

        if (thisMode == FunctionThisMode.Lexical || hasArguments)
        {
            state.ArgumentsObjectNeeded = false;
        }
        else if (!state.HasParameterExpressions)
        {
            if (state.FunctionNames.Contains(KnownKeys.Arguments) || lexicalNames?.Contains(KnownKeys.Arguments) == true)
            {
                state.ArgumentsObjectNeeded = false;
            }
        }

        // Whether this function has an arguments object of its own for anything to reach: the steps
        // above are the spec's, and everything below is Jint declining to build one nothing can name.
        var argumentsObjectReachable = state.ArgumentsObjectNeeded;
        state.ArgumentsObjectReachable = argumentsObjectReachable;

        if (state.ArgumentsObjectNeeded)
        {
            // just one extra check...
            state.ArgumentsObjectNeeded = ArgumentsUsageAstVisitor.HasArgumentsReference(function);
        }

        // A sloppy function was scanned above. A function whose source holds no `arguments` token can
        // still name the arguments object through a direct eval, which the scan above cannot see into.
        // `eval("arguments")` resolves lexically, so it reaches this function's arguments object in
        // strict mode as much as in sloppy mode — the strict eval gets a variable environment of its
        // own, not a fresh `arguments` — and a strict function is walked here for that alone.
        if (strict && argumentsObjectReachable && !state.ArgumentsObjectNeeded)
        {
            evalUsage = EvalContextAstVisitor.Scan(function);
        }

        state.NeedsEvalContext = !strict && (evalUsage & EvalContextAstVisitor.Usage.EvalContext) != EvalContextAstVisitor.Usage.None;

        if (argumentsObjectReachable && !state.ArgumentsObjectNeeded)
        {
            state.ArgumentsObjectNeeded = (evalUsage & EvalContextAstVisitor.Usage.ArgumentsReachingEval) != EvalContextAstVisitor.Usage.None;
        }

        // The arguments object is pooled, and reads straight out of the caller's argument array, until a read
        // hands it on; a call that ends with it unclaimed releases both. A closure's read comes after that, so
        // the functions that can have one are found here, once, and their calls take the snapshot up front.
        if (state.ArgumentsObjectNeeded && !function.Async && !function.Generator)
        {
            state.ArgumentsMayOutliveCall = ArgumentsCaptureAstVisitor.MayCapture(function);
        }

        var parameterBindings = new HashSet<Key>(state.ParameterNames);
        if (state.ArgumentsObjectNeeded)
        {
            parameterBindings.Add(KnownKeys.Arguments);
        }

        if (function.Type == NodeType.ArrowFunctionExpression)
        {
            state.RequiresInputArgumentsOwnership = state.ArgumentsObjectNeeded ||
                (function.Async && ArgumentsUsageAstVisitor.HasArgumentsReference(function));
        }
        else
        {
            state.RequiresInputArgumentsOwnership = state.ArgumentsObjectNeeded &&
                (function.Async || function.Generator);
        }

        state.ParameterBindings = parameterBindings;

        var varsToInitialize = new List<State.VariableValuePair>();
        if (!state.HasParameterExpressions)
        {
            // instantiatedVarNames starts as a copy of parameterBindings: a function named like a parameter takes over
            // that binding, and a second one of the name would be a slot that nothing reads.
            var instantiatedVarNames = new HashSet<Key>(state.ParameterBindings);

            // Add function names first (they take precedence over var declarations with same name)
            foreach (var fn in state.FunctionNames)
            {
                if (instantiatedVarNames.Add(fn))
                {
                    varsToInitialize.Add(new State.VariableValuePair(Name: fn, InitialValue: null));
                }
            }

            for (var i = 0; i < state.VarNames?.Count; i++)
            {
                var n = state.VarNames[i];
                if (instantiatedVarNames.Add(n))
                {
                    varsToInitialize.Add(new State.VariableValuePair(Name: n, InitialValue: null));
                }
            }
        }
        else
        {
            // https://tc39.es/ecma262/#sec-functiondeclarationinstantiation step 28: with parameter
            // expressions the body's vars live in a variableEnv of their own, and
            // instantiatedVariableNames starts out as a *new empty List* - not as a copy of
            // paramBindings, which is what the hasParamExprs=false arm above uses. So a var whose
            // name is also a parameter (or "arguments") still gets its own binding in variableEnv,
            // seeded with the parameter's already-initialized value. Seeding this set with
            // paramBindings instead left `var arguments` resolving straight to the parameter
            // environment's binding, so a later write to it was visible to a closure created in the
            // parameter list.
            var instantiatedVarNames = new HashSet<Key>();

            // Add function names first (they take precedence over var declarations with same name)
            foreach (var fn in state.FunctionNames)
            {
                if (instantiatedVarNames.Add(fn))
                {
                    // step 28.f.iv: funcNames contains the name, so the initial value is undefined
                    varsToInitialize.Add(new State.VariableValuePair(Name: fn, InitialValue: JsValue.Undefined));
                }
            }

            for (var i = 0; i < state.VarNames?.Count; i++)
            {
                var n = state.VarNames[i];
                if (instantiatedVarNames.Add(n))
                {
                    // step 28.f.iv/v: undefined unless the name is also a parameter binding, in
                    // which case the var starts out with that parameter's value (a null InitialValue
                    // tells FunctionDeclarationInstantiation to read it out of the parameter env)
                    var initialValue = state.ParameterBindings.Contains(n) ? null : JsValue.Undefined;
                    varsToInitialize.Add(new State.VariableValuePair(Name: n, InitialValue: initialValue));
                }
            }
        }

        state.VarsToInitialize = varsToInitialize;

        // https://tc39.es/ecma262/#sec-functiondeclarationinstantiation, the Normative Optional
        // "Block-Level Function Declarations Web Legacy Compatibility Semantics" step: a sloppy-mode
        // block-level function declaration also gets a var binding in the function's variable
        // environment, initialized to undefined. The value is written when the declaration is
        // evaluated - see JintFunctionDeclarationStatement.
        var annexBFunctions = hoistingScope._annexBFunctionDeclarations;
        if (annexBFunctions != null)
        {
            var instantiatedVarNames = new HashSet<Key>(state.ParameterNames);
            foreach (var pair in varsToInitialize)
            {
                instantiatedVarNames.Add(pair.Name);
            }

            for (var i = 0; i < annexBFunctions.Count; i++)
            {
                var f = annexBFunctions[i];
                Key fn = f.Id!.Name;

                // "...and paramNames does not contain funcName". paramNames, not paramBindings: the
                // implicit "arguments" binding does NOT disqualify a block function called
                // `arguments`, it only means no *new* var binding is created for it (below). Testing
                // ParameterBindings here made `{ function arguments() {} }` a no-op.
                if (System.Array.IndexOf(state.ParameterNames, fn) >= 0)
                {
                    continue;
                }

                // Skip if the name conflicts with a lexical declaration - "replacing the
                // FunctionDeclaration with a VariableStatement ... would not produce any Early Errors"
                if (lexicalNames?.Contains(fn) == true)
                {
                    continue;
                }

                state.AnnexBFunctionNames ??= new HashSet<Key>();
                state.AnnexBFunctionNames.Add(fn);

                state.AnnexBFunctionDeclarations ??= [];
                state.AnnexBFunctionDeclarations.Add(f);

                // "If instantiatedVariableNames does not contain funcName and funcName is not
                // 'arguments'": the arguments binding already exists and must not be re-created here,
                // but the declaration's evaluation still assigns over it.
                if (fn != KnownKeys.Arguments && instantiatedVarNames.Add(fn))
                {
                    varsToInitialize.Add(new State.VariableValuePair(Name: fn, InitialValue: JsValue.Undefined));
                }
            }
        }

        if (hoistingScope._lexicalDeclarations != null)
        {
            state.LexicalDeclarations = DeclarationCacheBuilder.Build(hoistingScope._lexicalDeclarations);
        }

        // Fixed-slot qualification: array-based binding storage where one environment holds all names and code cannot add
        // to them. The names that a pattern, an initializer or a rest parameter binds come like the others, in source order.
        if (!state.HasDuplicates
            && !state.HasParameterExpressions
            && !state.NeedsEvalContext
            && !state.ArgumentsObjectNeeded)
        {
            // Count the bindings of let, const and class. The names of functions are in varsToInitialize.
            var lexicalBindingCount = 0;
            var lexDecls = state.LexicalDeclarations;
            if (lexDecls is not null)
            {
                foreach (var decl in lexDecls.Value.Declarations)
                {
                    lexicalBindingCount += decl.BoundNames.Length;
                }
            }

            var totalSlots = state.ParameterNames.Length + varsToInitialize.Count + lexicalBindingCount;
            if (totalSlots > 0 && totalSlots <= MaxFixedSlots)
            {
                var slotNames = new Key[totalSlots];
                state.ParameterNames.CopyTo(slotNames, 0);
                var varOffset = state.ParameterNames.Length;

                // Every non-parameter slot's initial Binding, built here alongside the names so the
                // two orders can never drift. The fixed-slot instantiation arm then stamps this over
                // the whole non-parameter region unconditionally — one code path, whatever the
                // function declares. Empty (and allocation-free) for a parameters-only function.
                var nonParameterSlotTemplate = totalSlots > varOffset ? new Binding[totalSlots - varOffset] : [];

                for (var i = 0; i < varsToInitialize.Count; i++)
                {
                    slotNames[varOffset + i] = varsToInitialize[i].Name;

                    // A hoisted var starts initialized to undefined and mutable. JsValue.Undefined is a
                    // process-wide singleton, so this stays engine-independent.
                    nonParameterSlotTemplate[i] = new Binding(JsValue.Undefined, canBeDeleted: false, mutable: true, strict: false);
                }

                // Add lexical declaration names (let/const/class) and their initial Bindings.
                if (lexicalBindingCount > 0)
                {
                    var lexOffset = varOffset + varsToInitialize.Count;
                    var templateIndex = varsToInitialize.Count;
                    foreach (var decl in lexDecls!.Value.Declarations)
                    {
                        // A null value is the temporal dead zone: the binding exists but is
                        // uninitialized until its declaration executes, so a read before that
                        // point is a ReferenceError rather than `undefined`. Byte for byte what
                        // FunctionDeclarationInstantiation's general arm writes into these slots.
                        var template = decl.IsConstantDeclaration
                            ? new Binding(null!, canBeDeleted: false, mutable: false, strict: true)
                            : new Binding(null!, canBeDeleted: false, mutable: true, strict: false);

                        foreach (var bn in decl.BoundNames)
                        {
                            slotNames[lexOffset++] = bn;
                            nonParameterSlotTemplate[templateIndex++] = template;
                        }
                    }
                }

                state.SlotNames = slotNames;
                state.ParameterSlotCount = state.ParameterNames.Length;
                state.NonParameterSlotTemplate = nonParameterSlotTemplate;
                state.UseFixedSlots = true;

                if (!state.IsSimpleParameterList)
                {
                    state.ConstantDefaults = FindConstantDefaults(function);
                }

                // The fast arm copies arguments and constants, and a function object is new in every call.
                state.CanUseFastFDI = functionsToInitialize is null
                    && (state.IsSimpleParameterList || state.ConstantDefaults is not null);
                for (var i = 0; i < functionsToInitialize?.Length; i++)
                {
                    ref var f = ref functionsToInitialize[i];
                    f = f with { Slot = System.Array.IndexOf(slotNames, f.Name) };
                }
            }
        }

        // Empty-FDI: instantiation is a complete no-op. Common for tiny closure methods like
        // `this.start = function () { ... }` that only touch captured or global state.
        // IsSimpleParameterList is required because a pattern can bind no name (`function ({}) {}`):
        // ParameterNames is empty then, but ParameterListHandler still has to run the pattern, which
        // throws for undefined and can evaluate a default or a computed key.
        state.CanUseEmptyFDI = state.IsSimpleParameterList
            && state.ParameterNames.Length == 0
            && !state.NeedsEvalContext
            && !state.ArgumentsObjectNeeded
            && state.FunctionsToInitialize is null
            && varsToInitialize.Count == 0
            && state.LexicalDeclarations is null;

        state.SupportsRegisterCall = (state.CanUseFastFDI || state.CanUseEmptyFDI) && !function.Generator && !function.Async;

        // Compute EnvironmentMayEscape unconditionally so consumers (e.g. FunctionEnvironment pooling)
        // can rely on it without first checking UseFixedSlots. Generators / async functions / direct eval
        // always escape; otherwise inspect the body. When the function qualified for fixed slots, prefer
        // the slot-aware analysis (only escapes if a closure actually references a slot variable);
        // otherwise fall back to the conservative "any inner closure means escape" check.
        if (function.Generator || function.Async || state.NeedsEvalContext)
        {
            state.EnvironmentMayEscape = true;
        }
        else if (state.UseFixedSlots)
        {
            state.EnvironmentMayEscape = EnvironmentEscapeAstVisitor.MayEscapeWithReferences(function, state.SlotNames!);
        }
        else
        {
            state.EnvironmentMayEscape = EnvironmentEscapeAstVisitor.MayEscape(function);
        }

        // An arrow or a direct eval is a capturing node to the escape analysis as well, so a captured arguments
        // object always sits in an environment that is never reused — which is what lets it stay mapped to that
        // environment after the call returns (JsArguments.FunctionWasCalled).
        System.Diagnostics.Debug.Assert(!state.ArgumentsMayOutliveCall || state.EnvironmentMayEscape);

        state.IsSynthesizedConstructor = ClassDefinition.IsSynthesizedConstructor(function);

        // This-binding elision: a non-arrow function that never references this/super/new.target
        // and creates no closures (escape analysis; also excludes generators/async/direct eval)
        // can leave its frame's this-binding uninitialized — OrdinaryCallBindThis is dead work.
        // Arrows already skip the bind through FunctionThisMode.Lexical, so no flag is needed.
        if (!state.EnvironmentMayEscape && function.Type != NodeType.ArrowFunctionExpression)
        {
            state.CanSkipThisBinding = !ThisSuperNewTargetAstVisitor.HasReference(function);
        }

        // ...and when instantiation is additionally a complete no-op, the callee environment itself is dead: it would hold
        // no bindings and an unread this-binding, existing only as a chain pointer to the environment the function captured.
        // Such calls push that captured environment directly (identifier resolution already skips the empty env — this
        // removes its allocation/reset/write-back and the extra hop). An arrow function has no this-binding of its own
        // (https://tc39.es/ecma262/#sec-getthisenvironment).
        state.SupportsLeafCall = state.SupportsRegisterCall
            && state.CanUseEmptyFDI
            && !state.EnvironmentMayEscape
            && (state.CanSkipThisBinding || function.Type == NodeType.ArrowFunctionExpression);

        // Detect direct named self-call (function fib(n) { ...fib(n-1)... }). For these, the single-env
        // reuse cache is useless — only the topmost frame would ever be reusable, every deeper frame
        // allocates anyway — so they use the bounded RecursiveEnvPool on the function instance instead
        // (tight recursion, e.g. controlflow-recursive: ~500k calls per iteration).
        var name = function.Id?.Name;
        if (name is not null && !state.EnvironmentMayEscape)
        {
            state.IsDirectRecursive = SelfCallAstVisitor.ContainsCallTo(function.Body, name);
        }

        // Every function that can suspend gets its State here, whoever defines or prepares it, and before any engine
        // builds its body.
        if (function.Async || function.Generator)
        {
            SuspensionPoints.MarkBody(function.Body, asyncGenerator: function.Async && function.Generator);
        }

        state.SourceText = new SourceText(fullSourceText);

        return state;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void EnsureTailCallMarkers(State state, bool strict)
    {
        if (state.TailCallMarkersInitialized == 0 && strict)
        {
            EnsureTailCallMarkersSlow(state);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void EnsureTailCallMarkersSlow(State state)
    {
        lock ((Node) Function)
        {
            if (state.TailCallMarkersInitialized == 0)
            {
                if (!Function.Generator && !Function.Async)
                {
                    TailCallAstVisitor.Mark(Function.Body);
                }

                Volatile.Write(ref state.TailCallMarkersInitialized, 1);
            }
        }
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-isintailposition
    /// <para>
    /// Marks the call expressions for which EvaluateCall performs PrepareForTailCall.
    /// The marker is immutable AST metadata, so prepared functions can share it across engines.
    /// </para>
    /// </summary>
    private static class TailCallAstVisitor
    {
        public static void Mark(Node body)
        {
            if (body is Expression expression)
            {
                MarkTailExpression(expression);
                return;
            }

            MarkReturns(body, blockedByCleanup: false);
        }

        private static void MarkReturns(Node node, bool blockedByCleanup)
        {
            // A return is a statement, and no expression holds one of this function's: the functions and
            // arrows inside an expression return for themselves.
            if (node is IFunction or Expression)
            {
                return;
            }

            using var nesting = SyntaxNesting.Enter();

            if (node is ReturnStatement returnStatement)
            {
                if (!blockedByCleanup && returnStatement.Argument is not null)
                {
                    MarkTailExpression(returnStatement.Argument);
                }
                return;
            }

            if (node is BlockStatement block)
            {
                var precedingUsing = blockedByCleanup;
                foreach (var statement in block.Body)
                {
                    MarkReturns(statement, precedingUsing);
                    precedingUsing |= statement.DeclaresResource();
                }
                return;
            }

            if (node is TryStatement tryStatement)
            {
                var hasFinalizer = tryStatement.Finalizer is not null;
                MarkReturns(tryStatement.Block, blockedByCleanup || hasFinalizer || tryStatement.Handler is not null);
                if (tryStatement.Handler is not null)
                {
                    MarkReturns(tryStatement.Handler.Body, blockedByCleanup || hasFinalizer);
                }
                if (tryStatement.Finalizer is not null)
                {
                    MarkReturns(tryStatement.Finalizer, blockedByCleanup);
                }
                return;
            }

            if (node is ForOfStatement)
            {
                blockedByCleanup = true;
            }

            foreach (var child in node.ChildNodes)
            {
                MarkReturns(child, blockedByCleanup);
            }
        }

        private static void MarkTailExpression(Expression expression)
        {
            using var nesting = SyntaxNesting.Enter();

            switch (expression)
            {
                case CallExpression call:
                    call.UserData = TailCallMarker.Instance;
                    break;

                case TaggedTemplateExpression taggedTemplate:
                    taggedTemplate.UserData = TailCallMarker.Instance;
                    break;

                case ChainExpression chain:
                    MarkTailExpression(chain.Expression);
                    break;

                case ConditionalExpression conditional:
                    MarkTailExpression(conditional.Consequent);
                    MarkTailExpression(conditional.Alternate);
                    break;

                case LogicalExpression logical:
                    MarkTailExpression(logical.Right);
                    break;

                case SequenceExpression sequence when sequence.Expressions.Count > 0:
                    MarkTailExpression(sequence.Expressions[^1]);
                    break;
            }
        }
    }

    /// <summary>
    /// Statically classifies a constructor body as safe to start hidden-class shape building from the
    /// third instance on (see ScriptFunction's [[Construct]]; instances #1 and #2 stay dictionary-mode
    /// so constructors of unrepeated layouts intern no shape state) instead of after the sampling
    /// threshold. Eligible bodies consist, at the top level, only of:
    /// <list type="bullet">
    /// <item><c>this.identifier = value</c> assignments (plain <c>=</c>; non-computed, so index-like keys
    /// are excluded by grammar) whose RHS contains no call that can observe <c>this</c>;</item>
    /// <item><c>var</c>/<c>let</c>/<c>const</c> declarations, under the same no-this-escaping-call scan
    /// (<c>var x = f(this)</c> is the same hazard as <c>this.x = f(this)</c>);</item>
    /// <item>directives, empty statements and argument-less <c>return</c>s (in a base constructor
    /// <c>return;</c> just yields <c>this</c>);</item>
    /// </list>
    /// and parameter defaults/patterns pass the same call scan (they evaluate during construction, after
    /// <c>this</c> is bound). An EMPTY body is eligible — this covers class default constructors, whose
    /// fields are vetted separately per function instance (the empty-constructor AST and hence this
    /// verdict are shared across classes). A this-escaping call could add data-dependent keys mid-build,
    /// polluting the shared per-prototype transition tree — the real hazard. Allowed: this-free calls
    /// (<c>Date.now()</c>), <c>this.a</c> reads, literals, and function/arrow DEFINITIONS that capture
    /// <c>this</c> (they cannot run during construction in an otherwise-eligible body). Anything else —
    /// control flow, computed or non-this member targets, compound assignments — is ineligible and keeps
    /// the sampling behavior. Purely a heuristic: TryShapeAdd's megamorphic guards and the dictionary
    /// deopt remain the correctness authority either way.
    /// </summary>
    internal static bool ComputeCtorBodyShapeEligibility(IFunction function)
    {
        if (function.Body is not FunctionBody body)
        {
            // expression-bodied arrow — not constructible anyway
            return false;
        }

        foreach (var parameter in function.Params.AsSpan())
        {
            if (!parameter.ChildNodes.IsEmpty() && ContainsThisEscapingCall(parameter))
            {
                return false;
            }
        }

        foreach (var statement in body.Body.AsSpan())
        {
            if (!IsShapeEligibleCtorStatement(statement))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// The statement forms an eligible constructor body may contain: static-key `this.x = rhs`
    /// stores, local declarations and bare returns (each without a this-escaping call), and —
    /// because eligibility only decides how early shaping starts, never correctness — if/else and
    /// blocks over those same forms. Branchy constructors like sunspider-3d-raytrace's Triangle
    /// (`if (...) this.axis = 0; else this.axis = 2;`) assign the same key set on every path in
    /// practice, and a path-divergent layout merely splits the interned transition tree, which
    /// TryShapeAdd's fanout guard already bounds.
    /// </summary>
    private static bool IsShapeEligibleCtorStatement(Statement statement)
    {
        using var nesting = SyntaxNesting.Enter();

        switch (statement.Type)
        {
            case NodeType.EmptyStatement:
                return true;

            case NodeType.ExpressionStatement:
                if (statement is Directive)
                {
                    // directive prologue ("use strict") — an inert string literal
                    return true;
                }

                if (((ExpressionStatement) statement).Expression is AssignmentExpression
                    {
                        Operator: Operator.Assignment,
                        Left: MemberExpression { Object.Type: NodeType.ThisExpression, Computed: false, Property.Type: NodeType.Identifier },
                    } assignment
                    && !ContainsThisEscapingCall(assignment.Right))
                {
                    return true;
                }

                return false;

            case NodeType.VariableDeclaration:
                return !ContainsThisEscapingCall(statement);

            case NodeType.ReturnStatement:
                // `return expr` could replace the instance or evaluate arbitrarily
                return ((ReturnStatement) statement).Argument is null;

            case NodeType.IfStatement:
                var ifStatement = (IfStatement) statement;
                return !ContainsThisEscapingCall(ifStatement.Test)
                    && IsShapeEligibleCtorStatement(ifStatement.Consequent)
                    && (ifStatement.Alternate is null || IsShapeEligibleCtorStatement(ifStatement.Alternate));

            case NodeType.BlockStatement:
                foreach (var inner in ((BlockStatement) statement).Body.AsSpan())
                {
                    if (!IsShapeEligibleCtorStatement(inner))
                    {
                        return false;
                    }
                }
                return true;

            default:
                return false;
        }
    }

    /// <summary>
    /// True when the subtree contains a call-like node (call / new / tagged template) that could observe
    /// <c>this</c> — i.e. carries a ThisExpression anywhere inside its own subtree. Function and arrow
    /// definitions OUTSIDE such call subtrees are skipped: they merely capture <c>this</c> and cannot run
    /// during construction in an otherwise-eligible body (any invocation route would itself be a rejected
    /// call). Inside a call subtree nothing is skipped — <c>f(() =&gt; this)</c> hands the callee a live
    /// capture it could invoke mid-construction. Aliases (<c>var self = this</c> passed to a later call)
    /// are not tracked; a missed escape only risks bounded transition-tree churn, never correctness.
    /// </summary>
    private static bool ContainsThisEscapingCall(Node node)
    {
        using var nesting = SyntaxNesting.Enter();

        var type = node.Type;
        if (type is NodeType.CallExpression or NodeType.NewExpression or NodeType.TaggedTemplateExpression)
        {
            // A this-free call cannot leak `this`, and nothing nested inside it (including further
            // calls) can contain one either — so this check is complete for the whole subtree.
            return ContainsThis(node);
        }

        if (type is NodeType.FunctionExpression or NodeType.ArrowFunctionExpression or NodeType.FunctionDeclaration)
        {
            return false;
        }

        foreach (var childNode in node.ChildNodes)
        {
            if (!childNode.ChildNodes.IsEmpty() && ContainsThisEscapingCall(childNode))
            {
                return true;
            }
        }

        return false;
    }

    private static bool ContainsThis(Node node)
    {
        using var nesting = SyntaxNesting.Enter();

        foreach (var childNode in node.ChildNodes)
        {
            if (childNode.Type == NodeType.ThisExpression
                || (!childNode.ChildNodes.IsEmpty() && ContainsThis(childNode)))
            {
                return true;
            }
        }

        return false;
    }

    private static void GetBoundNames(
        Node parameter,
        List<Key> target,
        ref bool containsExpression,
        ref bool hasDuplicates,
        ref bool hasArguments)
    {
Start:
        if (parameter.Type == NodeType.Identifier)
        {
            var key = (Key) ((Identifier) parameter).Name;
            hasDuplicates |= target.Contains(key);
            target.Add(key);
            hasArguments |= key == KnownKeys.Arguments;
            return;
        }

        while (true)
        {
            if (parameter.Type == NodeType.RestElement)
            {
                parameter = ((RestElement) parameter).Argument;

                // need to goto Start so Identifier case is handled
                goto Start;
            }

            if (parameter.Type == NodeType.ArrayPattern)
            {
                foreach (var element in ((ArrayPattern) parameter).Elements.AsSpan())
                {
                    if (element is null)
                    {
                        continue;
                    }

                    if (element.Type == NodeType.RestElement)
                    {
                        parameter = ((RestElement) element).Argument;
                        goto Start;
                    }

                    GetBoundNames(
                        element,
                        target,
                        ref containsExpression,
                        ref hasDuplicates,
                        ref hasArguments);
                }
            }
            else if (parameter.Type == NodeType.ObjectPattern)
            {
                foreach (var property in ((ObjectPattern) parameter).Properties.AsSpan())
                {
                    if (property.Type == NodeType.RestElement)
                    {
                        parameter = ((RestElement) property).Argument;
                        goto Start;
                    }

                    var assignmentProperty = (AssignmentProperty) property;
                    containsExpression |= assignmentProperty.Computed;

                    GetBoundNames(
                        assignmentProperty.Value,
                        target,
                        ref containsExpression,
                        ref hasDuplicates,
                        ref hasArguments);
                }
            }
            else if (parameter.Type == NodeType.AssignmentPattern)
            {
                var assignmentPattern = (AssignmentPattern) parameter;
                containsExpression = true;
                parameter = assignmentPattern.Left;

                // need to goto Start so Identifier case is handled
                goto Start;
            }

            break;
        }
    }

    private static void ProcessParameters(
        IFunction function,
        State state,
        out bool containsExpression,
        out bool hasArguments)
    {
        containsExpression = false;
        hasArguments = false;
        state.IsSimpleParameterList = true;

        var countParameters = true;
        ref readonly var functionDeclarationParams = ref function.Params;
        var count = functionDeclarationParams.Count;
        var parameterNames = new List<Key>(count);
        foreach (var parameter in function.Params.AsSpan())
        {
            var type = parameter.Type;

            if (type == NodeType.Identifier)
            {
                var key = (Key) ((Identifier) parameter).Name;
                state.HasDuplicates |= parameterNames.Contains(key);
                hasArguments |= key == KnownKeys.Arguments;
                parameterNames.Add(key);
            }
            else if (type != NodeType.Literal)
            {
                countParameters &= type != NodeType.AssignmentPattern;
                state.IsSimpleParameterList = false;
                GetBoundNames(
                    parameter,
                    parameterNames,
                    ref containsExpression,
                    ref state.HasDuplicates,
                    ref hasArguments);
            }

            if (countParameters && type is NodeType.Identifier or NodeType.ObjectPattern or NodeType.ArrayPattern)
            {
                state.Length++;
            }
        }

        state.ParameterNames = parameterNames.ToArray();
    }

    /// <summary>
    /// The value of <see cref="State.ConstantDefaults"/> for <paramref name="function"/>.
    /// </summary>
    private static JsValue?[]? FindConstantDefaults(IFunction function)
    {
        ref readonly var parameters = ref function.Params;
        var defaults = new JsValue?[parameters.Count];
        for (var i = 0; i < defaults.Length; i++)
        {
            var parameter = parameters[i];
            if (parameter is Identifier)
            {
                continue;
            }

            if (parameter is not AssignmentPattern { Left: Identifier } withDefault
                || ConstantValue(withDefault.Right) is not { } value)
            {
                return null;
            }

            defaults[i] = value;
        }

        return defaults;

        static JsValue? ConstantValue(Expression expression) => expression switch
        {
            Literal literal => JintLiteralExpression.ConvertToJsValue(literal),
            NonUpdateUnaryExpression unary => (JintUnaryExpression.BuildConstantExpression(unary) as JintConstantExpression)?.Value,
            _ => null,
        };
    }

    private static class ArgumentsUsageAstVisitor
    {
        public static bool HasArgumentsReference(IFunction function)
        {
            if (HasArgumentsReference(function.Body))
            {
                return true;
            }

            foreach (var parameter in function.Params.AsSpan())
            {
                if (HasArgumentsReference(parameter))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool HasArgumentsReference(Node node)
        {
            using var nesting = SyntaxNesting.Enter();

            foreach (var childNode in node.ChildNodes)
            {
                var childType = childNode.Type;
                if (childType == NodeType.Identifier)
                {
                    if (string.Equals(((Identifier) childNode).Name, "arguments", StringComparison.Ordinal))
                    {
                        return true;
                    }
                }
                else if (childType != NodeType.FunctionDeclaration && !childNode.ChildNodes.IsEmpty())
                {
                    if (HasArgumentsReference(childNode))
                    {
                        return true;
                    }
                }
            }

            return false;
        }
    }

    /// <summary>
    /// Whether something a call creates can resolve the function's own <c>arguments</c> binding after the call
    /// has returned. An arrow has no binding of its own — it is created with the lexical this mode
    /// (https://tc39.es/ecma262/#sec-ordinaryfunctioncreate), and that is what makes
    /// https://tc39.es/ecma262/#sec-functiondeclarationinstantiation decline to make one — so the name in it
    /// resolves to the enclosing function's, at whatever time the arrow runs. A direct eval resolves the name
    /// in the function's scope too, and its code can leave such an arrow behind
    /// (https://tc39.es/ecma262/#sec-performeval), so any one of them counts, inside an arrow or not. A nested
    /// non-arrow function has a binding of its own, and nothing it names is this function's.
    /// </summary>
    /// <remarks>
    /// Over-approximates in the safe direction, which costs a snapshot per call and never a wrong answer: a
    /// property key spelled <c>arguments</c>, an arrow's own parameter of that name, and a call to something
    /// named <c>eval</c> that is not the intrinsic all count.
    /// </remarks>
    private static class ArgumentsCaptureAstVisitor
    {
        public static bool MayCapture(IFunction function)
        {
            foreach (var parameter in function.Params.AsSpan())
            {
                if (Visit(parameter, insideArrow: false))
                {
                    return true;
                }
            }

            return Visit(function.Body, insideArrow: false);
        }

        private static bool Visit(Node node, bool insideArrow)
        {
            switch (node.Type)
            {
                case NodeType.Identifier:
                    return insideArrow && string.Equals(((Identifier) node).Name, "arguments", StringComparison.Ordinal);
                case NodeType.FunctionDeclaration:
                case NodeType.FunctionExpression:
                    return false;
                case NodeType.ArrowFunctionExpression:
                    insideArrow = true;
                    break;
                case NodeType.CallExpression when ((CallExpression) node).Callee is Identifier { Name: "eval" }:
                    return true;
            }

            using var nesting = SyntaxNesting.Enter();

            foreach (var childNode in node.ChildNodes)
            {
                if (Visit(childNode, insideArrow))
                {
                    return true;
                }
            }

            return false;
        }
    }

    private static class ThisSuperNewTargetAstVisitor
    {
        public static bool HasReference(IFunction function)
        {
            foreach (var parameter in function.Params.AsSpan())
            {
                if (HasReference(parameter))
                {
                    return true;
                }
            }

            return HasReference(function.Body);
        }

        private static bool HasReference(Node node)
        {
            using var nesting = SyntaxNesting.Enter();

            foreach (var childNode in node.ChildNodes)
            {
                var childType = childNode.Type;

                // MetaProperty matches both new.target and import.meta — over-approximation is
                // the safe direction. Nested functions are deliberately scanned too (an arrow's
                // `this` resolves through this frame; consumers gate on !EnvironmentMayEscape,
                // which excludes nested functions, so the over-match never costs in practice).
                if (childType is NodeType.ThisExpression or NodeType.Super or NodeType.MetaProperty)
                {
                    return true;
                }

                if (!childNode.ChildNodes.IsEmpty() && HasReference(childNode))
                {
                    return true;
                }
            }

            return false;
        }
    }

    /// <summary>
    /// Finds the direct eval call sites — and the debugger statements — in a function's parameters
    /// and body, in one walk, for the two decisions that turn on them.
    /// </summary>
    private static class EvalContextAstVisitor
    {
        [Flags]
        public enum Usage
        {
            None = 0,

            /// <summary>
            /// A direct eval or a debugger statement anywhere: the function's top-level lexical
            /// declarations want a lexical environment of their own, so that a direct eval can tell
            /// whether the var declarations it introduces conflict with them.
            /// </summary>
            EvalContext = 1,

            /// <summary>
            /// A direct eval that resolves <c>arguments</c> in <em>this</em> function's scope, so the
            /// arguments object has to exist even though the token appears nowhere in the source. In
            /// sloppy code it is also the eval whose vars can land in this function's scope.
            /// </summary>
            ArgumentsReachingEval = 2,

            Both = EvalContext | ArgumentsReachingEval,
        }

        public static Usage Scan(IFunction function)
        {
            var usage = Usage.None;

            // A parameter default is evaluated after the arguments object has been created and bound
            // (https://tc39.es/ecma262/#sec-functiondeclarationinstantiation, steps 22 and 24), so a
            // direct eval there reaches it exactly as one in the body does.
            foreach (var parameter in function.Params.AsSpan())
            {
                if (!parameter.ChildNodes.IsEmpty())
                {
                    Scan(parameter, sharesArguments: true, ref usage);
                    if (usage == Usage.Both)
                    {
                        return usage;
                    }
                }
            }

            // The walk looks at a node's children, and a concise body is an expression with no node above
            // it: an arrow whose whole body is the eval call (`x => eval(src)`) is seen here or nowhere.
            var body = function.Body;
            if (body.Type == NodeType.CallExpression && ((CallExpression) body).Callee is Identifier { Name: "eval" })
            {
                return Usage.Both;
            }

            Scan(body, sharesArguments: true, ref usage);
            return usage;
        }

        private static void Scan(Node node, bool sharesArguments, ref Usage usage)
        {
            using var nesting = SyntaxNesting.Enter();

            foreach (var childNode in node.ChildNodes)
            {
                if (usage == Usage.Both)
                {
                    return;
                }

                var childType = childNode.Type;
                if (childType == NodeType.DebuggerStatement)
                {
                    usage |= Usage.EvalContext;
                    continue;
                }

                if (childType == NodeType.FunctionDeclaration)
                {
                    // Its own arguments object, its own eval context, its own State: nothing inside
                    // a nested declaration is this function's business.
                    continue;
                }

                if (childType == NodeType.CallExpression
                    && ((CallExpression) childNode).Callee is Identifier { Name: "eval" })
                {
                    // An over-approximation of the runtime test (JintCallExpression resolves the
                    // callee and compares it against the eval intrinsic), which is the safe
                    // direction: a call site that turns out not to be eval costs a fast lane.
                    usage |= sharesArguments ? Usage.Both : Usage.EvalContext;
                }

                if (!childNode.ChildNodes.IsEmpty())
                {
                    // A nested function has an arguments object of its own, and that is the one its
                    // direct eval names. An arrow has none, so an eval inside it still names ours.
                    Scan(childNode, sharesArguments && childType != NodeType.FunctionExpression, ref usage);
                }
            }
        }
    }

    /// <summary>
    /// Narrows the specification's hasParameterExpressions, true for any initializer or computed key
    /// (https://tc39.es/ecma262/#sec-static-semantics-containsexpression), to the parameter lists that can tell.
    /// </summary>
    /// <remarks>
    /// True costs two environments a call: one for the parameters and one for the body. Sharing one differs only in
    /// what the parameter list, and anything it leaves behind, finds there: the body's var and function names, bound
    /// before the initializers run, and its other declarations, added to it afterwards. So an expression is harmless
    /// when it cannot keep hold of the scope (no function, arrow or class), runs no direct eval and names nothing the
    /// body declares. A getter, conversion or constructor it runs is other code, with a scope of its own. Calls and
    /// assignments count without a closer look. A sloppy direct eval in the body is the caller's to test.
    /// </remarks>
    private static class ParameterScopeAstVisitor
    {
        internal static bool MayObserveBodyScope(IFunction function, HoistingScope hoistingScope, HashSet<Key> functionNames)
        {
            var bodyNames = new HashSet<Key>(functionNames);

            if (hoistingScope._varNames is { } varNames)
            {
                bodyNames.UnionWith(varNames);
            }

            if (hoistingScope._lexicalNames is { } lexicalNames)
            {
                bodyNames.UnionWith(lexicalNames);
            }

            if (hoistingScope._annexBFunctionDeclarations is { } blockFunctions)
            {
                foreach (var blockFunction in blockFunctions)
                {
                    bodyNames.Add(blockFunction.Id!.Name);
                }
            }

            foreach (var parameter in function.Params.AsSpan())
            {
                if (PatternObserves(parameter, bodyNames))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool PatternObserves(Node pattern, HashSet<Key> bodyNames)
        {
            using var nesting = SyntaxNesting.Enter();

            switch (pattern.Type)
            {
                case NodeType.Identifier:
                    // a binding being made, not a reference
                    return false;
                case NodeType.RestElement:
                    return PatternObserves(((RestElement) pattern).Argument, bodyNames);
                case NodeType.AssignmentPattern:
                    var assignmentPattern = (AssignmentPattern) pattern;
                    return PatternObserves(assignmentPattern.Left, bodyNames)
                        || ExpressionObserves(assignmentPattern.Right, bodyNames);
                case NodeType.ArrayPattern:
                    foreach (var element in ((ArrayPattern) pattern).Elements.AsSpan())
                    {
                        if (element is not null && PatternObserves(element, bodyNames))
                        {
                            return true;
                        }
                    }

                    return false;
                case NodeType.ObjectPattern:
                    foreach (var property in ((ObjectPattern) pattern).Properties.AsSpan())
                    {
                        if (property is AssignmentProperty assignmentProperty)
                        {
                            if ((assignmentProperty.Computed && ExpressionObserves(assignmentProperty.Key, bodyNames))
                                || PatternObserves(assignmentProperty.Value, bodyNames))
                            {
                                return true;
                            }
                        }
                        else if (PatternObserves(property, bodyNames))
                        {
                            return true;
                        }
                    }

                    return false;
                default:
                    return true;
            }
        }

        private static bool ExpressionObserves(Node node, HashSet<Key> bodyNames)
        {
            using var nesting = SyntaxNesting.Enter();

            switch (node.Type)
            {
                case NodeType.Identifier:
                    return bodyNames.Contains(((Identifier) node).Name);
                case NodeType.FunctionExpression:
                case NodeType.ArrowFunctionExpression:
                case NodeType.ClassExpression:
                case NodeType.CallExpression:
                case NodeType.AssignmentExpression:
                    return true;
                case NodeType.MetaProperty:
                    // `new.target` and `import.meta` are spelled with identifiers that name no binding
                    return false;
                case NodeType.MemberExpression:
                    var member = (MemberExpression) node;
                    return ExpressionObserves(member.Object, bodyNames)
                        || (member.Computed && ExpressionObserves(member.Property, bodyNames));
                case NodeType.Property:
                    // a key that is not computed is a name, not a reference
                    var objectProperty = (Property) node;
                    return (objectProperty.Computed && ExpressionObserves(objectProperty.Key, bodyNames))
                        || ExpressionObserves(objectProperty.Value, bodyNames);
                default:
                    foreach (var childNode in node.ChildNodes)
                    {
                        if (ExpressionObserves(childNode, bodyNames))
                        {
                            return true;
                        }
                    }

                    return false;
            }
        }
    }

    /// <summary>
    /// Looks for a direct call (`name(...)`) anywhere inside a node tree. Used to detect
    /// recursive functions so they can opt out of the FunctionEnvironment pool. Recurses into
    /// inner functions/classes since the same name in a nested closure is still a self-call
    /// (closure captures the outer binding). False positives are acceptable — the only effect
    /// is that the pool is bypassed for that function, which is the conservative direction.
    /// </summary>
    internal static class SelfCallAstVisitor
    {
        internal static bool ContainsCallTo(Node node, string name)
        {
            using var nesting = SyntaxNesting.Enter();

            foreach (var childNode in node.ChildNodes)
            {
                if (childNode.Type == NodeType.CallExpression
                    && ((CallExpression) childNode).Callee is Identifier id
                    && string.Equals(id.Name, name, StringComparison.Ordinal))
                {
                    return true;
                }

                if (!childNode.ChildNodes.IsEmpty() && ContainsCallTo(childNode, name))
                {
                    return true;
                }
            }

            return false;
        }
    }

    /// <summary>
    /// Checks if a function's per-call environment may escape (be captured by closures).
    /// If true, the environment cannot be pooled/cached for reuse.
    /// </summary>
    internal static class EnvironmentEscapeAstVisitor
    {
        internal static bool MayEscape(IFunction function)
        {
            // Parameter default/pattern expressions can contain closures (and direct eval) too:
            // `function f(a, get = function () { return a; }) { return get; }` — the escaped closure
            // resolves `a` through the call's environment chain, so the environment must not be reused.
            // (MayEscapeWithReferences doesn't need this: a parameter list that creates a function, an arrow or a
            // class, or makes a call, has HasParameterExpressions (ParameterScopeAstVisitor), and no fixed slots.)
            foreach (var parameter in function.Params)
            {
                if (!parameter.ChildNodes.IsEmpty() && MayEscape(parameter))
                {
                    return true;
                }
            }

            var body = function.Body;
            if (IsCapturing(body))
            {
                return true;
            }
            return MayEscape(body);
        }

        /// <summary>
        /// Smarter escape analysis: checks if any closures in the function body actually reference
        /// any of the specified slot variable names. If closures exist but don't reference any slot
        /// variables, the environment can still be safely cached.
        /// </summary>
        internal static bool MayEscapeWithReferences(IFunction function, Key[] slotNames)
        {
            var body = function.Body;

            // A concise body that is itself a direct eval (x => eval(src)) can reach every slot by name and
            // leave a closure over them behind; ClosureReferencesAny below only looks at a node's children.
            if (body.Type == NodeType.CallExpression && ((CallExpression) body).Callee is Identifier { Name: "eval" })
            {
                return true;
            }

            // For concise arrows like x => y => x * y, the body itself is a closure
            if (IsCapturing(body))
            {
                return ClosureReferencesAny(body, slotNames);
            }

            return ScanForCapturingReferences(body, slotNames);
        }

        internal static bool IsCapturing(Node node)
        {
            if (node.Type is NodeType.FunctionDeclaration
                or NodeType.FunctionExpression
                or NodeType.ArrowFunctionExpression
                or NodeType.ClassDeclaration
                or NodeType.ClassExpression
                or NodeType.WithStatement)
            {
                return true;
            }

            // Direct eval() can dynamically create closures that capture the environment
            if (node.Type == NodeType.CallExpression
                && ((CallExpression) node).Callee is Identifier { Name: "eval" })
            {
                return true;
            }

            return false;
        }

        internal static bool MayEscape(Node node)
        {
            using var nesting = SyntaxNesting.Enter();

            foreach (var childNode in node.ChildNodes)
            {
                // Captures the environment — function/class/eval/with create closures over bindings
                if (IsCapturing(childNode))
                {
                    return true;
                }

                // Safe to recurse: IsCapturing already caught function/class/eval/with nodes,
                // so we only recurse into non-capturing nodes (blocks, if/else, loops, etc.)
                if (!childNode.ChildNodes.IsEmpty() && MayEscape(childNode))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Scans the node tree for closures that reference any of the specified slot names.
        /// When a closure is found, its body is searched for identifier references matching slot names.
        /// eval() and with statements always cause escape (dynamic references can't be analyzed).
        /// </summary>
        private static bool ScanForCapturingReferences(Node node, Key[] slotNames)
        {
            using var nesting = SyntaxNesting.Enter();

            foreach (var childNode in node.ChildNodes)
            {
                // eval() and with statement always capture — can't analyze dynamic references
                if (childNode.Type == NodeType.WithStatement)
                {
                    return true;
                }

                if (childNode.Type == NodeType.CallExpression
                    && ((CallExpression) childNode).Callee is Identifier { Name: "eval" })
                {
                    return true;
                }

                // Found a closure — check if it references any slot variables
                if (childNode.Type is NodeType.FunctionDeclaration
                    or NodeType.FunctionExpression
                    or NodeType.ArrowFunctionExpression
                    or NodeType.ClassDeclaration
                    or NodeType.ClassExpression)
                {
                    if (ClosureReferencesAny(childNode, slotNames))
                    {
                        return true;
                    }
                    // Closure doesn't reference any slot vars — skip it
                    continue;
                }

                // Recurse into non-capturing nodes (blocks, if/else, loops, etc.)
                if (!childNode.ChildNodes.IsEmpty() && ScanForCapturingReferences(childNode, slotNames))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Checks if a closure node (function/arrow/class) references any of the specified names.
        /// Walks the entire closure tree looking for matching identifiers, including nested functions
        /// (since they can access outer variables through the scope chain).
        /// </summary>
        private static bool ClosureReferencesAny(Node closureNode, Key[] slotNames)
        {
            using var nesting = SyntaxNesting.Enter();

            foreach (var childNode in closureNode.ChildNodes)
            {
                if (childNode.Type == NodeType.Identifier)
                {
                    var name = ((Identifier) childNode).Name;
                    for (var i = 0; i < slotNames.Length; i++)
                    {
                        if (string.Equals(slotNames[i].Name, name, StringComparison.Ordinal))
                        {
                            return true;
                        }
                    }
                    continue;
                }

                // The call's FunctionEnvironment also carries the this-binding, new.target and the
                // super base — an arrow (transitively) captures those lexically, so a closure whose
                // only dependency is `this`/`new.target`/`super` still pins the environment:
                //   function f(a) { var h = () => this; return h; }
                // Reusing the env would rebind `this` under the escaped arrow. Conservative: any such
                // node in the subtree counts as a reference (a nested non-arrow function's `this` would
                // actually re-bind, but that over-approximation is cheap and always safe).
                if (childNode.Type is NodeType.ThisExpression or NodeType.MetaProperty or NodeType.Super)
                {
                    return true;
                }

                // eval() inside the closure can access any outer variable
                if (childNode.Type == NodeType.CallExpression
                    && ((CallExpression) childNode).Callee is Identifier { Name: "eval" })
                {
                    return true;
                }

                if (!childNode.ChildNodes.IsEmpty() && ClosureReferencesAny(childNode, slotNames))
                {
                    return true;
                }
            }

            return false;
        }
    }
}

/// <summary>
/// What <see cref="JintFunctionDefinition.GetParameterDifference"/> says about a function of two parameters. Immutable, and
/// of no engine, because engines share it.
/// </summary>
internal sealed class ParameterDifference
{
    /// <summary>The function does something else.</summary>
    internal static readonly ParameterDifference None = new(property: null, descending: false);

    internal ParameterDifference(string? property, bool descending)
    {
        Property = property;
        Descending = descending;
    }

    /// <summary>The name in <c>a.name - b.name</c>, or <see langword="null"/> for <c>a - b</c>.</summary>
    internal string? Property { get; }

    /// <summary>Whether the first parameter is subtracted from the second, as in <c>(a, b) => b - a</c>.</summary>
    internal bool Descending { get; }
}
