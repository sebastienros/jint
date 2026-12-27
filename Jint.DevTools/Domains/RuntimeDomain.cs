using System.Buffers;
using System.Text.Json;
using Jint.DevTools.Protocol;
using Jint.DevTools.Protocol.Runtime;
using Jint.DevTools.Session;
using Jint.Native;
using Jint.Runtime;
using Jint.Runtime.Debugger;
using Jint.Runtime.Interop;

namespace Jint.DevTools.Domains;

/// <summary>
/// The <c>Runtime</c> domain: the execution context, evaluation, the handles a client holds values by, and
/// the bindings script calls back through.
/// </summary>
/// <remarks>
/// <para>
/// Every member runs on the engine thread, brought there by <see cref="EngineDispatcher"/>. The one thing it
/// must never do is drain the event loop — that is what the <c>awaitPromise</c> paths attach reactions for
/// rather than waiting.
/// </para>
/// <para>
/// <b>One mapper per attachment.</b> A handle is a promise to keep a value alive until the client releases
/// it, so every identifier this domain mints is billed to this attachment and released when it detaches.
/// The table itself belongs to the target, because the values in it belong to the engine.
/// </para>
/// <para>
/// See <see href="https://chromedevtools.github.io/devtools-protocol/tot/Runtime/"/>.
/// </para>
/// </remarks>
internal sealed partial class RuntimeDomain : RuntimeDomainBase, IBindingListener, ITargetObserver
{
    private readonly DevToolsTarget _target;
    private readonly RemoteObjectMapper _objects;

    private int _exceptionId;

    internal RuntimeDomain(DevToolsTarget target)
    {
        _target = target;
        _objects = new RemoteObjectMapper(target, this);
    }

    /// <summary>
    /// Gets the identifier of the document's default execution context.
    /// </summary>
    /// <remarks>
    /// Chrome numbers page contexts from 1 and so does this -- but the counter is the <i>target's</i>, so a
    /// second document's default context is 2 and never 1 again. That is what makes a client sending back an
    /// identifier from before a navigation distinguishable from one sending the current one, which is the
    /// whole reason the number is not a constant.
    /// </remarks>
    private int MainExecutionContextId => _target.Runtime.ExecutionContextId;

    /// <summary>
    /// Releases everything this attachment holds of the engine: its handles, and its share of every binding.
    /// </summary>
    /// <remarks>
    /// Called from a transport thread, when the client detaches or the connection goes. Neither half touches
    /// the engine — dropping a reference and dropping a subscription both run no script — which is what
    /// makes detaching answerable without a round trip through the mailbox.
    /// </remarks>
    internal void Detach()
    {
        _objects.ReleaseAll();
        _target.Bindings.RemoveAll(this);
    }

    /// <inheritdoc/>
    protected override async ValueTask<EmptyResult> EnableAsync(EmptyParameters parameters, CommandContext context)
    {
        await MarkEnabledAsync(context).ConfigureAwait(false);
        return EmptyResult.Instance;
    }

    /// <inheritdoc/>
    protected override async ValueTask<EmptyResult> DisableAsync(EmptyParameters parameters, CommandContext context)
    {
        await MarkDisabledAsync(context).ConfigureAwait(false);
        return EmptyResult.Instance;
    }

    /// <summary>
    /// Announces the one execution context, which is what a client waits for before it evaluates anything.
    /// </summary>
    /// <remarks>
    /// Replayed on every <c>enable</c> rather than raised once when the context appeared: the context
    /// outlives every session, so a client attaching later would otherwise never hear of it. That is V8's
    /// behaviour too.
    /// </remarks>
    protected override async ValueTask OnEnabledAsync(CommandContext context)
    {
        await EmitAsync(RuntimeEvents.ExecutionContextCreated(DefaultContext()), context.CancellationToken).ConfigureAwait(false);

        // Every alias minted over the document that is running, so a client that enabled after
        // Page.createIsolatedWorld still knows the identifier it was handed is live.
        foreach (var world in _target.Worlds)
        {
            await EmitAsync(RuntimeEvents.ExecutionContextCreated(WorldContext(world)), context.CancellationToken).ConfigureAwait(false);
        }

        await ReplayConsoleAsync(context).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    protected override ValueTask<EmptyResult> RunIfWaitingForDebuggerAsync(EmptyParameters parameters, CommandContext context)
    {
        _target.ReleaseDebuggerWait();
        return new ValueTask<EmptyResult>(EmptyResult.Instance);
    }

    /// <summary>
    /// Empties the journal every attachment replays, and releases the handles minted for what was in it.
    /// </summary>
    /// <remarks>
    /// The journal is the target's, so this discards for every attachment rather than only for the one that
    /// asked. That is what the command means — Chrome's console history is the page's and not the session's
    /// — and it is why a client sends it when a user clears the console.
    /// </remarks>
    protected override ValueTask<EmptyResult> DiscardConsoleEntriesAsync(EmptyParameters parameters, CommandContext context)
    {
        _target.Runtime.Console.Clear(_target.Runtime.RemoteObjects);
        return new ValueTask<EmptyResult>(EmptyResult.Instance);
    }

    /// <summary>
    /// Answers a stable identifier for the engine, which is what a client groups targets sharing a heap by.
    /// </summary>
    /// <remarks>
    /// One engine is one isolate here: engines share nothing, and a <c>JsValue</c> crossing between two of
    /// them is unsupported, so the target's own identifier is exactly as unique as the isolate is.
    /// </remarks>
    protected override ValueTask<GetIsolateIdResponse> GetIsolateIdAsync(EmptyParameters parameters, CommandContext context)
    {
        return new ValueTask<GetIsolateIdResponse>(new GetIsolateIdResponse { Id = _target.TargetId });
    }

    /// <summary>
    /// Answers the process's managed heap, twice, and says so.
    /// </summary>
    /// <remarks>
    /// The protocol asks for a JavaScript heap's used and allocated sizes, and there is no such heap: a
    /// <c>JsValue</c> is a CLR object on the CLR's own garbage-collected heap, shared with the host. What is
    /// answered is <see cref="GC.GetTotalMemory(bool)"/> without forcing a collection, for both figures, and
    /// zero for the two that describe storage a .NET engine does not have separately. A client watching the
    /// number climb across one target is reading something real; a client comparing two targets in one
    /// process is reading the same number twice. <c>engine.Diagnostics.GetMemoryReport()</c> is where a host
    /// gets figures about one engine, and <c>LimitMemory</c> is where it bounds one.
    /// </remarks>
    protected override ValueTask<GetHeapUsageResponse> GetHeapUsageAsync(EmptyParameters parameters, CommandContext context)
    {
        var used = (double) GC.GetTotalMemory(forceFullCollection: false);

        return new ValueTask<GetHeapUsageResponse>(new GetHeapUsageResponse
        {
            UsedSize = used,
            TotalSize = used,
            EmbedderHeapUsedSize = 0,
            BackingStorageSize = 0,
        });
    }

    /// <summary>
    /// Answers the names of the global <c>let</c>, <c>const</c> and <c>class</c> declarations, which is what
    /// the console's completion list is built from.
    /// </summary>
    /// <remarks>
    /// The specification keeps these beside the global object rather than on it, so a client enumerating
    /// <c>globalThis</c> sees the <c>var</c>s and the function declarations and none of these. They come from
    /// <c>engine.Advanced.GetGlobalLexicalNames()</c>, in declaration order, and reading them runs no script:
    /// the names are the environment record's own, and no value is produced for any of them.
    /// </remarks>
    protected override ValueTask<GlobalLexicalScopeNamesResponse> GlobalLexicalScopeNamesAsync(
        GlobalLexicalScopeNamesRequest parameters,
        CommandContext context)
    {
        _target.RequireContext(parameters.ExecutionContextId);

        var names = _target.Runtime.Engine.Advanced.GetGlobalLexicalNames();
        var result = new string[names.Count];
        for (var i = 0; i < result.Length; i++)
        {
            result[i] = names[i];
        }

        return new ValueTask<GlobalLexicalScopeNamesResponse>(new GlobalLexicalScopeNamesResponse { Names = result });
    }

    /// <inheritdoc/>
    protected override ValueTask<EvaluateResponse> EvaluateAsync(EvaluateRequest parameters, CommandContext context)
    {
        _target.RequireContext(parameters.ContextId);
        RefuseSideEffectFreeEvaluation(parameters.ThrowOnSideEffect);

        var request = RemoteObjectRequest.From(parameters.ReturnByValue, parameters.GeneratePreview, parameters.ObjectGroup);

        JsValue value;
        try
        {
            value = Evaluate(parameters.Expression);
        }
        catch (JavaScriptException exception)
        {
            // A compile failure arrives here too: the engine raises a SyntaxError for one, with the
            // location filled in, so there is one path rather than two and neither is a protocol error --
            // the command was well formed and it is the client's expression that was not.
            return new ValueTask<EvaluateResponse>(EvaluateFailure(exception, request));
        }
        catch (Exception exception) when (_target.DescribeExecutionStop(exception) is { } stop)
        {
            return new ValueTask<EvaluateResponse>(Stopped(stop, EvaluateAnswer));
        }

        if (parameters.AwaitPromise == true && value.IsPromise())
        {
            return Settled(value, request, context, EvaluateAnswer);
        }

        return new ValueTask<EvaluateResponse>(Described(value, request, EvaluateAnswer));
    }

    private static readonly Func<RemoteObject, ExceptionDetails?, EvaluateResponse> EvaluateAnswer
        = static (result, details) => new EvaluateResponse { Result = result, ExceptionDetails = details };

    private static readonly Func<RemoteObject, ExceptionDetails?, CallFunctionOnResponse> CallAnswer
        = static (result, details) => new CallFunctionOnResponse { Result = result, ExceptionDetails = details };

    private static readonly Func<RemoteObject, ExceptionDetails?, RunScriptResponse> RunScriptAnswer
        = static (result, details) => new RunScriptResponse { Result = result, ExceptionDetails = details };

    /// <inheritdoc/>
    protected override ValueTask<CallFunctionOnResponse> CallFunctionOnAsync(CallFunctionOnRequest parameters, CommandContext context)
    {
        _target.RequireContext(parameters.ExecutionContextId);
        RefuseSideEffectFreeEvaluation(parameters.ThrowOnSideEffect);

        var engine = _target.Runtime.Engine;

        // The group a client asked for, or the one the receiver already belongs to. Inheriting it is what
        // makes releaseObjectGroup free the handles a client walked to rather than only the one it started
        // from, and it is what V8 does.
        var thisValue = JsValue.Undefined;
        var group = parameters.ObjectGroup;

        if (parameters.ObjectId is { } objectId)
        {
            thisValue = _target.Runtime.RemoteObjects.Resolve(objectId, out var owningGroup);
            group ??= owningGroup;
        }

        var request = RemoteObjectRequest.From(parameters.ReturnByValue, parameters.GeneratePreview, group);

        JsValue function;
        try
        {
            function = Evaluate(_target.Runtime.CompiledScripts.Declaration(parameters.FunctionDeclaration));
        }
        catch (ScriptPreparationException exception)
        {
            return Throw.ServerError<ValueTask<CallFunctionOnResponse>>("Given expression does not evaluate to a function", exception.Message);
        }
        catch (JavaScriptException exception)
        {
            return new ValueTask<CallFunctionOnResponse>(CallFailure(exception, request));
        }
        catch (Exception exception) when (_target.DescribeExecutionStop(exception) is { } stop)
        {
            return new ValueTask<CallFunctionOnResponse>(Stopped(stop, CallAnswer));
        }

        if (!function.IsCallable())
        {
            // Chrome's wording, and the one a client feature-detects a malformed declaration by.
            Throw.ServerError("Given expression does not evaluate to a function");
        }

        var arguments = CallArguments.Resolve(_target, parameters.Arguments);

        JsValue result;
        try
        {
            result = engine.Call(function, thisValue, arguments);
        }
        catch (JavaScriptException exception)
        {
            return new ValueTask<CallFunctionOnResponse>(CallFailure(exception, request));
        }
        catch (Exception exception) when (_target.DescribeExecutionStop(exception) is { } stop)
        {
            // axe.run's synchronous half on a large page is the case that found this (#4619): Playwright and
            // Puppeteer both evaluate through this command, and both surface a thrown error's description.
            return new ValueTask<CallFunctionOnResponse>(Stopped(stop, CallAnswer));
        }

        if (parameters.AwaitPromise == true && result.IsPromise())
        {
            return Settled(result, request, context, CallAnswer);
        }

        return new ValueTask<CallFunctionOnResponse>(Described(result, request, CallAnswer));
    }

    /// <inheritdoc/>
    protected override ValueTask<AwaitPromiseResponse> AwaitPromiseAsync(AwaitPromiseRequest parameters, CommandContext context)
    {
        var promise = _target.Runtime.RemoteObjects.Resolve(parameters.PromiseObjectId, out var group);
        if (!promise.IsPromise())
        {
            // Chrome's wording. A client sends this only for a handle it was told is a promise, so getting
            // here means the two disagree about what the handle is.
            Throw.ServerError("Could not find promise with given id");
        }

        var request = RemoteObjectRequest.From(parameters.ReturnByValue, parameters.GeneratePreview, group);
        return Settled(promise, request, context, static (value, details) => new AwaitPromiseResponse { Result = value, ExceptionDetails = details });
    }

    /// <inheritdoc/>
    /// <remarks>
    /// The front end sends this once per error object it is asked to render — an uncaught exception, an
    /// <c>Error</c> a script logged — to get the frames it draws an expandable stack from. Nothing here
    /// remembers an exception past the command that reported it, and nothing needs to: the details are
    /// reconstructed from the object the handle names, which is also what makes the command work for an
    /// error this server never reported at all.
    /// </remarks>
    protected override ValueTask<GetExceptionDetailsResponse> GetExceptionDetailsAsync(
        GetExceptionDetailsRequest parameters,
        CommandContext context)
    {
        var error = _target.Runtime.RemoteObjects.Resolve(parameters.ErrorObjectId, out _);
        if (!RemoteObjectMapper.IsError(error))
        {
            // Chrome's wording, verbatim: a client feature-detects nothing on it, but a host debugging a
            // handle mix-up reads it.
            Throw.ServerError("errorObjectId is not a JS error object");
        }

        var details = _objects.ErrorDetails(error, NextExceptionId(), MainExecutionContextId, _target.Runtime.Scripts);
        return new ValueTask<GetExceptionDetailsResponse>(new GetExceptionDetailsResponse { ExceptionDetails = details });
    }

    /// <inheritdoc/>
    protected override ValueTask<EmptyResult> ReleaseObjectAsync(ReleaseObjectRequest parameters, CommandContext context)
    {
        // A handle nothing knows about is not an error: a client releasing what it already released, or what
        // a detach took with it, is tidying up, and Chrome answers that with a success too.
        _target.Runtime.RemoteObjects.Release(parameters.ObjectId);
        return new ValueTask<EmptyResult>(EmptyResult.Instance);
    }

    /// <inheritdoc/>
    protected override ValueTask<EmptyResult> ReleaseObjectGroupAsync(ReleaseObjectGroupRequest parameters, CommandContext context)
    {
        _objects.ReleaseGroup(parameters.ObjectGroup);
        return new ValueTask<EmptyResult>(EmptyResult.Instance);
    }

    /// <inheritdoc/>
    protected override ValueTask<CompileScriptResponse> CompileScriptAsync(CompileScriptRequest parameters, CommandContext context)
    {
        _target.RequireContext(parameters.ExecutionContextId);

        Prepared<Acornima.Ast.Script> prepared;
        try
        {
            prepared = Engine.PrepareScript(parameters.Expression, string.IsNullOrEmpty(parameters.SourceURL) ? null : parameters.SourceURL);
        }
        catch (ScriptPreparationException exception)
        {
            // A parse failure is the command's answer rather than a protocol error: the command was well
            // formed and it is the client's source that was not. There is no error *object* to describe,
            // because nothing ran and no realm minted one; the text is what a front end prints.
            return new ValueTask<CompileScriptResponse>(new CompileScriptResponse
            {
                ExceptionDetails = new ExceptionDetails
                {
                    ExceptionId = NextExceptionId(),
                    Text = exception.Message,
                    LineNumber = 0,
                    ColumnNumber = 0,

                    // Through the same mapping every other command publishes a source name under, so a
                    // client that sent a filesystem path is answered the URL a later scriptParsed would
                    // announce rather than a second spelling of one script.
                    Url = string.IsNullOrEmpty(parameters.SourceURL) ? null : ScriptUrl.From(parameters.SourceURL),
                    ExecutionContextId = MainExecutionContextId,
                },
            });
        }

        return new ValueTask<CompileScriptResponse>(new CompileScriptResponse
        {
            // Not persisting is a compile-only syntax check, which is what a client sends it for; Chrome
            // answers that with no identifier rather than with one that addresses nothing.
            ScriptId = parameters.PersistScript ? _target.Runtime.CompiledScripts.Persist(prepared) : null,
        });
    }

    /// <inheritdoc/>
    protected override ValueTask<RunScriptResponse> RunScriptAsync(RunScriptRequest parameters, CommandContext context)
    {
        _target.RequireContext(parameters.ExecutionContextId);

        if (!_target.Runtime.CompiledScripts.TryGetPersisted(parameters.ScriptId, out var prepared))
        {
            // Chrome's wording for a script identifier that names nothing.
            Throw.ServerError("No script with given id");
        }

        var request = RemoteObjectRequest.From(parameters.ReturnByValue, parameters.GeneratePreview, parameters.ObjectGroup);

        JsValue value;
        try
        {
            value = _target.Runtime.Engine.Evaluate(prepared);
        }
        catch (JavaScriptException exception)
        {
            return new ValueTask<RunScriptResponse>(new RunScriptResponse
            {
                Result = _objects.Describe(exception.Error, Thrown(request, exception.Error)),
                ExceptionDetails = _objects.Exception(exception, NextExceptionId(), MainExecutionContextId),
            });
        }
        catch (Exception exception) when (_target.DescribeExecutionStop(exception) is { } stop)
        {
            return new ValueTask<RunScriptResponse>(Stopped(stop, RunScriptAnswer));
        }

        if (parameters.AwaitPromise == true && value.IsPromise())
        {
            return Settled(value, request, context, RunScriptAnswer);
        }

        return new ValueTask<RunScriptResponse>(Described(value, request, RunScriptAnswer));
    }

    /// <inheritdoc/>
    protected override ValueTask<EmptyResult> AddBindingAsync(AddBindingRequest parameters, CommandContext context)
    {
        _target.RequireContext(parameters.ExecutionContextId);

        // executionContextName is deliberately not checked against anything. It names an isolated world, and
        // an engine target has one context and no worlds; a client that asked for a named one gets the one
        // there is, because a binding it cannot call would fail silently in the page rather than loudly here.
        _target.Bindings.Add(_target.Runtime.Engine, parameters.Name, this);

        return new ValueTask<EmptyResult>(EmptyResult.Instance);
    }

    /// <inheritdoc/>
    protected override ValueTask<EmptyResult> RemoveBindingAsync(RemoveBindingRequest parameters, CommandContext context)
    {
        _target.Bindings.Remove(_target.Runtime.Engine, parameters.Name, this);

        return new ValueTask<EmptyResult>(EmptyResult.Instance);
    }

    /// <summary>
    /// Answers the success a client expects, and formats nothing differently.
    /// </summary>
    /// <remarks>
    /// A custom formatter is a page's own <c>devtoolsFormatters</c> global, which an engine target has no
    /// document to carry. Refusing would tell the DevTools front end that the target is broken; the honest
    /// answer is that the switch is on and nothing on this target reads it.
    /// </remarks>
    protected override ValueTask<EmptyResult> SetCustomObjectFormatterEnabledAsync(SetCustomObjectFormatterEnabledRequest parameters, CommandContext context)
    {
        return new ValueTask<EmptyResult>(EmptyResult.Instance);
    }

    /// <summary>
    /// Answers the success a client expects, and captures no differently.
    /// </summary>
    /// <remarks>
    /// The stacks this package reports come from the engine's own capture, whose depth is the engine's
    /// setting rather than a per-session one.
    /// </remarks>
    protected override ValueTask<EmptyResult> SetMaxCallStackSizeToCaptureAsync(SetMaxCallStackSizeToCaptureRequest parameters, CommandContext context)
    {
        return new ValueTask<EmptyResult>(EmptyResult.Instance);
    }

    /// <inheritdoc/>
    void IBindingListener.BindingCalled(string name, string payload)
    {
        EmitDetached(RuntimeEvents.BindingCalled(new BindingCalledEvent
        {
            Name = name,
            Payload = payload,
            ExecutionContextId = MainExecutionContextId,
        }));
    }

    /// <summary>
    /// Evaluates an expression where the engine currently is: at the top of the paused call stack, or at the
    /// top level when nothing is paused.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>A paused engine may not be given a new script to run.</b> <c>Engine.Evaluate</c> is
    /// a public entry, and the engine is suspended part-way through a statement of something else;
    /// <c>DebugHandler.Evaluate</c> is the path built for exactly this, running the expression in the active
    /// execution context — which is what makes a console expression see the locals a client is looking at.
    /// </para>
    /// <para>
    /// The debugger wraps whatever the expression threw in a <c>DebugEvaluationException</c>, and a client
    /// asked about the JavaScript rather than about the wrapper, so the inner failure is what comes back.
    /// </para>
    /// </remarks>
    private JsValue Evaluate(string expression)
    {
        if (!_target.IsPaused)
        {
            var engine = _target.Runtime.Engine;
            // A large expression is an automation client's injected script, sent to every page it opens.
            if (expression.Length >= PreparedScriptCache.MinimumLength && PreparedScriptCache.Suits(engine.Options))
            {
                Prepared<Acornima.Ast.Script> prepared;
                try
                {
                    prepared = PreparedScriptCache.GetOrPrepare(expression, null, 0, engine.Options.Strict, engine.Options.RetainFunctionSourceText);
                }
                catch (ScriptPreparationException)
                {
                    // The engine's own parse reports the SyntaxError the way an evaluation always has.
                    return engine.Evaluate(expression);
                }

                return engine.Evaluate(prepared);
            }

            return engine.Evaluate(expression);
        }

        try
        {
            return _target.Runtime.Engine.Debugger.Evaluate(expression);
        }
        catch (DebugEvaluationException exception)
        {
            throw Unwrap(exception);
        }
    }

    /// <inheritdoc cref="Evaluate(System.String)"/>
    private JsValue Evaluate(in Prepared<Acornima.Ast.Script> prepared)
    {
        if (!_target.IsPaused)
        {
            return _target.Runtime.Engine.Evaluate(prepared);
        }

        try
        {
            return _target.Runtime.Engine.Debugger.Evaluate(prepared);
        }
        catch (DebugEvaluationException exception)
        {
            throw Unwrap(exception);
        }
    }

    /// <summary>
    /// The failure a client asked about, out of the debugger's wrapper.
    /// </summary>
    /// <remarks>
    /// A parse failure comes out as the parse failure, so <c>Runtime.evaluate</c> of a malformed expression
    /// answers the same shape whether or not the engine happened to be paused.
    /// </remarks>
    private static Exception Unwrap(DebugEvaluationException exception)
    {
        return exception.InnerException switch
        {
            JavaScriptException javaScript => javaScript,
            Acornima.ParseErrorException parse => new ProtocolException(parse.Message, parse),
            _ => new ProtocolException(exception.Message, exception),
        };
    }

    /// <summary>
    /// Answers when the promise settles, by attaching reactions to it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Never by draining.</b> This runs inside an event-loop job and the pump's re-entrancy guard forbids
    /// a nested drain, so the command completes from the job that runs the reaction — on this same thread,
    /// with the value still in the engine's hands. What crosses back afterwards is a finished record.
    /// </para>
    /// <para>
    /// <b>A paused engine settles nothing</b>, because settling means running a reaction and the engine is
    /// stopped inside a statement of something else. Attaching one would answer the command only after the
    /// resume — long after the client stopped waiting — so the promise is described as it stands, pending,
    /// and the client can ask again once it has resumed.
    /// </para>
    /// </remarks>
    private ValueTask<TResponse> Settled<TResponse>(
        JsValue promise,
        RemoteObjectRequest request,
        CommandContext context,
        Func<RemoteObject, ExceptionDetails?, TResponse> build)
    {
        if (_target.IsPaused)
        {
            return new ValueTask<TResponse>(build(_objects.Describe(promise, request), null));
        }

        var engine = _target.Runtime.Engine;
        var then = promise.Get("then");
        if (!then.IsCallable())
        {
            return new ValueTask<TResponse>(build(_objects.Describe(promise, request), null));
        }

        var completion = new TaskCompletionSource<TResponse>(TaskCreationOptions.RunContinuationsAsynchronously);

        // Both reactions catch everything, and that is not defensive noise: they run as event-loop jobs, so
        // anything they let escape erupts out of the host's own pump. Describing the settled value can fail
        // -- a by-value result the protocol has no form for is a refusal -- and the client is what should
        // hear about it.
        var onFulfilled = ClrFunction.CreateBuiltIn(engine, "", (_, arguments) =>
        {
            try
            {
                var result = arguments.Length > 0 ? arguments[0] : JsValue.Undefined;
                completion.TrySetResult(build(_objects.Describe(result, request), null));
            }
            catch (Exception exception) when (_target.DescribeExecutionStop(exception) is { } stop)
            {
                completion.TrySetResult(Stopped(stop, build));
            }
            catch (Exception exception)
            {
                completion.TrySetException(exception);
            }

            return JsValue.Undefined;
        });

        var onRejected = ClrFunction.CreateBuiltIn(engine, "", (_, arguments) =>
        {
            try
            {
                var reason = arguments.Length > 0 ? arguments[0] : JsValue.Undefined;
                var details = _objects.Rejection(reason, NextExceptionId(), MainExecutionContextId);
                completion.TrySetResult(build(_objects.Describe(reason, Thrown(request, reason)), details));
            }
            catch (Exception exception) when (_target.DescribeExecutionStop(exception) is { } stop)
            {
                // Rendering the reason reads its `stack`, which may be a getter, inside the same turn.
                completion.TrySetResult(Stopped(stop, build));
            }
            catch (Exception exception)
            {
                completion.TrySetException(exception);
            }

            return JsValue.Undefined;
        });

        engine.Call(then, promise, [onFulfilled, onRejected]);

        // From here the answer depends on a reaction this engine runs, which is what lifts the command
        // timeout off it and what has the mailbox answer it when the engine is replaced (#4590) -- or when an
        // execution limit stops the turn the reaction was queued in (#4619).
        context.MarkAwaitingScript(stop => completion.TrySetResult(Stopped(stop, build)));
        _target.EndWithPendingWork(
            completion,
            (wait, exception) => wait.TrySetResult(Stopped(_target.DescribeExecutionStop(exception) ?? exception.Message, build)));

        // A client that has gone away reads no answer. Its wait ends with it, because the target may stay for long and
        // keeps every command that waits.
        var clientGone = context.CancellationToken.Register(
            static wait => ((TaskCompletionSource<TResponse>) wait!).TrySetCanceled(CancellationToken.None),
            completion);
        _ = completion.Task.ContinueWith(
            static (_, registration) => ((CancellationTokenRegistration) registration!).Dispose(),
            clientGone,
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
        return new ValueTask<TResponse>(completion.Task);
    }

    /// <summary>
    /// Describes a command's value, or answers the execution stop that describing it ran into.
    /// </summary>
    /// <remarks>
    /// <c>returnByValue</c> is <c>JSON.stringify</c>, so a <c>toJSON</c> or a getter runs inside the same turn
    /// the evaluation did and can spend the rest of its budget.
    /// </remarks>
    private TResponse Described<TResponse>(JsValue value, in RemoteObjectRequest request, Func<RemoteObject, ExceptionDetails?, TResponse> build)
    {
        try
        {
            return build(_objects.Describe(value, request), null);
        }
        catch (Exception exception) when (_target.DescribeExecutionStop(exception) is { } stop)
        {
            return Stopped(stop, build);
        }
    }

    /// <summary>
    /// Answers an evaluation an execution limit stopped, as a thrown <c>Error</c> whose message names the limit.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>A thrown error, not a protocol error, because that is what a client shows.</b> Playwright turns any
    /// <c>-32000</c> out of an evaluation into "Execution context was destroyed, most likely because of a
    /// navigation" and Puppeteer into a protocol error naming the method; both report an exception's
    /// <c>description</c> as the evaluation's error. The context is not destroyed — the limit ended one
    /// script, and the next command runs in the same document.
    /// </para>
    /// <para>
    /// <b>The error object is described, not made.</b> The engine has just been stopped inside the turn that ran
    /// out, so nothing is allocated in it; the remote object carries no <c>objectId</c>, which is what a client
    /// is handed for a value it cannot ask about again.
    /// </para>
    /// </remarks>
    private TResponse Stopped<TResponse>(string stop, Func<RemoteObject, ExceptionDetails?, TResponse> build)
    {
        var error = new RemoteObject
        {
            Type = RemoteObjectTypeValues.Object,
            Subtype = RemoteObjectSubtypeValues.Error,
            ClassName = "Error",
            Description = "Error: " + stop,
        };

        return build(error, new ExceptionDetails
        {
            ExceptionId = NextExceptionId(),
            Text = "Uncaught",
            LineNumber = 0,
            ColumnNumber = 0,
            ExecutionContextId = MainExecutionContextId,
            Exception = error,
        });
    }

    private EvaluateResponse EvaluateFailure(JavaScriptException exception, in RemoteObjectRequest request)
    {
        // The protocol wants both: the details a client renders in its console, and the thrown value itself
        // as the command's result, which is what a client inspects.
        return new EvaluateResponse
        {
            Result = _objects.Describe(exception.Error, Thrown(request, exception.Error)),
            ExceptionDetails = _objects.Exception(exception, NextExceptionId(), MainExecutionContextId),
        };
    }

    private CallFunctionOnResponse CallFailure(JavaScriptException exception, in RemoteObjectRequest request)
    {
        return new CallFunctionOnResponse
        {
            Result = _objects.Describe(exception.Error, Thrown(request, exception.Error)),
            ExceptionDetails = _objects.Exception(exception, NextExceptionId(), MainExecutionContextId),
        };
    }

    /// <summary>
    /// What a thrown value is described as. A client that asked for the <i>result</i> by value did not ask
    /// for the error object by value, and an error has no useful JSON form; it gets a handle instead.
    /// </summary>
    private static RemoteObjectRequest Thrown(in RemoteObjectRequest request, JsValue thrown)
    {
        return thrown.IsObject()
            ? request with { ByValue = false, Addressable = true }
            : request;
    }

    private int NextExceptionId() => ++_exceptionId;

    /// <summary>The document's own context, as every client waits to be told about it.</summary>
    /// <remarks>
    /// <c>frameId</c> is the target's own identifier, which is what a page target's main frame is named by:
    /// a client matches the frame it navigated against the context it evaluates in, and the two have to be
    /// the same string. An engine target has no document, so it has no name to give -- Chrome sends the
    /// empty string on a Node target and clients read it as opaque.
    /// </remarks>
    private ExecutionContextCreatedEvent DefaultContext() => new()
    {
        Context = new ExecutionContextDescription
        {
            Id = MainExecutionContextId,
            Origin = _target.Url,
            Name = "",
            UniqueId = _target.Runtime.UniqueContextId,
            AuxData = AuxData(isDefault: true, "default", _target.TargetId, name: null),
        },
    };

    /// <summary>One isolated world, which is an alias for the document's own realm under a name.</summary>
    private ExecutionContextCreatedEvent WorldContext(TargetWorld world) => new()
    {
        Context = new ExecutionContextDescription
        {
            Id = world.Id,
            Origin = _target.Url,
            Name = world.Name,
            UniqueId = world.UniqueId,
            AuxData = AuxData(isDefault: false, "isolated", _target.TargetId, world.Name),
        },
    };

    /// <summary>
    /// The <c>auxData</c> a client reads to tell a page's own context from a world it asked for.
    /// </summary>
    /// <remarks>
    /// Written rather than serialized from a record because the protocol types it as <c>any</c>: it is a bag
    /// whose shape is the embedder's, and Chrome's shape is the one every client parses.
    /// </remarks>
    private static JsonElement AuxData(bool isDefault, string type, string frameId, string? name)
    {
        var buffer = new ArrayBufferWriter<byte>(128);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteBoolean("isDefault", isDefault);
            writer.WriteString("type", type);
            writer.WriteString("frameId", frameId);

            if (!string.IsNullOrEmpty(name))
            {
                writer.WriteString("name", name);
            }

            writer.WriteEndObject();
        }

        using var document = JsonDocument.Parse(buffer.WrittenMemory);
        return document.RootElement.Clone();
    }
}
