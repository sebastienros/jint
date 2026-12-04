using System.Runtime.CompilerServices;
using Jint.Native;
using Jint.Native.Array;
using Jint.Native.Function;
using Jint.Native.Iterator;
using Jint.Native.Object;
using Environment = Jint.Runtime.Environments.Environment;

namespace Jint.Runtime.Interpreter.Expressions;

internal sealed class DestructuringPatternAssignmentExpression : JintExpression
{
    private readonly DestructuringPattern _pattern;
    private readonly JintExpression _right;

    public DestructuringPatternAssignmentExpression(AssignmentExpression expression) : base(expression)
    {
        _pattern = (DestructuringPattern) expression.Left;
        _right = Build(expression.Right);
    }

    /// <summary>
    /// AssignmentExpression : LeftHandSideExpression = AssignmentExpression with an ObjectLiteral or
    /// ArrayLiteral target (https://tc39.es/ecma262/#sec-assignment-operators-runtime-semantics-evaluation):
    /// GetValue of the right-hand side first, DestructuringAssignmentEvaluation of the pattern over it
    /// second, and the right-hand side's value is the expression's own.
    /// </summary>
    protected override object EvaluateInternal(EvaluationContext context)
    {
        var rightValue = _right.GetValue(context);

        // `({ a } = await p)`: the right-hand side suspended, and what came back is the suspension
        // placeholder - a plain undefined for an await, the yielded operand for a yield - not the value to
        // destructure. Hand it back untouched, as every other consumer of the placeholder does
        // (sebastienros/jint#4086), so the enclosing statement completes normally inside the suspended
        // frame and the statement list records its resume position; the resume re-runs this expression,
        // the await returns its memoized value, and the pattern runs once, over the real one. Destructuring
        // the placeholder opened with ToObject, whose TypeError AsyncBlockStart swallowed but which unwound
        // past the position bookkeeping, so the body replayed from statement 0 - and in a generator it read
        // the yielded operand's properties and wrote the targets before next() had been given the value
        // they were due.
        if (context.IsSuspended())
        {
            return rightValue;
        }

        ProcessPatterns(context, _pattern, rightValue, null);
        return rightValue;
    }

    internal static JsValue ProcessPatterns(
        EvaluationContext context,
        DestructuringPattern pattern,
        JsValue argument,
        Environment? environment,
        bool checkPatternPropertyReference = true)
    {
        if (pattern is ArrayPattern ap)
        {
            return HandleArrayPattern(context, ap, argument, environment, checkPatternPropertyReference);
        }

        if (pattern is ObjectPattern op)
        {
            return HandleObjectPattern(context, op, argument, environment, checkPatternPropertyReference);
        }

        Throw.ArgumentException("Not a pattern");
        return default;
    }

    /// <summary>
    /// IteratorStepValue (https://tc39.es/ecma262/#sec-iteratorstepvalue) under the
    /// <c>If iteratorRecord.[[Done]] is false</c> guard that every element form of
    /// IteratorDestructuringAssignmentEvaluation (https://tc39.es/ecma262/#sec-runtime-semantics-iteratordestructuringassignmentevaluation)
    /// and IteratorBindingInitialization (https://tc39.es/ecma262/#sec-runtime-semantics-iteratorbindinginitialization)
    /// is wrapped in: an iterator that has already reported done is never stepped again, and the
    /// element takes <c>undefined</c> instead. Every abrupt completion — the <c>next</c> call, the
    /// <c>done</c> read behind <see cref="IteratorInstance.TryIteratorStep"/>, or the <c>value</c>
    /// read — sets <paramref name="done"/>, so the caller's <c>finally</c> does not close an
    /// iterator the spec already considers done.
    /// </summary>
    private static JsValue StepValue(IteratorInstance it, ref bool done)
    {
        if (done)
        {
            return JsValue.Undefined;
        }

        try
        {
            if (!it.TryIteratorStep(out var result))
            {
                done = true;
                return JsValue.Undefined;
            }

            return result.Get(CommonProperties.Value);
        }
        catch
        {
            done = true;
            throw;
        }
    }

    /// <summary>
    /// IteratorStep (https://tc39.es/ecma262/#sec-iteratorstep) under the same <c>If iteratorRecord.[[Done]] is false</c>
    /// guard, for <c>Elision : ,</c> of IteratorDestructuringAssignmentEvaluation
    /// (https://tc39.es/ecma262/#sec-runtime-semantics-iteratordestructuringassignmentevaluation), which an array
    /// pattern's holes all reach: the step is made and discarded, so the result's <c>value</c> is never read, where
    /// <see cref="StepValue"/> reads it. An abrupt step sets <paramref name="done"/> as it does there.
    /// </summary>
    private static void StepElision(IteratorInstance it, ref bool done)
    {
        if (done)
        {
            return;
        }

        try
        {
            if (!it.TryStepWithoutValue())
            {
                done = true;
            }
        }
        catch
        {
            done = true;
            throw;
        }
    }

    /// <summary>
    /// The array lane reads elements by index in place of the iterator <c>%Array.prototype.values%</c> would create,
    /// and the pattern closes that iterator unless it ran out ("If iteratorRecord.[[Done]] is false, return ?
    /// IteratorClose(iteratorRecord, result)", https://tc39.es/ecma262/#sec-runtime-semantics-bindinginitialization).
    /// Leaving the iterator out is unobservable only while it would have no <c>return</c> to call
    /// (sebastienros/jint#4406). It inherits the <c>%ArrayIteratorPrototype%</c> of the realm whose function the lane's
    /// check finds: an array's own, and the running realm's for an array-like object, whose check compares against that
    /// realm's, and for a CLR collection, whose iterator is created in it. Asked after that check, which makes
    /// GetIterator's one read of <c>@@iterator</c>, since a getter can add a <c>return</c>; with one on the chain the
    /// pattern takes GetIterator with what that read found (sebastienros/jint#4426). Reached only once
    /// <see cref="Engine._builtinIteratorChainMayHaveReturn"/> is set; until then the lane's one load of that field
    /// answers.
    /// </summary>
    private static bool IndexReadsCloseNothing(ObjectInstance obj, Realm realm)
        => obj is JsArray array
            ? array.OriginalIteratorInheritsNoReturnMethod
            : realm.Intrinsics.ArrayIteratorPrototype.InstancesInheritNoReturnMethod();

    /// <summary>
    /// The step the array lane makes in place of the iterator's, under the same <c>If iteratorRecord.[[Done]] is
    /// false</c> guard as <see cref="StepValue"/>: %ArrayIteratorPrototype%.next
    /// (https://tc39.es/ecma262/#sec-%arrayiteratorprototype%.next) reads the length, then gets the element at the
    /// next index, through a hole to the prototype chain, or reports done without reading anything. The next index is
    /// the element's own, since every element and elision before it made one step while the iterator was not done;
    /// once it is, <paramref name="done"/> stays set and nothing is read again, however an initializer, a getter or a
    /// setter has grown the array since. An array is read as its own iterator reads it, anything else array-like as
    /// its iterator reads it through <see cref="ArrayOperations"/>: a bare Get, with no HasProperty first.
    /// <para>
    /// Out of line, as the virtual read it replaced was: inlined into the pattern's element forms, it grew
    /// <see cref="HandleArrayPattern"/> past the JIT's budget for the binding each form makes after its step.
    /// </para>
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static JsValue StepIndexed(JsArray? array, ArrayOperations? operations, uint index, ref bool done)
    {
        if (!done)
        {
            if (array is not null)
            {
                if (index < array.GetLength())
                {
                    return array.GetElement(index);
                }
            }
            else if (index < operations!.GetLongLength())
            {
                return operations.Get(index);
            }

            done = true;
        }

        return JsValue.Undefined;
    }

    /// <summary>
    /// BindingRestElement and AssignmentRestElement over an array the lane reads by index, from the index its steps
    /// reached (https://tc39.es/ecma262/#sec-runtime-semantics-iteratorbindinginitialization,
    /// https://tc39.es/ecma262/#sec-runtime-semantics-iteratordestructuringassignmentevaluation): nothing once the
    /// iterator is done, and otherwise one step per element until a step finds the index at the length, which each
    /// step reads again, since a getter may grow or shrink the array. While its elements are dense and no prototype
    /// holds an index, no read runs script, so the length cannot move, and what is left is copied in one pass into an
    /// exact-size list the rest array takes. A parameter's pattern collects through this too. The ownership-taking
    /// constructor validates no length, so the copy checks <c>MaxArraySize</c> itself, as every array the engine
    /// creates is bounded.
    /// </summary>
    internal static JsArray CollectRestFromArray(Engine engine, JsArray array, uint position, bool done)
    {
        var length = array.GetLength();
        if (!done && array.CanUseFastAccess && array._dense is { } dense && length <= (uint) dense.Length)
        {
            var count = position < length ? length - position : 0;
            if (engine._hasMaxArraySize)
            {
                ArrayInstance.ValidateListLength(engine, count);
            }

            var items = new JsValue[count];
            for (uint j = 0; j < count; j++)
            {
                array.TryGetValue(position + j, out var item);
                items[j] = item;
            }

            return new JsArray(engine, items);
        }

        return CollectRestByStepping(engine, array, position, done);
    }

    /// <summary>
    /// <see cref="CollectRestFromArray"/> once the iterator is done, or for an array whose reads may run script, which
    /// it steps as the iterator would, reading the length at every step. The rest array starts at the size left before
    /// the first step, which is what it ends at unless a getter moves the length.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static JsArray CollectRestByStepping(Engine engine, JsArray array, uint position, bool done)
    {
        var length = done ? 0 : array.GetLength();
        var rest = engine.Realm.Intrinsics.Array.ArrayCreate(position < length ? length - position : 0);
        uint index = 0;
        var iterations = 0;
        while (position < length)
        {
            // A step crosses no statement boundary, so the loop checks the constraints itself, as the iterator lane
            // does.
            if (++iterations % Engine.ConstraintCheckInterval == 0)
            {
                engine.Constraints.Check();
            }

            var item = array.GetElement(position++);
            rest.SetIndexValue(index++, item, updateLength: false);
            length = array.GetLength();
        }

        rest.SetLength(index);
        return rest;
    }

    /// <summary>
    /// <see cref="CollectRestByStepping"/> for an array-like object the lane reads through
    /// <see cref="ArrayOperations"/>: a host <see cref="ArrayLikeObject"/> or a wrapped CLR collection. Its length is
    /// read once per step, as the iterator reads it, and the read for the first step sizes the rest array. A wrapper's
    /// length is whatever its CLR <c>Count</c> or <c>Length</c> answers, which nothing keeps in the array index range,
    /// so it is clamped to it.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static JsArray CollectRestFromArrayLike(Engine engine, ArrayOperations operations, uint position, bool done)
    {
        var length = done ? 0 : System.Math.Min(operations.GetLongLength(), ArrayOperations.MaxArrayLength);
        var next = (ulong) position;
        var rest = engine.Realm.Intrinsics.Array.ArrayCreate(next < length ? length - next : 0);
        uint index = 0;
        var iterations = 0;
        while (next < length)
        {
            if (++iterations % Engine.ConstraintCheckInterval == 0)
            {
                engine.Constraints.Check();
            }

            rest.SetIndexValue(index++, operations.Get(next++), updateLength: false);
            length = System.Math.Min(operations.GetLongLength(), ArrayOperations.MaxArrayLength);
        }

        rest.SetLength(index);
        return rest;
    }

    private static JsValue HandleArrayPattern(
        EvaluationContext context,
        ArrayPattern pattern,
        JsValue argument,
        Environment? environment,
        bool checkReference)
    {
        var engine = context.Engine;
        var realm = engine.Realm;
        var generator = engine.ExecutionContext.Generator;
        var asyncGenerator = engine.ExecutionContext.AsyncGenerator;
        var suspendable = (ISuspendable?) generator ?? asyncGenerator;

        // Check if we're resuming from a yield inside this destructuring pattern
        DestructuringSuspendData? suspendData = null;
        var resuming = false;
        if (suspendable is { IsResuming: true })
        {
            if (suspendable.Data.TryGet(pattern, out suspendData))
            {
                resuming = true;
            }
        }

        var obj = TypeConverter.ToObject(realm, argument);
        JsArray? array = null;
        ArrayOperations? arrayOperations = null;
        IteratorInstance? iterator = null;

        if (resuming && suspendData is not null)
        {
            // Reuse the saved iterator
            iterator = suspendData.Iterator;

            // generator.return() was called while a yield inside this pattern was suspended. The replay has
            // not reached that yield and must not, since getting there would step the iterator again, so the
            // return completion the yield would have evaluated to is taken here: the resumption is consumed the
            // way the yield consumes it, the iterator is closed with that completion (an ArrayAssignmentPattern's
            // DestructuringAssignmentEvaluation: "If iteratorRecord.[[Done]] is false, return
            // ? IteratorClose(iteratorRecord, result)", https://tc39.es/ecma262/#sec-iteratorclose), and the completion
            // leaves the expression the way every return() resumption does, before anything around the pattern
            // can run (sebastienros/jint#4304). A return() that throws replaces it, with no return left requested.
            var isReturn = generator?._resumeCompletionType == CompletionType.Return
                           || asyncGenerator?._resumeCompletionType == CompletionType.Return;
            if (isReturn)
            {
                JsValue returnValue;
                if (generator is not null)
                {
                    returnValue = generator._nextValue ?? JsValue.Undefined;
                    generator._isResuming = false;
                    generator._lastYieldNode = null;
                    generator._resumeCompletionType = CompletionType.Normal;
                }
                else
                {
                    returnValue = asyncGenerator!._nextValue ?? JsValue.Undefined;
                    asyncGenerator._isResuming = false;
                    asyncGenerator._lastYieldNode = null;
                    asyncGenerator._resumeCompletionType = CompletionType.Normal;
                }

                suspendable!.Data.Clear(pattern);
                if (!suspendData.Done)
                {
                    suspendData.Done = true;
                    iterator?.Close(CompletionType.Return);
                }

                if (generator is not null)
                {
                    generator._returnRequested = true;
                    generator._suspendedValue = returnValue;
                }
                else
                {
                    asyncGenerator!._returnRequested = true;
                    asyncGenerator._suspendedValue = returnValue;
                }

                GeneratorReturnException.Raise(returnValue);
            }
        }
        else
        {
            // read by index while GetIterator would be unobservable: @@iterator and the `next` of the iterator it
            // answers both the built-ins (sebastienros/jint#4418), and no `return` for the pattern to call
            // (sebastienros/jint#4406). The check makes GetIterator's one @@iterator read, and both questions are asked
            // after it, which is what a getter that changes either needs; GetIterator then takes what the read found
            // (sebastienros/jint#4426). Nothing is asked before it, since GetIterator's first step is that read
            // (https://tc39.es/ecma262/#sec-getiterator): only an array, a host ArrayLikeObject and an indexed CLR
            // collection can answer true, each array-like by its type, and anything else answers false having read
            // nothing, so a Proxy, a `length` getter or a host's GetOwnProperty is never asked for `length` ahead of
            // the iterator (sebastienros/jint#4814).
            JsValue? iteratorMethod = null;
            if (obj.HasOriginalIterator(out iteratorMethod)
                && (!engine._builtinIteratorChainMayHaveReturn || IndexReadsCloseNothing(obj, realm)))
            {
                // Each element makes the step the iterator would (StepIndexed): an array read directly, as its own
                // iterator reads it, anything else array-like through the operations its iterator reads it through.
                array = obj as JsArray;
                if (array is null)
                {
                    arrayOperations = ArrayOperations.For(obj, forWrite: false);
                }
            }
            else
            {
                // ArrayBindingPattern's step is GetIterator(value, sync) over the *value*, not over
                // the object ToObject built from it (https://tc39.es/ecma262/#sec-runtime-semantics-bindinginitialization).
                // The conversion above exists for the array fast path and for the null/undefined throw.
                if (!argument.TryGetIteratorFromRead(realm, iteratorMethod, out iterator))
                {
                    Throw.TypeError(realm, "The value is not iterable");
                }

                // Save the iterator for potential yield inside this pattern
                if (suspendable is not null && iterator is not null)
                {
                    suspendData = suspendable.Data.GetOrCreate<DestructuringSuspendData>(pattern, iterator);
                }
            }
        }

        var completionType = CompletionType.Normal;
        var close = false;
        var done = false;
        uint i = 0;
        try
        {
            ref readonly var elements = ref pattern.Elements;
            for (; i < elements.Count; i++)
            {
                var left = elements[(int) i];

                if (left is null)
                {
                    // An elision consumes a step and discards it; it never ends the pattern, so the elements after
                    // it still bind (undefined, or their initializer). An array iterator's step reads the element even
                    // so.
                    if (iterator is null)
                    {
                        StepIndexed(array, arrayOperations, i, ref done);
                    }
                    else
                    {
                        StepElision(iterator, ref done);
                    }

                    continue;
                }

                if (left is Identifier identifier)
                {
                    var value = iterator is null
                        ? StepIndexed(array, arrayOperations, i, ref done)
                        : StepValue(iterator, ref done);

                    AssignToIdentifier(engine, identifier.Name, value, environment, checkReference);
                }
                else if (left is MemberExpression me)
                {
                    close = true;
                    var reference = GetReferenceFromMember(context, me);

                    // Check for generator suspension after evaluating member expression
                    if (context.IsSuspended())
                    {
                        close = false; // Don't close iterator, we'll resume later
                        return JsValue.Undefined;
                    }

                    // Check for generator return request
                    if (suspendable?.ReturnRequested == true)
                    {
                        if (!done && iterator is not null)
                        {
                            done = true;
                            iterator.Close(CompletionType.Return);
                        }
                        suspendable?.Data.Clear(pattern);
                        close = false; // Already closed
                        return JsValue.Undefined;
                    }

                    var value = iterator is null
                        ? StepIndexed(array, arrayOperations, i, ref done)
                        : StepValue(iterator, ref done);

                    AssignToReference(engine, reference, value, environment);
                }
                else if (left is DestructuringPattern dp)
                {
                    // BindingElement : BindingPattern binds the nested pattern to the value the
                    // step produced, never to the { value, done } result object the step returned.
                    var value = iterator is null
                        ? StepIndexed(array, arrayOperations, i, ref done)
                        : StepValue(iterator, ref done);
                    ProcessPatterns(context, dp, value, environment);
                }
                else if (left is RestElement restElement)
                {
                    close = true;
                    Reference? reference = null;
                    if (restElement.Argument is MemberExpression memberExpression)
                    {
                        reference = GetReferenceFromMember(context, memberExpression);

                        // Check for generator suspension after evaluating member expression
                        if (context.IsSuspended())
                        {
                            close = false; // Don't close iterator, we'll resume later
                            return JsValue.Undefined;
                        }

                        // Check for generator return request
                        if (suspendable?.ReturnRequested == true)
                        {
                            if (!done && iterator is not null)
                            {
                                done = true;
                                iterator.Close(CompletionType.Return);
                            }
                            suspendable?.Data.Clear(pattern);
                            close = false; // Already closed
                            return JsValue.Undefined;
                        }
                    }

                    JsArray rest;
                    if (iterator is null)
                    {
                        // Every element before the rest made one step while the iterator was not done, so the
                        // steps reached the rest's own index; once done, the rest takes none and is empty.
                        rest = array is not null
                            ? CollectRestFromArray(engine, array, i, done)
                            : CollectRestFromArrayLike(engine, arrayOperations!, i, done);
                    }
                    else
                    {
                        rest = engine.Realm.Intrinsics.Array.ArrayCreate(0);
                        uint index = 0;
                        var iterations = 0;
                        // AssignmentRestElement / BindingRestElement: "Repeat, while
                        // iteratorRecord.[[Done]] is false". An iterator a preceding element already
                        // drove to done contributes nothing and is not stepped at all.
                        while (!done)
                        {
                            // A built-in iterator's steps cross no statement boundary, so the loop checks the
                            // constraints itself, as IteratorProtocol.Execute does; the pattern's finally closes the
                            // iterator if one throws.
                            if (++iterations % Engine.ConstraintCheckInterval == 0)
                            {
                                engine.Constraints.Check();
                            }

                            JsValue value;
                            try
                            {
                                if (!iterator.TryIteratorStep(out var item))
                                {
                                    done = true;
                                    break;
                                }

                                value = item.Get(CommonProperties.Value);
                            }
                            catch
                            {
                                done = true;
                                throw;
                            }

                            rest.SetIndexValue(index++, value, updateLength: false);
                        }

                        rest.SetLength(index);
                    }

                    if (restElement.Argument is Identifier leftIdentifier)
                    {
                        AssignToIdentifier(engine, leftIdentifier.Name, rest, environment, checkReference);
                    }
                    else if (restElement.Argument is DestructuringPattern bp)
                    {
                        ProcessPatterns(context, bp, rest, environment);
                    }
                    else
                    {
                        AssignToReference(engine, reference!, rest, environment);
                    }
                }
                else if (left is AssignmentPattern assignmentPattern)
                {
                    // Per ECMAScript spec (IteratorDestructuringAssignmentEvaluation):
                    // 1. If DestructuringAssignmentTarget is neither ObjectLiteral nor ArrayLiteral, evaluate lref first
                    // 2. Then get the value from iterator
                    // 3. Then apply initializer if value is undefined
                    // 4. Then PutValue(lref, v)

                    Reference? memberReference = null;
                    if (assignmentPattern.Left is MemberExpression memberExpr)
                    {
                        close = true;
                        memberReference = GetReferenceFromMember(context, memberExpr);

                        // Check for generator suspension after evaluating member expression
                        if (context.IsSuspended())
                        {
                            close = false;
                            return JsValue.Undefined;
                        }

                        // Check for generator return request
                        if (suspendable?.ReturnRequested == true)
                        {
                            if (!done && iterator is not null)
                            {
                                done = true;
                                iterator.Close(CompletionType.Return);
                            }
                            suspendable?.Data.Clear(pattern);
                            close = false;
                            return JsValue.Undefined;
                        }
                    }

                    var value = iterator is null
                        ? StepIndexed(array, arrayOperations, i, ref done)
                        : StepValue(iterator, ref done);

                    // Only an initializer the engine actually ran can be the subject of
                    // NamedEvaluation below; a supplied value is bound exactly as it came in.
                    var initializerEvaluated = value.IsUndefined();
                    if (initializerEvaluated)
                    {
                        var jintExpression = Build(assignmentPattern.Right);
                        value = jintExpression.GetValue(context);

                        // Check for generator suspension after evaluating default value
                        if (context.IsSuspended())
                        {
                            close = false; // Don't close iterator, we'll resume later
                            return JsValue.Undefined;
                        }

                        // Check for generator return request after evaluating default value
                        if (suspendable?.ReturnRequested == true)
                        {
                            if (!done && iterator is not null)
                            {
                                done = true;
                                iterator.Close(CompletionType.Return);
                            }
                            suspendable?.Data.Clear(pattern);
                            close = false; // Already closed
                            return JsValue.Undefined;
                        }
                    }

                    if (memberReference is not null)
                    {
                        AssignToReference(engine, memberReference, value, environment);
                    }
                    else if (assignmentPattern.Left is Identifier leftIdentifier)
                    {
                        // IteratorDestructuringAssignmentEvaluation / IteratorBindingInitialization
                        // name the initializer's own closure, so both halves of the spec's condition
                        // have to hold: the initializer was evaluated, and it is an anonymous
                        // function definition.
                        if (initializerEvaluated && assignmentPattern.Right.IsAnonymousFunctionDefinition())
                        {
                            ((Function) value).SetFunctionName(leftIdentifier.Name);
                        }

                        AssignToIdentifier(engine, leftIdentifier.Name, value, environment, checkReference);
                    }
                    else if (assignmentPattern.Left is DestructuringPattern bp)
                    {
                        ProcessPatterns(context, bp, value, environment);
                    }
                }
                else
                {
                    Throw.ArgumentOutOfRangeException(nameof(pattern), $"Unable to determine how to handle array pattern element {left}");
                    break;
                }

                // Check for generator suspension after processing each element
                if (context.IsSuspended())
                {
                    // Generator yield - don't close the iterator, we'll resume later
                    close = false;
                    return JsValue.Undefined;
                }

                // Check for generator return request
                if (suspendable?.ReturnRequested == true)
                {
                    // Generator return() was called - close iterator with Return completion
                    if (!done && iterator is not null)
                    {
                        done = true; // Prevent double-close in finally
                        iterator.Close(CompletionType.Return);
                    }
                    suspendable?.Data.Clear(pattern);
                    close = false; // Prevent double-close in finally
                    return JsValue.Undefined;
                }
            }

            close = true;
            // Clear suspend data on normal completion
            suspendable?.Data.Clear(pattern);
        }
        catch
        {
            completionType = CompletionType.Throw;
            close = true;
            // Clear suspend data on error
            suspendable?.Data.Clear(pattern);
            throw;
        }
        finally
        {
            if (close && !done && iterator is not null)
            {
                iterator.Close(completionType);
            }
        }

        return JsValue.Undefined;
    }

    private static JsValue HandleObjectPattern(
        EvaluationContext context,
        ObjectPattern pattern,
        JsValue argument,
        Environment? environment,
        bool checkReference)
    {
        var processedProperties = pattern.Properties.Count > 0 && pattern.Properties[pattern.Properties.Count - 1] is RestElement
            ? new HashSet<JsValue>()
            : null;

        var source = TypeConverter.ToObject(context.Engine.Realm, argument);
        for (var i = 0; i < pattern.Properties.Count; i++)
        {
            if (pattern.Properties[i] is AssignmentProperty p)
            {
                JsValue sourceKey;
                var identifier = p.Key as Identifier;
                if (identifier == null || p.Computed)
                {
                    // Same per-node cache the object-literal and class-body key positions use: this
                    // method is static and has no handler of its own to hang the key expression on, and a
                    // freshly built one would lose the replay state a suspension inside the key parked
                    // under it (`({ [f() + await g()]: v } = o)` called f twice).
                    var keyExpression = context.Engine.GetOrBuildPropertyKeyExpression(p.Key);
                    var value = keyExpression.GetValue(context);
                    sourceKey = TypeConverter.ToPropertyKey(value);
                }
                else
                {
                    sourceKey = identifier.Name;
                }

                processedProperties?.Add(sourceKey);
                if (p.Value is AssignmentPattern assignmentPattern)
                {
                    // Per ECMAScript spec (KeyedDestructuringAssignmentEvaluation / KeyedBindingInitialization):
                    // If target is MemberExpression, evaluate lref first, then get value
                    // For binding patterns (environment != null), ResolveBinding before GetV (spec 14.3.3.3 step 2-3)
                    Reference? memberReference = null;
                    Reference? bindingRef = null;
                    if (assignmentPattern.Left is MemberExpression memberExpr)
                    {
                        memberReference = GetReferenceFromMember(context, memberExpr);
                        if (context.IsSuspended())
                        {
                            return JsValue.Undefined;
                        }
                    }
                    else if (assignmentPattern.Left is Identifier leftId)
                    {
                        var target = leftId ?? identifier;
                        bindingRef = context.Engine.ResolveBinding(target!.Name, environment);
                    }

                    var value = source.Get(sourceKey);

                    // Only an initializer the engine actually ran can be the subject of
                    // NamedEvaluation below; a supplied value is bound exactly as it came in.
                    var initializerEvaluated = value.IsUndefined();
                    if (initializerEvaluated)
                    {
                        var jintExpression = Build(assignmentPattern.Right);
                        var completion = jintExpression.GetValue(context);
                        // Check for async/generator suspension after evaluating default value
                        if (context.IsSuspended())
                        {
                            return JsValue.Undefined;
                        }
                        value = completion;
                    }

                    if (memberReference is not null)
                    {
                        AssignToReference(context.Engine, memberReference, value, environment);
                    }
                    else if (assignmentPattern.Left is DestructuringPattern bp)
                    {
                        ProcessPatterns(context, bp, value, environment);
                    }
                    else
                    {
                        var target = assignmentPattern.Left as Identifier ?? identifier;

                        // KeyedDestructuringAssignmentEvaluation / KeyedBindingInitialization name
                        // the initializer's own closure, so both halves of the spec's condition have
                        // to hold: the initializer was evaluated, and it is an anonymous function
                        // definition.
                        if (initializerEvaluated && assignmentPattern.Right.IsAnonymousFunctionDefinition())
                        {
                            ((Function) value).SetFunctionName(target!.Name);
                        }

                        if (bindingRef is not null)
                        {
                            if (environment is not null)
                            {
                                bindingRef.InitializeReferencedBinding(value, DisposeHint.Normal);
                            }
                            else
                            {
                                if (checkReference && bindingRef.IsUnresolvableReference && context.Engine.ExecutionContext.Strict)
                                {
                                    Throw.ReferenceError(context.Engine.Realm, bindingRef);
                                }
                                context.Engine.PutValue(bindingRef, value);
                            }
                        }
                        else
                        {
                            AssignToIdentifier(context.Engine, target!.Name, value, environment, checkReference);
                        }
                    }
                }
                else if (p.Value is DestructuringPattern dp)
                {
                    var value = source.Get(sourceKey);
                    ProcessPatterns(context, dp, value, environment);
                }
                else if (p.Value is MemberExpression memberExpression)
                {
                    var reference = GetReferenceFromMember(context, memberExpression);

                    // Check for suspension after evaluating the member expression, as every array-pattern
                    // branch above already does: `({ q: (await p).a } = src)` hands back the suspension
                    // sentinel, and writing through it threw inside the suspended frame - which also meant
                    // the statement never reached the point where its resume position is recorded, so the
                    // body replayed from the start (sebastienros/jint#4086). The resume re-runs the pattern.
                    if (context.IsSuspended())
                    {
                        return JsValue.Undefined;
                    }

                    var value = source.Get(sourceKey);
                    AssignToReference(context.Engine, reference, value, environment);
                }
                else
                {
                    var identifierReference = p.Value as Identifier;
                    var target = identifierReference ?? identifier;

                    // Per spec 14.3.3.3 step 2-3: ResolveBinding before GetV
                    var lhs = context.Engine.ResolveBinding(target!.Name, environment);
                    var value = source.Get(sourceKey);

                    if (environment is not null)
                    {
                        lhs.InitializeReferencedBinding(value, DisposeHint.Normal);
                    }
                    else
                    {
                        if (checkReference && lhs.IsUnresolvableReference && context.Engine.ExecutionContext.Strict)
                        {
                            Throw.ReferenceError(context.Engine.Realm, lhs);
                        }
                        context.Engine.PutValue(lhs, value);
                    }
                }
            }
            else
            {
                var restElement = (RestElement) pattern.Properties[i];
                if (restElement.Argument is Identifier leftIdentifier)
                {
                    // Shape-building target: CopyDataProperties adds flow through CreateDataProperty,
                    // interning the rest object's layout (or deopting on integer-like keys).
                    var rest = context.Engine.Realm.Intrinsics.Object.ConstructShapeBuilding();
                    source.CopyDataProperties(rest, processedProperties);
                    AssignToIdentifier(context.Engine, leftIdentifier.Name, rest, environment, checkReference);
                }
                else if (restElement.Argument is DestructuringPattern bp)
                {
                    ProcessPatterns(context, bp, argument, environment);
                }
                else if (restElement.Argument is MemberExpression memberExpression)
                {
                    var left = GetReferenceFromMember(context, memberExpression);

                    // Same suspension check as the property branch above: `({ ...(await p).a } = src)` must
                    // not copy into the suspension sentinel (sebastienros/jint#4086).
                    if (context.IsSuspended())
                    {
                        return JsValue.Undefined;
                    }

                    var rest = context.Engine.Realm.Intrinsics.Object.ConstructShapeBuilding();
                    source.CopyDataProperties(rest, processedProperties);
                    AssignToReference(context.Engine, left, rest, environment);
                }
                else
                {
                    Throw.ArgumentException("cannot handle parameter type " + restElement.Argument);
                }
            }
        }

        return JsValue.Undefined;
    }

    private static void AssignToReference(
        Engine engine,
        Reference lhs,
        JsValue v,
        Environment? environment)
    {
        if (environment is null)
        {
            engine.PutValue(lhs, v);
        }
        else
        {
            lhs.InitializeReferencedBinding(v, DisposeHint.Normal);
        }
        engine._referencePool.Return(lhs);
    }

    private static Reference GetReferenceFromMember(EvaluationContext context, MemberExpression memberExpression)
    {
        var expression = new JintMemberExpression(memberExpression);
        var reference = expression.Evaluate(context) as Reference;
        if (reference is null)
        {
            Throw.ReferenceError(context.Engine.Realm, "invalid reference");
        }
        reference.AssertValid(context.Engine.Realm);
        return reference;
    }

    private static void AssignToIdentifier(
        Engine engine,
        string name,
        JsValue rval,
        Environment? environment,
        bool checkReference = true)
    {
        var lhs = engine.ResolveBinding(name, environment);
        if (environment is not null)
        {
            lhs.InitializeReferencedBinding(rval, DisposeHint.Normal);
        }
        else
        {
            if (checkReference && lhs.IsUnresolvableReference && engine.ExecutionContext.Strict)
            {
                Throw.ReferenceError(engine.Realm, lhs);
            }
            engine.PutValue(lhs, rval);
        }
    }
}
