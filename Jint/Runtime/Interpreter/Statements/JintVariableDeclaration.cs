using Jint.Native;
using Jint.Native.Function;
using Jint.Runtime.Environments;
using Jint.Runtime.Interpreter.Expressions;
using Environment = Jint.Runtime.Environments.Environment;

namespace Jint.Runtime.Interpreter.Statements;

internal sealed class JintVariableDeclaration : JintStatement<VariableDeclaration>
{
    private readonly ResolvedDeclaration[] _declarations;
    private readonly ResolvedDeclaration? _singleVarSlotDeclaration;
    private readonly ResolvedDeclaration? _singleLexicalSlotDeclaration;

    /// <summary>
    /// Whether a suspension can leave the list part-way through: more than one declarator, and one of
    /// them contains an <c>await</c> or a <c>yield</c> of the enclosing frame, in its initializer or in
    /// a default inside its binding pattern. Only such a list parks the declarator it suspended at. Every
    /// other list runs the walk with no resume bookkeeping at all; a single declarator that suspends
    /// restarts at index 0, which is the declarator it suspended in.
    /// </summary>
    private readonly bool _tracksDeclaratorIndex;

    private sealed class ResolvedDeclaration
    {
        internal JintExpression? Left;
        internal DestructuringPatternHandler? LeftPattern;
        internal JintExpression? Init;
        internal JintIdentifierExpression? LeftIdentifierExpression;
        internal bool EvalOrArguments;
        internal bool CanUseSlotLane;
        internal bool CanUseVarSlotLane;
        internal SlotLane? Lane;
        internal SlotLocationCache VarSlotCache;
    }

    public JintVariableDeclaration(VariableDeclaration statement) : base(statement)
    {
        _declarations = new ResolvedDeclaration[statement.Declarations.Count];
        for (var i = 0; i < _declarations.Length; i++)
        {
            var declaration = statement.Declarations[i];

            JintExpression? left = null;
            JintExpression? init = null;
            DestructuringPatternHandler? pattern = null;

            if (declaration.Id is DestructuringPattern bp)
            {
                pattern = DestructuringPatternHandler.Build(bp);
            }
            else
            {
                left = JintExpression.Build((Identifier) declaration.Id);
            }

            if (declaration.Init != null)
            {
                init = JintExpression.Build(declaration.Init);
            }

            var leftIdentifier = left as JintIdentifierExpression;

            // let/const identifier targets whose initializer needs no naming side channel
            // (function definitions and class expressions call SetFunctionName/EvaluateWithName
            // with the reference's name) can initialize straight into a resolved slot.
            var initNeedsNoNaming = declaration.Init is null
                || (declaration.Init is not ClassExpression && !declaration.Init.IsFunctionDefinition());
            var canUseSlotLane = statement.Kind is VariableDeclarationKind.Let or VariableDeclarationKind.Const
                && leftIdentifier is not null
                && leftIdentifier.HasEvalOrArguments == false
                && initNeedsNoNaming;

            // var identifier targets with an initializer that needs no naming side channel can
            // write straight into a resolved slot, skipping AssignToIdentifier's environment
            // walk and SetMutableBinding's name scan. That lane does not look for a suspension.
            var canUseVarSlotLane = statement.Kind == VariableDeclarationKind.Var
                && leftIdentifier is not null
                && declaration.Init is not null
                && !SuspensionPoints.MaySuspend(declaration.Init)
                && leftIdentifier.HasEvalOrArguments == false
                && initNeedsNoNaming;

            _declarations[i] = new ResolvedDeclaration
            {
                Left = left,
                LeftPattern = pattern,
                LeftIdentifierExpression = leftIdentifier,
                EvalOrArguments = leftIdentifier?.HasEvalOrArguments == true,
                Init = init,
                CanUseSlotLane = canUseSlotLane,
                CanUseVarSlotLane = canUseVarSlotLane,
            };
        }

        if (_declarations.Length == 1 && _declarations[0].CanUseVarSlotLane)
        {
            _singleVarSlotDeclaration = _declarations[0];
        }
        else if (_declarations.Length == 1 && _declarations[0].CanUseSlotLane)
        {
            _singleLexicalSlotDeclaration = _declarations[0];
        }

        _tracksDeclaratorIndex = _declarations.Length > 1 && SuspensionPoints.AnyMaySuspend(statement.Declarations.AsSpan());
    }

    /// <summary>
    /// See <see cref="JintStatement.ExecuteDirect"/>. Declarations complete
    /// with an Empty Normal value on every path, so only the Execute wrapper ceremony is skipped;
    /// the current node still needs tracking for error locations. Skipping PrepareFor is safe
    /// because PrepareFor no longer does anything else: it only tracks the node, which this lane
    /// does itself below.
    /// </summary>
    internal override JsValue? ExecuteDirect(EvaluationContext context)
    {
        context.ChargeStatement(_statement);
        context.LastSyntaxElement = _statement;

        if (_singleVarSlotDeclaration is { } singleVar)
        {
            var engine = context.Engine;
            if (TryExecuteVarSlot(context, engine, engine.ExecutionContext.LexicalEnvironment, singleVar))
            {
                return null;
            }
        }
        else if (_singleLexicalSlotDeclaration is { } singleLexical && TryInitializeLexicalSlot(context, singleLexical))
        {
            return null;
        }

        ExecuteInternalSlow(context);
        return null;
    }

    /// <summary>
    /// <c>let x = expr</c> or <c>const x = expr</c> in a scope with slots, for an initializer that cannot suspend. A number
    /// goes into the slot as it is, as <see cref="JintExpression.EvaluateAndDiscard"/> of an assignment stores it.
    /// </summary>
    private static bool TryInitializeLexicalSlot(EvaluationContext context, ResolvedDeclaration declaration)
    {
        if (context.Engine.ExecutionContext.LexicalEnvironment is not DeclarativeEnvironment { _slotNames: not null } environment)
        {
            return false;
        }

        var slot = SlotLane.Find(ref declaration.Lane, environment, declaration.LeftIdentifierExpression!.Identifier.Key);
        if (slot < 0)
        {
            return false;
        }

        if (declaration.Init is null)
        {
            environment.InitializeSlotBinding(slot, JsValue.Undefined);
        }
        else if (declaration.Init.EvaluateNumberOrValue(context, out var number) is { } value)
        {
            environment.InitializeSlotBinding(slot, value);
        }
        else
        {
            ref var binding = ref environment._slots![slot];
            binding = binding.WithUnboxedNumber(number);
        }

        return true;
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-let-and-const-declarations-runtime-semantics-evaluation and
    /// https://tc39.es/ecma262/#sec-variable-statement-runtime-semantics-evaluation: each declarator of the
    /// list is evaluated once, left to right.
    /// </summary>
    /// <remarks>
    /// A suspension inside a declarator's initializer makes the statement list replay this statement on
    /// resume, and a replay that restarted at the first declarator re-ran every declarator before the
    /// suspended one, with their side effects, and initialized a let/const again with the second
    /// value. The index the walk suspended at is parked on the suspendable, keyed by this handler
    /// (handler trees are shared, so it cannot be a field here), read back only while resuming, and cleared
    /// when a resumed walk completes; <see cref="Expressions.JintSequenceExpression"/> keeps its operand
    /// index the same way. Only a list that can suspend part-way through pays for any of it
    /// (<see cref="_tracksDeclaratorIndex"/>): this handler runs for every declaration statement, so the
    /// others walk with a null suspendable and no bookkeeping.
    /// </remarks>
    protected override Completion ExecuteInternal(EvaluationContext context)
    {
        if (_singleVarSlotDeclaration is { } singleVar)
        {
            var engine = context.Engine;
            if (TryExecuteVarSlot(context, engine, engine.ExecutionContext.LexicalEnvironment, singleVar))
            {
                return Completion.Empty();
            }
        }

        return ExecuteInternalSlow(context);
    }

    private Completion ExecuteInternalSlow(EvaluationContext context)
    {
        var engine = context.Engine;
        var declarations = _declarations;

        ISuspendable? suspendable = null;
        var i = 0;
        if (_tracksDeclaratorIndex)
        {
            suspendable = engine.ExecutionContext.Suspendable;
            if (suspendable is { IsResuming: true }
                && suspendable.Data.TryTake(this, out VariableDeclarationSuspendData? resumeData))
            {
                i = resumeData.DeclarationIndex;
            }
        }

        for (; (uint) i < (uint) declarations.Length; i++)
        {
            var declaration = declarations[i];
            if (_statement.Kind != VariableDeclarationKind.Var && declaration.Left != null)
            {
                // Slot lane: the declaration's own binding lives in the current environment by
                // construction (blocks/loops instantiate their env before executing statements),
                // so when that env stores bindings in slots we can initialize the slot directly
                // and skip the Reference rent/evaluate/return round-trip and the name scan.
                if (declaration.CanUseSlotLane
                    && engine.ExecutionContext.LexicalEnvironment is DeclarativeEnvironment denv
                    && denv._slotNames is not null)
                {
                    var slot = SlotLane.Find(ref declaration.Lane, denv, declaration.LeftIdentifierExpression!.Identifier.Key);
                    if (slot >= 0)
                    {
                        JsValue laneValue;
                        if (declaration.Init is null)
                        {
                            laneValue = JsValue.Undefined;
                        }
                        else
                        {
                            laneValue = declaration.Init.GetValue(context);

                            // Check for generator suspension after evaluating initializer
                            if (context.IsSuspended())
                            {
                                return Suspended(suspendable, i, laneValue);
                            }
                        }

                        denv.InitializeSlotBinding(slot, laneValue);
                        continue;
                    }
                }

                // Slow arm kept out-of-line so this method stays compact for the var path.
                var suspendedValue = InitializeLexicalBindingSlow(context, engine, declaration);
                if (suspendedValue is not null)
                {
                    return Suspended(suspendable, i, suspendedValue);
                }
            }
            else if (declaration.Init != null)
            {
                if (declaration.LeftPattern != null)
                {
                    var environment = _statement.Kind != VariableDeclarationKind.Var
                        ? engine.ExecutionContext.LexicalEnvironment
                        : null;

                    // A resume inside the pattern finds the initializer's value parked with it; evaluating the
                    // initializer again would repeat its side effects (sebastienros/jint#4313).
                    if (!declaration.LeftPattern.TryGetResumedArgument(context, out var value))
                    {
                        value = declaration.Init.GetValue(context);

                        // Check for generator suspension after evaluating initializer
                        if (context.IsSuspended())
                        {
                            return Suspended(suspendable, i, value);
                        }
                    }

                    declaration.LeftPattern.Bind(context, value, environment);

                    // Check for async/generator suspension after processing patterns
                    if (context.IsSuspended())
                    {
                        return Suspended(suspendable, i, JsValue.Undefined);
                    }
                }
                else
                {
                    // A single declarator already tried the lane on the way in, and missed.
                    if (declaration.CanUseVarSlotLane
                        && _singleVarSlotDeclaration is null
                        && TryExecuteVarSlot(context, engine, engine.ExecutionContext.LexicalEnvironment, declaration))
                    {
                        continue;
                    }

                    var assigned = JintAssignmentExpression.SimpleAssignmentExpression.AssignToIdentifier(
                        context,
                        declaration.LeftIdentifierExpression!,
                        declaration.Init,
                        declaration.EvalOrArguments);

                    // The helper hands the suspension placeholder back without assigning it. A list that can
                    // suspend part-way through stops here too, or the declarators after this one run while the
                    // frame is already suspended; any other list has nothing after this declarator that it could
                    // run too early.
                    if (suspendable is not null && context.IsSuspended())
                    {
                        return Suspended(suspendable, i, assigned);
                    }
                }
            }
        }

        return Completion.Empty();
    }

    /// <summary>
    /// Parks the declarator the walk suspended at, for a tracked list, and completes with the suspension
    /// placeholder.
    /// </summary>
    private Completion Suspended(ISuspendable? suspendable, int index, JsValue value)
    {
        if (suspendable is not null)
        {
            suspendable.Data.GetOrCreate<VariableDeclarationSuspendData>(this).DeclarationIndex = index;
        }

        return new Completion(CompletionType.Normal, value, _statement);
    }

    /// <summary>
    /// Initializes a lexical (let/const/using) identifier binding through the Reference-based
    /// path (targets the slot lane can't serve). Returns the placeholder only when the initializer
    /// suspended (generator/async); null means the binding was initialized and the caller
    /// continues with the next declarator.
    /// </summary>
    private JsValue? InitializeLexicalBindingSlow(EvaluationContext context, Engine engine, ResolvedDeclaration declaration)
    {
        // A script's top level: the binding is in the slots of the script's segment. It is looked up once, before the
        // initializer runs, as ResolveBinding does; what that runs cannot move it, because RestoreGlobalSnapshot, the only
        // thing that takes a segment away, refuses to run during an evaluation.
        if (declaration.CanUseSlotLane
            && engine.ExecutionContext.LexicalEnvironment is GlobalEnvironment global
            && global._declarativeRecord.TryFind(declaration.LeftIdentifierExpression!.Identifier.Key, out var segment, out var slot))
        {
            var initial = declaration.Init?.GetValue(context) ?? JsValue.Undefined;
            if (context.IsSuspended())
            {
                return initial;
            }

            segment.InitializeSlotBinding(slot, initial);
            return null;
        }

        var lhs = (Reference) declaration.Left!.Evaluate(context);
        var value = JsValue.Undefined;
        if (declaration.Init != null)
        {
            if (declaration.Init is JintClassExpression classExpr && declaration.Init._expression.IsAnonymousFunctionDefinition())
            {
                value = classExpr.EvaluateWithName(context, lhs.ReferencedName.ToString());
            }
            else
            {
                value = declaration.Init.GetValue(context);
            }

            // Check for generator suspension after evaluating initializer
            if (context.IsSuspended())
            {
                engine._referencePool.Return(lhs);
                return value;
            }

            if (declaration.Init._expression.IsFunctionDefinition() && declaration.Init is not JintClassExpression)
            {
                ((Function) value).SetFunctionName(lhs.ReferencedName);
            }
        }

        lhs.InitializeReferencedBinding(value, _statement.Kind.GetDisposeHint());
        engine._referencePool.Return(lhs);
        return null;
    }

    /// <summary>
    /// Fast slot-assignment path for <c>var x = expr</c> with an initializer that cannot suspend: resolves
    /// hop-0 slotted environments by <see cref="Environment._slotNames"/> layout identity
    /// (hitting across fresh/recursive activations with zero allocations), and falls back to
    /// <see cref="SlotLocationCache"/> when the <c>var</c> is hoisted past a nested lexical block.
    /// Re-checks mutability and initialization live after evaluating the initializer, mirroring
    /// <see cref="JintAssignmentExpression.SimpleAssignmentExpression.TryAssignSlot"/>.
    /// </summary>
    private static bool TryExecuteVarSlot(
        EvaluationContext context,
        Engine engine,
        Environment env,
        ResolvedDeclaration declaration)
    {
        DeclarativeEnvironment targetEnv;
        int slotIndex;

        if (env is DeclarativeEnvironment denv && denv._slotNames is not null)
        {
            slotIndex = SlotLane.Find(ref declaration.Lane, denv, declaration.LeftIdentifierExpression!.Identifier.Key);
            if (slotIndex >= 0)
            {
                targetEnv = denv;
            }
            else if (!declaration.VarSlotCache.TryResolve(engine, env, declaration.LeftIdentifierExpression!.Identifier, out targetEnv, out slotIndex))
            {
                return false;
            }
        }
        else if (!declaration.VarSlotCache.TryResolve(engine, env, declaration.LeftIdentifierExpression!.Identifier, out targetEnv, out slotIndex))
        {
            return false;
        }

        var slots = targetEnv._slots;
        if (slots is null || (uint) slotIndex >= (uint) slots.Length)
        {
            return false;
        }

        ref var binding = ref slots[slotIndex];
        if (!binding.Mutable || !binding.IsInitialized())
        {
            return false;
        }

        var rval = declaration.Init!.GetValue(context);

        if (binding.Mutable && binding.IsInitialized())
        {
            binding = binding.ChangeValue(rval);
        }
        else
        {
            targetEnv.SetMutableBinding(declaration.LeftIdentifierExpression!.Identifier, rval, engine.ExecutionContext.Strict);
        }

        return true;
    }
}
