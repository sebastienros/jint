using System.Threading;
using Jint.Native;
using Jint.Native.Disposable;
using Jint.Runtime.Environments;
using Jint.Runtime.Interpreter.Expressions;
using Environment = Jint.Runtime.Environments.Environment;

namespace Jint.Runtime.Interpreter.Statements;

/// <summary>
/// https://tc39.es/ecma262/#sec-forbodyevaluation
/// </summary>
internal sealed class JintForStatement : JintIterationStatement<ForStatement>
{
    private readonly JintVariableDeclaration? _initStatement;
    private readonly JintExpression? _initExpression;

    private readonly JintExpression? _test;
    private readonly JintExpression? _increment;
    private readonly bool _incrementCanDiscard;

    private readonly ProbablyBlockStatement _body;
    private readonly List<Key>? _boundNames;

    // Tight loop: a body of expression statements, var/let/const declarations and if/else chains
    // over such statements cannot break/continue/label/return, so every body completion is
    // structurally Normal and, when the frame additionally cannot suspend, debug or observe
    // completion values, the per-iteration bookkeeping is dead. Bodies with lexical declarations
    // additionally require the flattened pooled environment (their slots live there); without it
    // the generic path creates the per-iteration block environment. The references reuse the
    // body's own handler instances — building duplicates here would allocate a fresh subtree
    // every time this handler is constructed.
    private readonly bool _tightBodyEligible;
    private readonly bool _tightBodyHasLexicalDeclarations;
    private readonly JintStatement? _tightSingleStatement;
    private readonly JintStatementList? _tightBodyList;

    // Body-lexical flattening: when the body block's let/const bindings are slot-eligible
    // (no function/class declarations, no escaping closures — BlockState.SlotNames implies both),
    // contain no using declarations and don't shadow the loop header's names, they fold into the
    // pooled loop environment. The body then runs against that environment directly, eliding the
    // block-env attach/swap/park ceremony per iteration; the body's slot range is re-TDZ'd before
    // each iteration instead — unless the block's conservative scan proved every slot initializes
    // before any reference can evaluate, in which case the previous iteration's leftover values
    // are unobservable and the per-iteration reset is skipped (loop entry still TDZ's all slots).
    private readonly bool _bodyFlattened;
    private readonly bool _flattenedBodySlotsInitBeforeUse;
    private readonly int _flattenedHeaderSlotCount;
    private readonly JintBlockStatement? _flattenedBodyBlock;

    private readonly bool _shouldCreatePerIterationEnvironment;
    private readonly bool _canReuseIterationEnvironment;

    // A `using` or `await using` header registers its resources on the loop environment, which disposes them once the
    // loop has ended (ExecuteDisposingHeader). Only such a header can register any, so every other loop keeps its own
    // path untouched.
    private readonly bool _disposesHeader;

    // When the loop env can be reused across iterations AND nothing captures it, it can also be pooled
    // across loop entries: a fixed-slot environment is reset and reused instead of allocated each entry.
    private readonly bool _canPoolLoopEnv;
    private readonly Key[]? _loopSlotNames;
    private readonly Binding[]? _loopSlotTemplates;
    private DeclarativeEnvironment? _cachedLoopEnv;

    public JintForStatement(ForStatement statement) : base(statement)
    {
        _body = new ProbablyBlockStatement(statement.Body);

        if (statement.Init != null)
        {
            if (statement.Init.Type == NodeType.VariableDeclaration)
            {
                var d = (VariableDeclaration) statement.Init;
                if (d.Kind != VariableDeclarationKind.Var)
                {
                    _boundNames = new List<Key>();
                    d.GetBoundNames(_boundNames);
                }
                _initStatement = new JintVariableDeclaration(d);
                _shouldCreatePerIterationEnvironment = d.Kind == VariableDeclarationKind.Let;
                _disposesHeader = d.Kind is VariableDeclarationKind.Using or VariableDeclarationKind.AwaitUsing;

                // If no closures in the loop body/test/update capture the iteration environment,
                // we can reuse the same environment each iteration instead of allocating a new one
                if (_shouldCreatePerIterationEnvironment)
                {
                    _canReuseIterationEnvironment = !ForLoopMayCapture(statement);

                    // ...and pool that environment across loop entries via fixed slots (let bindings,
                    // 1-16 names). Re-entries reset and reuse one DeclarativeEnvironment.
                    if (_canReuseIterationEnvironment && _boundNames!.Count is > 0 and <= 16)
                    {
                        var slotNames = new Key[_boundNames.Count];
                        var slotTemplates = new Binding[_boundNames.Count];
                        for (var i = 0; i < _boundNames.Count; i++)
                        {
                            slotNames[i] = _boundNames[i];
                            slotTemplates[i] = new Binding(null!, canBeDeleted: false, mutable: true, strict: false);
                        }

                        _loopSlotNames = slotNames;
                        _loopSlotTemplates = slotTemplates;
                        _canPoolLoopEnv = true;
                    }
                }
            }
            else
            {
                _initExpression = JintExpression.Build((Expression) statement.Init);
            }
        }

        if (statement.Test != null)
        {
            _test = JintExpression.Build(statement.Test);
        }

        if (statement.Update != null)
        {
            _increment = JintExpression.Build(statement.Update);
            // restricted to types whose Evaluate() result is a plain value (never a Reference)
            // so the discard path matches today's semantics exactly
            _incrementCanDiscard = _increment.HasDiscardFastPath;
        }

        if (_canPoolLoopEnv && _body.BlockStatement is { } flattenCandidate)
        {
            var bodyState = flattenCandidate.State;
            if (bodyState.SlotNames is { } bodyNames
                && _boundNames!.Count + bodyNames.Length <= 16
                && !HasUsingDeclarations(bodyState)
                && !NamesOverlap(_loopSlotNames!, bodyNames)
                && !HeaderReferencesAnyBodyName(statement, bodyNames))
            {
                var headerCount = _loopSlotNames!.Length;
                var combinedNames = new Key[headerCount + bodyNames.Length];
                var combinedTemplates = new Binding[combinedNames.Length];
                System.Array.Copy(_loopSlotNames, combinedNames, headerCount);
                System.Array.Copy(_loopSlotTemplates!, combinedTemplates, headerCount);
                System.Array.Copy(bodyNames, 0, combinedNames, headerCount, bodyNames.Length);
                System.Array.Copy(bodyState.SlotTemplates!, 0, combinedTemplates, headerCount, bodyNames.Length);

                _loopSlotNames = combinedNames;
                _loopSlotTemplates = combinedTemplates;
                _flattenedHeaderSlotCount = headerCount;
                _flattenedBodyBlock = flattenCandidate;
                _flattenedBodySlotsInitBeforeUse = bodyState.AllBodySlotsInitBeforeUse;
                _bodyFlattened = true;
            }
        }

        if (_test is not null && IsTightBodyShape(statement.Body))
        {
            _tightBodyEligible = true;
            if (_body.BlockStatement is { } bodyBlock)
            {
                // single-statement blocks live in SingleStatement, larger (and empty) ones in the list
                _tightSingleStatement = bodyBlock.SingleStatement;
                _tightBodyList = _tightSingleStatement is null ? bodyBlock.StatementList : null;
                _tightBodyHasLexicalDeclarations = bodyBlock.State.Declarations.Count > 0;
            }
            else if (_body.Statement is not JintEmptyStatement)
            {
                // an EmptyStatement body leaves both references null (nothing to run per iteration)
                _tightSingleStatement = _body.Statement;
            }
        }
    }

    /// <summary>
    /// A tight-loop body contains only statements whose completions are structurally Normal:
    /// expression statements, empty statements, var/let/const declarations, and if/else chains
    /// over such statements (including declaration-free brace blocks). Control flow that routes
    /// completions (break/continue/return/labels/loops/switch/try), other declarations, and
    /// AnnexB function-declaration branches all disqualify the body. Shared with the while and
    /// do-while tight lanes, which apply the same predicate to their bodies.
    /// </summary>
    internal static bool IsTightBodyShape(Statement body)
    {
        if (body is NestedBlockStatement block)
        {
            foreach (var statement in block.Body)
            {
                if (!IsTightStatement(statement))
                {
                    return false;
                }
            }

            return true;
        }

        return IsTightStatement(body);
    }

    private static bool IsTightStatement(Statement statement)
    {
        switch (statement.Type)
        {
            case NodeType.ExpressionStatement:
            case NodeType.EmptyStatement:
                return true;

            case NodeType.VariableDeclaration:
                // using/await using declarations register dispose resources — not tight
                return ((VariableDeclaration) statement).Kind
                    is VariableDeclarationKind.Var
                    or VariableDeclarationKind.Let
                    or VariableDeclarationKind.Const;

            case NodeType.IfStatement:
                // A chain of `else if` is as long as the script wrote it, so it is followed in a loop.
                var ifStatement = (IfStatement) statement;
                while (IsTightBranch(ifStatement.Consequent))
                {
                    if (ifStatement.Alternate is not IfStatement elseIf)
                    {
                        return ifStatement.Alternate is null || IsTightBranch(ifStatement.Alternate);
                    }

                    ifStatement = elseIf;
                }

                return false;

            default:
                return false;
        }
    }

    private static bool IsTightBranch(Statement branch)
    {
        // sloppy-mode `if (c) function f() {}` takes the AnnexB var-scope copy path at runtime
        if (branch.Type == NodeType.FunctionDeclaration)
        {
            return false;
        }

        if (branch is NestedBlockStatement block)
        {
            foreach (var statement in block.Body)
            {
                // a lexical declaration would require the nested block's own environment
                if (statement.Type is NodeType.ClassDeclaration or NodeType.FunctionDeclaration
                    || statement is VariableDeclaration { Kind: not VariableDeclarationKind.Var })
                {
                    return false;
                }

                if (!IsTightStatement(statement))
                {
                    return false;
                }
            }

            return true;
        }

        return IsTightStatement(branch);
    }

    protected override Completion ExecuteInternal(EvaluationContext context)
    {
        if (_disposesHeader)
        {
            return ExecuteDisposingHeader(context);
        }

        Environment? oldEnv = null;
        DeclarativeEnvironment? loopEnv = null;
        var engine = context.Engine;

        // Set when this entry adopts the iteration environment the suspension left behind instead of
        // building a fresh one. It is what tells ForBodyEvaluation not to fork away from it again;
        // see the entry CreatePerIterationEnvironment there.
        var restoredIterationEnv = false;

        // Check if we're resuming from a yield/await inside this for statement
        // If resuming from body, test, or update, skip initialization to avoid resetting loop variables
        // If resuming from init expression, we must re-execute init to complete pending nested awaits
        var suspendable = engine.ExecutionContext.Suspendable;

        var resumeNode = GetSuspensionNode(suspendable);

        // Only skip init when resuming from body/test/update, NOT from init
        var resumingInLoop = resumeNode is not null && IsNodeInsideForStatementExcludingInit(resumeNode);
        var resumingInBody = resumeNode is not null && IsNodeInsideRange(resumeNode, _statement.Body.Range);
        var resumingInUpdate = resumeNode is not null && _statement.Update is not null && IsNodeInsideRange(resumeNode, _statement.Update.Range);
        var resumingInInit = resumeNode is not null && _statement.Init is not null && IsNodeInsideRange(resumeNode, _statement.Init.Range);

        ForLoopSuspendData? suspendData = null;
        if (resumingInLoop || resumingInInit)
        {
            suspendable?.Data.TryGet(this, out suspendData);
        }

        if (_boundNames != null)
        {
            oldEnv = engine.ExecutionContext.LexicalEnvironment;

            // The environment current at the top of a replayed body is the one that was live at
            // the await, not the loop's outer environment, so it cannot be read from the execution
            // context on any resume into this loop. Resuming into the *body* it is the body block's
            // environment whenever the body declares let/const; resuming into the *init* it is the
            // first-attempt loop environment itself (reused below), whose suspended header binding
            // is still in TDZ — reinstating that on exit makes a later read of a same-named outer
            // binding throw ReferenceError (and `typeof` on an out-of-scope name must never throw).
            // Restore the real one from suspend data, exactly as JintForInForOfStatement.BodyEvaluation does.
            //
            // The init case has to be repaired here, at the read, and not merely tolerated: `oldEnv`
            // is what the finally below writes back into the suspend data, so leaving it poisoned
            // lets each further suspension re-poison the entry and chain another dead loop
            // environment onto the next one's outer link.
            //
            // Only the value is taken. JintForInForOfStatement.BodyEvaluation additionally installs
            // it, because there the iterator step runs in the outer environment before the
            // iteration environment exists; here every path below ends in
            // UpdateLexicalEnvironment(loopEnv) and nothing in between reads the environment, so
            // installing it would be immediately overwritten.
            if ((resumingInLoop || resumingInInit) && suspendData?.OuterEnv is not null)
            {
                oldEnv = suspendData.OuterEnv;
            }

            var resumedIterationEnv = (resumingInLoop || resumingInInit) ? suspendData?.IterationEnv : null;

            // An init resume is not an iteration in progress: the fork before the first test still
            // has to happen (ForBodyEvaluation), so only a resume into the loop proper sets the flag.
            restoredIterationEnv = resumingInLoop && resumedIterationEnv is not null;
            if (resumedIterationEnv is not null)
            {
                // Reuse the very environment the suspension left behind rather than building a
                // fresh one and copying the bindings' values into it. A closure created before the
                // await already captured this environment, so a rebuild would strand it: writes
                // after the await would land in the new environment while the closure kept reading
                // the old one. ForOfSuspendData.IterationEnv exists for the same reason.
                //
                // An init resume reuses it as well. The declaration resumes at the declarator that
                // suspended (VariableDeclarationSuspendData) and does not run the ones before it
                // again, so their bindings have to still be there, initialized — which only the
                // environment they were initialized in can provide. A fresh environment left them
                // in their temporal dead zone, and the loop's test threw ReferenceError on the first
                // header name. The declarator that suspended is still uninitialized here, as the
                // declaration expects.
                loopEnv = resumedIterationEnv;
                engine.UpdateLexicalEnvironment(loopEnv);
            }
            else if (_canPoolLoopEnv && suspendable is null && !engine._isDebugMode)
            {
                // Pooled fixed-slot environment, reset and reused across loop entries. ResetSlots leaves
                // every binding uninitialized (TDZ re-established); the for-init then initializes them.
                // Gated on a non-suspendable context so a pooled env never has to round-trip through the
                // async/generator suspend/resume save-and-restore machinery, and on an engine without a
                // debugger, whose host could hold the env since a breakpoint.
                var cachedEnv = Interlocked.Exchange(ref _cachedLoopEnv, null);
                if (cachedEnv is not null && ReferenceEquals(cachedEnv._engine, engine))
                {
                    cachedEnv._outerEnv = oldEnv;
                    ResetSlots(cachedEnv._slots!, _loopSlotTemplates!);
                    loopEnv = cachedEnv;
                }
                else
                {
                    loopEnv = JintEnvironment.NewDeclarativeEnvironment(engine, oldEnv);
                    loopEnv._slotNames = _loopSlotNames;
                    loopEnv._slots = (Binding[]) _loopSlotTemplates!.Clone();
                }

                engine.UpdateLexicalEnvironment(loopEnv);
            }
            else
            {
                loopEnv = JintEnvironment.NewDeclarativeEnvironment(engine, oldEnv);
                var loopEnvRec = loopEnv;
                var kind = _initStatement!._statement.Kind;

                // A using or await using header never comes here (ExecuteDisposingHeader).
                System.Diagnostics.Debug.Assert(kind is VariableDeclarationKind.Let or VariableDeclarationKind.Const);
                for (var i = 0; i < _boundNames.Count; i++)
                {
                    var name = _boundNames[i];
                    if (kind is VariableDeclarationKind.Const)
                    {
                        loopEnvRec.CreateImmutableBinding(name);
                    }
                    else
                    {
                        loopEnvRec.CreateMutableBinding(name);
                    }
                }

                engine.UpdateLexicalEnvironment(loopEnv);
            }
        }

        try
        {
            // Skip initialization if resuming from inside the loop (body, test, or update)
            if (!resumingInLoop)
            {
                if (_initExpression != null)
                {
                    _initExpression?.GetValue(context);

                    // Check for async suspension in init expression
                    if (context.IsSuspended())
                    {
                        return new Completion(CompletionType.Return, JsValue.Undefined, _statement);
                    }
                }
                else
                {
                    _initStatement?.Execute(context);

                    // Check for async suspension in init statement
                    if (context.IsSuspended())
                    {
                        return new Completion(CompletionType.Return, JsValue.Undefined, _statement);
                    }
                }
            }

            // body flattening engages only when the pooled combined-slot environment is live
            var flattenActive = _bodyFlattened && loopEnv is not null && _canPoolLoopEnv && suspendable is null && !engine._isDebugMode;
            return ForBodyEvaluation(context, suspendData?.AccumulatedValue ?? JsValue.Undefined, skipTestOnce: resumingInBody, resumeUpdateOnce: resumingInUpdate, restoredIterationEnv, flattenActive);
        }
        finally
        {
            if (oldEnv is not null)
            {
                // Save loop variable values if generator/async function is suspended (don't save on normal completion)
                if (context.IsSuspended() && _boundNames != null && suspendable is not null)
                {
                    // Use the CURRENT lexical environment, not loopEnv, because
                    // CreatePerIterationEnvironment may have created new environments during the loop
                    var currentEnv = engine.ExecutionContext.LexicalEnvironment;

                    var data = suspendable.Data.GetOrCreate<ForLoopSuspendData>(this);

                    // The environment to restore on loop exit, and the live iteration environment
                    // to resume into. Both are rewritten on *every* suspension, and that is
                    // load-bearing rather than idempotent: unless _canReuseIterationEnvironment,
                    // CreatePerIterationEnvironment installs a fresh environment at the end of
                    // every iteration, so the environment saved by the second suspension is not the
                    // one saved by the first. Hoisting these writes to the first suspension, or
                    // guarding them with `if (data.IterationEnv is null)` as redundant work,
                    // silently returns iterations 2+ to the stranded-closure behaviour this whole
                    // mechanism exists to prevent — and no single-iteration test can see it.
                    //
                    // oldEnv is sound to write on every path, including a suspension in the init,
                    // precisely because the read above repairs it first: only the very first entry
                    // takes it from the execution context, and that one is not a replay.
                    data.OuterEnv = oldEnv;
                    data.IterationEnv = currentEnv as DeclarativeEnvironment;
                }
                else if (!context.IsSuspended())
                {
                    // Clear suspend data on normal completion
                    suspendable?.Data.Clear(this);
                }

                // Cache the pooled environment for the next loop entry (only on clean, non-suspended
                // completion; a suspended loop may still reference it).
                if (_canPoolLoopEnv && !context.IsSuspended() && loopEnv!._slots is not null)
                {
                    Interlocked.Exchange(ref _cachedLoopEnv, loopEnv);
                }

                engine.UpdateLexicalEnvironment(oldEnv);
            }
        }
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-runtime-semantics-forloopevaluation for a <c>using</c> or <c>await using</c> header.
    /// The header's resources live on the loop environment and are disposed once
    /// (https://tc39.es/ecma262/#sec-disposeresources), with the completion the loop ends with (step 13) or the throw out
    /// of its declarations (step 8). A suspension anywhere in the loop does not end it: the loop environment is parked
    /// with the rest of the loop's state and resumed into, resources and all.
    /// <para>
    /// Such a header is never <c>let</c>, so the loop environment is the environment of every iteration: there is no
    /// per-iteration copy, no pooled environment and no flattened body.
    /// </para>
    /// </summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private Completion ExecuteDisposingHeader(EvaluationContext context)
    {
        var engine = context.Engine;
        var suspendable = engine.ExecutionContext.Suspendable;
        var resumeNode = GetSuspensionNode(suspendable);

        ForLoopSuspendData? suspendData = null;
        if (resumeNode is not null)
        {
            suspendable!.Data.TryGet(this, out suspendData);

            // The loop itself is the suspension point only while it awaits its own dispose.
            if (ReferenceEquals(resumeNode, _statement) && suspendData is { DisposeInProgress: true })
            {
                return ResumeHeaderDispose(context, suspendable, suspendData);
            }
        }

        var resumingInLoop = resumeNode is not null && IsNodeInsideForStatementExcludingInit(resumeNode);
        if (!resumingInLoop && (resumeNode is null || !IsNodeInsideRange(resumeNode, _statement.Init!.Range)))
        {
            suspendData = null;
        }

        var resumingInBody = resumingInLoop && IsNodeInsideRange(resumeNode!, _statement.Body.Range);
        var resumingInUpdate = resumingInLoop && _statement.Update is not null && IsNodeInsideRange(resumeNode!, _statement.Update.Range);

        // ForLoopSuspendData.OuterEnv says why the environment to go back to is not the one current on a resume, and
        // IterationEnv why the loop environment is resumed into rather than rebuilt; here it also holds the resources.
        var oldEnv = suspendData?.OuterEnv ?? engine.ExecutionContext.LexicalEnvironment;
        var resumedEnv = suspendData?.IterationEnv;
        var loopEnv = resumedEnv;
        if (loopEnv is null)
        {
            loopEnv = JintEnvironment.NewDeclarativeEnvironment(engine, oldEnv);
            foreach (var name in _boundNames!)
            {
                loopEnv.CreateImmutableBinding(name);
            }
        }

        engine.UpdateLexicalEnvironment(loopEnv);

        Completion completion;
        var unwinding = true;
        Exception? thrown = null;
        try
        {
            if (!resumingInLoop)
            {
                _initStatement!.Execute(context);
            }

            completion = context.IsSuspended()
                ? new Completion(CompletionType.Return, JsValue.Undefined, _statement)
                : ForBodyEvaluation(context, suspendData?.AccumulatedValue ?? JsValue.Undefined, skipTestOnce: resumingInBody, resumeUpdateOnce: resumingInUpdate, restoredIterationEnv: resumingInLoop && resumedEnv is not null);
            unwinding = false;
        }
        catch (Exception ex) when (ex is JintException && JintStatementList.ShouldCatch(ex) && !context.IsSuspended() && ExceptionFilter.Keep(ex, ref thrown))
        {
            // A throw out of the declarations (step 8), the test, the update or a body that is not a block (step 12) is the
            // completion the resources are disposed with, as a throw out of a block's statements is the block's. So is a
            // return() resumption at a yield there, which HandleException turns into its return completion.
            completion = JintStatementList.HandleException(context, thrown, _statement);
            unwinding = false;
        }
        finally
        {
            if (unwinding)
            {
                // Anything else, a constraint or a host exception, leaves without disposing, as it leaves a block or a
                // function body: the dispose methods are script, and that is not a completion script can observe.
                LeaveHeaderLoop(context, suspendable, oldEnv, loopEnv);
            }
        }

        if (context.IsSuspended())
        {
            LeaveHeaderLoop(context, suspendable, oldEnv, loopEnv);
            return completion;
        }

        return DisposeHeader(context, suspendable, loopEnv, oldEnv, loopEnv.BeginDisposeResources(completion));
    }

    /// <summary>
    /// Re-entered by the replayed body once an await <see cref="DisposeHeader"/> suspended on has settled.
    /// </summary>
    private Completion ResumeHeaderDispose(EvaluationContext context, ISuspendable suspendable, ForLoopSuspendData data)
    {
        var loopEnv = data.IterationEnv!;
        var oldEnv = data.OuterEnv!;
        data.DisposeInProgress = false;
        context.Engine.UpdateLexicalEnvironment(loopEnv);

        return DisposeHeader(context, suspendable, loopEnv, oldEnv, StatementDisposal.Resume(context.Engine, suspendable, loopEnv));
    }

    /// <summary>
    /// Steps 13 and 15, or 8.a and 8.c: runs DisposeResources over the loop environment, suspending the frame on each
    /// await it owes, and then leaves the loop environment with what it produced.
    /// </summary>
    private Completion DisposeHeader(EvaluationContext context, ISuspendable? suspendable, DeclarativeEnvironment loopEnv, Environment oldEnv, DisposeStepResult step)
    {
        var engine = context.Engine;
        if (StatementDisposal.Drive(engine, this, loopEnv, ref step))
        {
            // Only an async function or an async generator suspends here, so there is a suspendable.
            var data = suspendable!.Data.GetOrCreate<ForLoopSuspendData>(this);
            data.OuterEnv = oldEnv;
            data.IterationEnv = loopEnv;
            data.DisposeInProgress = true;
            engine.UpdateLexicalEnvironment(oldEnv);
            return new Completion(CompletionType.Normal, JsValue.Undefined, _statement);
        }

        suspendable?.Data.Clear(this);
        engine.UpdateLexicalEnvironment(oldEnv);

        var result = step.CompletedResult;
        if (result.Type == CompletionType.Throw)
        {
            // A dispose that threw replaced the loop's completion (DisposeResources step 4.e.iii), so a generator's
            // return() request that completion stood for is no longer in force (JintBlockStatement.CompleteDispose).
            JintStatementList.ClearReturnRequest(engine);
        }

        return result;
    }

    /// <summary>
    /// Leaves the loop environment without disposing it: parks the loop's state when the frame has suspended, and drops
    /// it otherwise.
    /// </summary>
    private void LeaveHeaderLoop(EvaluationContext context, ISuspendable? suspendable, Environment oldEnv, DeclarativeEnvironment loopEnv)
    {
        if (suspendable is not null)
        {
            if (context.IsSuspended())
            {
                var data = suspendable.Data.GetOrCreate<ForLoopSuspendData>(this);
                data.OuterEnv = oldEnv;
                data.IterationEnv = loopEnv;
            }
            else
            {
                suspendable.Data.Clear(this);
            }
        }

        context.Engine.UpdateLexicalEnvironment(oldEnv);
    }

    /// <summary>
    /// Reset the slots of a reused loop environment to the pre-computed templates (every binding
    /// uninitialized). Hand-rolled small-array fast path: loop headers hold 1-3 bindings.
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

    /// <summary>
    /// Re-establishes the TDZ of the flattened body's slot range before an iteration; the header
    /// range is left untouched (a reused iteration environment keeps its header bindings).
    /// Skipped entirely when <see cref="JintBlockStatement.BlockState.AllBodySlotsInitBeforeUse"/>
    /// holds for the body: no reference can evaluate before its slot's declaration re-initializes
    /// it, so the previous iteration's values are dead and loop entry's full reset covers the
    /// first iteration.
    /// </summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    private static void ResetBodySlotRange(Binding[] slots, Binding[] templates, int headerCount)
    {
        for (var i = headerCount; i < templates.Length; i++)
        {
            slots[i] = templates[i];
        }
    }

    private static bool HasUsingDeclarations(JintBlockStatement.BlockState state)
    {
        foreach (var declaration in state.Declarations)
        {
            if (declaration.Declaration is VariableDeclaration { Kind: VariableDeclarationKind.Using or VariableDeclarationKind.AwaitUsing })
            {
                return true;
            }
        }

        return false;
    }

    private static bool NamesOverlap(Key[] headerNames, Key[] bodyNames)
    {
        foreach (var bodyName in bodyNames)
        {
            foreach (var headerName in headerNames)
            {
                if (bodyName == headerName)
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>
    /// Whether the loop header (init, test, or update) contains an identifier matching a body-block
    /// lexical name. Flattening folds the body's let/const slots into the loop environment, so such a
    /// name resolves there — but the header scope excludes the body block's declarations, so the
    /// reference targets an <b>outer</b> binding the body shadows. Folding it in resolves the header
    /// reference against the still-uninitialized body slot, a spurious TDZ ("x has not been
    /// initialized"). Over-approximates in the safe direction (a matching property name or a
    /// nested-scope declaration only forgoes the optimization), mirroring
    /// <c>EnvironmentEscapeAstVisitor.ClosureReferencesAny</c>.
    /// </summary>
    private static bool HeaderReferencesAnyBodyName(ForStatement statement, Key[] bodyNames)
    {
        return (statement.Init is not null && ReferencesAnyName(statement.Init, bodyNames, SyntaxNesting.StartWalk()))
            || (statement.Test is not null && ReferencesAnyName(statement.Test, bodyNames, SyntaxNesting.StartWalk()))
            || (statement.Update is not null && ReferencesAnyName(statement.Update, bodyNames, SyntaxNesting.StartWalk()));
    }

    private static bool ReferencesAnyName(Node node, Key[] names, int depth)
    {
        if (node.Type == NodeType.Identifier)
        {
            var name = ((Identifier) node).Name;
            foreach (var candidate in names)
            {
                if (string.Equals(candidate.Name, name, StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }

        SyntaxNesting.CheckLevel(node, depth);

        foreach (var childNode in node.ChildNodes)
        {
            if (ReferencesAnyName(childNode, names, depth + 1))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Checks if the given node is inside this for statement's body, test, or update (but NOT init).
    /// Used to determine if we're resuming from a yield/await inside the loop.
    /// When resuming from init, we must re-execute init to complete nested awaits.
    /// When resuming from body/test/update, we skip init to avoid resetting variables.
    /// </summary>
    private bool IsNodeInsideForStatementExcludingInit(Node node)
    {
        var nodeRange = node.Range;

        // Check if inside body
        var bodyRange = _statement.Body.Range;
        if (bodyRange.Start <= nodeRange.Start && nodeRange.End <= bodyRange.End)
        {
            return true;
        }

        // Check if inside test expression
        if (_statement.Test != null)
        {
            var testRange = _statement.Test.Range;
            if (testRange.Start <= nodeRange.Start && nodeRange.End <= testRange.End)
            {
                return true;
            }
        }

        // Check if inside update expression
        if (_statement.Update != null)
        {
            var updateRange = _statement.Update.Range;
            if (updateRange.Start <= nodeRange.Start && nodeRange.End <= updateRange.End)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-forbodyevaluation
    /// </summary>
    private Completion ForBodyEvaluation(EvaluationContext context, JsValue initialValue, bool skipTestOnce, bool resumeUpdateOnce, bool restoredIterationEnv, bool flattenActive = false)
    {
        var v = initialValue;

        // Tight loop: with an expression-statements-only body, a non-suspendable frame, no
        // per-statement (exact) constraint/debug checks, dead completion values and no fresh
        // per-iteration environment, nothing per iteration remains observable but test, body
        // expressions and update. Amortized constraints (timeout, cancellation) do not disarm
        // the lane: TightForBody drives the shared amortized countdown once per iteration,
        // keeping their detection latency bounded. Exact constraints do disarm it, and the
        // memory limit is exact — registering one sends the loop down the generic path below.
        // The DebugMode probe is live (same coarseness as the debugHandler hoisting below).
        if (_tightBodyEligible
            && !skipTestOnce
            && !resumeUpdateOnce
            && !context.CompletionValuesObservable
            && !context.ShouldRunPerStatementChecks
            && !context.DebugMode
            && (!_shouldCreatePerIterationEnvironment || _canReuseIterationEnvironment)
            && (!_tightBodyHasLexicalDeclarations || flattenActive)
            && context.Engine.ExecutionContext.Suspendable is null)
        {
            return TightForBody(context, flattenActive);
        }

        // CreatePerIterationEnvironment runs once before the first iteration (spec ForBodyEvaluation
        // step 2). A resume into the loop lands MID-iteration, where the spec creates no new
        // per-iteration environment — and creating one anyway would fork away from the environment a
        // closure made earlier in this same iteration already captured.
        //
        // The key is the restored environment, not the resume position. Keying it on skipTestOnce /
        // resumeUpdateOnce alone covered a resume into the body or the update but missed the third
        // position, the test: a test-await is the one resume that legitimately re-runs the test from
        // the top, so both flags are false, yet the caller has just installed the suspension's own
        // iteration environment and forking away from it strands every closure the test made before
        // the await (`for (let i = 0; (fns.push(() => i), await p); )` froze each closure at the value
        // i held when it was created). Whenever that environment was restored there is by definition
        // an iteration already in progress to stay inside, whichever position resumed.
        //
        // A closure that a debugger evaluated in an iteration captures its environment like one of the script.
        var createPerIterationEnvironment = _shouldCreatePerIterationEnvironment && (!_canReuseIterationEnvironment || context.DebugMode);
        if (createPerIterationEnvironment && !restoredIterationEnv && !skipTestOnce && !resumeUpdateOnce)
        {
            CreatePerIterationEnvironment(context);
        }

        var debugHandler = context.DebugMode ? context.Engine.Debugger : null;

        while (true)
        {
            context.Engine.ExecutionContext.ClearCompletedAwaitsIfNotResuming();

            if (!resumeUpdateOnce && !skipTestOnce && _test != null)
            {
                debugHandler?.OnStep(_test._expression);

                var testHeld = _test.GetBooleanValue(context);

                // The suspension check has to precede the result check, not sit inside its false
                // branch. A yield/await in the test suspends and yet leaves a *truthy* value behind
                // whenever the suspending expression's value is the memoized one — which is exactly
                // what the trip after a resume does, since the resume's memo is not cleared until
                // the loop stops resuming. Testing the value first let that trip fall through into
                // the body: the loop ran one extra iteration per resume, incrementing the loop
                // variable a second time and yielding the wrong value on the next trip.
                if (context.IsSuspended())
                {
                    SaveAccumulatedValue(context, v);
                    return new Completion(CompletionType.Return, JsValue.Undefined, ((JintStatement) this)._statement);
                }

                if (!testHeld)
                {
                    context.Engine.ExecutionContext.Suspendable?.Data.Clear(this);
                    return new Completion(CompletionType.Normal, v, ((JintStatement) this)._statement);
                }
            }

            skipTestOnce = false;

            var suspendable = context.Engine.ExecutionContext.Suspendable;
            if (!resumeUpdateOnce)
            {
                Completion result;
                if (flattenActive)
                {
                    // the pooled loop environment carries the body's slots: re-establish their TDZ
                    // and run the block contents in place. Never under a debugger: code evaluated at a
                    // pause in the test or the update must not find the names of the body.
                    // When the block scan proved every slot initializes before any use, the
                    // re-TDZ is unobservable (loop entry already reset the whole slot array for
                    // the first iteration) and is skipped.
                    if (!_flattenedBodySlotsInitBeforeUse)
                    {
                        var env = (DeclarativeEnvironment) context.Engine.ExecutionContext.LexicalEnvironment;
                        ResetBodySlotRange(env._slots!, _loopSlotTemplates!, _flattenedHeaderSlotCount);
                    }
                    result = _flattenedBodyBlock!.ExecuteFlattenedContents(context);
                }
                else
                {
                    result = _body.Execute(context);
                }
                if (!result.Value.IsEmpty)
                {
                    v = result.Value;
                }

                // Check for suspension - if suspended, we need to exit the loop
                if (context.IsSuspended())
                {
                    SaveAccumulatedValue(context, v);
                    var suspendedValue = suspendable?.SuspendedValue ?? result.Value;
                    return new Completion(CompletionType.Return, suspendedValue, ((JintStatement) this)._statement);
                }

                if (result.Type == CompletionType.Break && (result.Target == null || string.Equals(result.Target, _statement?.LabelSet?.Name, StringComparison.Ordinal)))
                {
                    suspendable?.Data.Clear(this);
                    return new Completion(CompletionType.Normal, result.Value, ((JintStatement) this)._statement);
                }

                if (result.Type != CompletionType.Continue || (result.Target is { } target && !LabelSetContains(target)))
                {
                    if (result.Type != CompletionType.Normal)
                    {
                        return result;
                    }
                }

                if (createPerIterationEnvironment)
                {
                    CreatePerIterationEnvironment(context);
                }
            }
            resumeUpdateOnce = false;

            if (_increment != null)
            {
                debugHandler?.OnStep(_increment._expression);
                if (_incrementCanDiscard)
                {
                    // update/compound assignment results are unobservable here and these
                    // node types have non-materializing fast paths
                    _increment.EvaluateAndDiscard(context);
                }
                else
                {
                    _increment.Evaluate(context);
                }

                // Check for suspension in update expression (e.g., yield in the update)
                if (context.IsSuspended())
                {
                    SaveAccumulatedValue(context, v);
                    var suspendedValue = suspendable?.SuspendedValue ?? JsValue.Undefined;
                    return new Completion(CompletionType.Return, suspendedValue, ((JintStatement) this)._statement);
                }

                // Check for return request (e.g., generator.return() was called)
                if (suspendable?.ReturnRequested == true)
                {
                    var returnValue = suspendable.SuspendedValue ?? JsValue.Undefined;
                    return new Completion(CompletionType.Return, returnValue, ((JintStatement) this)._statement);
                }
            }
        }
    }

    /// <summary>
    /// The bare test → body-statements → update cycle. Exceptions propagate to the enclosing
    /// statement list exactly as on the generic path (ForBodyEvaluation catches nothing); the
    /// loop's Normal completion value is dead by the caller's gate, so Undefined stands in. Under
    /// flattening the pooled loop environment carries the body's slots: their TDZ is re-established
    /// per iteration before the body statements run, mirroring the generic flattened arm — skipped
    /// when the block scan proved every slot initializes before any use (leftovers are unobservable).
    /// Amortized constraints stay live through the context's shared countdown, driven once per
    /// iteration (a tripped constraint throws and propagates like any other exception); exact
    /// constraints and debug mode never reach this lane by the caller's gate.
    /// </summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private Completion TightForBody(EvaluationContext context, bool flattenActive)
    {
        var test = _test!;
        var increment = _increment;
        var single = _tightSingleStatement;
        var list = _tightBodyList;
        var engine = context.Engine;
        var resetBodySlotsPerIteration = flattenActive && !_flattenedBodySlotsInitBeforeUse;

        // The generic lane charges the statement counter once more per iteration than the per-statement
        // charges below account for, whenever the body is not a single statement: a block body whose
        // contents run through JintStatementList charges for the block, and an EmptyStatement body (which
        // leaves both references null) charges for the empty statement. Both are exactly the `single is
        // null` shape.
        var chargeBodyEnvelope = single is null;

        while (test.GetBooleanValue(context))
        {
            context.RunAmortizedConstraintChecks();

            if (chargeBodyEnvelope)
            {
                context.ChargeStatement();
            }

            if (resetBodySlotsPerIteration)
            {
                var env = (DeclarativeEnvironment) engine.ExecutionContext.LexicalEnvironment;
                ResetBodySlotRange(env._slots!, _loopSlotTemplates!, _flattenedHeaderSlotCount);
            }

            if (single is not null)
            {
                single.ExecuteDiscarded(context);
            }
            else if (list is not null)
            {
                for (var i = 0; i < list.Count; i++)
                {
                    var statement = list.GetStatement(i);
                    statement.ExecuteDiscarded(context);
                }
            }

            if (increment is not null)
            {
                if (_incrementCanDiscard)
                {
                    increment.EvaluateAndDiscard(context);
                }
                else
                {
                    increment.Evaluate(context);
                }
            }
        }

        return new Completion(CompletionType.Normal, JsValue.Undefined, ((JintStatement) this)._statement);
    }

    private void SaveAccumulatedValue(EvaluationContext context, JsValue value)
    {
        var suspendable = context.Engine.ExecutionContext.Suspendable;
        if (suspendable is not null)
        {
            suspendable.Data.GetOrCreate<ForLoopSuspendData>(this).AccumulatedValue = value;
        }
    }

    /// <summary>
    /// Checks if any part of the for-loop (init, test, update, body) contains closures
    /// that could capture the per-iteration environment.
    /// </summary>
    private static bool ForLoopMayCapture(ForStatement statement)
    {
        // Check init declarators (e.g., for (let i = 0, f = function() { return i }; ...))
        if (statement.Init is VariableDeclaration vd)
        {
            foreach (var decl in vd.Declarations)
            {
                // a destructuring pattern's default values can embed closures too:
                // for (let i = 0, {f = () => i} = {}; ...)
                if (decl.Id is not Identifier
                    && (JintFunctionDefinition.EnvironmentEscapeAstVisitor.IsCapturing(decl.Id)
                        || JintFunctionDefinition.EnvironmentEscapeAstVisitor.MayEscape(decl.Id)))
                {
                    return true;
                }

                if (decl.Init is not null)
                {
                    if (JintFunctionDefinition.EnvironmentEscapeAstVisitor.IsCapturing(decl.Init)
                        || JintFunctionDefinition.EnvironmentEscapeAstVisitor.MayEscape(decl.Init))
                    {
                        return true;
                    }
                }
            }
        }

        if (statement.Test is not null
            && (JintFunctionDefinition.EnvironmentEscapeAstVisitor.IsCapturing(statement.Test)
                || JintFunctionDefinition.EnvironmentEscapeAstVisitor.MayEscape(statement.Test)))
        {
            return true;
        }

        if (statement.Update is not null
            && (JintFunctionDefinition.EnvironmentEscapeAstVisitor.IsCapturing(statement.Update)
                || JintFunctionDefinition.EnvironmentEscapeAstVisitor.MayEscape(statement.Update)))
        {
            return true;
        }

        return JintFunctionDefinition.EnvironmentEscapeAstVisitor.IsCapturing(statement.Body)
            || JintFunctionDefinition.EnvironmentEscapeAstVisitor.MayEscape(statement.Body);
    }

    private void CreatePerIterationEnvironment(EvaluationContext context)
    {
        var engine = context.Engine;
        var lastIterationEnv = (DeclarativeEnvironment) engine.ExecutionContext.LexicalEnvironment;
        var thisIterationEnv = JintEnvironment.NewDeclarativeEnvironment(engine, lastIterationEnv._outerEnv);

        lastIterationEnv.TransferTo(_boundNames!, thisIterationEnv);

        engine.UpdateLexicalEnvironment(thisIterationEnv);
    }
}
