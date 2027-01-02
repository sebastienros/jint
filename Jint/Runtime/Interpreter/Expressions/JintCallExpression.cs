using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using Jint.Native;
using Jint.Native.Function;
using Jint.Native.Object;
using Jint.Runtime.CallStack;
using Jint.Runtime.Environments;
using Environment = Jint.Runtime.Environments.Environment;

namespace Jint.Runtime.Interpreter.Expressions;

internal sealed class JintCallExpression : JintExpression
{
    private readonly ExpressionCache _arguments = new();
    private readonly JintExpression _calleeExpression;

    // Callee shape is fixed at build time. Keeping it in fields instead of re-testing
    // `_calleeExpression._expression.Type == NodeType.Super` and `_calleeExpression is
    // JintMemberExpression` on every evaluation removes two loads and a type check per call;
    // `_calleeMember` doubles as the already-narrowed receiver for the fast member-call lane.
    private readonly bool _calleeIsSuper;
    private readonly JintMemberExpression? _calleeMember;
    private readonly bool _calleeMemberFastEligible;

    // A bare-name callee other than `eval` (whose direct form needs the reference) and `arguments`.
    private readonly JintIdentifierExpression? _calleeIdentifier;
    private readonly bool _isTailPosition;

    /// <summary>
    /// Whether <see cref="EvaluateInternal"/> hands the whole evaluation to another method at its first test:
    /// a <c>super(…)</c> call, and a call whose arguments may suspend the frame
    /// (<see cref="_argumentsMaySuspend"/>). Both are decided at build time, and the test is the one
    /// <c>super(…)</c> always cost, so an ordinary call pays nothing for the second reason to leave.
    /// </summary>
    private readonly bool _delegatesEvaluation;

    /// <summary>
    /// Whether one of the arguments contains an <c>await</c> or a <c>yield</c> of the enclosing frame, which
    /// sends the call, <c>super(…)</c> included, to <see cref="EvaluateSuspendable"/>. Read only once
    /// <see cref="_delegatesEvaluation"/> has said the call is not an ordinary one.
    /// </summary>
    private readonly bool _argumentsMaySuspend;

    // Monomorphic fast-call cache: the callee seen by the last evaluation plus its verdict for this
    // site's arity. Identity is what makes the verdict safe to reuse — re-assigning the property
    // (`Math.abs = f`) swaps the value without bumping any version counter, so nothing weaker than a
    // reference compare would notice. A miss re-caches rather than declining permanently, so a site
    // that legitimately sees more than one callee over its lifetime keeps the lane.
    // NOTE: _fastCallee is a Function, i.e. engine-affine state. Handler trees are engine-owned for
    // exactly this reason (Engine._functionDefinitions / _scriptStatementLists) and must never be
    // stashed on the AST shared by a Prepared<Script> — see the INVARIANT in JintStatement.Build.
    private Function? _fastCallee;
    private FastCallShape _fastShape;

    // `array.push(x)` whose result nobody reads, which a statement says through EvaluateAndDiscard: the built-in would
    // make a number object for the new length. _resultIsUnused is set right before Evaluate and taken by the first
    // lines of EvaluateInternal, so neither the callee nor an argument that runs this node again can meet it.
    private readonly bool _mayDiscardPush;
    private bool _fastCalleeIsPush;
    private bool _resultIsUnused;

    // Argument shape is fixed at build time; only sites the fast lane could ever serve pay any probe.
    private readonly int _argCount;
    private readonly bool _fastArgsEligible;

    /// <summary>
    /// Whether this site's argument shape is one <see cref="ScriptFunction.CallFromRegisters"/> can carry,
    /// which is the half of the register lane's gate that is decidable here rather than per callee.
    /// </summary>
    /// <remarks>
    /// Spreads make the arity a runtime quantity, which the register form cannot express, however few
    /// arguments a particular spread produces.
    /// </remarks>
    private readonly bool _regLaneEligible;

    // Monomorphic register-call cache for interpreted callees, deliberately NOT merged with
    // _fastCallee/_fastShape above. The built-in lane's fixed-arity shapes report Supported without
    // consulting the site's arity (the emitter writes ShapeExpression(only, arity: null)), which is
    // only safe because that lane is capped at two arguments by _fastArgsEligible; this lane serves
    // four, so sharing the slots would route a four-argument call into CallFast(this, arg0, arg1)
    // and silently drop the tail.
    //
    // _regCallee is non-null only when the probe *accepted* the callee, and every static half of the
    // gate — this site's arity and spread shape, the callee's SupportsRegisterCall, the engine's
    // readonly _isDebugMode — is folded into the arming. So the dispatch test below is a single
    // reference compare, and a site that never sees an eligible callee (every built-in call, every
    // call with a spread) compares against a field that stays null and pays nothing else.
    // _regProbedCallee is whatever callee this site last examined, accepted or not, so such a site
    // remembers the rejection instead of re-probing on every dispatch. Only a site _regLaneEligible
    // admits ever examines one: the rest cannot arm the lane whatever they are handed, so they are
    // spared both the probe and the reference they would otherwise hold for the engine's lifetime.
    //
    // NOTE: these are engine-affine, like _fastCallee. Handler trees are engine-owned for exactly
    // this reason (Engine._functionDefinitions / _scriptStatementLists) and must never be stashed on
    // the AST shared by a Prepared<Script> — see the INVARIANT in JintStatement.Build. Unlike a realm
    // intrinsic, which is rooted anyway, a ScriptFunction drags its closure environment along — the
    // same retention a warmed member-read site already has for the holder of an inherited member
    // (JintMemberExpression._inherited).
    private Function? _regProbedCallee;
    private ScriptFunction? _regCallee;
    private JintFunctionDefinition.State? _regState;

    // Set by the next link of the same optional chain (see JintExpression.EnableShortCircuitPropagation):
    // true means this node's short circuit is consumed by its parent link, false means this node is the
    // outermost link and its short circuit is the chain's value, i.e. a real undefined.
    private bool _propagatesShortCircuit;

    public JintCallExpression(CallExpression expression) : base(expression)
    {
        _arguments.Initialize(expression.Arguments.AsSpan());
        _calleeExpression = Build(expression.Callee);
        _calleeIsSuper = _calleeExpression._expression.Type == NodeType.Super;
        _calleeMember = _calleeExpression as JintMemberExpression;
        _calleeMember?.HandsOnBaseAsReceiver();
        _calleeMemberFastEligible = _calleeMember is not null
                                    && _calleeMember.IsFastCallEligible
                                    && !expression.IsOptional();
        // An optional call (`f?.()`) stays on the Reference path, which owns the short circuit.
        if (_calleeExpression is JintIdentifierExpression { HasEvalOrArguments: false } identifier
            && !expression.IsOptional())
        {
            identifier.MarkAsCallee();
            _calleeIdentifier = identifier;
        }
        _isTailPosition = ReferenceEquals(expression.UserData, TailCallMarker.Instance);

        // A ChainExpression callee is a chain of its own whose value has already been taken
        // (`(a?.b)()`), so its short circuit is a real undefined and this call must run against it.
        // Anything else is the same chain continuing.
        if (expression.Callee.Type != NodeType.ChainExpression && CanShortCircuit(expression.Callee))
        {
            _calleeExpression.EnableShortCircuitPropagation();
        }

        _argCount = expression.Arguments.Count;
        _fastArgsEligible = !_arguments.HasSpreads && _argCount <= 2;
        _regLaneEligible = !_arguments.HasSpreads && _argCount <= RegisterArguments.Capacity;

        _argumentsMaySuspend = SuspensionPoints.AnyMaySuspend(expression.Arguments.AsSpan());
        _delegatesEvaluation = _calleeIsSuper || _argumentsMaySuspend;
        _mayDiscardPush = _calleeMemberFastEligible && _fastArgsEligible && !_delegatesEvaluation && _argCount == 1
                          && expression.Callee is MemberExpression { Property: Identifier { Name: "push" } };
    }

    /// <summary>
    /// The handler of a call: this one, or the one of a call of a private member or of the <c>super(...args)</c> that
    /// Jint synthesizes.
    /// </summary>
    internal static JintExpression Build(CallExpression expression)
    {
        var call = new JintCallExpression(expression);
        if (call._calleeIsSuper && ReferenceEquals(expression, ClassDefinition._defaultSuperCall))
        {
            return new DefaultSuperCallExpression(call);
        }

        return call is { _calleeExpression: JintPrivateMemberExpression { MayShortCircuit: false }, _argumentsMaySuspend: false }
               && !expression.IsOptional()
            ? new PrivateCallExpression(call)
            : call;
    }

    internal override void EnableShortCircuitPropagation() => _propagatesShortCircuit = true;

    /// <summary>
    /// What this link returns when the chain short-circuits here or below: the signal when the next link
    /// is waiting for it, and the chain's actual value — <c>undefined</c> — when this is the outermost link.
    /// </summary>
    private JsValue ShortCircuit() => _propagatesShortCircuit ? ShortCircuited : JsValue.Undefined;

    private object EvaluateOnEmptyStack(EvaluationContext context)
    {
        context.Engine._stackGuard.StayOnEmptyStack();
        return EvaluateInternal(context);
    }

    internal override bool HasDiscardFastPath => _mayDiscardPush;

    internal override void EvaluateAndDiscard(EvaluationContext context)
    {
        _resultIsUnused = true;
        Evaluate(context);
    }

    protected override object EvaluateInternal(EvaluationContext context)
    {
        var discardPush = false;
        if (_mayDiscardPush)
        {
            discardPush = _resultIsUnused;
            _resultIsUnused = false;
        }

        if (!context.Engine._stackGuard.TryEnterOnCurrentStack())
        {
            return context.Engine._stackGuard.RunOnEmptyStack(EvaluateOnEmptyStack, context);
        }

        if (_delegatesEvaluation)
        {
            return _argumentsMaySuspend ? EvaluateSuspendable(context) : SuperCall(context);
        }

        // https://tc39.es/ecma262/#sec-function-calls

        var engine = context.Engine;

        // The frame's suspendable is fixed for the duration of this evaluation (nested calls
        // balance their context push/pop), so capture it once and probe the reference instead
        // of re-reading the execution context after every sub-expression.
        var suspendable = engine.ExecutionContext.Suspendable;
        var tailPosition = ScriptFunction.CanPrepareTailCall(context, _isTailPosition);

        object reference;
        Reference? referenceRecord;
        JsValue func;
        JsValue thisObject;

        // Fast path: non-computed, non-optional member calls (`obj.m()`, `this.left.itemCheck()`,
        // `arr[i].m()`). Reuses JintMemberExpression's own-property and prototype inline caches to
        // resolve the callee and `this` without renting a Reference. When the resolved value is not
        // callable or the base is a non-object that missed the string-method cache, a Reference is
        // built from the already-evaluated base so the base is never evaluated twice.
        if (_calleeMemberFastEligible && !engine._resolverWatchesValueBase)
        {
            var member = _calleeMember!;
            var fastFunc = member.GetCalleeForCall(context, out var fastThis);
            if (suspendable is not null && suspendable.IsSuspended)
            {
                return fastFunc ?? JsValue.Undefined;
            }

            if (fastFunc is not null)
            {
                func = fastFunc;
                thisObject = fastThis;
                if (IsCallableFlagged(func))
                {
                    referenceRecord = null;
                    reference = func;
                }
                else
                {
                    referenceRecord = engine._referencePool.Rent(fastThis, member.DeterminedPropertyString, engine.ExecutionContext.Strict, thisValue: null);
                    reference = referenceRecord;
                }
            }
            else
            {
                referenceRecord = engine._referencePool.Rent(fastThis, member.DeterminedPropertyString, engine.ExecutionContext.Strict, thisValue: null);
                func = engine.GetValue(referenceRecord, false);
                thisObject = referenceRecord.ThisValue;
                reference = referenceRecord;
            }
        }
        else if (_calleeIdentifier is { } identifier
                 && !engine._hasWithEnvironment
                 && !engine._resolverWatchesUnresolvable
                 && !engine._resolverWatchesCallee)
        {
            // Identifier lane. EvaluateCall (https://tc39.es/ecma262/#sec-evaluatecall) takes the callee's
            // value from its Reference and the this value from the base environment's WithBaseObject,
            // which is undefined for every environment but a with-object's. With no with
            // statement ever run there is none on any chain, so the value can come from the identifier's own
            // read path — its slot, global and environment caches — and no Reference is built for a call by
            // name. The read happens exactly once either way: an unresolvable name throws the same
            // ReferenceError from it, and a value that is not callable gets the reference the error
            // messages below are built from, by name only, rather than being read a second time.
            func = identifier.GetValue(context);
            thisObject = JsValue.Undefined;
            if (IsCallableFlagged(func))
            {
                referenceRecord = null;
                reference = func;
            }
            else
            {
                referenceRecord = engine._referencePool.Rent(JsValue.Undefined, identifier.Identifier.Value, engine.ExecutionContext.Strict, thisValue: null);
                reference = referenceRecord;
            }
        }
        else
        {
            var calleeReference = _calleeExpression.Evaluate(context);

            // Narrowed up front rather than after the exits below, so every one of them can hand the
            // rented Reference back. GetValue is called with returnReferenceToPool: false because the
            // reference is still needed for the this-binding and for the "not a function" messages, so
            // releasing it is this method's job on every path it can leave by.
            referenceRecord = calleeReference as Reference;

            // Check for generator suspension after evaluating callee
            if (suspendable is not null && suspendable.IsSuspended)
            {
                // Resume re-evaluates the callee and rents its own reference, so this one is done with.
                engine._referencePool.Return(referenceRecord);
                return calleeReference as JsValue ?? JsValue.Undefined;
            }

            if (ReferenceEquals(calleeReference, ShortCircuited))
            {
                // The callee link short-circuited, so this call is skipped along with the rest of the
                // chain — its arguments are never evaluated. A callee that merely evaluated to undefined
                // is *not* this case and falls through to the "not a function" throw below.
                return ShortCircuit();
            }

            func = engine.GetValue(calleeReference, false);

            // This link's own `?.(`: the value being called is nullish, so the chain short-circuits here.
            if (func.IsNullOrUndefined() && _expression.IsOptional())
            {
                engine._referencePool.Return(referenceRecord);
                return ShortCircuit();
            }

            if (ReferenceEquals(func, engine.Realm.Intrinsics.Eval)
                && referenceRecord != null
                && !referenceRecord.IsPropertyReference
                && CommonProperties.Eval.Equals(referenceRecord.ReferencedName))
            {
                return HandleEval(context, func, engine, referenceRecord);
            }

            // https://tc39.es/ecma262/#sec-evaluatecall

            if (referenceRecord is not null)
            {
                if (referenceRecord.IsPropertyReference)
                {
                    thisObject = referenceRecord.ThisValue;
                }
                else
                {
                    var baseValue = referenceRecord.Base;

                    // deviation from the spec to support null-propagation helper;
                    // since the unresolvable reference base is a sentinel (not undefined), also
                    // consult the resolver for unresolvable references so a call to an undefined
                    // name is routed through it instead of casting the sentinel to an Environment
                    if (engine._resolverWatchesUnresolvable
                        && (baseValue.IsNullOrUndefined() || referenceRecord.IsUnresolvableReference)
                        && engine._referenceResolver.TryUnresolvableReference(engine, referenceRecord, out var value))
                    {
                        thisObject = value;
                    }
                    else
                    {
                        var refEnv = (Environment) baseValue;
                        thisObject = refEnv.WithBaseObject();
                    }
                }
            }
            else
            {
                thisObject = JsValue.Undefined;
            }

            reference = calleeReference;
        }

        var tailCall = tailPosition && func is ScriptFunction;

        // Fast-call lane. Gated on callee identity, so a re-assigned or shadowed built-in, a different
        // engine's instance, or any non-built-in callee simply misses and takes the path below.
        // Debug mode is excluded because the debugger walks the call stack. No argument can suspend
        // here, where they go straight into locals: _delegatesEvaluation sends those that can elsewhere.
        if (_fastArgsEligible
            && ReferenceEquals(func, _fastCallee)
            && _fastShape.Supported
            && !engine._isDebugMode)
        {
            // Snapshot the shape beside the guard, i.e. before any argument expression can run. An
            // argument can re-enter this very node and re-cache it against a different callee, and
            // the guards this dispatch consults must be the ones belonging to the callee it is about
            // to invoke — otherwise a re-entrant re-cache could route it under another built-in's
            // Variadic verdict, or elide a frame that error.stack can observe.
            var shape = _fastShape;

            var arg0 = _argCount >= 1 ? _arguments.GetValue(context, 0) : JsValue.Undefined;
            var arg1 = _argCount >= 2 ? _arguments.GetValue(context, 1) : JsValue.Undefined;

            // Everything the reference was kept for has been read (the this-binding above; the
            // "not a function" messages below cannot be reached from here, the callee is callable).
            if (referenceRecord is not null)
            {
                engine._referencePool.Return(referenceRecord);
            }

            // Asked after the argument, which may have frozen the array, changed a prototype or given this site another
            // callee. An array that cannot simply take the element goes to the built-in, which reports why.
            if (discardPush
                && _fastCalleeIsPush
                && ReferenceEquals(func, _fastCallee)
                && thisObject is JsArray { CanUseFastAccess: true } array
                && array.TryAppendDense(array.GetLength(), arg0))
            {
                return JsValue.Undefined;
            }

            return FastCall(engine, Unsafe.As<Function>(func), shape, thisObject, arg0, arg1);
        }

        // Register-argument lane for interpreted callees, strictly additive to the built-in lane
        // above: a call that took that lane has already returned, and every other call pays exactly
        // one reference compare against a field that is null unless this site's last callee was an
        // eligible ScriptFunction. Everything else the lane needs — the argument evaluation, the
        // reference return, the frame and the dispatch — lives in RegisterLaneCall, so this method
        // grows by the guard alone.
        if (ReferenceEquals(func, _regCallee))
        {
            return RegisterLaneCall(context, engine, Unsafe.As<ScriptFunction>(func), thisObject, referenceRecord, tailCall);
        }

        var arguments = this._arguments.ArgumentListEvaluation(context, this, out var rented);

        // Check for generator suspension after argument evaluation
        if (suspendable is not null && suspendable.IsSuspended)
        {
            // When suspended mid-arglist, ExpressionCache keeps the array alive
            // in suspend data and returns rented=false, so we don't release it here.
            if (rented && arguments is not null)
            {
                engine._jsValueArrayPool.ReturnArray(arguments);
            }

            // Resume re-evaluates the callee and rents its own reference, so this one is done with.
            engine._referencePool.Return(referenceRecord);
            return func; // Return any value, caller will check Suspended
        }

        if (!func.IsObject()
            && (!engine._resolverWatchesCallee || !engine._referenceResolver.TryGetCallable(engine, reference, out func)))
        {
            ThrowMemberIsNotFunction(referenceRecord, reference, engine);
        }

        if (!IsCallableFlagged(func))
        {
            ThrowReferenceNotFunction(referenceRecord, reference, engine);
        }

        if (tailCall)
        {
            if (referenceRecord is not null)
            {
                engine._referencePool.Return(referenceRecord);
            }

            var tailTarget = (ScriptFunction) func;
            if (_regLaneEligible && !ReferenceEquals(tailTarget, _regProbedCallee))
            {
                ProbeRegisterCallee(tailTarget);
            }

            return engine.RentTailCallRequest(
                tailTarget,
                thisObject,
                arguments,
                rented,
                _calleeExpression);
        }

        var callable = Unsafe.As<ICallable>(func);

        // Ensure logic is in sync between Call, Construct, engine.Invoke and JintCallExpression: the
        // call-stack frame and the pop in a finally, and the ScriptFunction-vs-native branch.
        //
        // NOT the native stack probe, which is asymmetric on purpose: only Engine.Call's and
        // Engine.Construct's copies have one (Engine.CallNativeFunction). ClrFunction, HostFunction,
        // DelegateWrapper and BindFunction probe at the top of their own Call, which is what covers this
        // copy and the ~170 other sites that invoke ICallable.Call with no dispatcher above them, so a
        // probe here would be the second one on every host method call and would guard nothing new. Do
        // not restore the symmetry; Jint/Constraints/AGENTS.md carries the rule and what it guards.

        JsValue result;
        if (IsFunctionFlagged(func))
        {
            var functionInstance = Unsafe.As<Function>(func);
            var callStack = engine.CallStack;
            var recursionDepth = callStack.Push(functionInstance, _calleeExpression, engine.ExecutionContext);

            if (recursionDepth > engine._maxRecursionDepth)
            {
                // automatically pops the current element as it was never reached
                engine.AbandonImplicitMemoryOperation();
                Throw.RecursionDepthOverflowException(callStack);
            }

            try
            {
                result = functionInstance is ScriptFunction scriptFunction
                    ? scriptFunction.CallWithStackFrame(thisObject, arguments)
                    : functionInstance.Call(thisObject, arguments);
            }
            finally
            {
                // if call stack was reset due to recursive call to engine or similar, we might not have it anymore
                callStack.TryPopAndDiscard();
            }

            // Populate the fast-call cache after a successful dispatch, so the *next* evaluation of
            // this site can take the lane above. Deliberately after the call: asking the callee for
            // its shape is only worth it once we know this site actually reaches a Function.
            if (_fastArgsEligible && !ReferenceEquals(functionInstance, _fastCallee))
            {
                _fastCallee = functionInstance;
                _fastShape = functionInstance.GetFastCallShape(_argCount);
                _fastCalleeIsPush = _mayDiscardPush
                                    && ReferenceEquals(functionInstance, engine.Realm.Intrinsics.Array.PrototypeObject._originalPushFunction);
            }

            // Same deal for the register lane, in its own slots. Recorded against _regProbedCallee
            // rather than _regCallee so a callee the probe rejects is remembered as rejected —
            // otherwise a site whose callee never qualifies would re-probe on every dispatch.
            //
            // The build-time half of the gate is tested first, so a site the lane could never arm
            // neither probes nor remembers. Remembering is not free there: _regProbedCallee is a
            // strong reference, and a ScriptFunction drags its closure environment along, so a site
            // with five arguments or a spread would pin one such graph for the engine's lifetime in
            // exchange for a lane it can never take.
            if (_regLaneEligible && !ReferenceEquals(functionInstance, _regProbedCallee))
            {
                ProbeRegisterCallee(functionInstance);
            }
        }
        else
        {
            result = callable.Call(thisObject, arguments);
        }

        if (rented)
        {
            engine._jsValueArrayPool.ReturnArray(arguments);
        }

        // The fast member-call lane never rents a Reference, so skip the call on that path rather
        // than entering Return only to have it discover the null.
        if (referenceRecord is not null)
        {
            engine._referencePool.Return(referenceRecord);
        }

        return result;
    }

    /// <summary>
    /// <c>o.#m(…)</c> with arguments that do not suspend
    /// (https://tc39.es/ecma262/#sec-function-calls-runtime-semantics-evaluation), without a <see cref="Reference"/>
    /// unless an error message or a host's resolver needs one. It uses the lanes and the callee caches of
    /// <see cref="EvaluateInternal"/>, whose comments say what their conditions are for. <see cref="PrivateCallExpression"/>
    /// comes straight here, so that no other call pays for it, and a recursion does not have both methods on the stack.
    /// </summary>
    internal JsValue PrivateMemberCall(EvaluationContext context)
    {
        var engine = context.Engine;
        if (engine._resolverWatchesValueBase)
        {
            return EvaluateSuspendable(context);
        }

        var tailPosition = ScriptFunction.CanPrepareTailCall(context, _isTailPosition);

        var member = Unsafe.As<JintPrivateMemberExpression>(_calleeExpression);
        var thisObject = member.EvaluateBase(context);
        if (thisObject is null)
        {
            // The object suspended, and resumes through its own handler.
            return JsValue.Undefined;
        }

        var func = member.GetElement(context, thisObject);

        if (_fastArgsEligible
            && ReferenceEquals(func, _fastCallee)
            && _fastShape.Supported
            && !engine._isDebugMode)
        {
            // Read before an argument can run this node again.
            var shape = _fastShape;
            var arg0 = _argCount >= 1 ? _arguments.GetValue(context, 0) : JsValue.Undefined;
            var arg1 = _argCount >= 2 ? _arguments.GetValue(context, 1) : JsValue.Undefined;
            return FastCall(engine, Unsafe.As<Function>(func), shape, thisObject, arg0, arg1);
        }

        if (ReferenceEquals(func, _regCallee))
        {
            return RegisterLaneCall(context, engine, Unsafe.As<ScriptFunction>(func), thisObject, referenceRecord: null, tailPosition);
        }

        object reference = IsCallableFlagged(func) ? func : member.RentReference(context, thisObject);
        var arguments = _arguments.ArgumentListEvaluation(context, this, out var rented);
        var result = CompleteCall(engine, func, thisObject, reference, arguments, rented, tailPosition);

        if (IsFunctionFlagged(func))
        {
            var function = Unsafe.As<Function>(func);
            if (_fastArgsEligible && !ReferenceEquals(function, _fastCallee))
            {
                _fastCallee = function;
                _fastShape = function.GetFastCallShape(_argCount);
            }

            if (_regLaneEligible && !ReferenceEquals(function, _regProbedCallee))
            {
                ProbeRegisterCallee(function);
            }
        }

        return result;
    }

    /// <summary>
    /// A call one of whose arguments may suspend the frame. EvaluateCall resolves the function and its this
    /// value once, before ArgumentListEvaluation
    /// (https://tc39.es/ecma262/#sec-function-calls-runtime-semantics-evaluation,
    /// https://tc39.es/ecma262/#sec-evaluatecall,
    /// https://tc39.es/ecma262/#sec-runtime-semantics-argumentlistevaluation), so a resume must go back into the
    /// arguments with them rather than evaluate the callee again.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A resume replays the statement the frame suspended in. The argument list keeps the arguments that
    /// completed, in its own resume buffer, but evaluating the callee again re-ran everything in it: the inner
    /// call of <c>o.m(1).m(await x)</c>, a getter on the callee, a callee or receiver reassigned inside the
    /// arguments, and in an async generator an <c>await</c> in the callee that a <c>yield</c> in the arguments had
    /// already cleared from the memo (sebastienros/jint#4314). So when the arguments suspend, what the callee
    /// resolved to is parked on the suspendable keyed by this handler (<see cref="CallSuspendData"/>; handler
    /// trees are shared, so it cannot be a field), and the resume that re-enters the handler takes it back
    /// instead of evaluating the callee. The argument buffer is keyed by <see cref="_arguments"/> here rather
    /// than by this handler, since one key holds one entry. A direct <c>eval</c> stops at a suspended argument
    /// list as well, rather than evaluating code with the placeholder standing in for the argument.
    /// </para>
    /// <para>
    /// This is <see cref="EvaluateInternal"/>'s generic lane with that bookkeeping added, and none of its fast
    /// lanes: the built-in and register lanes never serve a frame that can suspend, and the member-call lane
    /// produces the same answer as the generic one. Only a site <see cref="SuspensionPoints"/> flags at build
    /// time comes here, through the test <c>super(…)</c> always cost, so no other call pays for it. It keeps the
    /// dispatch in sync with the generic lane, and records nothing in the lanes' callee caches.
    /// </para>
    /// </remarks>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private JsValue EvaluateSuspendable(EvaluationContext context)
    {
        if (_calleeIsSuper)
        {
            return SuspendableSuperCall(context);
        }

        var engine = context.Engine;
        var suspendable = engine.ExecutionContext.Suspendable;
        var tailPosition = ScriptFunction.CanPrepareTailCall(context, _isTailPosition);

        object reference;
        JsValue func;
        JsValue thisObject;
        bool directEval;

        if (suspendable is { IsResuming: true }
            && suspendable.Data.TryTake(this, out CallSuspendData? parked))
        {
            func = parked.Function;
            thisObject = parked.ThisValue;
            reference = parked.Callee!;
            directEval = parked.DirectEval;
        }
        else
        {
            var calleeReference = _calleeExpression.Evaluate(context);
            var calleeRecord = calleeReference as Reference;

            if (suspendable is not null && suspendable.IsSuspended)
            {
                // The callee itself suspended, and it resumes through its own handler, which rents a new
                // reference; nothing has been resolved yet that the arguments would need kept.
                engine._referencePool.Return(calleeRecord);
                return calleeReference as JsValue ?? JsValue.Undefined;
            }

            if (ReferenceEquals(calleeReference, ShortCircuited))
            {
                return ShortCircuit();
            }

            func = engine.GetValue(calleeReference, false);

            if (func.IsNullOrUndefined() && _expression.IsOptional())
            {
                engine._referencePool.Return(calleeRecord);
                return ShortCircuit();
            }

            directEval = ReferenceEquals(func, engine.Realm.Intrinsics.Eval)
                         && calleeRecord != null
                         && !calleeRecord.IsPropertyReference
                         && CommonProperties.Eval.Equals(calleeRecord.ReferencedName);

            if (directEval || calleeRecord is null)
            {
                thisObject = JsValue.Undefined;
            }
            else if (calleeRecord.IsPropertyReference)
            {
                thisObject = calleeRecord.ThisValue;
            }
            else
            {
                // The same deviation as the generic lane, for the null-propagation helper.
                var baseValue = calleeRecord.Base;
                if (engine._resolverWatchesUnresolvable
                    && (baseValue.IsNullOrUndefined() || calleeRecord.IsUnresolvableReference)
                    && engine._referenceResolver.TryUnresolvableReference(engine, calleeRecord, out var value))
                {
                    thisObject = value;
                }
                else
                {
                    thisObject = ((Environment) baseValue).WithBaseObject();
                }
            }

            reference = calleeReference;
        }

        var arguments = _arguments.ArgumentListEvaluation(context, _arguments, out var rented);

        if (suspendable is not null && suspendable.IsSuspended)
        {
            // The argument list keeps its own buffer and returned rented=false. The reference stays rented: it is
            // parked with the rest, and only the evaluation that completes the call hands it back.
            var data = suspendable.Data.GetOrCreate<CallSuspendData>(this);
            data.Function = func;
            data.ThisValue = thisObject;
            data.Callee = reference;
            data.DirectEval = directEval;
            return func;
        }

        if (directEval)
        {
            return PerformDirectEval(engine, func, (Reference) reference, arguments, rented);
        }

        return CompleteCall(engine, func, thisObject, reference, arguments, rented, tailPosition);
    }

    /// <summary>
    /// EvaluateCall (https://tc39.es/ecma262/#sec-evaluatecall) once the arguments are in hand, for the methods that
    /// do not go through all of <see cref="EvaluateInternal"/>. Hands <paramref name="reference"/> back to the pool
    /// when it is a <see cref="Reference"/>, and <paramref name="arguments"/> when <paramref name="rented"/>.
    /// </summary>
    private JsValue CompleteCall(
        Engine engine,
        JsValue func,
        JsValue thisObject,
        object reference,
        JsCallArguments arguments,
        bool rented,
        bool tailPosition)
    {
        var referenceRecord = reference as Reference;
        var tailCall = tailPosition && func is ScriptFunction;

        if (!func.IsObject()
            && (!engine._resolverWatchesCallee || !engine._referenceResolver.TryGetCallable(engine, reference, out func)))
        {
            ThrowMemberIsNotFunction(referenceRecord, reference, engine);
        }

        if (!IsCallableFlagged(func))
        {
            ThrowReferenceNotFunction(referenceRecord, reference, engine);
        }

        if (referenceRecord is not null)
        {
            engine._referencePool.Return(referenceRecord);
        }

        if (tailCall)
        {
            return engine.RentTailCallRequest(
                (ScriptFunction) func,
                thisObject,
                arguments,
                rented,
                _calleeExpression);
        }

        // The generic lane's dispatch; see the note there on keeping it in sync with Engine.Call.
        JsValue result;
        if (IsFunctionFlagged(func))
        {
            var functionInstance = Unsafe.As<Function>(func);
            var callStack = engine.CallStack;
            var recursionDepth = callStack.Push(functionInstance, _calleeExpression, engine.ExecutionContext);

            if (recursionDepth > engine._maxRecursionDepth)
            {
                // automatically pops the current element as it was never reached
                engine.AbandonImplicitMemoryOperation();
                Throw.RecursionDepthOverflowException(callStack);
            }

            try
            {
                result = functionInstance is ScriptFunction scriptFunction
                    ? scriptFunction.CallWithStackFrame(thisObject, arguments)
                    : functionInstance.Call(thisObject, arguments);
            }
            finally
            {
                // if call stack was reset due to recursive call to engine or similar, we might not have it anymore
                callStack.TryPopAndDiscard();
            }
        }
        else
        {
            result = Unsafe.As<ICallable>(func).Call(thisObject, arguments);
        }

        if (rented)
        {
            engine._jsValueArrayPool.ReturnArray(arguments);
        }

        return result;
    }

    /// <summary>
    /// Decides whether <paramref name="functionInstance"/> can be dispatched through
    /// <see cref="ScriptFunction.CallFromRegisters"/> and records the verdict for this site. Kept out
    /// of line because it runs at most once per distinct callee, on the already-slow generic path,
    /// and because everything it settles here is one reference compare at dispatch time.
    /// </summary>
    /// <remarks>
    /// Only reached for a site whose argument shape can arm the lane at all — see
    /// <see cref="_regLaneEligible"/>, which the caller tests first — so what is left to settle is
    /// the callee.
    /// </remarks>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private void ProbeRegisterCallee(Function functionInstance)
    {
        _regProbedCallee = functionInstance;
        var scriptFunction = functionInstance as ScriptFunction;
        _regState = scriptFunction?.GetRegisterCallState();
        _regCallee = _regState is null ? null : scriptFunction;
    }

    /// <summary>
    /// Invokes an interpreted callee through its register-argument entry point, evaluating this
    /// site's arguments straight into locals instead of into a rented <c>JsCallArguments</c>. The
    /// call-stack frame is deliberately kept: unlike the built-in lane's leaf shapes, a script body
    /// can throw and read <c>error.stack</c>, where its own frame is observable.
    /// </summary>
    /// <remarks>
    /// <paramref name="target"/> arrives as a parameter and <see cref="_regState"/> is read as the
    /// first statement, i.e. both are snapshotted before any argument expression can run. That
    /// ordering is required, not incidental: an argument can re-enter this very node —
    /// <c>function h() { return f(h()); }</c> recurses through the same handler — and a re-entrant
    /// evaluation taking the generic path re-probes and overwrites the cache, so reading the state
    /// afterwards could hand this frame another function's slot layout. <c>_argCount</c> is readonly
    /// and safe to read at any point.
    /// </remarks>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private JsValue RegisterLaneCall(
        EvaluationContext context,
        Engine engine,
        ScriptFunction target,
        JsValue thisObject,
        Reference? referenceRecord,
        bool tailCall)
    {
        var state = _regState!;

        var arg0 = _argCount >= 1 ? _arguments.GetValue(context, 0) : JsValue.Undefined;
        var arg1 = _argCount >= 2 ? _arguments.GetValue(context, 1) : JsValue.Undefined;
        var arg2 = _argCount >= 3 ? _arguments.GetValue(context, 2) : JsValue.Undefined;
        var arg3 = _argCount >= 4 ? _arguments.GetValue(context, 3) : JsValue.Undefined;

        // Everything the reference was kept for has been read (the this-binding at the call site; the
        // "not a function" messages cannot be reached from here, the callee is callable).
        if (referenceRecord is not null)
        {
            engine._referencePool.Return(referenceRecord);
        }

        if (tailCall)
        {
            return engine.RentTailCallRequest(
                target,
                thisObject,
                arg0,
                arg1,
                arg2,
                arg3,
                _argCount,
                state,
                _calleeExpression);
        }

        var callStack = engine.CallStack;
        var recursionDepth = callStack.Push(target, _calleeExpression, engine.ExecutionContext);

        if (recursionDepth > engine._maxRecursionDepth)
        {
            // automatically pops the current element as it was never reached
            engine.AbandonImplicitMemoryOperation();
            Throw.RecursionDepthOverflowException(callStack);
        }

        try
        {
            return target.CallFromRegisters(
                thisObject,
                arg0,
                arg1,
                arg2,
                arg3,
                _argCount,
                state,
                ownsFrame: true);
        }
        finally
        {
            // if call stack was reset due to recursive call to engine or similar, we might not have it anymore
            callStack.TryPopAndDiscard();
        }
    }

    /// <summary>
    /// Whether <paramref name="value"/> is a <see cref="Function"/>, decided by the
    /// <see cref="InternalTypes.Function"/> flag instead of a class-hierarchy walk. Only functions get a
    /// call-stack frame, so this runs on every dispatched call; <see cref="Function"/> is abstract with
    /// many subclasses, which is exactly the shape `is` resolves via <c>CastHelpers.IsInstanceOfClass</c>.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsFunctionFlagged(JsValue value)
    {
        var flagged = (value._type & InternalTypes.Function) != InternalTypes.Empty;
        Debug.Assert(flagged == value is Function, $"InternalTypes.Function disagrees with `is Function` for {value.GetType()}");
        return flagged;
    }

    /// <summary>
    /// Whether <paramref name="value"/> implements <see cref="ICallable"/>, decided by the
    /// <see cref="InternalTypes.Callable"/> flag instead of an `is ICallable` interface-map scan.
    /// Every <see cref="ICallable"/> root sets the flag in its constructor, so the two answers are
    /// equivalent by construction — asserted here so a future ICallable implementer that forgets
    /// the flag trips in debug builds rather than silently losing callability.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsCallableFlagged(JsValue value)
    {
        var flagged = (value._type & InternalTypes.Callable) != InternalTypes.Empty;
        Debug.Assert(flagged == value is ICallable, $"InternalTypes.Callable disagrees with `is ICallable` for {value.GetType()}");
        return flagged;
    }

    /// <summary>
    /// Invokes a built-in through its arity-specialized entry point, eliding the call-stack frame
    /// only when the shape's guards hold for these exact values.
    /// </summary>
    /// <remarks>
    /// The leaf test is per-call and not per-method on purpose: <c>Math.abs(x)</c> cannot reach user
    /// code when <c>x</c> is a number, but with an object it coerces through <c>valueOf</c>, and that
    /// user code can both throw and read <c>error.stack</c> — where the built-in's own frame is
    /// observable. Anything that fails a guard keeps its frame and only takes the argument-passing
    /// half of the optimization.
    /// <para>
    /// <paramref name="shape"/> arrives as a parameter rather than being re-read from
    /// <see cref="_fastShape"/>, because by this point the site's arguments have been evaluated and
    /// one of them may have re-entered this node and re-cached it against a different callee. The
    /// guards consulted here must belong to <paramref name="target"/>.
    /// </para>
    /// </remarks>
    private JsValue FastCall(Engine engine, Function target, FastCallShape shape, JsValue thisObject, JsValue arg0, JsValue arg1)
    {
        if (shape.Variadic)
        {
            return FastCallVariadic(engine, target, shape, thisObject, arg0, arg1);
        }

        if (shape.IsLeafFor(thisObject, arg0, arg1))
        {
#if DEBUG
            // try/finally so a throw out of a mis-annotated built-in cannot strand the debug
            // counter above zero and poison every later assertion on this thread. Compiled out
            // rather than left to [Conditional] emptying the finally, so Release codegen on the
            // engine's fastest lane carries no exception-handling region at all.
            LeafCallGuard.Enter();
            try
            {
                return target.CallFast(thisObject, arg0, arg1);
            }
            finally
            {
                LeafCallGuard.Exit();
            }
#else
            return target.CallFast(thisObject, arg0, arg1);
#endif
        }

        var callStack = engine.CallStack;
        var recursionDepth = callStack.Push(target, _calleeExpression, engine.ExecutionContext);

        if (recursionDepth > engine._maxRecursionDepth)
        {
            engine.AbandonImplicitMemoryOperation();
            Throw.RecursionDepthOverflowException(callStack);
        }

        try
        {
            return target.CallFast(thisObject, arg0, arg1);
        }
        finally
        {
            callStack.TryPopAndDiscard();
        }
    }

#if NET8_0_OR_GREATER
    /// <summary>
    /// Stack storage for the argument span a variadic built-in receives. It exists only because a
    /// <see cref="ReadOnlySpan{T}"/> needs contiguous memory and <see cref="JsValue"/> is a managed
    /// type, so <c>stackalloc</c> cannot supply it; the length matches the fast-call lane's two
    /// argument registers, which is the widest site the lane serves.
    /// </summary>
    [InlineArray(2)]
    private struct TwoArguments
    {
        private JsValue _element0;
    }
#endif

    /// <summary>
    /// The <see cref="FastCallShape.Variadic"/> lane: same dispatch as <see cref="FastCall"/>, but the
    /// built-in takes a <c>[Rest]</c> tail and so is handed a span sized to the site's real arity.
    /// The site's arity is a build-time constant and spreads are excluded, which is what makes the
    /// span's length knowable without walking an argument array.
    /// </summary>
    /// <remarks>
    /// On runtimes with inline arrays the buffer is stack memory and the lane allocates nothing;
    /// elsewhere it falls back to the same pooled array the framed path would have rented, which
    /// costs what today's path costs rather than adding to it.
    /// </remarks>
    private JsValue FastCallVariadic(Engine engine, Function target, FastCallShape shape, JsValue thisObject, JsValue arg0, JsValue arg1)
    {
        var count = _argCount;

#if NET8_0_OR_GREATER
        TwoArguments buffer = default;
        buffer[0] = arg0;
        buffer[1] = arg1;
        return InvokeVariadic(engine, target, shape, thisObject, arg0, arg1, ((ReadOnlySpan<JsValue>) buffer).Slice(0, count));
#else
        var rented = engine._jsValueArrayPool.RentArray(count);
        if (count >= 1)
        {
            rented[0] = arg0;
        }
        if (count >= 2)
        {
            rented[1] = arg1;
        }

        try
        {
            return InvokeVariadic(engine, target, shape, thisObject, arg0, arg1, new ReadOnlySpan<JsValue>(rented, 0, count));
        }
        finally
        {
            engine._jsValueArrayPool.ReturnArray(rented);
        }
#endif
    }

    /// <summary>
    /// The frame decision for the variadic lane, kept identical to <see cref="FastCall"/>'s: the
    /// guards are consulted before the frameless branch is entered, and the debug leaf audit brackets
    /// it, so a mis-annotated variadic built-in trips the same assertions as any other.
    /// </summary>
    private JsValue InvokeVariadic(
        Engine engine,
        Function target,
        FastCallShape shape,
        JsValue thisObject,
        JsValue arg0,
        JsValue arg1,
        ReadOnlySpan<JsValue> arguments)
    {
        if (shape.IsLeafFor(thisObject, arg0, arg1))
        {
#if DEBUG
            LeafCallGuard.Enter();
            try
            {
                return target.CallFastVariadic(thisObject, arguments);
            }
            finally
            {
                LeafCallGuard.Exit();
            }
#else
            return target.CallFastVariadic(thisObject, arguments);
#endif
        }

        var callStack = engine.CallStack;
        var recursionDepth = callStack.Push(target, _calleeExpression, engine.ExecutionContext);

        if (recursionDepth > engine._maxRecursionDepth)
        {
            engine.AbandonImplicitMemoryOperation();
            Throw.RecursionDepthOverflowException(callStack);
        }

        try
        {
            return target.CallFastVariadic(thisObject, arguments);
        }
        finally
        {
            callStack.TryPopAndDiscard();
        }
    }

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowReferenceNotFunction(Reference? referenceRecord1, object reference, Engine engine)
    {
        var message = $"{DescribeCallee(referenceRecord1, reference)} is not a function";
        Throw.TypeError(engine.Realm, message);
    }

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowMemberIsNotFunction(Reference? referenceRecord1, object reference, Engine engine)
    {
        var message = referenceRecord1 == null
            ? $"{DescribeCallee(referenceRecord1, reference)} is not a function"
            : $"Property '{referenceRecord1.ReferencedName}' of object is not a function";
        Throw.TypeError(engine.Realm, message);
    }

    /// <summary>
    /// A description of the callee for an error message, built without running user JavaScript — see
    /// <see cref="Throw.SafeToDisplayString"/> for why interpolating an evaluated <see cref="JsValue"/>
    /// directly is a bug. A named callee is quoted by name; an unnamed one (the result of a call, an
    /// index, a parenthesized expression) is quoted by value as far as that is safe.
    /// </summary>
    private static string DescribeCallee(Reference? referenceRecord, object reference)
    {
        if (referenceRecord is not null)
        {
            // A referenced name is a property key, i.e. a String or a Symbol; both render from own state.
            return Throw.SafeToDisplayString(referenceRecord.ReferencedName);
        }

        return reference is JsValue value ? Throw.SafeToDisplayString(value) : "expression";
    }

    // Kept out of line: inlined, it would grow EvaluateInternal for a path no fast lane takes.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private JsValue HandleEval(EvaluationContext context, JsValue func, Engine engine, Reference referenceRecord)
    {
        var argList = _arguments.ArgumentListEvaluation(context, this, out var rented);
        return PerformDirectEval(engine, func, referenceRecord, argList, rented);
    }

    /// <summary>
    /// The direct-eval half of EvaluateCall once the arguments are in hand: evaluates the first one as code in the
    /// caller's context. Hands <paramref name="referenceRecord"/> back to the pool, and <paramref name="argList"/>
    /// when <paramref name="rented"/>.
    /// </summary>
    private JsValue PerformDirectEval(Engine engine, JsValue func, Reference referenceRecord, JsValue[] argList, bool rented)
    {
        if (argList.Length == 0)
        {
            engine._referencePool.Return(referenceRecord);
            return JsValue.Undefined;
        }

        var evalFunctionInstance = (EvalFunction) func;
        var evalArg = argList[0];
        var strictCaller = engine.ExecutionContext.Strict;
        var evalRealm = evalFunctionInstance._realm;
        var direct = !_expression.IsOptional();

        var value = evalFunctionInstance.PerformEval(evalArg, evalRealm, strictCaller, direct);

        if (rented)
        {
            engine._jsValueArrayPool.ReturnArray(argList);
        }
        engine._referencePool.Return(referenceRecord);

        return value;
    }

    private ObjectInstance SuperCall(EvaluationContext context)
    {
        var engine = context.Engine;
        var thisEnvironment = (FunctionEnvironment) engine.ExecutionContext.GetThisEnvironment();
        var newTarget = engine.GetNewTarget(thisEnvironment);
        var func = GetSuperConstructor(thisEnvironment);

        var rented = false;
        var defaultSuperCall = ReferenceEquals(_expression, ClassDefinition._defaultSuperCall);

        JsValue[] argList;
        if (defaultSuperCall)
        {
            argList = _arguments.DefaultSuperCallArgumentListEvaluation(context);
            // The synthesized call is nowhere in the script. The class is what a stack can show for it, here and in
            // ScriptFunction.ConstructSynthesized.
            context.PrepareFor((Node) thisEnvironment._functionObject._functionDefinition!.SourceTextNode);
        }
        else
        {
            argList = _arguments.ArgumentListEvaluation(context, this, out rented);
        }

        if (func is null || !func.IsConstructor)
        {
            if (rented)
            {
                engine._jsValueArrayPool.ReturnArray(argList);
            }
            Throw.TypeError(engine.Realm, "Not a constructor");
        }

        var result = ((IConstructor) func).Construct(argList, newTarget);

        var thisER = (FunctionEnvironment) engine.ExecutionContext.GetThisEnvironment();
        thisER.BindThisValue(result);
        var F = thisER._functionObject;

        result.InitializeInstanceElements((ScriptFunction) F);

        if (rented)
        {
            engine._jsValueArrayPool.ReturnArray(argList);
        }

        return result;
    }

    /// <summary>
    /// <see cref="SuperCall"/> for a <c>super(…)</c> whose arguments may suspend, which only an async arrow
    /// function inside a derived constructor can hold. SuperCall looks the parent constructor up before
    /// ArgumentListEvaluation (https://tc39.es/ecma262/#sec-super-keyword-runtime-semantics-evaluation), so it is
    /// parked with the suspended arguments, and a suspended argument list stops the call: constructing then would
    /// hand the parent the suspension placeholder and bind <c>this</c>, and the resume would call super a second
    /// time. What follows the arguments is <see cref="SuperCall"/>'s, repeated rather than shared so that method
    /// compiles as it did.
    /// </summary>
    private JsValue SuspendableSuperCall(EvaluationContext context)
    {
        var engine = context.Engine;
        var suspendable = engine.ExecutionContext.Suspendable;
        var thisEnvironment = (FunctionEnvironment) engine.ExecutionContext.GetThisEnvironment();
        var newTarget = engine.GetNewTarget(thisEnvironment);

        ObjectInstance? func;
        if (suspendable is { IsResuming: true }
            && suspendable.Data.TryTake(this, out CallSuspendData? parked))
        {
            func = parked.Function as ObjectInstance;
        }
        else
        {
            func = GetSuperConstructor(thisEnvironment);
        }

        var argList = _arguments.ArgumentListEvaluation(context, _arguments, out var rented);
        if (suspendable is not null && suspendable.IsSuspended)
        {
            suspendable.Data.GetOrCreate<CallSuspendData>(this).Function = (JsValue?) func ?? JsValue.Null;
            return JsValue.Undefined;
        }

        if (func is null || !func.IsConstructor)
        {
            if (rented)
            {
                engine._jsValueArrayPool.ReturnArray(argList);
            }
            Throw.TypeError(engine.Realm, "Not a constructor");
        }

        var result = ((IConstructor) func).Construct(argList, newTarget);

        var thisER = (FunctionEnvironment) engine.ExecutionContext.GetThisEnvironment();
        thisER.BindThisValue(result);
        var F = thisER._functionObject;

        result.InitializeInstanceElements((ScriptFunction) F);

        if (rented)
        {
            engine._jsValueArrayPool.ReturnArray(argList);
        }

        return result;
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-getsuperconstructor
    /// </summary>
    private static ObjectInstance? GetSuperConstructor(FunctionEnvironment thisEnvironment)
    {
        var envRec = thisEnvironment;
        var activeFunction = envRec._functionObject;
        var superConstructor = activeFunction.GetPrototypeOf();
        return superConstructor;
    }

}

/// <summary>
/// The <c>super(...args)</c> of a default constructor. It is no node of the script, so nothing may be located there, also
/// not what runs after it: the last node stays the one that ran last in the parent, as in
/// <c>ScriptFunction.ConstructSynthesized</c>. The general handler does the call.
/// </summary>
internal sealed class DefaultSuperCallExpression : JintExpression
{
    private readonly JintCallExpression _general;

    public DefaultSuperCallExpression(JintCallExpression general) : base(general._expression)
    {
        _general = general;
    }

    protected override object EvaluateInternal(EvaluationContext context) => _general.EvaluateWithoutNodeTracking(context);

    public override JsValue GetValue(EvaluationContext context) => (JsValue) EvaluateInternal(context);
}

internal sealed class TailCallMarker
{
    internal static readonly TailCallMarker Instance = new();

    private TailCallMarker()
    {
    }
}
