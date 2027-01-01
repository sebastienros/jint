using Jint.Native;
using Jint.Native.Disposable;
using Jint.Runtime.Environments;
using Jint.Runtime.Interpreter.Expressions;
using Environment = Jint.Runtime.Environments.Environment;

namespace Jint.Runtime.Interpreter.Statements;

internal sealed class JintBlockStatement : JintStatement<NestedBlockStatement>
{
    private readonly JintStatementList? _statementList;
    private readonly JintStatement? _singleStatement;
    private readonly BlockState _blockState;

    // Whether a throw that only passes this block may go on as the exception it is; see JintStatementList.OnlyPasses.
    private readonly bool _letsThrowsPass;

    // exposed so enclosing loop fast paths can reuse the exact handler instances of this block
    internal JintStatement? SingleStatement => _singleStatement;
    internal JintStatementList? StatementList => _statementList;
    internal BlockState State => _blockState;

    // Reuse cache for this block's environment, when BlockState.CanReuseEnvironment allows it. Held on the handler
    // instance — which is built per statement list, i.e. per engine — rather than on the shared BlockState: BlockState lives on the
    // AST node's UserData and is shared by every engine running a prepared script, and an environment roots
    // its creating engine, so caching it there pinned the last-caller engine (issue #2560). Single-threaded
    // like the engine, so no Interlocked or engine-identity check is needed.
    private DeclarativeEnvironment? _cachedEnv;

    /// <param name="blockStatement">The block.</param>
    /// <param name="takesThrows">
    /// Whether the statement around the block needs a throw out of it as a completion, as <c>try</c> does.
    /// </param>
    public JintBlockStatement(NestedBlockStatement blockStatement, bool takesThrows = false) : base(blockStatement)
    {
        _blockState = GetState(blockStatement);
        _letsThrowsPass = !takesThrows && !_blockState.MaySuspend && !JintStatementList.DeclaresResource(in blockStatement.Body);

        if (blockStatement.Body.Count == 1)
        {
            // BuildBlockLevel: a Block's own StatementList is the position Annex B B.3.2 gives a
            // function declaration its var-scope alias in - see JintFunctionDeclarationStatement.
            _singleStatement = BuildBlockLevel(blockStatement.Body[0]);
            (_singleStatement as JintExpressionStatement)?.MarkStatementPosition(YieldStatementPosition.SingleStatementBlock);
        }
        else
        {
            _statementList = new JintStatementList(blockStatement, blockStatement.Body, blockLevel: true, letsThrowsPass: _letsThrowsPass);
        }
    }

    /// <summary>
    /// The state the static analysis left on the node, or a new one. A new one takes the place of the mark that
    /// <see cref="SuspensionPoints"/> may have left there, and carries it on.
    /// </summary>
    private static BlockState GetState(NestedBlockStatement blockStatement)
    {
        if (blockStatement.UserData is BlockState blockState)
        {
            return blockState;
        }

        blockState = BuildState(blockStatement);
        blockState.MaySuspend = SuspensionPoints.MaySuspend(blockStatement);
        blockStatement.UserData = blockState;
        return blockState;
    }

    internal static BlockState BuildState(BlockStatement blockStatement)
    {
        var declarations = DeclarationCacheBuilder.Build(blockStatement);
        return new BlockState(declarations, blockStatement);
    }

    /// <summary>
    /// Optimized for direct access without virtual dispatch.
    /// </summary>
    public Completion ExecuteBlock(EvaluationContext context)
    {
        DeclarativeEnvironment? blockEnv = null;
        Environment? oldEnv = null;
        var engine = context.Engine;
        var blockState = _blockState;
        var suspendable = blockState.MaySuspend ? engine.ExecutionContext.Suspendable : null;
        if (blockState.Declarations.Count > 0)
        {
            if (suspendable is { IsResuming: true }
                && suspendable.Data.TryGet(this, out BlockSuspendData? suspendData)
                && suspendData?.BlockEnvironment is not null)
            {
                blockEnv = suspendData.BlockEnvironment;
                if (suspendData.OuterEnvironment is null)
                {
                    // OuterEnvironment should be captured on suspension; fall back to current env if missing.
                    oldEnv = engine.ExecutionContext.LexicalEnvironment;
                }
                else
                {
                    oldEnv = suspendData.OuterEnvironment;
                }
                if (!ReferenceEquals(engine.ExecutionContext.LexicalEnvironment, blockEnv))
                {
                    engine.UpdateLexicalEnvironment(blockEnv);
                }
            }
            else
            {
                oldEnv = engine.ExecutionContext.LexicalEnvironment;

                if (blockState.SlotNames is not null)
                {
                    // Try to reuse this handler's cached environment (per engine by construction)
                    var cachedEnv = _cachedEnv;

                    if (cachedEnv is not null)
                    {
                        _cachedEnv = null;
                        // Reuse environment: re-attach the outer reference (slots were already reset
                        // and the outer chain detached when the env was parked).
                        cachedEnv._outerEnv = oldEnv;
                        blockEnv = cachedEnv;
                    }
                    else
                    {
                        // Create new environment with fixed-slot storage
                        blockEnv = JintEnvironment.NewDeclarativeEnvironment(engine, oldEnv);
                        blockEnv._slotNames = blockState.SlotNames;
                        blockEnv._slots = (Binding[]) blockState.SlotTemplates!.Clone();
                        if (blockState.DeclaresFunction)
                        {
                            JintStatementList.InstantiateBlockFunctions(blockEnv, blockState.DeclarationCache);
                        }
                    }
                }
                else
                {
                    blockEnv = JintEnvironment.NewDeclarativeEnvironment(engine, oldEnv);
                    JintStatementList.BlockDeclarationInstantiation(blockEnv, blockState.DeclarationCache);
                }

                engine.UpdateLexicalEnvironment(blockEnv);
            }
        }

        Completion blockValue;

        // Resuming from a dispose-driven suspension: don't re-execute the body — advance
        // the dispose state machine from where it suspended.
        if (suspendable is { IsResuming: true }
            && suspendable.Data.TryGet(this, out BlockSuspendData? disposeResumeData)
            && disposeResumeData?.DisposeInProgress == true)
        {
            return ResumeDispose(context, blockEnv, oldEnv, disposeResumeData, suspendable);
        }

        if (blockEnv is not null && _letsThrowsPass)
        {
            blockValue = ExecuteAndLeaveOnThrow(context, blockEnv, oldEnv!);
        }
        else if (_singleStatement is not null)
        {
            blockValue = ExecuteSingle(context);
        }
        else
        {
            blockValue = _statementList!.Execute(context);
        }

        if (blockEnv != null)
        {
            if (context.IsSuspended())
            {
                if (suspendable is not null)
                {
                    var data = suspendable.Data.GetOrCreate<BlockSuspendData>(this);
                    data.BlockEnvironment = blockEnv;
                    data.OuterEnvironment = oldEnv;
                }
            }
            else if (!blockEnv.HasDisposeResources)
            {
                // Nothing was registered for dispose (no using/await-using declaration ran), so the
                // dispose state machine is a no-op — finalize inline instead of round-tripping a
                // DisposeStepResult through CompleteDispose. Mirrors its finalize arm exactly.
                suspendable?.Data.Clear(this);
                if (oldEnv is not null)
                {
                    engine.UpdateLexicalEnvironment(oldEnv);
                    Park(engine, blockEnv);
                }
                return blockValue;
            }
            else
            {
                return CompleteDispose(
                    context,
                    blockEnv,
                    oldEnv,
                    suspendable,
                    blockEnv.BeginDisposeResources(blockValue));
            }
        }

        if (oldEnv is not null)
        {
            engine.UpdateLexicalEnvironment(oldEnv);
        }

        return blockValue;
    }

    /// <summary>
    /// Executes the block's contents, and leaves its environment when an exception passes: what takes the exception may be
    /// in the same function, and goes on in the environment that is current then.
    /// </summary>
    private Completion ExecuteAndLeaveOnThrow(EvaluationContext context, DeclarativeEnvironment blockEnv, Environment oldEnv)
    {
        var unwinding = true;
        try
        {
            var blockValue = ExecuteFlattenedContents(context);
            unwinding = false;
            return blockValue;
        }
        finally
        {
            if (unwinding)
            {
                context.Engine.UpdateLexicalEnvironment(oldEnv);
                Park(context.Engine, blockEnv);
            }
        }
    }

    /// <summary>
    /// Keeps the environment for the next run of this block, once the block has been left. It is reset here, so that it
    /// does not root the scope chain and the values of the last run until then. With the debugger on nothing is kept:
    /// a host can hold the environment since a breakpoint, as a scope or in a closure.
    /// </summary>
    private void Park(Engine engine, DeclarativeEnvironment blockEnv)
    {
        if (_blockState.CanReuseEnvironment && !engine._isDebugMode)
        {
            blockEnv._outerEnv = null;
            ResetSlots(blockEnv._slots!, _blockState.SlotTemplates!);
            _cachedEnv = blockEnv;
        }
    }

    /// <summary>
    /// Resume the dispose state machine after an awaited dispose promise settled.
    /// </summary>
    private Completion ResumeDispose(
        EvaluationContext context,
        DeclarativeEnvironment? blockEnv,
        Environment? oldEnv,
        BlockSuspendData data,
        ISuspendable suspendable)
    {
        var engine = context.Engine;

        // Use the env captured at suspend time, in case the env-setup branch above
        // didn't run on this re-entry (no declarations path).
        blockEnv ??= data.BlockEnvironment!;
        oldEnv ??= data.OuterEnvironment;
        engine.UpdateLexicalEnvironment(blockEnv);

        return CompleteDispose(
            context,
            blockEnv,
            oldEnv,
            suspendable,
            StatementDisposal.Resume(engine, suspendable, blockEnv));
    }

    /// <summary>
    /// Drives the dispose state machine to completion
    /// (https://tc39.es/ecma262/#sec-block-runtime-semantics-evaluation step 6,
    /// https://tc39.es/ecma262/#sec-disposeresources). For each await it owes, suspends the surrounding async function
    /// or async generator (via the same machinery as <c>await</c>); when the dispose promise settles, the body resumes
    /// and the block re-enters <see cref="ExecuteBlock"/> with the dispose-in-progress flag set.
    /// </summary>
    private Completion CompleteDispose(
        EvaluationContext context,
        DeclarativeEnvironment blockEnv,
        Environment? oldEnv,
        ISuspendable? suspendable,
        DisposeStepResult step)
    {
        var engine = context.Engine;

        if (StatementDisposal.Drive(engine, this, blockEnv, ref step))
        {
            var data = suspendable!.Data.GetOrCreate<BlockSuspendData>(this);
            data.BlockEnvironment = blockEnv;
            data.OuterEnvironment = oldEnv;
            data.DisposeInProgress = true;

            if (oldEnv is not null)
            {
                engine.UpdateLexicalEnvironment(oldEnv);
            }
            return new Completion(CompletionType.Normal, JsValue.Undefined, _statement);
        }

        // Dispose finished — finalize: restore outer env, cache env, return.
        suspendable?.Data.Clear(this);
        if (oldEnv is not null)
        {
            engine.UpdateLexicalEnvironment(oldEnv);
            Park(engine, blockEnv);
        }

        var result = step.CompletedResult;
        if (result.Type == CompletionType.Throw)
        {
            // A dispose that threw replaced the completion the block was leaving with (DisposeResources step 4.e.iii),
            // so a generator's return() request that completion stood for is no longer in force; left set, the next
            // test of it turned the throw back into the return, and no catch saw it.
            JintStatementList.ClearReturnRequest(engine);
        }

        return result;
    }

    /// <summary>
    /// Executes the block's contents against the CURRENT lexical environment, without creating,
    /// attaching or parking the block environment. For enclosing-loop flattening only: the caller
    /// owns an environment that already carries this block's slot layout (re-TDZ'd per iteration)
    /// and has verified there are no dispose resources to run.
    /// </summary>
    internal Completion ExecuteFlattenedContents(EvaluationContext context)
        => _statementList is not null ? _statementList.Execute(context) : ExecuteSingle(context);

    /// <summary>
    /// Tight-loop entry; see <see cref="JintStatement.ExecuteDiscarded"/>. Valid only for blocks
    /// without lexical declarations (enforced by the enclosing loop's shape predicate), so no block
    /// environment is created or attached.
    /// </summary>
    internal void ExecuteDiscardedContents(EvaluationContext context)
    {
        if (_singleStatement is not null)
        {
            // ExecuteSingle runs the statement directly, so only that statement is charged — matched here
            // by its own ExecuteDiscarded.
            _singleStatement.ExecuteDiscarded(context);
            return;
        }

        // The list form runs through JintStatementList.Execute, which charges once for the block itself
        // before charging each contained statement; reproduce that first charge here.
        context.ChargeStatement();

        var list = _statementList!;
        var count = list.Count;
        for (var i = 0; i < count; i++)
        {
            list.GetStatement(i).ExecuteDiscarded(context);
        }
    }

    private Completion ExecuteSingle(EvaluationContext context)
    {
        Completion blockValue;
        Exception? abrupt = null;
        try
        {
            blockValue = _singleStatement!.Execute(context);
        }
        // Keep in step with the catches in JintStatementList.Execute.
        catch (Exception ex) when (!(_letsThrowsPass && JintStatementList.OnlyPasses(context, ex, ref abrupt))
                                   && JintStatementList.IsAbruptCompletion(ex, ref abrupt))
        {
            blockValue = JintStatementList.HandleException(context, abrupt, _singleStatement);
        }
        catch (Exception ex) when (JintStatementList.LacksLocation(ex))
        {
            JintStatementList.AttachLocation(context.Engine, ex, _singleStatement!._statement);
            throw;
        }

        // Check for generator suspension
        var gen = context.Engine.ExecutionContext.Generator;
        if (context.IsSuspended())
        {
            var suspendedValue = gen?._suspendedValue ?? blockValue.Value;
            return new Completion(CompletionType.Return, suspendedValue, _singleStatement!._statement);
        }

        // Check for generator return request
        if (gen?._returnRequested == true)
        {
            var returnValue = gen._suspendedValue ?? blockValue.Value;
            return new Completion(CompletionType.Return, returnValue, _singleStatement!._statement);
        }

        return blockValue;
    }

    protected override Completion ExecuteInternal(EvaluationContext context)
    {
        return ExecuteBlock(context);
    }

    /// <summary>
    /// Reset the slots of a reused block environment to the pre-computed templates.
    /// Hand-rolled small-array fast path: typical block scopes hold 1-3 bindings, where the
    /// JIT can unroll this loop and avoid the Span construction + generic copy of CopyTo.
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
    /// Pre-computed block scope state, cached on AST node UserData.
    /// </summary>
    internal sealed class BlockState
    {
        public readonly DeclarationCache DeclarationCache;
        public readonly List<ScopedDeclaration> Declarations;

        // Fixed-slot storage for block scopes with 1-16 bindings, whatever declares them. The names are also the layout
        // by which a site inside the block recognises the scope of the next entry (ScopePath).
        public readonly Key[]? SlotNames;
        public readonly Binding[]? SlotTemplates;

        // Whether SlotNames has functions, which are initialized on entry and not by a statement.
        public readonly bool DeclaresFunction;

        // Whether the environment object itself can serve the next entry: it has slots, and nothing in the block can keep
        // it (a function, a class, a with statement or a direct eval). The env cache lives on the per-engine
        // JintBlockStatement handler instance — never here: BlockState is shared across engines via AST UserData, and a
        // cached environment would root its creating engine (issue #2560).
        public readonly bool CanReuseEnvironment;

        // True when a conservative in-order scan proves every slot binding's declaring statement
        // executes before any reference to its name can evaluate. Re-establishing the slots' TDZ
        // between repeated executions of the block against the same environment (enclosing-loop
        // body flattening) is then unobservable — every reachable read/write hits a binding its
        // own execution just initialized — so the per-iteration reset can be skipped. Computed
        // only for an environment that can be reused; false never affects semantics, it just keeps the reset.
        public readonly bool AllBodySlotsInitBeforeUse;

        /// <summary>
        /// The answer of <see cref="SuspensionPoints.MaySuspend"/> for the block, whose node this state occupies. Written
        /// before any handler of the block is built.
        /// </summary>
        public bool MaySuspend;

        public BlockState(DeclarationCache declarationCache, BlockStatement blockStatement)
        {
            DeclarationCache = declarationCache;
            Declarations = declarationCache.Declarations;

            var totalBindings = 0;
            foreach (var decl in declarationCache.Declarations)
            {
                totalBindings += decl.BoundNames.Length;
                DeclaresFunction |= decl.Declaration is FunctionDeclaration;
            }

            if (totalBindings is 0 or > 16)
            {
                return;
            }

            DeclarationCacheBuilder.BuildSlots(Declarations, totalBindings, isGlobal: false, out var slotNames, out var slotTemplates);
            if (DeclaresFunction && HasDuplicates(slotNames))
            {
                // sloppy code may declare a function twice in one block, and a layout has a name once
                return;
            }

            SlotNames = slotNames;
            SlotTemplates = slotTemplates;
            CanReuseEnvironment = !JintFunctionDefinition.EnvironmentEscapeAstVisitor.MayEscape(blockStatement);
            AllBodySlotsInitBeforeUse = CanReuseEnvironment && ComputeAllSlotsInitializedBeforeUse(blockStatement, slotNames);
        }

        private static bool HasDuplicates(Key[] names)
        {
            for (var i = 1; i < names.Length; i++)
            {
                if (System.Array.IndexOf(names, names[i], 0, i) >= 0)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Conservative scan over the block's top-level statements in source order, tracking which
        /// slot names have completed their declaring declarator. Any identifier occurrence of a
        /// not-yet-declared slot name rejects: identifiers are over-approximated as references
        /// (property keys, labels etc. count too), which can only cost the optimization, never
        /// correctness. A declarator's initializer is scanned before its own name is marked, so
        /// `let x = x` counts as before-use; destructuring declarators reject outright (computed
        /// keys and defaults evaluate while the pattern's own names are still uninitialized).
        /// CanReuseEnvironment has already excluded closures, direct eval and `with`, so a runtime
        /// reference to a slot binding always appears as an Identifier node in this subtree.
        /// </summary>
        private static bool ComputeAllSlotsInitializedBeforeUse(BlockStatement blockStatement, Key[] slotNames)
        {
            var declaredMask = 0; // bit i set => slotNames[i] initialized; eligibility caps slots at 16
            ref readonly var statements = ref blockStatement.Body;
            foreach (var statement in statements.AsSpan())
            {
                if (statement is VariableDeclaration { Kind: not VariableDeclarationKind.Var } declaration)
                {
                    for (var i = 0; i < declaration.Declarations.Count; i++)
                    {
                        var declarator = declaration.Declarations[i];
                        if (declarator.Id is not Identifier identifier)
                        {
                            return false;
                        }

                        if (declarator.Init is { } init && ReferencesUndeclaredSlot(init, slotNames, declaredMask))
                        {
                            return false;
                        }

                        // mark only after the initializer scan: the name is in TDZ while its own initializer runs
                        var index = FindSlotName(slotNames, identifier.Name);
                        if (index >= 0)
                        {
                            declaredMask |= 1 << index;
                        }
                    }
                }
                else if (ReferencesUndeclaredSlot(statement, slotNames, declaredMask))
                {
                    return false;
                }
            }

            return true;
        }

        private static bool ReferencesUndeclaredSlot(Node node, Key[] slotNames, int declaredMask)
        {
            if (node.Type == NodeType.Identifier)
            {
                return IsUndeclaredSlotName(((Identifier) node).Name, slotNames, declaredMask);
            }

            using var nesting = SyntaxNesting.Enter();

            foreach (var child in node.ChildNodes)
            {
                if (ReferencesUndeclaredSlot(child, slotNames, declaredMask))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool IsUndeclaredSlotName(string name, Key[] slotNames, int declaredMask)
        {
            for (var i = 0; i < slotNames.Length; i++)
            {
                if ((declaredMask & (1 << i)) == 0 && string.Equals(slotNames[i].Name, name, StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }

        private static int FindSlotName(Key[] slotNames, string name)
        {
            for (var i = 0; i < slotNames.Length; i++)
            {
                if (string.Equals(slotNames[i].Name, name, StringComparison.Ordinal))
                {
                    return i;
                }
            }

            return -1;
        }
    }
}
