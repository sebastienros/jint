using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using Jint.Native;
using Jint.Native.AsyncFunction;
using Jint.Native.AsyncGenerator;
using Jint.Native.Disposable;
using Jint.Native.Function;
using Jint.Native.Generator;
using Jint.Native.Iterator;
using Jint.Native.Object;
using Jint.Native.Promise;
using Jint.Runtime.Descriptors;
using Jint.Runtime.Environments;
using Jint.Runtime.Interop;
using Jint.Runtime.Interpreter.Expressions;
using Environment = Jint.Runtime.Environments.Environment;

namespace Jint.Runtime.Interpreter.Statements;

/// <summary>
/// https://tc39.es/ecma262/#sec-for-in-and-for-of-statements
/// </summary>
internal sealed class JintForInForOfStatement : JintIterationStatement<Statement>
{
    private readonly Node _leftNode;
    private readonly Statement _forBody;
    private readonly Expression _rightExpression;
    private readonly IterationKind _iterationKind;

    private readonly ProbablyBlockStatement _body;
    private readonly JintExpression? _expr;
    private readonly DestructuringPattern? _assignmentPattern;

    // Whether the head's pattern contains an await or a yield of the enclosing frame, so that it takes the
    // destructuring's resumable lane and a suspension inside it parks the iteration it belongs to.
    private readonly bool _patternMaySuspend;

    // Whether the frame can suspend while the loop runs, so that an iteration has to be kept for the resume: in the
    // head's target, in the body, or by the loop itself. The right-hand side is over by then.
    private readonly bool _loopMaySuspend;
    private readonly JintExpression _right;
    private readonly List<Key>? _tdzNames;
    private readonly bool _destructuring;
    private readonly LhsKind _lhsKind;
    private readonly DisposeHint _disposeHint;

    // AnnexB B.3.6: for-in initializer expression (e.g., `for (var a = expr in obj)`)
    private readonly JintExpression? _forInVarInitializer;
    private readonly JintIdentifierExpression? _forInVar;

    // Per-iteration environment reuse: for-of/for-in create a fresh binding per iteration with
    // no copy step, so when nothing in the body (or a destructuring default) captures the
    // environment, one fixed-slot environment reset per iteration is unobservable, unless the
    // loop suspends and has to find the environment again — and its stable identity keeps
    // per-node slot caches in the body hot. The pooled instance lives on this handler (per
    // statement list); the Interlocked + engine-identity discipline mirrors
    // JintForStatement._cachedLoopEnv (a cached env must never pin a foreign engine, #2560).
    private readonly bool _canReuseIterationEnv;
    private readonly Key[]? _iterationSlotNames;
    private readonly Binding[]? _iterationSlotTemplates;
    private DeclarativeEnvironment? _cachedIterationEnv;

    // Per-statement pooled for-in key iterator (Enumerate kind only). Each loop entry otherwise allocates
    // a fresh ForInIterator plus, on the first prototype-chain descent, a List<CompletedLevel>. Reused only
    // by a loop that cannot suspend (it then runs to completion, freeing the instance by the finally) and
    // taken via Interlocked.Exchange, so a nested/recursive enumeration of the SAME statement finds the cache
    // emptied and allocates its own — pooling never shares live enumeration state. Engine-identity checked,
    // mirroring _cachedIterationEnv (a cached instance must never pin/serve a foreign engine, #2560).
    private IteratorInstance.ForInIterator? _cachedForInIterator;

    // Fast identifier assignment target for non-lexical, non-destructuring heads (`for (var k in obj)`,
    // `for (k in obj)`): avoids renting a Reference and calling PutValue on every iteration when the
    // target resolves to a mutable slot or cached writable global property.
    private readonly JintIdentifierExpression? _lhsFastIdentifier;
    private SlotLocationCache _lhsSlotCache;

    public JintForInForOfStatement(ForInStatement statement) : base(statement)
    {
        _leftNode = statement.Left;
        _rightExpression = statement.Right;
        _forBody = statement.Body;
        _iterationKind = IterationKind.Enumerate;
        InitializeLhs(out _lhsKind, out _disposeHint, out _tdzNames, out _destructuring, out _assignmentPattern, out _expr);
        _patternMaySuspend = _assignmentPattern is not null && SuspensionPoints.MaySuspend(_assignmentPattern);
        _loopMaySuspend = SuspensionPoints.MaySuspend(_leftNode) || SuspensionPoints.MaySuspend(_forBody);
        _body = new ProbablyBlockStatement(_forBody);
        _right = JintExpression.Build(_rightExpression);

        // AnnexB B.3.6: for-in with initializer
        if (_leftNode is VariableDeclaration { Kind: VariableDeclarationKind.Var } varDecl
            && varDecl.Declarations[0] is { Init: not null, Id: Identifier id })
        {
            _forInVarInitializer = JintExpression.Build(varDecl.Declarations[0].Init!);
            _forInVar = new JintIdentifierExpression(id);
        }

        InitializeIterationEnvReuse(out _canReuseIterationEnv, out _iterationSlotNames, out _iterationSlotTemplates);
        _lhsFastIdentifier = _lhsKind != LhsKind.LexicalBinding && !_destructuring && _expr is JintIdentifierExpression { HasEvalOrArguments: false } fastId
            ? fastId
            : null;
    }

    public JintForInForOfStatement(ForOfStatement statement) : base(statement)
    {
        _leftNode = statement.Left;
        _rightExpression = statement.Right;
        _forBody = statement.Body;
        _iterationKind = statement.Await ? IterationKind.AsyncIterate : IterationKind.Iterate;
        InitializeLhs(out _lhsKind, out _disposeHint, out _tdzNames, out _destructuring, out _assignmentPattern, out _expr);
        _patternMaySuspend = _assignmentPattern is not null && SuspensionPoints.MaySuspend(_assignmentPattern);
        _loopMaySuspend = statement.Await
                          || _disposeHint == DisposeHint.Async
                          || SuspensionPoints.MaySuspend(_leftNode)
                          || SuspensionPoints.MaySuspend(_forBody);

        // Only a using or await using head registers resources, and only a body that is not a block can leave as an
        // exception: see DisposingIterationBody. Every other loop runs its body as it always has.
        _body = _disposeHint != DisposeHint.Normal && _forBody is not NestedBlockStatement
            ? new ProbablyBlockStatement(new DisposingIterationBody(JintStatement.Build(_forBody)))
            : new ProbablyBlockStatement(_forBody);
        _right = JintExpression.Build(_rightExpression);

        InitializeIterationEnvReuse(out _canReuseIterationEnv, out _iterationSlotNames, out _iterationSlotTemplates);
        _lhsFastIdentifier = _lhsKind != LhsKind.LexicalBinding && !_destructuring && _expr is JintIdentifierExpression { HasEvalOrArguments: false } fastId
            ? fastId
            : null;
    }

    private void InitializeIterationEnvReuse(out bool canReuse, out Key[]? slotNames, out Binding[]? slotTemplates)
    {
        canReuse = false;
        slotNames = null;
        slotTemplates = null;

        // Only plain let/const heads qualify (using/await-using register per-iteration dispose
        // resources on the environment), with 1-16 bindings, and nothing in the body — or in a
        // destructuring pattern's default-value expressions — may capture or escape the
        // per-iteration environment (closures, direct eval).
        if (_lhsKind != LhsKind.LexicalBinding
            || _disposeHint != DisposeHint.Normal
            || _tdzNames is null
            || _tdzNames.Count is 0 or > 16)
        {
            return;
        }

        if (JintFunctionDefinition.EnvironmentEscapeAstVisitor.IsCapturing(_forBody)
            || JintFunctionDefinition.EnvironmentEscapeAstVisitor.MayEscape(_forBody))
        {
            return;
        }

        if (_destructuring
            && (JintFunctionDefinition.EnvironmentEscapeAstVisitor.IsCapturing(_leftNode)
                || JintFunctionDefinition.EnvironmentEscapeAstVisitor.MayEscape(_leftNode)))
        {
            return;
        }

        var kind = ((VariableDeclaration) _leftNode).Kind;
        var names = new Key[_tdzNames.Count];
        var templates = new Binding[_tdzNames.Count];
        for (var i = 0; i < _tdzNames.Count; i++)
        {
            names[i] = _tdzNames[i];
            templates[i] = kind == VariableDeclarationKind.Const
                ? new Binding(null!, canBeDeleted: false, mutable: false, strict: true)
                : new Binding(null!, canBeDeleted: false, mutable: true, strict: false);
        }

        slotNames = names;
        slotTemplates = templates;
        canReuse = true;
    }

    private void InitializeLhs(
        out LhsKind lhsKind,
        out DisposeHint disposeHint,
        out List<Key>? tdzNames,
        out bool destructuring,
        out DestructuringPattern? assignmentPattern,
        out JintExpression? expr)
    {
        lhsKind = LhsKind.Assignment;
        disposeHint = DisposeHint.Normal;
        tdzNames = null;
        destructuring = false;
        assignmentPattern = null;
        expr = null;
        switch (_leftNode)
        {
            case VariableDeclaration variableDeclaration:
                {
                    lhsKind = variableDeclaration.Kind == VariableDeclarationKind.Var
                        ? LhsKind.VarBinding
                        : LhsKind.LexicalBinding;

                    disposeHint = variableDeclaration.Kind.GetDisposeHint();

                    var variableDeclarationDeclaration = variableDeclaration.Declarations[0];
                    var id = variableDeclarationDeclaration.Id;
                    if (lhsKind == LhsKind.LexicalBinding)
                    {
                        tdzNames = new List<Key>(1);
                        id.GetBoundNames(tdzNames);
                    }

                    if (id is DestructuringPattern pattern)
                    {
                        destructuring = true;
                        assignmentPattern = pattern;
                    }
                    else
                    {
                        var identifier = (Identifier) id;
                        expr = new JintIdentifierExpression(identifier);
                    }

                    break;
                }
            case DestructuringPattern pattern:
                destructuring = true;
                assignmentPattern = pattern;
                break;
            case MemberExpression memberExpression:
                expr = new JintMemberExpression(memberExpression);
                break;
            default:
                expr = _leftNode is Expression expression
                    ? JintExpression.Build(expression)
                    : new JintIdentifierExpression((Identifier) _leftNode);
                break;
        }
    }

    protected override Completion ExecuteInternal(EvaluationContext context)
    {
        var engine = context.Engine;
        var suspendable = engine.ExecutionContext.Suspendable;

        // Check if we're resuming from a yield/await inside this for-of/for-await-of loop
        IteratorInstance? keyResult = null;
        ForOfSuspendData? suspendData = null;
        ForAwaitSuspendData? forAwaitSuspendData = null;
        var resuming = false;

        if (suspendable is { IsResuming: true })
        {
            // Try sync for-of suspend data first (generators)
            if (suspendable.Data.TryGet(this, out suspendData))
            {
                if (suspendData!.DisposeInProgress)
                {
                    return ResumeFromDispose(context, suspendable, suspendData);
                }
                // We're resuming into this for-of loop - use the saved iterator
                keyResult = suspendData.Iterator;
                resuming = true;
            }
            // Try async for-await-of suspend data
            else if (suspendable.Data.TryGet(this, out forAwaitSuspendData))
            {
                if (forAwaitSuspendData!.DisposeInProgress)
                {
                    return ResumeFromDispose(context, suspendable, forAwaitSuspendData);
                }

                // Resuming from AsyncIteratorClose's Await (step 4.d). The settlement is read from
                // the suspend data, never from _resumeWithThrow below: a rejected close is only
                // sometimes a throw, and steps 5-8 are what decide.
                if (forAwaitSuspendData.CloseInProgress)
                {
                    return ResumeFromAsyncClose(context, suspendable, forAwaitSuspendData);
                }

                // Check if we're resuming from a rejection in an async function - if so, throw the error
                var asyncFunction = engine.ExecutionContext.AsyncFunction;
                if (asyncFunction is not null && asyncFunction._lastAwaitNode == this && asyncFunction._resumeWithThrow)
                {
                    var error = suspendable.SuspendedValue ?? JsValue.Undefined;
                    suspendable.IsResuming = false;
                    asyncFunction._lastAwaitNode = null;
                    asyncFunction._resumeWithThrow = false;
                    suspendable.Data.Clear(this);

                    Throw.JavaScriptException(engine, error, _statement!.Location);
                    return default;
                }

                // Check if we're resuming from a rejection in an async generator - if so, throw the error
                if (forAwaitSuspendData.RejectedValue is { } rejectedValue)
                {
                    suspendable.IsResuming = false;
                    ForgetStepSuspension(engine);
                    suspendable.Data.Clear(this);

                    Throw.JavaScriptException(engine, rejectedValue, _statement!.Location);
                    return default;
                }

                // We're resuming into this for-await-of loop - use the saved iterator
                keyResult = forAwaitSuspendData.Iterator;
                resuming = true;
                // Only clear IsResuming if NOT resuming from yield inside destructuring
                // (yield needs IsResuming to be true to return the resume value)
                if (forAwaitSuspendData.CurrentValue is null)
                {
                    suspendable.IsResuming = false;
                    ForgetStepSuspension(engine);
                }
            }
        }

        if (!resuming)
        {
            // Normal execution - create new iterator via HeadEvaluation
            if (!HeadEvaluation(context, out keyResult))
            {
                return new Completion(CompletionType.Normal, JsValue.Undefined, _statement);
            }
        }

        var iteratorKind = _iterationKind == IterationKind.AsyncIterate ? IteratorKind.Async : IteratorKind.Sync;
        return BodyEvaluation(context, _expr, in _body, keyResult!, _iterationKind, _lhsKind, suspendData, resuming, iteratorKind);
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-runtime-semantics-forin-div-ofheadevaluation-tdznames-expr-iterationkind
    /// </summary>
    private bool HeadEvaluation(EvaluationContext context, [NotNullWhen(true)] out IteratorInstance? result)
    {
        var engine = context.Engine;
        var suspendable = engine.ExecutionContext.Suspendable;

        LoopHeadSuspendData? resumed = null;
        if (suspendable is { IsResuming: true })
        {
            suspendable.Data.TryTake(this, out resumed);
        }

        var oldEnv = resumed?.OuterEnvironment ?? engine.ExecutionContext.LexicalEnvironment;

        // AnnexB B.3.6: evaluate for-in initializer before the right-hand expression, but not again when that
        // expression resumes.
        if (_forInVarInitializer is not null && resumed is null)
        {
            // Only sloppy code has this form, so no name is refused.
            JintAssignmentExpression.SimpleAssignmentExpression.AssignToIdentifier(
                context,
                _forInVar!,
                _forInVarInitializer,
                hasEvalOrArguments: false);

            if (context.IsSuspended())
            {
                result = null;
                return false;
            }
        }

        // Spec only requires the TDZ environment when there are TDZ names to protect (lexical
        // heads); var/assignment forms evaluate the right-hand side in the current environment.
        var exprValue = _tdzNames is null ? _right.GetValue(context) : EvaluateRightWithTdzNames(context, _tdzNames, oldEnv);

        // Check if execution suspended during the right-hand-side evaluation (e.g., await in array)
        if (context.IsSuspended())
        {
            suspendable!.Data.GetOrCreate<LoopHeadSuspendData>(this).OuterEnvironment = oldEnv;

            // Return false with null - the for-await statement will return normally and the
            // statement list's suspension check will handle saving the index for resume.
            result = null;
            return false;
        }

        if (_iterationKind == IterationKind.Enumerate)
        {
            if (exprValue.IsNullOrUndefined())
            {
                result = null;
                return false;
            }

            var obj = TypeConverter.ToObject(engine.Realm, exprValue);

            // Reuse a parked iterator when the loop cannot suspend — it then
            // runs start-to-finish, so the instance is free again by BodyEvaluation's finally. Interlocked
            // take empties the cache, so a nested/recursive enumeration of the same statement allocates its
            // own instance and never shares live state.
            IteratorInstance.ForInIterator? pooled = null;
            if (!_loopMaySuspend)
            {
                pooled = System.Threading.Interlocked.Exchange(ref _cachedForInIterator, null);
            }

            if (pooled is not null && pooled.BelongsTo(engine))
            {
                pooled.ResetForReuse(obj);
                result = pooled;
            }
            else
            {
                result = new IteratorInstance.ForInIterator(engine, obj);
            }
        }
        else if (_iterationKind == IterationKind.AsyncIterate)
        {
            // GetIterator(obj, async), https://tc39.es/ecma262/#sec-getiterator: a built-in iterator object
            // (arr.values(), map.entries(), ...) has no @@asyncIterator, so step 1.b wraps the sync iterator
            // its @@iterator hands back in CreateAsyncFromSyncIterator, whose next() and return() each await.
            // Adopting the built-in iterator as the record, as the sync kind below once did, skipped both awaits
            // (sebastienros/jint#4392).
            result = exprValue.GetIterator(engine.Realm, Native.Generator.GeneratorKind.Async).Iterator;
        }
        else
        {
            // GetIterator(obj, sync) for every operand. A built-in iterator object used to be adopted as the record
            // directly, which ignored any @@iterator or `next` but the built-in ones (sebastienros/jint#4405); its
            // TryGetIterator now answers that same record, without a property read, whenever both are built-in.
            result = exprValue.GetIterator(engine.Realm).Iterator;
        }

        return true;
    }

    /// <summary>
    /// The steps of HeadEvaluation that evaluate the right-hand side while the names of the head are uninitialized.
    /// The outer environment comes back for every completion, so also when the expression throws.
    /// </summary>
    private JsValue EvaluateRightWithTdzNames(EvaluationContext context, List<Key> tdzNames, Environment oldEnv)
    {
        var engine = context.Engine;
        var tdz = JintEnvironment.NewDeclarativeEnvironment(engine, oldEnv);
        foreach (var name in tdzNames)
        {
            tdz.CreateMutableBinding(name);
        }

        engine.UpdateLexicalEnvironment(tdz);
        try
        {
            return _right.GetValue(context);
        }
        finally
        {
            engine.UpdateLexicalEnvironment(oldEnv);
        }
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-runtime-semantics-forin-div-ofbodyevaluation-lhs-stmt-iterator-lhskind-labelset
    /// </summary>
    private Completion BodyEvaluation(
        EvaluationContext context,
        JintExpression? lhs,
        in ProbablyBlockStatement stmt,
        IteratorInstance iteratorRecord,
        IterationKind iterationKind,
        LhsKind lhsKind,
        ForOfSuspendData? suspendData = null,
        bool resuming = false,
        IteratorKind iteratorKind = IteratorKind.Sync)
    {
        var engine = context.Engine;

        // null while nothing can suspend, which is what lets the loop run without any of the bookkeeping below
        var suspendable = _loopMaySuspend ? engine.ExecutionContext.Suspendable : null;
        var oldEnv = engine.ExecutionContext.LexicalEnvironment;

        // When resuming from await/yield inside a body with let declarations,
        // the saved execution context has a block-scoped environment. Restore
        // the correct outer env from suspend data.
        if (resuming && suspendData?.OuterEnv is not null)
        {
            oldEnv = suspendData.OuterEnv;
            engine.UpdateLexicalEnvironment(oldEnv);
        }
        else if (resuming && iteratorKind == IteratorKind.Async
                 && suspendable?.Data.TryGet<ForAwaitSuspendData>(this, out var forAwaitEntryData) == true
                 && forAwaitEntryData is { CurrentValue: not null, OuterEnv: not null })
        {
            // Same restoration for a for-await-of resuming from a suspension INSIDE the
            // loop body (CurrentValue set): the saved execution context's lexical env is
            // the env at the await itself (e.g. the body block's env). Leaving oldEnv
            // pointing there would parent the NEXT iteration's environment under the
            // previous iteration's body block — and the block's env-reuse cache then
            // re-attaches that block env under the new iteration env, creating a CYCLIC
            // environment chain that turns the next identifier lookup into an infinite
            // walk. (A resume from the awaited next() suspends at loop level, where the
            // context env already is the outer env — nothing to restore.)
            oldEnv = forAwaitEntryData.OuterEnv;
            engine.UpdateLexicalEnvironment(oldEnv);
        }

        // Reusable fixed-slot iteration environment: gated on a loop that cannot suspend so a
        // pooled env never round-trips through suspend/resume save-and-restore. ResetSlots at
        // each iteration start re-establishes TDZ; the stable identity keeps body slot caches hot.
        DeclarativeEnvironment? reusableEnv = null;
        if (_canReuseIterationEnv && suspendable is null)
        {
            var cachedEnv = System.Threading.Interlocked.Exchange(ref _cachedIterationEnv, null);
            if (cachedEnv is not null && ReferenceEquals(cachedEnv._engine, engine))
            {
                cachedEnv._outerEnv = oldEnv;
                reusableEnv = cachedEnv;
            }
            else
            {
                reusableEnv = JintEnvironment.NewDeclarativeEnvironment(engine, oldEnv);
                reusableEnv._slotNames = _iterationSlotNames;
                reusableEnv._slots = (Binding[]) _iterationSlotTemplates!.Clone();
            }
        }

        // Restore accumulated value if resuming
        var v = suspendData?.AccumulatedValue ?? JsValue.Undefined;
        var destructuring = _destructuring;
        string? lhsName = null;

        var completionType = CompletionType.Normal;
        var close = false;
        Exception? thrownOutOfAsyncLoop;

        try
        {
            while (true)
            {
                // Steps 8.a-8.f (next(), the await, the non-object check, the "done" read and the
                // "value" read) all propagate with ?, and step 8.e returns iterationResult when done
                // — none of them reaches IteratorClose. So the loop enters every iteration with
                // nothing to close, and only a completed step (below) arms it. Re-arming per
                // iteration is what keeps a next() that throws on the SECOND step from closing on
                // the strength of the first step's success.
                close = false;

                if (suspendable is not null)
                {
                    engine.ExecutionContext.ClearCompletedAwaitsIfNotResuming();
                }

                DeclarativeEnvironment? iterationEnv = null;
                JsValue nextValue;
                var skipLhsSetup = false;

                // Skip TryIteratorStep if we're resuming and already have a current value
                // (this happens when yield occurred during body execution or destructuring)
                if (resuming && suspendData?.CurrentValue is not null)
                {
                    nextValue = suspendData.CurrentValue;
                    iterationEnv = suspendData.IterationEnv;
                    skipLhsSetup = suspendData.LhsBindingComplete;
                    suspendData.CurrentValue = null; // Clear after use
                    suspendData.LhsBindingComplete = false; // Save block re-sets if body re-suspends
                    resuming = false; // Only skip step on first iteration after resume

                    // Restore the iteration environment if it was saved
                    if (iterationEnv is not null)
                    {
                        engine.UpdateLexicalEnvironment(iterationEnv);
                    }
                }
                else if (resuming && iteratorKind == IteratorKind.Async
                         && suspendable?.Data.TryGet<ForAwaitSuspendData>(this, out var asyncResumeData) == true
                         && asyncResumeData?.CurrentValue is not null)
                {
                    // Resuming from a yield/await inside the loop body (LhsBindingComplete,
                    // saved before the body ran) or from a yield inside destructuring
                    // (LhsBindingComplete false) in for-await-of — re-enter the CURRENT
                    // iteration instead of awaiting the iterator's next result.
                    nextValue = asyncResumeData.CurrentValue;
                    iterationEnv = asyncResumeData.IterationEnv;
                    skipLhsSetup = asyncResumeData.LhsBindingComplete;
                    asyncResumeData.CurrentValue = null; // Clear after use
                    asyncResumeData.LhsBindingComplete = false; // Save block re-sets if body re-suspends
                    resuming = false;

                    // Restore the iteration environment if it was saved — but never rewind a
                    // FINER-grained environment the resume machinery already restored: an async
                    // function's saved execution context holds the env at the await itself
                    // (e.g. the body block's environment, a descendant of the iteration env when
                    // the body declares let/const). Clobbering it would detach the body block's
                    // fast-forward from its own bindings. Only update when the current env is
                    // not already the iteration env or nested inside it.
                    if (iterationEnv is not null)
                    {
                        var currentEnv = engine.ExecutionContext.LexicalEnvironment;
                        var withinIterationEnv = false;
                        for (var env = currentEnv; env is not null; env = env._outerEnv)
                        {
                            if (ReferenceEquals(env, iterationEnv))
                            {
                                withinIterationEnv = true;
                                break;
                            }
                        }

                        if (!withinIterationEnv)
                        {
                            engine.UpdateLexicalEnvironment(iterationEnv);
                        }
                    }
                }
                else if (iteratorKind == IteratorKind.Async)
                {
                    ObjectInstance nextResult;
                    {
                        // For async iteration, we need to await the Promise from next()
                        // Note: We need direct access to async instances for state manipulation in SuspendForAsyncIteration
                        var asyncInstance = engine.ExecutionContext.AsyncFunction;
                        var asyncGenerator = engine.ExecutionContext.AsyncGenerator;
                        var asyncSuspendData = suspendable?.Data.GetOrCreate<ForAwaitSuspendData>(this);

                        // Resuming from the step's Await (step 8.b), which fulfilled with this value
                        if (asyncSuspendData?.SettledNextResult is { } settledNextResult)
                        {
                            asyncSuspendData.SettledNextResult = null;

                            // Step 8.c: "If nextResult is not an Object, throw a TypeError exception". A plain throw,
                            // with `close` still false, so the iterator is not closed.
                            if (!settledNextResult.IsObject())
                            {
                                ThrowNextResultNotAnObject(engine, settledNextResult);
                                return default;
                            }

                            nextResult = settledNextResult.AsObjectNoTypeCheck();
                            v = asyncSuspendData.AccumulatedValue;

                            // Check if iterator is done
                            var doneVal = nextResult.Get(CommonProperties.Done);
                            if (!doneVal.IsUndefined() && TypeConverter.ToBoolean(doneVal))
                            {
                                // step 8.e: "If done is true, return iterationResult" — no close
                                return new Completion(CompletionType.Normal, v, _statement!);
                            }
                        }
                        else
                        {
                            // Call(iteratorRecord.[[NextMethod]], iteratorRecord.[[Iterator]]) - for async iterators
                            // this returns a Promise. The method is the record's, never `next` read again
                            // (sebastienros/jint#4410).
                            var nextPromise = iteratorRecord.CallNextMethod();

                            // Per spec 13.7.5.13 step 5.b.c: Await(nextResult)
                            // Await step 2: PromiseResolve(%Promise%, nextResult)
                            // This makes constructor lookups observable per spec.
                            var promise = PromiseConstructor.ResolveForAwaitToPromise(engine, nextPromise);

                            // Save current state for resume (including iterator)
                            if (asyncSuspendData is not null)
                            {
                                asyncSuspendData.AccumulatedValue = v;
                                asyncSuspendData.Iterator = iteratorRecord;
                            }

                            // Don't close the iterator when suspending - we'll resume later
                            close = false;

                            // Suspend and await the promise; the resume finds the settled result above
                            return SuspendForAsyncIteration(context, promise, asyncInstance, asyncGenerator, iteratorRecord, v);
                        }
                    }

                    nextValue = nextResult.Get(CommonProperties.Value);
                }
                else
                {
                    // Sync iteration; TryStepValue skips the per-step IteratorResult for iterators that
                    // can (for-in keys, the values of an array, and every step over a Map, a Set, a string
                    // or a typed array) and is the same TryIteratorStep + Get(value) sequence for the rest.
                    if (!iteratorRecord.TryStepValue(out var steppedValue))
                    {
                        // step 8.e: "If done is true, return iterationResult" — no close. An
                        // iterator that runs out is not closed; only an abrupt completion of the
                        // binding or the body (below) reaches IteratorClose.
                        return new Completion(CompletionType.Normal, v, _statement!);
                    }

                    nextValue = steppedValue;
                }

                // The step produced a value, so from here on an abrupt completion is the loop's own
                // (steps 8.i and 8.m) and does reach IteratorClose.
                close = true;

                var valueForResume = nextValue;

                // Skip lhs setup (env creation, BindingInstantiation, destructuring/init) on body
                // resume — bindings already exist in the restored iterationEnv. Re-running
                // destructuring against `valueForResume` would consume a one-shot iterator twice.
                if (!skipLhsSetup)
                {
                    var fastLhsAssigned = false;
                    object lhsRef = null!;
                    if (lhsKind != LhsKind.LexicalBinding)
                    {
                        if (!destructuring)
                        {
                            var fastLhsId = _lhsFastIdentifier;
                            if (fastLhsId is not null
                                && suspendable is null
                                && !context.DebugMode
                                && !engine._hasWithEnvironment
                                && !engine._resolverWatchesUnresolvable
                                && TryAssignLhsIdentifierFast(engine, oldEnv, fastLhsId, nextValue))
                            {
                                fastLhsAssigned = true;
                            }
                            else
                            {
                                lhsRef = lhs!.Evaluate(context);

                                // `for ((await p).a of it)`: the target expression itself suspended, so this is
                                // the suspension sentinel rather than a reference the step's value may be
                                // written through — doing so threw inside a frame that was already suspended
                                // (sebastienros/jint#4086).
                                if (context.IsSuspended())
                                {
                                    close = false; // Don't close iterator, we'll resume later
                                    engine._referencePool.Return(lhsRef as Reference);
                                    ParkIterationInHead(suspendable, iteratorRecord, valueForResume, v, iterationEnv, oldEnv);
                                    completionType = CompletionType.Return;
                                    return new Completion(CompletionType.Return, suspendable?.SuspendedValue ?? nextValue, _statement!);
                                }
                            }
                        }
                    }
                    else if (reusableEnv is not null)
                    {
                        // Fresh per-iteration binding via slot reset (spec has no copy step for
                        // for-in/of, so reuse is unobservable without captures). The single
                        // identifier binding initializes straight into its slot below.
                        ResetSlots(reusableEnv._slots!, _iterationSlotTemplates!);
                        iterationEnv = reusableEnv;
                        engine.UpdateLexicalEnvironment(iterationEnv);
                    }
                    else if (iterationEnv is null)
                    {
                        iterationEnv = JintEnvironment.NewDeclarativeEnvironment(engine, oldEnv);
                        if (_tdzNames != null)
                        {
                            BindingInstantiation(iterationEnv);
                        }
                        engine.UpdateLexicalEnvironment(iterationEnv);

                        if (!destructuring)
                        {
                            var identifier = (Identifier) ((VariableDeclaration) _leftNode).Declarations[0].Id;
                            lhsName ??= identifier.Name;
                            lhsRef = engine.ResolveBinding(lhsName);
                        }
                    }

                    // Otherwise this is a resume inside the head's pattern, and the environment its first attempt
                    // was initializing is current again (restored above). The pattern resumes at the element that
                    // suspended and does not run the ones before it again, so their bindings have to be the ones
                    // already initialized there; a fresh environment would leave them in their temporal dead zone.

                    if (context.DebugMode)
                    {
                        context.Engine.Debugger.OnStep(_leftNode);
                    }

                    if (!destructuring)
                    {
                        if (fastLhsAssigned)
                        {
                            // Already written directly into slot or validated global descriptor above.
                        }
                        else if (reusableEnv is not null)
                        {
                            // single bound name -> slot 0; ChangeValue preserves the const/let flags
                            iterationEnv!.InitializeSlotBinding(0, nextValue);
                        }
                        else
                        {
                            var reference = lhsRef as Reference;
                            if (reference is null)
                            {
                                Throw.ReferenceError(engine.Realm, "Invalid left-hand side in assignment");
                            }
                            // Only a lexical head initializes its binding. An identifier head that declares nothing
                            // (`for (x of xs)`) is an assignment and goes through PutValue like any other: initializing
                            // the binding instead overwrote a const and wrote through a temporal dead zone
                            // (https://tc39.es/ecma262/#sec-runtime-semantics-forin-div-ofbodyevaluation-lhs-stmt-iterator-lhskind-labelset).
                            if (lhsKind == LhsKind.LexicalBinding)
                            {
                                reference.InitializeReferencedBinding(nextValue, _disposeHint);
                            }
                            else
                            {
                                engine.PutValue(reference, nextValue);
                                if (_lhsFastIdentifier is not null && reference.Base is GlobalEnvironment globalEnv)
                                {
                                    _lhsFastIdentifier.TryRememberGlobalBinding(globalEnv);
                                }
                            }

                            // The lhs reference is rented fresh from the pool each iteration by
                            // lhs.Evaluate(context) (identifier/member targets); neither
                            // InitializeReferencedBinding nor PutValue returns it, so a var/assignment
                            // for-in/of target leaked one Reference per key-step. Return it now — the
                            // reference is not read again this iteration.
                            engine._referencePool.Return(reference);
                        }
                    }
                    else
                    {
                        nextValue = _patternMaySuspend
                            ? DestructuringPatternAssignmentExpression.ProcessResumablePattern(
                                context,
                                _assignmentPattern!,
                                valueForResume,
                                iterationEnv,
                                checkPatternPropertyReference: _lhsKind != LhsKind.VarBinding)
                            : DestructuringPatternAssignmentExpression.ProcessPatterns(
                                context,
                                _assignmentPattern!,
                                valueForResume,
                                iterationEnv,
                                checkPatternPropertyReference: _lhsKind != LhsKind.VarBinding);

                        // Check for suspension after destructuring (yield inside pattern)
                        if (context.IsSuspended())
                        {
                            close = false; // Don't close iterator, we'll resume later
                            ParkIterationInHead(suspendable, iteratorRecord, valueForResume, v, iterationEnv, oldEnv);
                            completionType = CompletionType.Return;
                            return new Completion(CompletionType.Return, suspendable?.SuspendedValue ?? nextValue, _statement!);
                        }

                        // Check for return request after destructuring (e.g., generator.return() was called)
                        if (suspendable?.ReturnRequested == true)
                        {
                            completionType = CompletionType.Return;
                            close = false; // Prevent double-close in finally
                            return LeaveOnReturnRequest(context, suspendable, iteratorRecord, iteratorKind, suspendable.SuspendedValue ?? nextValue);
                        }

                        if (lhsKind == LhsKind.Assignment)
                        {
                            // DestructuringAssignmentEvaluation of assignmentPattern using nextValue as the argument.
                        }
#pragma warning disable MA0140
                        else if (lhsKind == LhsKind.VarBinding)
                        {
                            // BindingInitialization for lhs passing nextValue and undefined as the arguments.
                        }
                        else
                        {
                            // BindingInitialization for lhs passing nextValue and iterationEnv as arguments
                        }
#pragma warning restore MA0140
                    }
                }

                // Before executing body, save state in case of yield/await suspension.
                GeneratorInstance? generator = null;
                AsyncGeneratorInstance? asyncGenBody = null;
                if (suspendable is not null)
                {
                    generator = engine.ExecutionContext.Generator;
                    if (generator is not null)
                    {
                        var data = generator.Data.GetOrCreate<ForOfSuspendData>(this, iteratorRecord);
                        data.AccumulatedValue = v;
                        data.CurrentValue = valueForResume;
                        data.IterationEnv = iterationEnv;
                        data.OuterEnv = oldEnv;
                        data.LhsBindingComplete = true;
                    }

                    // For async functions with sync iterators, save state so that if an await
                    // in the body suspends execution, we can resume at the correct iteration
                    // without restarting the whole loop from scratch.
                    var asyncFnBody = engine.ExecutionContext.AsyncFunction;
                    if (iteratorKind == IteratorKind.Sync && asyncFnBody is not null)
                    {
                        var asyncData = asyncFnBody.Data.GetOrCreate<ForOfSuspendData>(this, iteratorRecord);
                        asyncData.AccumulatedValue = v;
                        asyncData.CurrentValue = valueForResume;
                        asyncData.IterationEnv = iterationEnv;
                        asyncData.OuterEnv = oldEnv;
                        asyncData.LhsBindingComplete = true;
                    }

                    // Async generators iterating a SYNC iterable (a plain for...of in an async
                    // generator body) need the same treatment: a yield/await in the body suspends
                    // and later re-enters this statement from the top, and without saved state
                    // the resume path restarts the loop with a fresh iterator — replaying the
                    // first step into the consumed resume value and re-yielding the second
                    // element forever. for-await-of (async iterables) is handled separately via
                    // ForAwaitSuspendData in SuspendForAsyncIteration.
                    asyncGenBody = engine.ExecutionContext.AsyncGenerator;
                    if (iteratorKind == IteratorKind.Sync && asyncGenBody is not null)
                    {
                        var asyncGenData = asyncGenBody.Data.GetOrCreate<ForOfSuspendData>(this, iteratorRecord);
                        asyncGenData.AccumulatedValue = v;
                        asyncGenData.CurrentValue = valueForResume;
                        asyncGenData.IterationEnv = iterationEnv;
                        asyncGenData.OuterEnv = oldEnv;
                        asyncGenData.LhsBindingComplete = true;
                    }

                    // for-await-of (async iterators) needs the same save: an await/yield in the
                    // body suspends and re-enters this statement from the top, and without the
                    // saved current value the resume path would await the iterator's NEXT result
                    // instead of re-entering the current iteration — dropping the in-flight item
                    // and, once the stream ends, silently completing the loop.
                    if (iteratorKind == IteratorKind.Async
                        && (asyncFnBody is not null || asyncGenBody is not null))
                    {
                        var forAwaitData = suspendable.Data.GetOrCreate<ForAwaitSuspendData>(this);
                        forAwaitData.Iterator = iteratorRecord;
                        forAwaitData.AccumulatedValue = v;
                        forAwaitData.CurrentValue = valueForResume;
                        forAwaitData.IterationEnv = iterationEnv;
                        forAwaitData.OuterEnv = oldEnv;
                        forAwaitData.LhsBindingComplete = true;
                    }
                }

                var result = stmt.Execute(context);

                if (suspendable is not null)
                {
                    // Clear current value after successful body execution (not suspended)
                    if (generator is not null && !context.IsSuspended())
                    {
                        if (generator.Data.TryGet<ForOfSuspendData>(this, out var currentData))
                        {
                            currentData!.CurrentValue = null;
                        }
                    }
                    else if (asyncGenBody is not null && !context.IsSuspended())
                    {
                        if (asyncGenBody.Data.TryGet<ForOfSuspendData>(this, out var currentData))
                        {
                            currentData!.CurrentValue = null;
                        }
                    }

                    // The for-await-of current value must clear too once the body has run
                    // without suspending — a stale value would shadow the awaited-next()
                    // resume on a LATER suspension and replay this iteration's item.
                    if (iteratorKind == IteratorKind.Async && !context.IsSuspended()
                        && suspendable.Data.TryGet<ForAwaitSuspendData>(this, out var completedAwaitData))
                    {
                        completedAwaitData!.CurrentValue = null;
                        completedAwaitData.LhsBindingComplete = false;
                    }
                }

                // Step 8.k: DisposeResources(iterationEnv, result), once the body has completed. A body suspended at
                // an await or a yield has not: its resources stay on the iteration environment the resume re-enters,
                // and are disposed when that body completes (sebastienros/jint#4358). Each await DisposeResources owes
                // suspends the async function or the async generator with this loop as the suspension point, and the
                // replayed body re-enters it at ResumeFromDispose.
                if (iterationEnv?.HasDisposeResources == true && !context.IsSuspended())
                {
                    if (DisposeIterationResources(engine, suspendable, iterationEnv, oldEnv, v, iteratorRecord, iteratorKind, result, out var disposed))
                    {
                        // Neither clear the suspend data stored there nor close the iterator on the way out: the loop
                        // resumes.
                        close = false;
                        return new Completion(CompletionType.Normal, JsValue.Undefined, _statement!);
                    }

                    result = disposed;
                }

                if (iterationEnv is not null)
                {
                    engine.UpdateLexicalEnvironment(oldEnv);
                }

                if (!result.Value.IsEmpty)
                {
                    v = result.Value;
                    // Update accumulated value in suspend data
                    if (generator is not null && generator.Data.TryGet<ForOfSuspendData>(this, out var data))
                    {
                        data!.AccumulatedValue = v;
                    }
                    else if (asyncGenBody is not null && asyncGenBody.Data.TryGet<ForOfSuspendData>(this, out var asyncGenAccData))
                    {
                        asyncGenAccData!.AccumulatedValue = v;
                    }
                }

                // Check for suspension - if suspended, we need to exit the loop
                if (context.IsSuspended())
                {
                    // Iterator is already saved in suspend data, just exit
                    close = false; // Don't close - we'll resume
                    var suspendedValue = suspendable?.SuspendedValue ?? result.Value;
                    completionType = CompletionType.Return;
                    return new Completion(CompletionType.Return, suspendedValue, _statement!);
                }

                // Check for return request (e.g., generator.return() was called)
                if (suspendable?.ReturnRequested == true)
                {
                    // Close iterator with Return completion
                    completionType = CompletionType.Return;
                    close = false; // Prevent double-close in finally
                    return LeaveOnReturnRequest(context, suspendable, iteratorRecord, iteratorKind, suspendable.SuspendedValue ?? result.Value);
                }

                if (result.Type == CompletionType.Break && (result.Target == null || string.Equals(result.Target, _statement?.LabelSet?.Name, StringComparison.Ordinal)))
                {
                    completionType = CompletionType.Normal;
                    if (iteratorKind == IteratorKind.Async)
                    {
                        // step 8.j.ii.3: "If iteratorKind is async, return ? AsyncIteratorClose(
                        // iteratorRecord, status)". The close awaits, so it may suspend, and its
                        // rejection outranks this (non-throw) completion — see CloseAsyncIterator.
                        close = false;
                        return CloseAsyncIterator(context, iteratorRecord, new Completion(CompletionType.Normal, v, _statement!));
                    }

                    return new Completion(CompletionType.Normal, v, _statement!);
                }

                if (result.Type != CompletionType.Continue || (result.Target is { } target && !LabelSetContains(target)))
                {
                    completionType = result.Type;
                    if (result.IsAbrupt())
                    {
                        // Same step, for a throw, a return or a jump naming an enclosing label. A
                        // throw completion awaits the close too, even though step 5 then returns it
                        // whatever the close did (sebastienros/jint#4354).
                        if (iteratorKind == IteratorKind.Async)
                        {
                            close = false;
                            return CloseAsyncIterator(context, iteratorRecord, result);
                        }

                        close = true;
                        return result;
                    }
                }
            }
        }
        catch (Exception exception) when (iterationKind == IterationKind.AsyncIterate && close && LeavingAsyncLoopAbruptly(suspendable, exception))
        {
            // A throw, or a generator's return() resumption, that a for-await-of loop's AsyncIteratorClose has to await,
            // which only a frame that has left the unwind can do. Taken below, once the finally has restored the
            // environment the close suspends in. (iterationKind rather than the equivalent iteratorKind: the finally
            // already reads it.)
            close = false;
            thrownOutOfAsyncLoop = exception;
        }
        catch (Exception exception) when (LeavingOnException(exception, out completionType))
        {
            // Unreachable: the filter always declines. Kept as a rethrow so that a filter which one day
            // sometimes accepts still leaves this site behaving exactly as it did before it had one.
            throw;
        }
        finally
        {
            // Step 8.l restores the LexicalEnvironment, after 8.k has disposed the iteration's resources and before 8.m
            // closes the iterator
            // (https://tc39.es/ecma262/#sec-runtime-semantics-forin-div-ofbodyevaluation-lhs-stmt-iterator-lhskind-labelset). A
            // completion the body returned was restored from already; this is the one an exception leaves with, such as a
            // generator's return() resumption at a `yield` that is the whole body. Restored after the close instead, a
            // `return` that threw skipped it, and the catch around the loop saw the loop's bindings.
            engine.UpdateLexicalEnvironment(oldEnv);

            // A loop that is left for good leaves nothing to resume; one whose frame suspended does. Cleared here and not
            // in the filter above, because an exception a filter saw may never leave the loop: a host's own finally can
            // put an error in its place that the body catches, and a generator that went on without the data started the
            // loop over at its next yield.
            if (suspendable is not null && (close || !suspendable.IsSuspended))
            {
                suspendable.Data.Clear(this);
            }

            if (close)
            {
                // IteratorClose discards what `return` raises under a throw completion itself (step 5), and propagates
                // only what must end the run, a constraint that tripped inside `return` among them; under any other
                // completion what it raises is the loop's (https://tc39.es/ecma262/#sec-iteratorclose).
                iteratorRecord.Close(completionType);
            }

            // Park the reusable iteration environment for the next loop entry; reset at park
            // time so the cached env doesn't root the completed loop's values or scope chain.
            // Reuse is gated on a loop that cannot suspend, so it cannot exit suspended.
            if (reusableEnv is not null)
            {
                reusableEnv._outerEnv = null;
                ResetSlots(reusableEnv._slots!, _iterationSlotTemplates!);
                System.Threading.Interlocked.Exchange(ref _cachedIterationEnv, reusableEnv);
            }

            // Park the for-in key iterator for the next entry. Gated on a loop that cannot suspend (it
            // ran to completion, so the instance is no longer referenced by suspend data or the body) and
            // on engine identity. Cleared first so the cache never roots the finished enumeration's object.
            if (iterationKind == IterationKind.Enumerate
                && suspendable is null
                && iteratorRecord is IteratorInstance.ForInIterator forInIterator
                && forInIterator.BelongsTo(engine))
            {
                forInIterator.ClearForPark();
                System.Threading.Interlocked.Exchange(ref _cachedForInIterator, forInIterator);
            }
        }

        // Reached only from the first catch above: every other way out of the loop returns or rethrows.
        return CloseAsyncIteratorOnException(context, iteratorRecord, thrownOutOfAsyncLoop);
    }

    /// <summary>
    /// Parks the iteration whose head suspended, in its pattern or in the object or key of its member target: the
    /// value this step produced and the environment the head was initializing.
    /// </summary>
    /// <remarks>
    /// The resume re-enters this iteration with them rather than stepping the iterator again, and the pattern or the
    /// member resumes where it suspended (sebastienros/jint#4313). Every field is written, since an entry left by an
    /// earlier iteration's body still holds that iteration's environment.
    /// </remarks>
    private void ParkIterationInHead(
        ISuspendable? suspendable,
        IteratorInstance iteratorRecord,
        JsValue currentValue,
        JsValue accumulatedValue,
        DeclarativeEnvironment? iterationEnv,
        Environment outerEnv)
    {
        if (suspendable is null)
        {
            return;
        }

        if (_iterationKind == IterationKind.AsyncIterate)
        {
            var data = suspendable.Data.GetOrCreate<ForAwaitSuspendData>(this);
            data.Iterator = iteratorRecord;
            data.CurrentValue = currentValue;
            data.AccumulatedValue = accumulatedValue;
            data.IterationEnv = iterationEnv;
            data.OuterEnv = outerEnv;
            data.LhsBindingComplete = false;
        }
        else
        {
            var data = suspendable.Data.GetOrCreate<ForOfSuspendData>(this, iteratorRecord);
            data.Iterator = iteratorRecord;
            data.CurrentValue = currentValue;
            data.AccumulatedValue = accumulatedValue;
            data.IterationEnv = iterationEnv;
            data.OuterEnv = outerEnv;
            data.LhsBindingComplete = false;
        }
    }

    /// <summary>
    /// Filter for the catch in <see cref="BodyEvaluation"/> that hands a for-await-of loop's abrupt exit to
    /// <see cref="CloseAsyncIteratorOnException"/>: an exception a script can catch — the ones a statement list would
    /// turn into a throw completion — or a <see cref="GeneratorReturnException"/>, the return completion a <c>yield</c>
    /// in the loop's binding pattern or brace-less body was resumed with, leaving a loop whose iterator is due a close.
    /// Everything else declines into <see cref="LeavingOnException"/> as before, and so does an exception out of a frame
    /// that has already suspended, which must not suspend a second time: what it threw came from the placeholder of the
    /// first suspension.
    /// </summary>
    private static bool LeavingAsyncLoopAbruptly(ISuspendable? suspendable, Exception exception)
        => suspendable is { IsSuspended: false }
           && (exception is GeneratorReturnException || ThrowCompletion.Is(exception));

    /// <summary>
    /// The abrupt status of a for-await-of loop that arrived as an exception — from a body that is not a block, a
    /// destructuring binding, an assignment target — handed to
    /// <see href="https://tc39.es/ecma262/#sec-asynciteratorclose">AsyncIteratorClose</see> exactly as a completion
    /// returned by the body is. The exception becomes that completion the way a statement list makes it one: a throw
    /// completion, debugger report included, or the return completion a <see cref="GeneratorReturnException"/> carries.
    /// </summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private Completion CloseAsyncIteratorOnException(EvaluationContext context, IteratorInstance iteratorRecord, Exception exception)
    {
        var completion = JintStatementList.HandleException(context, exception, this);
        return CloseAsyncIterator(context, iteratorRecord, completion);
    }

    /// <summary>
    /// The way out of the loop for a generator's return() resumption that a <c>yield</c> in its body or binding pattern
    /// handed back in-band, as <see cref="ISuspendable.ReturnRequested"/>: the return completion is the loop's abrupt
    /// status, and the iterator is closed with it before it goes on (ForIn/OfBodyEvaluation steps 8.i and 8.m,
    /// https://tc39.es/ecma262/#sec-runtime-semantics-forin-div-ofbodyevaluation-lhs-stmt-iterator-lhskind-labelset).
    /// For a <c>for await</c> loop that close is
    /// <see href="https://tc39.es/ecma262/#sec-asynciteratorclose">AsyncIteratorClose</see>, so the return completion
    /// waits for what <c>return()</c> answers and loses to a rejection, a throw or a non-object (steps 4.d, 6 and 7);
    /// Jint used to close it with the synchronous IteratorClose, which awaits nothing (sebastienros/jint#4391).
    /// Kept out of <see cref="BodyEvaluation"/>: only a loop a return() resumption leaves reaches it.
    /// </summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private Completion LeaveOnReturnRequest(
        EvaluationContext context,
        ISuspendable suspendable,
        IteratorInstance iteratorRecord,
        IteratorKind iteratorKind,
        JsValue returnValue)
    {
        var completion = new Completion(CompletionType.Return, returnValue, _statement!);
        if (iteratorKind == IteratorKind.Async)
        {
            return CloseAsyncIterator(context, iteratorRecord, completion);
        }

        suspendable.Data.Clear(this);
        iteratorRecord.Close(CompletionType.Return);
        return completion;
    }

    /// <summary>
    /// Exception filter for <see cref="BodyEvaluation"/>, and for the array pattern of a destructuring. It notes the
    /// completion the <c>finally</c> closes the iterator with, and then <em>always declines</em>, so the frame never
    /// enters the unwind of an exception it could only rethrow.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Declining is the point, and it is the point <see cref="JintStatementList.ShouldCatch"/> already
    /// makes for statement lists: a throw from inside a catch handler restarts the two-pass dispatch, so
    /// the runtime cannot collapse the frames it has already searched and each level costs roughly 10 KB
    /// that stays live for the rest of the unwind. A <c>for-of</c> on the recursion path contributes one
    /// such frame per JavaScript call, which is why a constraint exception raised underneath one unwound a
    /// fraction as far as the same exception raised anywhere else — far enough short of the forward
    /// ceiling that <c>Options.LimitRecursion</c> went on killing the process for that shape after the
    /// statement lists had been fixed. A filter is answered in the first pass and leaves nothing behind.
    /// </para>
    /// <para>
    /// <paramref name="completionType"/> can be written from that first pass: it is a local of the invocation being
    /// unwound, its only reader is that invocation's <c>finally</c>, and an exit that is no exception writes it again.
    /// Writing it does not recurse, allocate or throw, which is what a filter owes here — see
    /// <see cref="ExceptionDataHelper.HasJavaScriptLocation"/>. What the loop has suspended with stays until the
    /// <c>finally</c>, since an exception seen in the first pass may be replaced before it reaches the loop.
    /// </para>
    /// <para>
    /// What the loop still does on the way out is unchanged. The <c>finally</c> reads the very
    /// <see cref="CompletionType.Throw"/> written here, so IteratorClose is still performed with a throw
    /// completion — which is what makes a failing <c>return()</c> swallowed rather than allowed to replace
    /// the exception in flight, per step 5 of
    /// <see href="https://tc39.es/ecma262/#sec-iteratorclose">IteratorClose</see>. The one exception that is not a
    /// throw is a <see cref="GeneratorReturnException"/>: the return completion a <c>yield</c> in the loop's binding
    /// pattern or brace-less body was resumed with. It closes a sync iterator with <see cref="CompletionType.Return"/>,
    /// so a failing <c>return()</c> does replace it, as it replaces a <c>return</c> statement's. A loop whose head
    /// declares <c>using</c> never sees one from its body: <see cref="DisposingIterationBody"/> hands the body's
    /// exceptions on as completions, which the iteration's dispose needs.
    /// </para>
    /// <para>
    /// One catch ahead of this filter does accept: a <c>for await</c> loop's throw that a script could catch, or its
    /// generator's return() resumption, because
    /// <see href="https://tc39.es/ecma262/#sec-asynciteratorclose">AsyncIteratorClose</see> awaits and only a frame that
    /// has left the unwind can suspend (<see cref="LeavingAsyncLoopAbruptly"/>, sebastienros/jint#4354 and
    /// sebastienros/jint#4391). That is not the shape above: its handler only parks the exception and returns, the close
    /// runs after the <c>finally</c>, and nothing a statement list would decline is accepted, so a constraint exception
    /// still unwinds through every loop untouched.
    /// </para>
    /// </remarks>
    internal static bool LeavingOnException(Exception exception, out CompletionType completionType)
    {
        completionType = exception is GeneratorReturnException ? CompletionType.Return : CompletionType.Throw;
        return false;
    }

    /// <summary>
    /// Reset the slots of a reused iteration environment to the pre-computed templates (every
    /// binding back to uninitialized/TDZ). Hand-rolled small-array fast path: for-of/for-in
    /// heads hold 1-2 bindings.
    /// </summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    private static void ResetSlots(Binding[] slots, Binding[] templates)
    {
        var len = slots.Length;
        if (len == templates.Length && len <= 4)
        {
            for (var i = 0; i < len; i++)
            {
                slots[i] = templates[i];
            }
        }
        else
        {
            templates.AsSpan().CopyTo(slots);
        }
    }

    private void BindingInstantiation(Environment environment)
    {
        var envRec = (DeclarativeEnvironment) environment;
        var variableDeclaration = (VariableDeclaration) _leftNode;
        var boundNames = new List<Key>();
        variableDeclaration.GetBoundNames(boundNames);
        for (var i = 0; i < boundNames.Count; i++)
        {
            var name = boundNames[i];
            // const, using, and await using all create immutable bindings
            if (variableDeclaration.Kind is VariableDeclarationKind.Const or VariableDeclarationKind.Using or VariableDeclarationKind.AwaitUsing)
            {
                envRec.CreateImmutableBinding(name, strict: true);
            }
            else
            {
                envRec.CreateMutableBinding(name, canBeDeleted: false);
            }
        }
    }

    /// <summary>
    /// Clears the suspension point that <see cref="SuspendForAsyncIteration"/> set on an async generator, once the step
    /// it awaited has resumed. Every other await in an async generator clears its own node the same way.
    /// </summary>
    /// <remarks>
    /// A stale node would hide the next suspension point that publishes no node of its own: the generator's
    /// <c>LastSuspensionNode</c> reads <c>_lastYieldNode</c> before <c>_delegatingYieldNode</c>, so a later
    /// <c>yield*</c> would be reported as suspended at this loop.
    /// </remarks>
    private void ForgetStepSuspension(Engine engine)
    {
        if (engine.ExecutionContext.AsyncGenerator is { } asyncGenerator && ReferenceEquals(asyncGenerator._lastYieldNode, this))
        {
            asyncGenerator._lastYieldNode = null;
        }
    }

    /// <summary>
    /// Suspends the current async function/generator to await the iterator's next() Promise.
    /// </summary>
    private Completion SuspendForAsyncIteration(
        EvaluationContext context,
        JsPromise promise,
        AsyncFunctionInstance? asyncInstance,
        Native.AsyncGenerator.AsyncGeneratorInstance? asyncGenerator,
        IteratorInstance iterator,
        JsValue accumulatedValue)
    {
        var engine = context.Engine;

        if (HostContractVerification.Enabled)
        {
            SuspensionPoints.Verify(engine, _statement!);
        }

        if (asyncInstance is not null)
        {
            // Save iterator and state for resume
            var suspendData = asyncInstance.Data.GetOrCreate<ForAwaitSuspendData>(this);
            suspendData.Iterator = iterator;
            suspendData.AccumulatedValue = accumulatedValue;

            // Suspend async function
            asyncInstance._lastAwaitNode = this;
            asyncInstance._state = AsyncFunctionState.SuspendedAwait;
            asyncInstance._savedContext = engine.ExecutionContext;

            // Per spec Await step 3: PerformPromiseThen(promise, onFulfilled, onRejected) with no
            // resultCapability. The continuation resumes directly inside the reaction job (no
            // extra AddToEventLoop hop) and needs no JS-callable handler pair.
            PromiseOperations.PerformPromiseThen(engine, promise, new ForAwaitFunctionContinuation(this, asyncInstance));

            // Return with completion that signals suspension
            return new Completion(CompletionType.Normal, JsValue.Undefined, _statement!);
        }
        else if (asyncGenerator is not null)
        {
            // Save iterator and state for resume
            var suspendData = asyncGenerator.Data.GetOrCreate<ForAwaitSuspendData>(this);
            suspendData.Iterator = iterator;
            suspendData.AccumulatedValue = accumulatedValue;

            // The suspension point is this loop, as it is for the async function above and for the close
            // (CloseAsyncIterator). The statements around the loop read it through GetSuspensionNode to tell that
            // the resume lands inside them. Without it, each of them took the resume for a fresh entry. An enclosing
            // for ran its init again, so it went back to its first round on every step and never ended. A while, an
            // if or a switch ran its test again, after the body had already changed what that test reads
            // (sebastienros/jint#4504). ForgetStepSuspension clears the node once the step has resumed.
            asyncGenerator._lastYieldNode = this;

            // Mark that we're waiting for the iterator result
            asyncGenerator._asyncGeneratorState = Native.AsyncGenerator.AsyncGeneratorState.SuspendedYield;

            // Capture the current promise capability before suspending —
            // the request was already dequeued by AsyncGeneratorResumeNext() before
            // reaching here, so the queue is now empty. On resume we must continue
            // THIS request's execution, not start a new one via AsyncGeneratorResumeNext().
            //
            // Per spec Await step 3, exactly as the async-function branch above: the continuation resumes
            // inside the reaction job. Await's fulfilledClosure pushes the suspended context back on and
            // resumes it there and then, so the reaction job *is* the resumption and a hop of its own would
            // be a job boundary the algorithm does not have.
            PromiseOperations.PerformPromiseThen(
                engine,
                promise,
                new ForAwaitGeneratorContinuation(this, asyncGenerator, asyncGenerator._currentPromiseCapability!));

            // Return with completion that signals suspension
            return new Completion(CompletionType.Normal, JsValue.Undefined, _statement!);
        }
        else
        {
            // Fallback: synchronously unwrap the promise (blocking)
            try
            {
                var resolvedResult = promise.UnwrapIfPromise(engine.Options.Constraints.PromiseTimeout);
                // Continue normally with the resolved result
                // This won't work correctly for truly async promises
                Throw.TypeError(engine.Realm, "for-await-of requires an async context");
                return default;
            }
            catch (PromiseRejectedException e)
            {
                Throw.JavaScriptException(engine, e.RejectedValue, _statement!.Location);
                return default;
            }
        }
    }

    /// <summary>
    /// Step 8.c of https://tc39.es/ecma262/#sec-runtime-semantics-forin-div-ofbodyevaluation-lhs-stmt-iterator-lhskind-labelset
    /// for a <c>for await</c> step that settled to a primitive. Kept out of <see cref="BodyEvaluation"/>, whose frame
    /// would otherwise carry the message's interpolation; <paramref name="settled"/> is never an object, so rendering it
    /// runs no script.
    /// </summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    [DoesNotReturn]
    private static void ThrowNextResultNotAnObject(Engine engine, JsValue settled)
    {
        Throw.TypeError(engine.Realm, $"Iterator result {settled} is not an object");
    }

    /// <summary>
    /// Await continuation for a for-await-of running inside an async function: stores the
    /// settled step and resumes directly inside the reaction job.
    /// </summary>
    private sealed class ForAwaitFunctionContinuation : IPromiseContinuation
    {
        private readonly JintForInForOfStatement _statement;
        private readonly AsyncFunctionInstance _asyncInstance;

        public ForAwaitFunctionContinuation(JintForInForOfStatement statement, AsyncFunctionInstance asyncInstance)
        {
            _statement = statement;
            _asyncInstance = asyncInstance;
        }

        public void Invoke(Engine engine, JsValue value, ReactionType type)
        {
            if (type == ReactionType.Fulfill)
            {
                // Store the settled value for the resume as it is, a primitive included (sebastienros/jint#4489)
                var resumeSuspendData = _asyncInstance.Data.GetOrCreate<ForAwaitSuspendData>(_statement);
                resumeSuspendData.SettledNextResult = value;

                _asyncInstance._resumeValue = JsValue.Undefined;
                _asyncInstance._resumeWithThrow = false;
            }
            else
            {
                _asyncInstance._resumeValue = value;
                _asyncInstance._resumeWithThrow = true;
            }

            JintAwaitExpression.AsyncFunctionResume(engine, _asyncInstance);
        }

        public void AddWaiting(List<JsPromise> waiting) => ((IPromiseWaiter) _asyncInstance).AddWaiting(waiting);
    }

    /// <summary>
    /// Await continuation for a for-await-of running inside an async generator: hands the
    /// settled value to the suspend data and resumes the current request, inside this reaction
    /// job — the same shape as <see cref="ForAwaitFunctionContinuation"/>, and the same shape
    /// https://tc39.es/ecma262/#await gives every other Await.
    /// </summary>
    private sealed class ForAwaitGeneratorContinuation : IPromiseContinuation
    {
        private readonly JintForInForOfStatement _statement;
        private readonly Native.AsyncGenerator.AsyncGeneratorInstance _asyncGenerator;
        private readonly PromiseCapability _capability;

        public ForAwaitGeneratorContinuation(
            JintForInForOfStatement statement,
            Native.AsyncGenerator.AsyncGeneratorInstance asyncGenerator,
            PromiseCapability capability)
        {
            _statement = statement;
            _asyncGenerator = asyncGenerator;
            _capability = capability;
        }

        public void Invoke(Engine engine, JsValue value, ReactionType type)
        {
            var resumeSuspendData = _asyncGenerator.Data.GetOrCreate<ForAwaitSuspendData>(_statement);
            if (type == ReactionType.Fulfill)
            {
                // Store the settled value for the resume as it is, a primitive included (sebastienros/jint#4489)
                resumeSuspendData.SettledNextResult = value;
            }
            else
            {
                // Store the rejection so ExecuteInternal can propagate it as a throw
                resumeSuspendData.RejectedValue = value;
            }

            // Resume the current request's execution (queue is empty – cannot use AsyncGeneratorResumeNext)
            _asyncGenerator.AsyncGeneratorContinueForAwait(_capability);
        }

        public void AddWaiting(List<JsPromise> waiting) => _capability.AddWaiting(waiting);
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-asynciteratorclose
    /// AsyncIteratorClose for a for-await-of leaving its loop with an abrupt completion — a break, a
    /// return, a jump naming an enclosing label, or a throw. Steps 3 and 4.a-4.c run here; step 4.d's
    /// Await suspends the async function or async generator, and <see cref="ResumeFromAsyncClose"/>
    /// performs steps 5-8 once it settles.
    /// <para>
    /// A generator's return() resumption at a <c>yield</c> in the loop is a return completion like a
    /// <c>return</c> statement's, and closes here as well (<see cref="LeaveOnReturnRequest"/>,
    /// <see cref="CloseAsyncIteratorOnException"/>); it used to take the synchronous close (#4391). The
    /// generator's return request stays set across the Await, as it does across a sync close, and the
    /// statement lists the replay passes through test it only after the loop has completed.
    /// </para>
    /// <para>
    /// The suspension is the whole point. Jint used to perform the synchronous IteratorClose here,
    /// which calls <c>return()</c>, sees the promise it answers with, finds it <em>is</em> an object
    /// and stops — so a <c>return()</c> that rejects was dropped on the floor and
    /// <c>for await (…) { break; }</c> completed normally where step 6 requires the rejection to
    /// become the loop's completion (#3098).
    /// </para>
    /// <para>
    /// A throw completion suspends too. Step 5 returns it whatever the close did, but only after step
    /// 4.d has awaited what <c>return()</c> answered, so the throw reaches the next <c>catch</c> a
    /// microtask (a thenable: its two jobs) after the close — where the synchronous close it used to
    /// take had it arrive at once and never called a thenable's <c>then</c> at all (#4354).
    /// </para>
    /// </summary>
    private Completion CloseAsyncIterator(EvaluationContext context, IteratorInstance iteratorRecord, Completion completion)
    {
        var engine = context.Engine;
        var suspendable = engine.ExecutionContext.Suspendable;

        // The loop is over either way: whatever happens from here, it never resumes iterating.
        suspendable?.Data.Clear(this);

        // Steps 3 and 4.a-4.c. An abrupt completion of either is innerResult: for a throw completion
        // step 5 discards it, and there is no Await to perform; otherwise it propagates as the loop's
        // own, which is step 6.
        JsValue innerResult;
        if (completion.Type == CompletionType.Throw)
        {
            if (!TryStartAsyncCloseDiscardingAbrupt(iteratorRecord, out innerResult))
            {
                return completion;
            }
        }
        else if (!iteratorRecord.TryStartAsyncClose(out innerResult))
        {
            // Step 4.b: If return is undefined, return ? completion.
            return completion;
        }

        // Step 4.d: Await(innerResult).
        var suspended = SuspendForAsyncClose(context, iteratorRecord, innerResult, completion);
        if (suspended is { } suspension)
        {
            return suspension;
        }

        // No async context to suspend in. for-await-of outside one is an early error, so this is the
        // same unreachable fallback SuspendForAsyncIteration keeps: unwrap synchronously and finish
        // the algorithm inline rather than lose the completion.
        try
        {
            var resolved = innerResult.UnwrapIfPromise(engine.Options.Constraints.PromiseTimeout);
            return FinishAsyncIteratorClose(context, iteratorRecord, completion, resolved, rejected: false);
        }
        catch (PromiseRejectedException e)
        {
            return FinishAsyncIteratorClose(context, iteratorRecord, completion, e.RejectedValue, rejected: true);
        }
    }

    /// <summary>
    /// AsyncIteratorClose steps 3 and 4.a-4.c for a throw completion: <see langword="false"/> when there is nothing to
    /// await, because <c>return</c> is undefined (step 4.b) or reading or calling it was abrupt — a throw completion
    /// that step 5 then discards in favour of the loop's own. What is discarded is what
    /// <see cref="IteratorInstance.Close"/> discards for a throw completion: everything but an exception that ends the
    /// run (<see cref="Throw.MustPropagateHostException"/>), so a constraint that trips inside <c>return</c> still stops
    /// the engine.
    /// </summary>
    private static bool TryStartAsyncCloseDiscardingAbrupt(IteratorInstance iteratorRecord, out JsValue innerResult)
    {
        try
        {
            return iteratorRecord.TryStartAsyncClose(out innerResult);
        }
        catch (Exception e) when (!Throw.MustPropagateHostException(e))
        {
            innerResult = JsValue.Undefined;
            return false;
        }
    }

    /// <summary>
    /// Suspends the surrounding async function or async generator on AsyncIteratorClose's Await
    /// (step 4.d), parking the completion steps 5 and 8 still owe. Returns <see langword="null"/>
    /// when there is no async context to suspend in. An Await that is abrupt before it can suspend
    /// finishes the close at once, with its throw completion as innerResult.
    /// </summary>
    private Completion? SuspendForAsyncClose(
        EvaluationContext context,
        IteratorInstance iteratorRecord,
        JsValue innerResult,
        Completion completion)
    {
        var engine = context.Engine;
        var suspendable = engine.ExecutionContext.Suspendable;
        var asyncInstance = engine.ExecutionContext.AsyncFunction;
        var asyncGenerator = engine.ExecutionContext.AsyncGenerator;

        if (suspendable is null || (asyncInstance is null && asyncGenerator is null))
        {
            return null;
        }

        // Await step 2: PromiseResolve(%Promise%, value), whose read of a promise's constructor may throw. Then the Await
        // is abrupt before it suspends, and its throw completion is innerResult, which steps 5-8 take as it is.
        JsPromise promise;
        try
        {
            promise = PromiseConstructor.ResolveForAwaitToPromise(engine, innerResult);
        }
        catch (Exception e) when (ThrowCompletion.Is(e))
        {
            return FinishAsyncIteratorClose(context, iteratorRecord, completion, ThrowCompletion.ValueOf(e, engine.Realm), rejected: true);
        }

        if (HostContractVerification.Enabled)
        {
            SuspensionPoints.Verify(engine, _statement!);
        }

        var data = suspendable.Data.GetOrCreate<ForAwaitSuspendData>(this, iteratorRecord);
        data.Iterator = iteratorRecord;
        data.CloseInProgress = true;
        data.CloseCompletion = completion;
        data.CloseSettledValue = null;
        data.CloseSettledRejected = false;

        if (asyncInstance is not null)
        {
            asyncInstance._lastAwaitNode = this;
            asyncInstance._state = AsyncFunctionState.SuspendedAwait;
            asyncInstance._savedContext = engine.ExecutionContext;
            PromiseOperations.PerformPromiseThen(engine, promise, new AsyncCloseFunctionContinuation(this, asyncInstance));
        }
        else
        {
            asyncGenerator!._lastYieldNode = this;
            asyncGenerator._awaitSuspended = true;
            PromiseOperations.PerformPromiseThen(
                engine,
                promise,
                new AsyncCloseGeneratorContinuation(this, asyncGenerator, asyncGenerator._currentPromiseCapability!));
        }

        return new Completion(CompletionType.Normal, JsValue.Undefined, _statement!);
    }

    /// <summary>
    /// Resume entry point for a for-await-of suspended on AsyncIteratorClose's Await, reached from
    /// <see cref="ExecuteInternal"/> when the parked data says the close is what is in flight.
    /// </summary>
    private Completion ResumeFromAsyncClose(EvaluationContext context, ISuspendable suspendable, ForAwaitSuspendData data)
    {
        var engine = context.Engine;
        var completion = data.CloseCompletion;
        var settled = data.CloseSettledValue ?? JsValue.Undefined;
        var rejected = data.CloseSettledRejected;
        var iteratorRecord = data.Iterator;

        suspendable.IsResuming = false;
        suspendable.Data.Clear(this);

        // Undo the suspension that was armed. A context carries at most one suspendable (see
        // ExecutionContext.Suspendable), so at most one of the two is there and their order does not matter.
        var asyncFn = engine.ExecutionContext.AsyncFunction;
        if (asyncFn is not null)
        {
            asyncFn._resumeValue = null;
            asyncFn._resumeWithThrow = false;
            asyncFn._lastAwaitNode = null;
        }
        else if (engine.ExecutionContext.AsyncGenerator is { } asyncGenerator)
        {
            asyncGenerator._resumeWithThrow = false;
            asyncGenerator._lastYieldNode = null;
        }

        return FinishAsyncIteratorClose(context, iteratorRecord, completion, settled, rejected);
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-asynciteratorclose steps 5-8, applied once the Await of step 4.d
    /// has settled.
    /// <para>
    /// First the built-in iterator under the record releases its native state - a wrapped CLR collection's iterator
    /// disposes its host enumerator - now that the <c>return</c> the close called has settled, and before the steps
    /// below decide what leaves the loop (sebastienros/jint#4406). It is told a throw completion whenever one is what
    /// leaves, so that a host's <c>Dispose</c> cannot replace it. Without a <c>return</c> it was released at step 4.b,
    /// and this is never reached.
    /// </para>
    /// </summary>
    private Completion FinishAsyncIteratorClose(
        EvaluationContext context,
        IteratorInstance? iteratorRecord,
        Completion completion,
        JsValue settled,
        bool rejected)
    {
        var engine = context.Engine;

        // Steps 5 to 8 decide, in the helper every AsyncIteratorClose shares: what the close raises in place of the
        // loop's own completion, a rejection (step 6) or the TypeError for an answer that is not an object (step 7), or
        // nothing, when the completion stands (steps 5 and 8).
        var error = IteratorInstance.AsyncIteratorCloseError(engine.Realm, completion.Type, settled, rejected);

        iteratorRecord?.CloseNativeStateAfterReturn(
            completion.Type == CompletionType.Throw || error is not null ? CompletionType.Throw : completion.Type);

        // A throw completion is handed back as the completion it is rather than raised again: it has been reported to
        // the debugger once already, and a fresh exception would report it a second time and lose the location it was
        // thrown at.
        if (error is null)
        {
            return completion;
        }

        Throw.JavaScriptException(engine, error, _statement!.Location);
        return completion;
    }

    /// <summary>
    /// Await continuation for AsyncIteratorClose step 4.d inside an async function: records how the
    /// close settled and resumes the function, which re-enters this statement at
    /// <see cref="ResumeFromAsyncClose"/>.
    /// </summary>
    private sealed class AsyncCloseFunctionContinuation : IPromiseContinuation
    {
        private readonly JintForInForOfStatement _statement;
        private readonly AsyncFunctionInstance _asyncInstance;

        public AsyncCloseFunctionContinuation(JintForInForOfStatement statement, AsyncFunctionInstance asyncInstance)
        {
            _statement = statement;
            _asyncInstance = asyncInstance;
        }

        public void Invoke(Engine engine, JsValue value, ReactionType type)
        {
            var data = _asyncInstance.Data.GetOrCreate<ForAwaitSuspendData>(_statement);
            data.CloseSettledValue = value;
            data.CloseSettledRejected = type == ReactionType.Reject;

            // The generic resume path must stay neutral: steps 5-8, not _resumeWithThrow, decide
            // whether a rejected close becomes a throw.
            _asyncInstance._resumeValue = JsValue.Undefined;
            _asyncInstance._resumeWithThrow = false;

            JintAwaitExpression.AsyncFunctionResume(engine, _asyncInstance);
        }

        public void AddWaiting(List<JsPromise> waiting) => ((IPromiseWaiter) _asyncInstance).AddWaiting(waiting);
    }

    /// <summary>
    /// Await continuation for AsyncIteratorClose step 4.d inside an async generator. Mirrors
    /// <see cref="AsyncCloseFunctionContinuation"/>, resuming the current request the way a plain
    /// <c>await</c> in a generator body does.
    /// </summary>
    private sealed class AsyncCloseGeneratorContinuation : IPromiseContinuation
    {
        private readonly JintForInForOfStatement _statement;
        private readonly Native.AsyncGenerator.AsyncGeneratorInstance _asyncGenerator;
        private readonly PromiseCapability _capability;

        public AsyncCloseGeneratorContinuation(
            JintForInForOfStatement statement,
            Native.AsyncGenerator.AsyncGeneratorInstance asyncGenerator,
            PromiseCapability capability)
        {
            _statement = statement;
            _asyncGenerator = asyncGenerator;
            _capability = capability;
        }

        public void Invoke(Engine engine, JsValue value, ReactionType type)
        {
            var data = _asyncGenerator.Data.GetOrCreate<ForAwaitSuspendData>(_statement);
            data.CloseSettledValue = value;
            data.CloseSettledRejected = type == ReactionType.Reject;

            _asyncGenerator._nextValue = JsValue.Undefined;
            _asyncGenerator._resumeWithThrow = false;
            _asyncGenerator._awaitSuspended = false;
            _asyncGenerator.AsyncGeneratorContinueForAwait(_capability);
        }

        public void AddWaiting(List<JsPromise> waiting) => _capability.AddWaiting(waiting);
    }

    /// <summary>
    /// Step 8.k for an iteration whose environment holds resources: runs DisposeResources over it with the body's
    /// completion. When an await it owes suspends the frame, parks what <see cref="ResumeFromDispose"/> needs and
    /// returns <see langword="true"/>; otherwise <paramref name="disposed"/> is the completion the iteration goes on
    /// with. Kept out of <see cref="BodyEvaluation"/>, which every loop runs and only a <c>using</c> head reaches this.
    /// </summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private bool DisposeIterationResources(
        Engine engine,
        ISuspendable? suspendable,
        DeclarativeEnvironment iterationEnv,
        Environment oldEnv,
        JsValue v,
        IteratorInstance iteratorRecord,
        IteratorKind iteratorKind,
        Completion result,
        out Completion disposed)
    {
        var step = iterationEnv.BeginDisposeResources(result);
        if (StatementDisposal.Drive(engine, this, iterationEnv, ref step))
        {
            SaveDisposeSuspendState(suspendable, iterationEnv, oldEnv, v, iteratorRecord, iteratorKind);
            disposed = default;
            return true;
        }

        disposed = step.CompletedResult;
        if (disposed.Type == CompletionType.Throw)
        {
            // A dispose that threw replaced the completion the body left with (DisposeResources step 4.e.iii.2), so a
            // generator's return() request that completion stood for is no longer in force; left set, the test of it
            // below turned the throw back into the return, and no catch saw it (sebastienros/jint#4360). The resume
            // after a suspended dispose does the same (ResumeFromDispose), as a block does (JintBlockStatement.CompleteDispose).
            JintStatementList.ClearReturnRequest(engine);
        }

        return false;
    }

    /// <summary>
    /// Resume entry point when the async function or the async generator was suspended mid-dispose (step 8.k).
    /// Advances the iteration env's dispose state machine with the awaited result, and suspends again on the next
    /// await it owes (<see cref="StatementDisposal"/>). When the state machine completes, applies the same
    /// post-dispose handling the main loop applies (update accumulator, propagate abrupt completions) and either
    /// continues with the next iteration via <see cref="BodyEvaluation"/>, or returns the abrupt completion.
    /// </summary>
    private Completion ResumeFromDispose(EvaluationContext context, ISuspendable suspendable, SuspendData data)
    {
        var engine = context.Engine;

        DeclarativeEnvironment iterationEnv;
        Environment oldEnv;
        JsValue v;
        IteratorInstance iteratorRecord;
        IteratorKind iteratorKind;
        if (data is ForOfSuspendData syncData)
        {
            iterationEnv = syncData.IterationEnv!;
            oldEnv = syncData.OuterEnv!;
            v = syncData.AccumulatedValue;
            iteratorRecord = syncData.Iterator!;
            iteratorKind = IteratorKind.Sync;
            syncData.DisposeInProgress = false;
        }
        else if (data is ForAwaitSuspendData asyncData)
        {
            iterationEnv = asyncData.IterationEnv!;
            oldEnv = asyncData.OuterEnv!;
            v = asyncData.AccumulatedValue;
            iteratorRecord = asyncData.Iterator!;
            iteratorKind = IteratorKind.Async;
            asyncData.DisposeInProgress = false;
        }
        else
        {
            Throw.InvalidOperationException("Unexpected suspend data type for dispose resume.");
            return default;
        }

        engine.UpdateLexicalEnvironment(iterationEnv);
        var step = StatementDisposal.Resume(engine, suspendable, iterationEnv);
        if (StatementDisposal.Drive(engine, this, iterationEnv, ref step))
        {
            SaveDisposeSuspendState(suspendable, iterationEnv, oldEnv, v, iteratorRecord, iteratorKind);
            engine.UpdateLexicalEnvironment(oldEnv);
            return new Completion(CompletionType.Normal, JsValue.Undefined, _statement!);
        }

        var result = step.CompletedResult;
        engine.UpdateLexicalEnvironment(oldEnv);
        if (!result.Value.IsEmpty)
        {
            v = result.Value;
        }

        // Post-dispose abrupt handling — mirrors the inline code in BodyEvaluation, closing the iterator with the
        // completion the dispose left (step 8.m): https://tc39.es/ecma262/#sec-iteratorclose swallows what return()
        // does only for a throw completion, and propagates it for every other.
        if (result.Type == CompletionType.Throw)
        {
            suspendable.Data.Clear(this);

            // A dispose that threw or rejected replaced the completion the body left with (DisposeResources step
            // 4.e.iii), so a generator's return() request that completion stood for is no longer in force; left set,
            // the statement list around the loop would turn the throw back into the return
            // (JintBlockStatement.CompleteDispose).
            JintStatementList.ClearReturnRequest(engine);
            if (iteratorKind == IteratorKind.Async)
            {
                return CloseAsyncIterator(context, iteratorRecord, result);
            }

            // Handed back as the completion it is rather than raised again, as BodyEvaluation hands back a throw
            // completion: a body's throw has been reported to the debugger once already, where it was thrown. The close
            // discards what `return` raises itself, and propagates only what must end the run, a constraint that
            // tripped inside `return` among them.
            iteratorRecord.Close(CompletionType.Throw);
            return result;
        }

        if (result.Type == CompletionType.Break
            && (result.Target is null || string.Equals(result.Target, _statement?.LabelSet?.Name, StringComparison.Ordinal)))
        {
            suspendable.Data.Clear(this);
            var breakCompletion = new Completion(CompletionType.Normal, v, _statement!);
            if (iteratorKind == IteratorKind.Async)
            {
                return CloseAsyncIterator(context, iteratorRecord, breakCompletion);
            }

            iteratorRecord.Close(CompletionType.Normal);
            return breakCompletion;
        }

        if (result.Type == CompletionType.Return)
        {
            suspendable.Data.Clear(this);
            if (iteratorKind == IteratorKind.Async)
            {
                return CloseAsyncIterator(context, iteratorRecord, result);
            }

            iteratorRecord.Close(CompletionType.Return);
            return result;
        }

        // Step 8.m: LoopContinues is false for a continue naming a label this loop does not carry as well, which
        // continues an enclosing loop and so leaves this one, exactly as BodyEvaluation treats it.
        if (result.IsAbrupt()
            && (result.Type != CompletionType.Continue
                || (result.Target is { } target && !LabelSetContains(target))))
        {
            suspendable.Data.Clear(this);
            if (iteratorKind == IteratorKind.Async)
            {
                return CloseAsyncIterator(context, iteratorRecord, result);
            }

            iteratorRecord.Close(result.Type);
            return result;
        }

        // Normal / Continue → next iteration. Clear dispose-specific state but
        // pass the accumulator forward via a fresh ForOfSuspendData (read by
        // BodyEvaluation's `v` init).
        suspendable.Data.Clear(this);
        var carrier = new ForOfSuspendData { Iterator = iteratorRecord, AccumulatedValue = v };
        return BodyEvaluation(context, _expr, in _body, iteratorRecord, _iterationKind, _lhsKind, carrier, resuming: false, iteratorKind);
    }

    private void SaveDisposeSuspendState(
        ISuspendable? suspendable,
        DeclarativeEnvironment iterationEnv,
        Environment oldEnv,
        JsValue v,
        IteratorInstance iteratorRecord,
        IteratorKind iteratorKind)
    {
        if (suspendable is null)
        {
            return;
        }

        // Clear any pre-existing suspend data for this statement so the dispose
        // resume isn't ambiguous with a body-await resume of a different shape.
        suspendable.Data.Clear(this);

        if (iteratorKind == IteratorKind.Async)
        {
            var data = suspendable.Data.GetOrCreate<ForAwaitSuspendData>(this, iteratorRecord);
            data.Iterator = iteratorRecord;
            data.IterationEnv = iterationEnv;
            data.OuterEnv = oldEnv;
            data.AccumulatedValue = v;
            data.DisposeInProgress = true;
        }
        else
        {
            var data = suspendable.Data.GetOrCreate<ForOfSuspendData>(this, iteratorRecord);
            data.Iterator = iteratorRecord;
            data.IterationEnv = iterationEnv;
            data.OuterEnv = oldEnv;
            data.AccumulatedValue = v;
            data.DisposeInProgress = true;
        }
    }

    /// <summary>
    /// The body of a loop whose head declares <c>using</c> or <c>await using</c>, when that body is not a block. Step 8.j
    /// takes the body's completion, abrupt or not, and step 8.k disposes the iteration's resources with it before the
    /// iterator is closed
    /// (https://tc39.es/ecma262/#sec-runtime-semantics-forin-div-ofbodyevaluation-lhs-stmt-iterator-lhskind-labelset).
    /// A statement's abrupt completion reaches its caller as a completion or, from inside an expression, as an exception:
    /// a call that throws, a <c>TypeError</c>, a generator's <c>return()</c> or <c>throw()</c> resumption at a
    /// <c>yield</c> (<see cref="GeneratorReturnException"/>). This turns the exceptions a statement list turns into
    /// completions into those completions, as a block body's own statements are, so that the dispose and everything after
    /// it — awaiting an <c>await using</c> result, closing the iterator — runs on the path a block body takes
    /// (sebastienros/jint#4393).
    /// </summary>
    /// <remarks>
    /// Built only for such a loop, so every other loop runs its body exactly as before. It is transparent as
    /// <see cref="JintStackProbeStatement"/> is: <see cref="JintStatement.Execute"/> runs the per-statement checks once, for
    /// the node both handlers share, and the wrapped statement then runs without them. What it declines — a constraint,
    /// a cancellation, a host exception — unwinds through the loop untouched and is not disposed for, as out of a block
    /// body.
    /// </remarks>
    private sealed class DisposingIterationBody : JintStatement
    {
        private readonly JintStatement _body;

        internal DisposingIterationBody(JintStatement body) : base(body._statement)
        {
            _body = body;
        }

        protected override Completion ExecuteInternal(EvaluationContext context)
        {
            try
            {
                return _body.ExecuteWithoutStatementChecks(context);
            }
            catch (Exception exception) when (exception is GeneratorReturnException || ThrowCompletion.Is(exception))
            {
                // Reported to the debugger here, once, as a statement list reports it; the loop hands the throw on as the
                // completion it now is.
                return JintStatementList.HandleException(context, exception, _body);
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private bool TryAssignLhsIdentifierFast(Engine engine, Environment oldEnv, JintIdentifierExpression lhsId, JsValue nextValue)
    {
        if (_lhsSlotCache.TryResolve(engine, oldEnv, lhsId.Identifier, out var environment, out var slotIndex))
        {
            var slots = environment._slots;
            if (slots is not null && (uint) slotIndex < (uint) slots.Length)
            {
                ref var binding = ref slots[slotIndex];
                if (binding.Mutable && binding.IsInitialized())
                {
                    binding = binding.ChangeValue(nextValue);
                    return true;
                }
            }
        }

        if (lhsId._cachedGlobalEnv is not null)
        {
            var cachedGlobalDescriptor = lhsId.TryGetValidatedGlobalDescriptor(engine, oldEnv);
            if (cachedGlobalDescriptor is not null
                && (cachedGlobalDescriptor._flags & (PropertyFlag.NonData | PropertyFlag.CustomJsValue | PropertyFlag.Writable | PropertyDescriptor.WritesThroughDefineOwnProperty)) == PropertyFlag.Writable)
            {
                cachedGlobalDescriptor._value = nextValue;
                return true;
            }
        }

        return false;
    }

    private enum LhsKind
    {
        Assignment,
        VarBinding,
        LexicalBinding
    }

    private enum IteratorKind
    {
        Sync,
        Async
    }

    private enum IterationKind
    {
        Enumerate,
        Iterate,
        AsyncIterate
    }
}
