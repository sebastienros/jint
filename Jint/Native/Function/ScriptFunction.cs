using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Threading;
using Jint.Native.Object;
using Jint.Native.Promise;
using Jint.Pooling;
using Jint.Runtime;
using Jint.Runtime.CallStack;
using Jint.Runtime.Descriptors;
using Jint.Runtime.Environments;
using Jint.Runtime.Interpreter;
using Jint.Runtime.Interpreter.Expressions;
using Environment = Jint.Runtime.Environments.Environment;

namespace Jint.Native.Function;

public sealed class ScriptFunction : Function, IConstructor
{
    internal bool _isClassConstructor;

    // Whether this function's code is strict, resolved once at creation. Normally that is a static
    // property of the AST: the parser marks the FunctionBody, propagating an enclosing "use strict"
    // into every nested function. An arrow function with a *concise* (expression) body has no
    // FunctionBody node to carry the mark, yet is still strict when it appears in strict code
    // (https://tc39.es/ecma262/#sec-strict-mode-code), so JintArrowFunctionExpression ORs in the
    // strictness of the running context it was created from.
    internal bool _strict;

    // Which of the own restricted properties "arguments" and "caller" the function has: both for a function that is not
    // strict, an arrow function, a generator or async, until they are deleted or the function becomes a method. Their
    // descriptors are made when somebody asks for one, so a plain function allocates neither them nor a property
    // dictionary. One that was deleted and is defined again goes to the dictionary. Enumeration order: length, name,
    // prototype, arguments, caller.
    private RestrictedProperties _restrictedProperties;

    // What only few functions have: constructors, classes, and a function whose restricted properties were read.
    private RareState? _rare;

    // Reuse cache for this function's call environments, populated on a pool-eligible call's return.
    // Interpreted via State.IsDirectRecursive: a FunctionEnvironment (the next call reuses it directly)
    // for ordinary functions, or a RecursiveEnvPool for direct-recursive ones. Held per function instance
    // (thus per engine) rather than on the shared JintFunctionDefinition.State so a prepared script reused
    // across engines never pins an engine via a cached environment (issue #2560). The cleared slot array is
    // parked on the definition (JintFunctionDefinition.ParkSlots), which all instances of it share.
    internal object? _envReuse;

    // A constructor's first CtorShapePromoteThreshold instances build dictionaries; see RareState.CtorShaped.
    private const int CtorShapePromoteThreshold = 16;

    /// <summary>
    /// http://www.ecma-international.org/ecma-262/5.1/#sec-13.2
    /// </summary>
    public ScriptFunction(
        Engine engine,
        IFunction functionDeclaration,
        bool strict,
        ObjectInstance? proto = null)
        : this(
            engine,
            new JintFunctionDefinition(functionDeclaration),
            JintEnvironment.NewDeclarativeEnvironment(engine, engine.ExecutionContext.LexicalEnvironment),
            strict ? FunctionThisMode.Strict : FunctionThisMode.Global,
            proto)
    {
    }

    internal ScriptFunction(
        Engine engine,
        JintFunctionDefinition function,
        Environment env,
        FunctionThisMode thisMode,
        ObjectInstance? proto = null)
        : base(engine, engine.Realm, function, env, thisMode)
    {
        _prototype = proto ?? _engine.Realm.Intrinsics.Function.PrototypeObject;
        // The own "length" property exists from birth; its descriptor is materialized lazily
        // from the definition on first read (see Function._pendingDescriptor).
        _length = _pendingDescriptor;
        _strict = function.Strict || thisMode == FunctionThisMode.Strict;

        if (!function.Strict
            && function.Function is not ArrowFunctionExpression
            && !function.Function.Generator
            && !function.Function.Async)
        {
            _restrictedProperties = RestrictedProperties.Arguments | RestrictedProperties.Caller;
        }
    }

    [Flags]
    private enum RestrictedProperties : byte
    {
        None = 0,
        Arguments = 1,
        Caller = 2,
    }

    /// <summary>
    /// The state of a function that few functions have. It is one object, created on demand, so that the many closures
    /// without any of it stay small.
    /// </summary>
    private sealed class RareState
    {
        // See TryGetRestrictedOwnProperty.
        internal PropertyDescriptor? ArgumentsDescriptor;
        internal PropertyDescriptor? CallerDescriptor;

        internal JsValue? ClassFieldInitializerName;
        internal List<PrivateElement>? PrivateMethods;
        internal List<ClassFieldDefinition>? Fields;

        // Allocation-site feedback for shaping `new T()` instances. A constructor's first
        // CtorShapePromoteThreshold instances build dictionaries (so a constructor called once or twice — the
        // overwhelming norm, e.g. across the Test262 suite — never grows the shared per-prototype transition
        // tree); once it proves "hot" it is promoted to shape mode so repeated `new T()` with a stable layout
        // reuse one interned hidden class. CtorEmptyShape caches the prototype's empty root to avoid a
        // per-construct lookup (revalidated when .prototype is reassigned).
        internal bool CtorShaped;

        // Static eligibility verdict for this function instance: 0 = not yet analyzed, 1 = eligible
        // (body statically clean AND every class field name shape-compatible), 2 = ineligible. Provably
        // clean constructors skip the sampling window and shape from instance #3 — a short-lived engine
        // constructing 3-15 instances of each type otherwise never promotes — while instances #1 and #2
        // stay on the dictionary path: the shared per-prototype transition tree only pays off from about
        // three instances of a layout, so constructors of unrepeated layouts intern no shape state at
        // all. Combines the AST-pure State.CtorBodyShapeEligibility with the per-function class-fields
        // check; the combined verdict cannot live on the shared State because the shared
        // empty-constructor AST serves classes with different fields.
        internal byte CtorStaticEligibility;
        internal int CtorSampleCount;
        internal Shape? CtorEmptyShape;
        internal ObjectInstance? CtorEmptyShapeProto;
    }

    private RareState Rare => _rare ??= new RareState();

    /// <summary>
    /// The name of the class field whose initializer this function is, or <see langword="null"/>.
    /// </summary>
    internal JsValue? ClassFieldInitializerName
    {
        get => _rare?.ClassFieldInitializerName;
        set => Rare.ClassFieldInitializerName = value;
    }

    /// <summary>
    /// [[PrivateMethods]] of a class constructor; <see langword="null"/> for an ordinary function.
    /// </summary>
    internal List<PrivateElement>? PrivateMethods => _rare?.PrivateMethods;

    /// <summary>
    /// [[Fields]] of a class constructor; <see langword="null"/> for an ordinary function.
    /// </summary>
    internal List<ClassFieldDefinition>? Fields => _rare?.Fields;

    /// <summary>
    /// Gives a class constructor both its lists, even when they are empty. A class whose decorators added instance
    /// initializers keeps its fields in its private-methods list, a <see cref="DecoratedInstanceElements"/>, and has no
    /// fields list: <see cref="ObjectInstance.InitializeInstanceElements"/> relies on all three.
    /// </summary>
    internal void SetInstanceElements(List<PrivateElement> privateMethods, List<ClassFieldDefinition>? fields)
    {
        var rare = Rare;
        rare.PrivateMethods = privateMethods;
        rare.Fields = fields;
    }

    internal bool HasOwnArguments => (_restrictedProperties & RestrictedProperties.Arguments) != RestrictedProperties.None;

    internal bool HasOwnCaller => (_restrictedProperties & RestrictedProperties.Caller) != RestrictedProperties.None;

    /// <summary>
    /// Which own restricted property <paramref name="property"/> names, if the function has it.
    /// </summary>
    private RestrictedProperties FindRestrictedOwnProperty(JsValue property)
    {
        if (_restrictedProperties == RestrictedProperties.None)
        {
            return RestrictedProperties.None;
        }

        if (HasOwnArguments && CommonProperties.Arguments.Equals(property))
        {
            return RestrictedProperties.Arguments;
        }

        return HasOwnCaller && CommonProperties.Caller.Equals(property) ? RestrictedProperties.Caller : RestrictedProperties.None;
    }

    /// <summary>
    /// The descriptor of an own restricted property, which the first read makes.
    /// </summary>
    internal bool TryGetRestrictedOwnProperty(JsValue property, [NotNullWhen(true)] out PropertyDescriptor? descriptor)
    {
        switch (FindRestrictedOwnProperty(property))
        {
            case RestrictedProperties.Arguments:
                // A plain data property holding null, which is what a browser answers for a function that is not
                // currently executing. %ThrowTypeError% belongs on Function.prototype — where AddRestrictedFunctionProperties
                // puts it, and where a *strict* function's read still lands; a thrower on the own property is reachable by
                // a read no browser makes throw. Real code walks it:
                // Object.getOwnPropertyNames(fn).reduce((acc, k) => (acc[k] = fn[k], acc), {}) is how a Flux-era
                // library copies a store's statics, and its skip-list is built from a *strict* function, which has no
                // own "arguments" to list — so the copy reads it off every sloppy one it is given.
                descriptor = Rare.ArgumentsDescriptor ??= new PropertyDescriptor(Null, PropertyFlag.Configurable);
                return true;

            case RestrictedProperties.Caller:
                // Deliberately undefined rather than the null a browser answers: undefined is test262's sentinel for
                // "this implementation does not offer the caller extension" (language/arguments-object/10.6-13-a-2 and
                // -3), and the alternative is a value the suite then requires to be callable.
                descriptor = Rare.CallerDescriptor ??= new PropertyDescriptor(Undefined, PropertyFlag.Configurable);
                return true;

            default:
                descriptor = null;
                return false;
        }
    }

    /// <summary>
    /// Stores a replacement descriptor for an own restricted property. Returns false when the function does not have it
    /// (never had it, or it was deleted), in which case the caller stores it in the property dictionary, which puts a
    /// resurrected property at the end of the key order.
    /// </summary>
    internal bool TrySetRestrictedOwnProperty(JsValue property, PropertyDescriptor desc)
    {
        switch (FindRestrictedOwnProperty(property))
        {
            case RestrictedProperties.Arguments:
                Rare.ArgumentsDescriptor = desc;
                return true;

            case RestrictedProperties.Caller:
                Rare.CallerDescriptor = desc;
                return true;

            default:
                return false;
        }
    }

    internal void RemoveRestrictedOwnProperty(JsValue property)
        => _restrictedProperties &= ~FindRestrictedOwnProperty(property);

    /// <summary>
    /// https://tc39.es/ecma262/#sec-ecmascript-function-objects-call-thisargument-argumentslist
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    protected internal override JsValue Call(JsValue thisObject, JsCallArguments arguments)
    {
        // Deliberately the first statement, and deliberately here rather than at the call expression.
        // A call expression is only one of the routes into a function body — `new`, an accessor, a
        // valueOf/toString coercion, a Proxy trap and a host Invoke all reach one without evaluating a
        // CallExpression, and every one of those recursions ends as a native stack overflow when the
        // only probe in the engine is the call expression's. Being first also keeps it outside the
        // try/finally in CallOnce: a throw from inside it must not reach a finally that pops an
        // execution context this frame never pushed. On unless the host explicitly disables
        // Options.Constraints.StackOverflowGuard; what is left here is one branch on a cached bool —
        // see StackGuard.MayStayOnCurrentStack.
        //
        // The probe belongs on the entry points that add a native frame, which is why it is here and in
        // CallWithStackFrame rather than inside CallOnce: ContinueTailCalls re-enters CallOnce and
        // CallCore from a loop, and a trampolined tail call consumes no stack to probe for.
        if (!_engine._stackGuard.MayStayOnCurrentStack())
        {
            return CallOnEmptyStack(thisObject, arguments, ownsFrame: false);
        }

        var result = CallOnce(thisObject, arguments);
        return result is TailCallRequest ? ContinueTailCalls(result, ownsFrame: false) : result;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal JsValue CallWithStackFrame(JsValue thisObject, JsCallArguments arguments)
    {
        if (!_engine._stackGuard.MayStayOnCurrentStack())
        {
            return CallOnEmptyStack(thisObject, arguments, ownsFrame: true);
        }

        var result = CallOnce(thisObject, arguments);
        return result is TailCallRequest ? ContinueTailCalls(result, ownsFrame: true) : result;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private JsValue CallOnEmptyStack(JsValue thisObject, JsCallArguments arguments, bool ownsFrame)
        => _engine._stackGuard.RunOnEmptyStack(static call =>
        {
            var result = call.Function.CallOnce(call.ThisObject, call.Arguments);
            return result is TailCallRequest ? call.Function.ContinueTailCalls(result, call.OwnsFrame) : result;
        }, (Function: this, ThisObject: thisObject, Arguments: arguments, OwnsFrame: ownsFrame));

    /// <summary>
    /// Builds the function's State on its first call. Analysing the body is part of the call, so a body too deep for
    /// the stack fails as a <c>RangeError</c> the caller can catch, and an async function rejects its promise with it,
    /// as it does with any throw from its body. Returns the State, or that rejected promise: one object rather than an
    /// out parameter, so that <see cref="CallOnce"/>'s frame gains no address-taken local to clear on every call.
    /// See <see cref="SyntaxNesting"/>.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private object InitializeDefinitionForCall()
    {
        var definition = _functionDefinition!;
        if (definition.Function is not { Async: true, Generator: false })
        {
            return definition.InitializeOrThrowRangeError(_realm);
        }

        try
        {
            return definition.Initialize();
        }
        catch (ScriptPreparationException exception) when (SyntaxNesting.IsTooDeep(exception))
        {
            // Nothing runs in here: a catch block runs on top of the frames of the walk that threw, and only
            // leaving it gives their stack back.
        }

        var promiseCapability = PromiseConstructor.NewPromiseCapability(_engine, _realm.Intrinsics.Promise);
        promiseCapability.Reject(SyntaxNesting.CreateRangeError(_realm));
        return promiseCapability.PromiseInstance;
    }

    /// <summary>
    /// The State, built if need be, for a call site that only wants it to choose a faster lane; <see langword="null"/>
    /// when the body is too deep for the stack to analyse, which the call itself then reports.
    /// </summary>
    internal JintFunctionDefinition.State? TryInitializeDefinition()
    {
        var state = _functionDefinition!.BuiltState;
        if (state is not null)
        {
            return state;
        }

        try
        {
            return _functionDefinition.Initialize();
        }
        catch (ScriptPreparationException exception) when (SyntaxNesting.IsTooDeep(exception))
        {
            return null;
        }
    }

    /// <summary>
    /// The State with which <see cref="CallFromRegisters"/> can run this function, or <see langword="null"/> when only
    /// <see cref="Call"/> can. This is the one place that decides it. The answer holds for the life of the function, so
    /// a caller may keep it: the State is on the immutable syntax tree, and neither a class constructor nor the debug
    /// mode of an engine changes.
    /// </summary>
    internal JintFunctionDefinition.State? GetRegisterCallState()
        => !_engine._isDebugMode && !_isClassConstructor && TryInitializeDefinition() is { SupportsRegisterCall: true } state
            ? state
            : null;

    private JsValue CallOnce(JsValue thisObject, JsCallArguments arguments)
    {
        var state = _functionDefinition!.BuiltState;
        if (state is null)
        {
            var initialized = InitializeDefinitionForCall();
            if (initialized is not JintFunctionDefinition.State built)
            {
                return (JsValue) initialized;
            }

            state = built;
        }

        var strict = _strict;
        _functionDefinition.EnsureTailCallMarkers(state, strict);

        // Env-less leaf call: no bindings to create, no this/arguments/new.target route, no
        // closures — the callee FunctionEnvironment would exist only as a chain pointer, so the
        // frame runs against the captured environment directly. `arguments` are intentionally
        // ignored (0 params, no arguments object). Strictness rides on the pushed execution
        // context (set in CallLeaf), so no separate scope is needed here.
        if (state.SupportsLeafCall && !_engine._isDebugMode && !_isClassConstructor)
        {
            return CallLeaf(strict);
        }

        // Fixed-slot synchronous call: shares its whole body with the register-argument entry point
        // (CallFromRegisters) through CallCore, which the ArrayArguments source specializes back to
        // reading this very array. Disjoint from the leaf arm above — SupportsLeafCall requires
        // CanUseEmptyFDI (no slots at all) while SupportsRegisterCall requires CanUseFastFDI (at
        // least one). Anything else falls through to the general arm below unchanged.
        if (state.SupportsRegisterCall && !_engine._isDebugMode && !_isClassConstructor)
        {
            return CallCore(thisObject, new ArrayArguments(arguments), state);
        }

        FunctionEnvironment? localEnv = null;
        Exception? abrupt = null;
        var environmentIsReusable = EnvironmentIsReusableWhenInterrupted(state);

        try
        {
            localEnv = PrepareForOrdinaryCall(Undefined, state, strict);

            if (_isClassConstructor)
            {
                Throw.TypeError(_realm, ClassConstructorWithoutNewMessage());
            }

            // Bodies that provably never resolve this/super/new.target leave the this-binding
            // Uninitialized (any missed route throws via GetThisBinding rather than silently
            // observing a wrong value). The debugger reads the binding through CallFrame.This,
            // so debug mode always binds.
            if (!state.CanSkipThisBinding || _engine._isDebugMode)
            {
                OrdinaryCallBindThis(localEnv, thisObject);
            }

            // actual call
            var context = _engine._evaluationContext;

            Completion result;
            try
            {
                result = _functionDefinition.EvaluateBody(context, this, arguments, state);
            }
            catch (Exception e) when (IsRaisedByExpressionBody(e, ref abrupt))
            {
                result = Completion.Empty();
            }

            if (abrupt is not null)
            {
                RaiseFromExpressionBody(context, abrupt);
            }

            environmentIsReusable = state.EnvironmentIsReusable(_engine);

            // For async functions/generators, DisposeResources is deferred to when
            // the body truly completes (AsyncBlockStart/AsyncFunctionResume).
            // Calling it here would dispose too early (before awaits complete).
            if (!_functionDefinition.Function.Async)
            {
                result = DisposeBodyResources(localEnv, state, result);
            }

            if (result.Type == CompletionType.Throw)
            {
                Throw.JavaScriptException(_engine, result.Value, in result);
            }

            // The DebugHandler needs the current execution context before the return for stepping through the return point
            if (context.DebugMode)
            {
                // We don't have a statement, but we still need a Location for debuggers. DebugHandler will infer one from
                // the function body:
                _engine.Debugger.OnReturnPoint(
                    _functionDefinition.Function.Body,
                    result.Type == CompletionType.Normal ? Undefined : result.Value
                );
            }

            if (result.Type == CompletionType.Return)
            {
                return result.Value;
            }
        }
        finally
        {
            if (localEnv is not null)
            {
                ReturnOrAbandonEnvironment(localEnv, state, environmentIsReusable);
            }
            _engine.LeaveExecutionContext();
        }

        return Undefined;
    }

    /// <summary>
    /// The exception filter around the body of a call. An arrow function whose body is an expression has no statement list
    /// that says where a throw was while the function is still on the call stack, so the call does it. It costs next to
    /// nothing there until something is thrown, unlike a method with a catch around the expression.
    /// https://tc39.es/ecma262/#sec-runtime-semantics-evaluateconcisebody
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private bool IsRaisedByExpressionBody(Exception exception, [NotNullWhen(true)] ref Exception? abrupt)
    {
        if (_functionDefinition!.Function.Body is FunctionBody)
        {
            return false;
        }

        // With a debugger each level takes the throw, because HandleException reports it.
        var isThrow = _engine._isDebugMode
            ? JintStatementList.IsAbruptCompletion(exception, ref abrupt)
            : JintStatementList.IsThrowWithoutLocation(exception, ref abrupt);

        return isThrow || JintStatementList.LacksLocation(exception) && ExceptionFilter.Keep(exception, ref abrupt);
    }

    /// <summary>
    /// Raises again what <see cref="IsRaisedByExpressionBody"/> took: a throw as the end of a body with a statement list
    /// raises it, and an exception of .NET as it is, with its location.
    /// </summary>
    /// <remarks>
    /// Called behind the catch and not in it. Only leaving the catch gives back the stack that the exception unwound, and a
    /// catch that does something makes the frame of every call larger, which costs recursion depth.
    /// </remarks>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private void RaiseFromExpressionBody(EvaluationContext context, Exception exception)
    {
        var body = _functionDefinition!.Function.Body;
        if (!ThrowCompletion.Is(exception))
        {
            JintStatementList.AttachLocation(_engine, exception, body);
            ExceptionDispatchInfo.Capture(exception).Throw();
        }

        var completion = JintStatementList.HandleException(context, exception, body);
        Throw.JavaScriptException(_engine, completion.Value, in completion);
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-disposeresources for the <c>using</c> declarations of a body that has completed.
    /// They registered in the body's lexical environment: the function's own, or a child of it where parameter
    /// expressions, a sloppy direct eval or a debugger call for one.
    /// </summary>
    private Completion DisposeBodyResources(FunctionEnvironment localEnv, JintFunctionDefinition.State state, Completion result)
        => state.HasParameterExpressions || state.NeedsEvalContext || _engine._isDebugMode
            ? _engine.ExecutionContext.LexicalEnvironment.DisposeResources(result)
            : localEnv.DisposeResources(result);

    /// <summary>
    /// The message for calling a class constructor as a function. The class's name lives on the constructor's
    /// own <c>name</c> property and nowhere else: <c>_functionDefinition</c> here is the constructor
    /// <em>method</em>'s, whose name is empty for every class, named or not. Reading the property instead
    /// covers all three ways a class acquires a name — a declaration's binding, a class expression's own
    /// identifier, and the target NamedEvaluation gives an anonymous one — and a class that acquired none
    /// gets the nameless phrasing rather than a message with a hole in it.
    /// </summary>
    private string ClassConstructorWithoutNewMessage()
    {
        var name = GetOwnFunctionName();
        return string.IsNullOrEmpty(name)
            ? "Class constructors cannot be invoked without 'new'"
            : $"Class constructor {name} cannot be invoked without 'new'";
    }

    /// <summary>
    /// Whether the environment of an activation can serve a later one although an exception ended the body: a throw
    /// that only passes (<c>JintStatementList.OnlyPasses</c>), a host exception or a limit. A mapped arguments object reads the parameters out of the environment until
    /// <see cref="JsArguments.FunctionWasCalled"/> detaches it, which such an exception skips: whoever kept the object
    /// would then see the arguments of the later activation.
    /// </summary>
    private bool EnvironmentIsReusableWhenInterrupted(JintFunctionDefinition.State state)
        => state.EnvironmentIsReusable(_engine) && !state.ArgumentsObjectNeeded;

    /// <summary>
    /// <see cref="ReturnEnvironment"/> for an environment that can serve a later activation. This function may have kept
    /// any other one while the activation had it, and lets go of it: it belongs to whoever captured it.
    /// </summary>
    private void ReturnOrAbandonEnvironment(FunctionEnvironment funcEnv, JintFunctionDefinition.State state, bool reusable)
    {
        if (reusable)
        {
            ReturnEnvironment(funcEnv, state);
        }
        else if (ReferenceEquals(_envReuse, funcEnv))
        {
            _envReuse = null;
        }
        else if (_envReuse is RecursiveEnvPool pool)
        {
            pool.Abandon(funcEnv);
        }
    }

    /// <summary>
    /// The end-of-call environment-reuse step, shared by <see cref="Call"/>'s general arm,
    /// <see cref="CallCore{TArgs}"/> and <see cref="Construct"/>: hands a non-escaping environment (and its
    /// fixed-slot array) to whichever cache can serve the next call or construction.
    /// </summary>
    private void ReturnEnvironment(FunctionEnvironment funcEnv, JintFunctionDefinition.State state)
    {
        // Cache on this function instance (per-engine by construction, so a prepared script's
        // shared State can't pin engines — see _envReuse). Single-threaded like the engine, so
        // no Interlocked is needed on the instance side.
        if (state.IsDirectRecursive)
        {
            // Return the env (with its fixed-slot array still attached) to the bounded
            // recursive pool so another simultaneously live frame can reuse env + slots.
            if (funcEnv._slots is { } recursiveSlots)
            {
                System.Array.Clear(recursiveSlots, 0, recursiveSlots.Length);
            }
            var pool = _envReuse as RecursiveEnvPool;
            if (pool is null)
            {
                _envReuse = pool = new RecursiveEnvPool();
            }
            pool.Return(funcEnv);
        }
        else
        {
            // Park the slot array on the definition: cleared, it keeps nothing of this call alive, and any
            // instance of the definition can take it. The parked environment still refers to it, although another
            // instance may be using it: a closure that resolves through this environment names none of the slots
            // (EnvironmentMayEscape), so it does not read them.
            var definition = _functionDefinition!;
            if (funcEnv._slots is { } slots)
            {
                System.Array.Clear(slots, 0, slots.Length);
                definition.ParkSlots(slots);
            }

            if (definition.IsDynamic)
            {
                // Function-constructor instances are one-shot (a fresh ScriptFunction per
                // `new Function(...)`), so an instance-level cache never warms. Park the env
                // on the per-realm definition instead — env identity then stays stable across
                // instances, keeping the shared statement tree's per-node slot caches valid.
                //
                // The outer link stays attached, unlike the block/catch/loop parks. Those pool only
                // environments no closure can reach at all; EnvironmentMayEscape is weaker — it lets a
                // closure that reads none of the slots escape this one — and such a closure still
                // resolves its free identifiers *through* this record. Detaching left such a closure
                // starting its lookup at a record with no outer link, which identifier resolution reads
                // as "this is the global environment" — so a plain global read threw InvalidCastException.
                // Keeping the link roots nothing: a dynamic function closes over the realm's global
                // environment (CreateDynamicFunction), which the realm holds for its own lifetime.
                Interlocked.Exchange(ref state._dynamicCachedEnv, funcEnv);
            }
            else
            {
                // Cache the env itself so the next call to this function avoids the allocation.
                funcEnv._inUse = false;
                ReferenceField.Set(ref _envReuse, funcEnv);
            }
        }
    }

    /// <summary>
    /// The shared body behind this function's two fast synchronous [[Call]] entry points — the
    /// array-backed <see cref="Call"/> arm and the register-backed <see cref="CallFromRegisters"/> —
    /// generic over where the argument values live, so the JIT specializes it per source and the
    /// register form never materializes an argument array.
    /// </summary>
    /// <remarks>
    /// Covers only what both callers gate on: <see cref="JintFunctionDefinition.State.SupportsRegisterCall"/>
    /// (fixed-slot FDI, neither generator nor async), not in debug mode, not a class constructor.
    /// Those preconditions are exactly what removes the three things <see cref="Call"/>'s general arm
    /// still carries — the async DisposeResources deferral, the JsArguments materialization (fixed
    /// slots require !ArgumentsObjectNeeded) and the debugger's OnReturnPoint hook. Everything else
    /// is step for step the general arm.
    /// </remarks>
    private JsValue CallCore<TArgs>(JsValue thisObject, in TArgs args, JintFunctionDefinition.State state)
        where TArgs : struct, IArgumentSource
    {
        FunctionEnvironment? funcEnv = null;
        Exception? abrupt = null;

        try
        {
            var localEnv = PrepareForOrdinaryCall(Undefined, state, _strict);

            // Capture funcEnv for end-of-call pool return when bindings can't escape.
            if (!state.EnvironmentMayEscape)
            {
                funcEnv = localEnv;
            }

            // Bodies that provably never resolve this/super/new.target leave the this-binding
            // Uninitialized. Debug mode, which always binds, is excluded by the gate.
            if (!state.CanSkipThisBinding)
            {
                OrdinaryCallBindThis(localEnv, thisObject);
            }

            // actual call
            var context = _engine._evaluationContext;

            // The value is returned in here because a completion that leaves the try would be one more copy for each call.
            try
            {
                var result = _functionDefinition!.EvaluateBodyFast(context, in args, state);

                // Not async by the gate, so disposal is never deferred to AsyncBlockStart. Fixed slots also mean that the
                // body has no environment but the function's own (see DisposeBodyResources).
                result = localEnv.DisposeResources(result);

                if (result.Type == CompletionType.Throw)
                {
                    Throw.JavaScriptException(_engine, result.Value, in result);
                }

                if (result.Type == CompletionType.Return)
                {
                    return result.Value;
                }
            }
            catch (Exception e) when (IsRaisedByExpressionBody(e, ref abrupt))
            {
            }

            if (abrupt is not null)
            {
                RaiseFromExpressionBody(context, abrupt);
            }
        }
        finally
        {
            if (funcEnv is not null)
            {
                ReturnEnvironment(funcEnv, state);
            }
            _engine.LeaveExecutionContext();
        }

        return Undefined;
    }

    /// <summary>
    /// The register-argument [[Call]] entry point: same observable behaviour as <see cref="Call"/>,
    /// but the arguments arrive in locals instead of through a rented <see cref="JsCallArguments"/>.
    /// Arguments the site did not supply arrive as <see cref="JsValue.Undefined"/>, matching
    /// <c>Arguments.At</c>; <paramref name="argCount"/> is the site's real arity, so registers beyond
    /// it are never read.
    /// </summary>
    /// <remarks>
    /// Only valid when <paramref name="state"/> is what <see cref="GetRegisterCallState"/> returned — the same gate
    /// <see cref="Call"/> applies before taking the array-backed arm. Deliberately not named CallFast: that name belongs
    /// to <see cref="Function.CallFast"/>, the arity-specialized built-in lane, which this is not.
    /// </remarks>
    internal JsValue CallFromRegisters(
        JsValue thisObject,
        JsValue arg0,
        JsValue arg1,
        JsValue arg2,
        JsValue arg3,
        int argCount,
        JintFunctionDefinition.State state,
        bool ownsFrame)
    {
        // The register lane is dispatched straight from JintCallExpression, a built-in's CallbackInvoker, or call, apply
        // and Reflect.apply, so it never passes through Call above and needs a probe of its own. As there, the probe sits
        // on the entry that adds the native frame, not on the CallCore the trampoline re-enters. Only the backstop: the
        // call expression, the one that called the built-in with the callback, or FunctionPrototype.GetRegisterCallState
        // has just asked whether to move.
        _engine._stackGuard.EnsureNativeStackHeadroom();

        _functionDefinition!.EnsureTailCallMarkers(state, _strict);
        var result = CallCore(thisObject, new RegisterArguments(arg0, arg1, arg2, arg3, argCount), state);
        return result is TailCallRequest ? ContinueTailCalls(result, ownsFrame) : result;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool CanPrepareTailCall(EvaluationContext context, bool isTailPosition)
    {
        var engine = context.Engine;
        return isTailPosition
               && engine.ExecutionContext.Strict
               && engine.ExecutionContext.Suspendable is null
               && !engine._isDebugMode;
    }

    /// <summary>
    /// Runs interpreted proper tail calls as a trampoline, after the caller's execution context and
    /// environment have unwound. Replacing the visible frame keeps error stacks and recursion tracking
    /// aligned with the execution-context replacement required by PrepareForTailCall.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Recursion depth is read straight off the call stack — <see cref="JintCallStack.ReplaceTop"/>
    /// returns it exactly as <c>JintCallStack.Push</c> does — because a replaced frame keeps
    /// counting until this trampoline returns (see that method's remarks). The counters used to be
    /// private locals here instead, which held only while <em>one</em> activation of this loop was on
    /// the stack: a tail-call target that re-entered the engine through a non-tail route, and so landed
    /// in a nested trampoline, restarted them from zero, and <c>Options.LimitRecursion</c> then never
    /// fired however deep the native stack grew.
    /// </para>
    /// <para>
    /// What is left here is the ledger of retentions to hand back on the way out: one per
    /// <see cref="JintCallStack.ReplaceTop"/>, tallied against the function that call <em>displaced</em>
    /// — the replacement is accounted by the frame it now names, so it is the displaced one whose
    /// occurrence outlives its element. Two fields carry the one- and two-function cases (direct and
    /// mutual tail recursion) without allocating; anything wider spills into the dictionary. Tallied by
    /// <see cref="Function"/> identity rather than by definition — two instances sharing a definition
    /// share one count (RecursionCounts), so their separate tallies release against the same count and still
    /// sum to what was retained.
    /// </para>
    /// </remarks>
    private JsValue ContinueTailCalls(JsValue result, bool ownsFrame)
    {
        var engine = _engine;
        var callStack = engine.CallStack;
        var pushedFrame = false;
        Function? currentFrame = ownsFrame ? this : null;
        var tracksDepth = engine._maxRecursionDepth >= 0;

        Function? retained0 = null;
        var retainCount0 = 0;
        Function? retained1 = null;
        var retainCount1 = 0;
        Dictionary<Function, int>? retainedRest = null;

        try
        {
            while (result is TailCallRequest request)
            {
                var target = request.Target;
                var thisObject = request.ThisObject;
                var arguments = request.Arguments;
                var argumentsRented = request.ArgumentsRented;
                var expression = request.Expression;
                var registerState = request.RegisterState;
                var arg0 = request.Arg0;
                var arg1 = request.Arg1;
                var arg2 = request.Arg2;
                var arg3 = request.Arg3;
                var argCount = request.ArgCount;
                engine.ReturnTailCallRequest(request);

                try
                {
                    int recursionDepth;
                    if (currentFrame is not null && callStack.TopIs(currentFrame))
                    {
                        recursionDepth = callStack.ReplaceTop(target, expression);

                        if (tracksDepth)
                        {
                            var displaced = currentFrame;
                            if (retained0 is null || ReferenceEquals(retained0, displaced))
                            {
                                retained0 = displaced;
                                retainCount0++;
                            }
                            else if (retained1 is null || ReferenceEquals(retained1, displaced))
                            {
                                retained1 = displaced;
                                retainCount1++;
                            }
                            else
                            {
                                retainedRest ??= new Dictionary<Function, int>();
                                retainedRest.TryGetValue(displaced, out var retained);
                                retainedRest[displaced] = retained + 1;
                            }
                        }
                    }
                    else
                    {
                        recursionDepth = callStack.Push(target, expression, engine.ExecutionContext);
                        pushedFrame = true;
                    }

                    currentFrame = target;

                    if (recursionDepth > engine._maxRecursionDepth)
                    {
                        engine.AbandonImplicitMemoryOperation();
                        Throw.RecursionDepthOverflowException(callStack, preserveTop: true);
                    }

                    result = registerState is null
                        ? target.CallOnce(thisObject, arguments)
                        : target.CallCore(
                            thisObject,
                            new RegisterArguments(arg0, arg1, arg2, arg3, argCount),
                            registerState);
                }
                finally
                {
                    if (argumentsRented)
                    {
                        engine._jsValueArrayPool.ReturnArray(arguments);
                    }
                }
            }

            return result;
        }
        finally
        {
            if (pushedFrame)
            {
                callStack.TryPopAndDiscard();
            }

            if (retained0 is not null)
            {
                callStack.ReleaseTailRetention(retained0, retainCount0);
            }

            if (retained1 is not null)
            {
                callStack.ReleaseTailRetention(retained1, retainCount1);
            }

            if (retainedRest is not null)
            {
                foreach (var entry in retainedRest)
                {
                    callStack.ReleaseTailRetention(entry.Key, entry.Value);
                }
            }
        }
    }

    /// <summary>
    /// The env-less [[Call]] arm for <see cref="JintFunctionDefinition.State.SupportsLeafCall"/>
    /// functions: pushes an execution context whose environments are the captured environment
    /// itself, runs the body statement list, and maps the completion exactly like the ordinary
    /// arm (Return → value, fall-through → undefined, Throw → JavaScriptException).
    /// Function-level DisposeResources is skipped deliberately: a leaf body cannot register
    /// function-level dispose resources (no lexical declarations), and running dispose against
    /// the CAPTURED environment would drain the enclosing function's pending `using` resources
    /// mid-lifetime. Nested blocks own their disposal end-to-end.
    /// </summary>
    private JsValue CallLeaf(bool strict)
    {
        var engine = _engine;
        engine.EnterLeafCallExecutionContext(_scriptOrModule, _environment!, _privateEnvironment, _realm, this, strict);
        try
        {
            var context = engine._evaluationContext;
            var result = _functionDefinition!.EvaluateLeafBody(context);

            if (result.Type == CompletionType.Throw)
            {
                Throw.JavaScriptException(engine, result.Value, in result);
            }

            return result.Type == CompletionType.Return ? result.Value : Undefined;
        }
        finally
        {
            engine.LeaveExecutionContext();
        }
    }

    internal override bool IsConstructor
    {
        get
        {
            if (!_homeObject.IsUndefined() && !_isClassConstructor)
            {
                return false;
            }

            var function = _functionDefinition?.Function;
            return function is not null
                   && function is not ArrowFunctionExpression
                   && !function.Generator
                   && !function.Async;
        }
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-ecmascript-function-objects-construct-argumentslist-newtarget
    /// </summary>
    ObjectInstance IConstructor.Construct(JsCallArguments arguments, JsValue newTarget)
        => Construct(arguments, newTarget, ownsFrame: false);

    internal ObjectInstance ConstructWithStackFrame(JsCallArguments arguments, JsValue newTarget)
        => Construct(arguments, newTarget, ownsFrame: true);

    private ObjectInstance Construct(JsCallArguments arguments, JsValue newTarget, bool ownsFrame)
    {
        // `function F() { new F(); } new F();` reaches a function body without ever evaluating a
        // CallExpression, so [[Construct]] carries the probe as [[Call]] does.
        if (!_engine._stackGuard.MayStayOnCurrentStack())
        {
            return ConstructOnEmptyStack(arguments, newTarget, ownsFrame);
        }

        var state = _functionDefinition!.BuiltState ?? _functionDefinition.InitializeOrThrowRangeError(_realm);
        _functionDefinition.EnsureTailCallMarkers(state, _strict);
        var callerContext = _engine.ExecutionContext;
        var kind = _constructorKind;

        var thisArgument = Undefined;

        if (kind == ConstructorKind.Base)
        {
            var currentPrototypeDescriptor = _prototypeDescriptor;
            if (ReferenceEquals(newTarget, this) && ReferenceEquals(currentPrototypeDescriptor, _pendingDescriptor))
            {
                currentPrototypeDescriptor = MaterializePrototypeDescriptor();
            }

            if (ReferenceEquals(newTarget, this)
                && currentPrototypeDescriptor is { } prototypeDescriptor
                && !prototypeDescriptor.IsAccessorDescriptor())
            {
                var prototype = prototypeDescriptor.Value as ObjectInstance ?? _realm.Intrinsics.Object.PrototypeObject;
                thisArgument = new JsObject(_engine)
                {
                    _prototype = prototype
                };
            }
            else
            {
                thisArgument = OrdinaryCreateFromConstructor(
                    newTarget,
                    static intrinsics => intrinsics.Object.PrototypeObject,
                    static (Engine engine, Realm _, object? _) => new JsObject(engine));
            }

            // Once the constructor is hot, start each fresh `this` in shape-building mode so this.x= /
            // class fields transition a shared interned hidden class instead of building a dictionary.
            // Cold constructors (below the promote threshold) stay on the dictionary path — unless the
            // body is statically provably clean, in which case shaping starts already at instance #3.
            if (thisArgument is JsObject thisObject && thisObject.Prototype is { } proto)
            {
                var rare = Rare;
                if (rare.CtorShaped || CheckCtorShapeEligibility(rare, state))
                {
                    if (!ReferenceEquals(rare.CtorEmptyShapeProto, proto))
                    {
                        rare.CtorEmptyShape = _engine.GetEmptyShape(proto);
                        rare.CtorEmptyShapeProto = proto;
                    }
                    thisObject.StartShapeBuilding(rare.CtorEmptyShape!);
                }
            }
        }

        if (state.IsSynthesizedConstructor && !_engine._evaluationContext.BypassStatementFastPaths)
        {
            return ConstructSynthesized(arguments, newTarget, thisArgument as ObjectInstance);
        }

        var strict = _thisMode == FunctionThisMode.Strict;
        var constructorEnv = PrepareForOrdinaryCall(newTarget, state, strict);
        TailCallRequest? tailCallRequest = null;
        var environmentIsReusable = EnvironmentIsReusableWhenInterrupted(state);

        try
        {
            try
            {
                if (kind == ConstructorKind.Base)
                {
                    OrdinaryCallBindThis(constructorEnv, thisArgument);
                    ((ObjectInstance) thisArgument).InitializeInstanceElements(this);
                }

                var context = _engine._evaluationContext;

                var result = _functionDefinition.EvaluateBody(context, this, arguments, state);
                environmentIsReusable = state.EnvironmentIsReusable(_engine);

                result = DisposeBodyResources(constructorEnv, state, result);

                // The DebugHandler needs the current execution context before the return for stepping through the return point
                // We exclude the constructors Jint synthesizes for classes without an explicit one: their body
                // belongs to no program the host was handed, so its end is not a position anything can name.
                bool isStep = context.DebugMode &&
                              result.Type != CompletionType.Throw &&
                              !ClassDefinition.IsSynthesizedConstructor(_functionDefinition.Function);
                if (isStep)
                {
                    // We don't have a statement, but we still need a Location for debuggers. DebugHandler will infer one from
                    // the function body:
                    _engine.Debugger.OnReturnPoint(
                        _functionDefinition.Function.Body,
                        result.Type == CompletionType.Normal ? thisArgument : result.Value
                    );
                }

                if (result is { Type: CompletionType.Return, Value: TailCallRequest request })
                {
                    tailCallRequest = request;
                }
                else if (result.Type == CompletionType.Return)
                {
                    if (ResolveConstructorReturn(result.Value, kind, thisArgument, callerContext.Realm) is { } returnObject)
                    {
                        return returnObject;
                    }
                }
                else if (result.Type == CompletionType.Throw)
                {
                    Throw.JavaScriptException(_engine, result.Value, in result);
                }
            }
            finally
            {
                _engine.LeaveExecutionContext();
            }

            if (tailCallRequest is not null)
            {
                var value = ContinueTailCalls(tailCallRequest, ownsFrame);
                if (ResolveConstructorReturn(value, kind, thisArgument, callerContext.Realm) is { } returnObject)
                {
                    return returnObject;
                }
            }

            return (ObjectInstance) constructorEnv.GetThisBinding();
        }
        finally
        {
            // Only here, once for every way out: the environment holds `this` until the tail call has returned and the
            // result is resolved, and what runs until then can construct with this function again.
            if (environmentIsReusable)
            {
                constructorEnv.ReleaseBindings();
            }

            ReturnOrAbandonEnvironment(constructorEnv, state, environmentIsReusable);
        }
    }

    /// <summary>
    /// The default constructor of a class that declares none, step 14.a of
    /// https://tc39.es/ecma262/#sec-runtime-semantics-classdefinitionevaluation, without running the function Jint
    /// synthesizes for it: no environment, no rest array and no copy of it. The parent receives the caller's argument
    /// list, as it would from a <c>new</c> of its own.
    /// </summary>
    /// <remarks>
    /// What script and host can see is what the synthesized body does: the running execution context, the statements
    /// charged and when, and the node an error is located at. Debug mode and coverage run that body.
    /// An error of a private method that cannot be added is at the last node that ran; when that was in a parent, it stays there.
    /// </remarks>
    /// <param name="arguments">The arguments of the construction.</param>
    /// <param name="newTarget">The constructor <c>new</c> was applied to.</param>
    /// <param name="instance">The new object of a base class, or null for a derived class, whose parent makes it.</param>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private ObjectInstance ConstructSynthesized(JsCallArguments arguments, JsValue newTarget, ObjectInstance? instance)
    {
        var engine = _engine;
        engine.EnterLeafCallExecutionContext(_scriptOrModule, _environment!, _privateEnvironment, _realm, this, strict: true);
        try
        {
            var context = engine._evaluationContext;
            var body = _functionDefinition!.Function.Body;
            if (instance is not null)
            {
                instance.InitializeInstanceElements(this);
                context.PrepareFor(body);
                context.RunBeforeExecuteStatementChecks(body);
                return instance;
            }

            context.PrepareFor(body);
            context.RunBeforeExecuteStatementChecks(body);
            var statement = ClassDefinition._defaultSuperCallStatement;
            Exception? abrupt = null;
            try
            {
                context.PrepareFor(statement);
                context.RunBeforeExecuteStatementChecks(statement);
                context.PrepareFor((Node) _functionDefinition.SourceTextNode);

                var parent = GetPrototypeOf();
                if (parent is null || !parent.IsConstructor)
                {
                    Throw.TypeError(engine.Realm, "Not a constructor");
                }

                instance = ((IConstructor) parent).Construct(arguments, newTarget);
                instance.InitializeInstanceElements(this);
                return instance;
            }
            // What the statement list of the body does with an exception, except for one that only passes through.
            catch (Exception e) when (JintStatementList.IsThrowWithoutLocation(e, ref abrupt))
            {
                var completion = JintStatementList.CreateThrowCompletion(engine, abrupt, statement);
                Throw.JavaScriptException(engine, completion.Value, in completion);
                throw;
            }
            catch (Exception e) when (JintStatementList.LacksLocation(e))
            {
                JintStatementList.AttachLocation(engine, e, statement);
                throw;
            }
        }
        finally
        {
            engine.LeaveExecutionContext();
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private ObjectInstance ConstructOnEmptyStack(JsCallArguments arguments, JsValue newTarget, bool ownsFrame)
        => _engine._stackGuard.RunOnEmptyStack(static call =>
        {
            call.Function._engine._stackGuard.StayOnEmptyStack();
            return call.Function.Construct(call.Arguments, call.NewTarget, call.OwnsFrame);
        }, (Function: this, Arguments: arguments, NewTarget: newTarget, OwnsFrame: ownsFrame));

    private static ObjectInstance? ResolveConstructorReturn(
        JsValue value,
        ConstructorKind kind,
        JsValue thisArgument,
        Realm callerRealm)
    {
        if (value is ObjectInstance objectValue)
        {
            return objectValue;
        }

        if (kind == ConstructorKind.Base)
        {
            return (ObjectInstance) thisArgument;
        }

        if (!value.IsUndefined())
        {
            Throw.TypeError(callerRealm);
        }

        return null;
    }

    /// <summary>
    /// Cold-path shaping decision for a not-yet-promoted constructor: statically clean bodies (see
    /// <see cref="JintFunctionDefinition.ComputeCtorBodyShapeEligibility"/>) promote after their SECOND
    /// construction and shape from instance #3 — instances #1 and #2 stay on the dictionary path, so
    /// constructors of layouts that never recur (the overwhelming norm) intern no transition tree,
    /// empty-shape root or prototype CWT entry. Measured: shaping at instance #1 regressed a
    /// 200-distinct-one-shot-ctor guard ~20% time/alloc; shaping at instance #2 still lost ~3% time /
    /// ~440 B per eval on re-evaluated class declarations constructing exactly two instances — the
    /// interned tree pays off at ≥3 instances of a layout. (Documented alternatives: shape from #1 =
    /// `return true` from the eligible branch; from #2 = set CtorShaped unconditionally there.)
    /// Ineligible bodies keep the sampling threshold with its pre-existing pacing (the
    /// threshold-tripping instance itself stays on the dictionary path; the next construct starts
    /// shaped). Returns whether the CURRENT instance should start in shape-building mode.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private bool CheckCtorShapeEligibility(RareState rare, JintFunctionDefinition.State state)
    {
        var eligibility = rare.CtorStaticEligibility;
        if (eligibility == 0)
        {
            rare.CtorStaticEligibility = eligibility = ComputeCtorStaticEligibility(state);
        }

        if (eligibility == 1)
        {
            // dictionaries for the first two instances; shape from the THIRD construction on
            if (++rare.CtorSampleCount >= 2)
            {
                rare.CtorShaped = true;
            }
            return false;
        }

        if (++rare.CtorSampleCount >= CtorShapePromoteThreshold)
        {
            rare.CtorShaped = true;
        }

        return false;
    }

    /// <summary>
    /// Combines the shared AST-level body verdict (cached on the cross-engine State) with this function's
    /// class-field names: every field must be a plain string key that cannot be an array index — a
    /// digit-leading key would force the ordered-enumeration deopt on first keys read. Private names are
    /// fine (PrivateFieldAdd bypasses property storage), while symbol names reject, and so does a
    /// class whose decorators added instance initializers (its fields are in a
    /// <see cref="DecoratedInstanceElements"/>; they invoke arbitrary callables against `this`). Field
    /// initializer bodies are deliberately not scanned: post-threshold hot constructors already run
    /// them under shape building today, and TryShapeAdd's MaxFanout bounds any dynamism.
    /// </summary>
    private byte ComputeCtorStaticEligibility(JintFunctionDefinition.State state)
    {
        var bodyEligibility = state.CtorBodyShapeEligibility;
        if (bodyEligibility == 0)
        {
            bodyEligibility = JintFunctionDefinition.ComputeCtorBodyShapeEligibility(_functionDefinition!.Function) ? (byte) 1 : (byte) 2;
            state.CtorBodyShapeEligibility = bodyEligibility;
        }

        if (bodyEligibility != 1)
        {
            return 2;
        }

        if (PrivateMethods is DecoratedInstanceElements)
        {
            return 2;
        }

        var fields = Fields;
        if (fields is not null)
        {
            for (var i = 0; i < fields.Count; i++)
            {
                var name = fields[i].Name;
                if (name is PrivateName)
                {
                    continue;
                }

                if (name is not JsString jsString)
                {
                    return 2;
                }

                var stringName = jsString.ToString();
                if (stringName.Length > 0 && char.IsDigit(stringName[0]))
                {
                    return 2;
                }
            }
        }

        return 1;
    }

    internal void MakeClassConstructor()
    {
        _isClassConstructor = true;
    }
}

/// <summary>
/// Internal completion payload used to transfer an interpreted tail call to the trampoline.
/// It is represented as a non-empty JsValue so ordinary Completion propagation carries it unchanged.
/// </summary>
internal sealed class TailCallRequest : JsValue
{
    internal TailCallRequest()
        : base(InternalTypes.TailCall)
    {
    }

    internal TailCallRequest Reassign(
        ScriptFunction target,
        JsValue thisObject,
        JsValue[] arguments,
        bool argumentsRented,
        JintExpression expression)
    {
        Target = target;
        ThisObject = thisObject;
        Arguments = arguments;
        ArgumentsRented = argumentsRented;
        RegisterState = null;
        Expression = expression;
        return this;
    }

    internal TailCallRequest Reassign(
        ScriptFunction target,
        JsValue thisObject,
        JsValue arg0,
        JsValue arg1,
        JsValue arg2,
        JsValue arg3,
        int argCount,
        JintFunctionDefinition.State state,
        JintExpression expression)
    {
        Target = target;
        ThisObject = thisObject;
        Arguments = null!;
        ArgumentsRented = false;
        Arg0 = arg0;
        Arg1 = arg1;
        Arg2 = arg2;
        Arg3 = arg3;
        ArgCount = argCount;
        RegisterState = state;
        Expression = expression;
        return this;
    }

    internal ScriptFunction Target = null!;
    internal JsValue ThisObject = null!;
    internal JsValue[] Arguments = null!;
    internal bool ArgumentsRented;
    internal JsValue Arg0 = null!;
    internal JsValue Arg1 = null!;
    internal JsValue Arg2 = null!;
    internal JsValue Arg3 = null!;
    internal int ArgCount;
    internal JintFunctionDefinition.State? RegisterState;
    internal JintExpression Expression = null!;

    public override object? ToObject() => throw new InvalidOperationException("A tail-call request escaped the interpreter trampoline.");
}

internal static class TailCallRequestReuse
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static TailCallRequest RentTailCallRequest(
        this Engine engine,
        ScriptFunction target,
        JsValue thisObject,
        JsValue[] arguments,
        bool argumentsRented,
        JintExpression expression)
    {
        var request = engine._tailCallRequest;
        engine._tailCallRequest = null;
        return (request ?? new TailCallRequest()).Reassign(target, thisObject, arguments, argumentsRented, expression);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static TailCallRequest RentTailCallRequest(
        this Engine engine,
        ScriptFunction target,
        JsValue thisObject,
        JsValue arg0,
        JsValue arg1,
        JsValue arg2,
        JsValue arg3,
        int argCount,
        JintFunctionDefinition.State state,
        JintExpression expression)
    {
        var request = engine._tailCallRequest;
        engine._tailCallRequest = null;
        return (request ?? new TailCallRequest()).Reassign(
            target,
            thisObject,
            arg0,
            arg1,
            arg2,
            arg3,
            argCount,
            state,
            expression);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void ReturnTailCallRequest(this Engine engine, TailCallRequest request)
    {
        request.Target = null!;
        request.ThisObject = null!;
        request.Arguments = null!;
        request.ArgumentsRented = false;
        request.Arg0 = null!;
        request.Arg1 = null!;
        request.Arg2 = null!;
        request.Arg3 = null!;
        request.ArgCount = 0;
        request.RegisterState = null;
        request.Expression = null!;
        engine._tailCallRequest = request;
    }
}
