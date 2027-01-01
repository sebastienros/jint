using System.Runtime.CompilerServices;
using Jint.Native;
using Jint.Native.Array;
using Jint.Native.Iterator;
using Jint.Native.Object;
using Jint.Native.Promise;
using Environment = Jint.Runtime.Environments.Environment;

namespace Jint.Runtime.Interpreter;

/// <summary>
/// The handler of an array pattern: IteratorDestructuringAssignmentEvaluation
/// (https://tc39.es/ecma262/#sec-runtime-semantics-iteratordestructuringassignmentevaluation) and
/// IteratorBindingInitialization (https://tc39.es/ecma262/#sec-runtime-semantics-iteratorbindinginitialization).
/// </summary>
internal sealed class ArrayPatternHandler : DestructuringPatternHandler
{
    // An elision is null.
    private readonly PatternElement?[] _elements;

    internal ArrayPatternHandler(ArrayPattern pattern, bool isParameter) : base(pattern, isParameter)
    {
        ref readonly var elements = ref pattern.Elements;
        _elements = new PatternElement?[elements.Count];
        for (var i = 0; i < _elements.Length; i++)
        {
            _elements[i] = elements[i] is { } element ? new PatternElement(element, property: null, isParameter) : null;
        }
    }

    internal override void Bind(EvaluationContext context, JsValue argument, Environment? environment)
    {
        var engine = context.Engine;
        var realm = engine.Realm;

        JsArray? array = null;
        ArrayOperations? arrayOperations = null;
        IteratorInstance? iterator = null;
        var done = false;
        uint i = 0;

        if (TryTakeParked(engine, out var resumed))
        {
            iterator = resumed.Iterator!;
            done = resumed.Done;
            i = (uint) resumed.Index;
        }
        else
        {
            if (argument.IsNullOrUndefined())
            {
                ThrowNullish(realm, argument);
            }

            // Read by index while GetIterator would be unobservable: @@iterator and the `next` of the iterator it answers
            // both the built-ins (sebastienros/jint#4418), and no `return` for the pattern to call
            // (sebastienros/jint#4406). The check makes GetIterator's one @@iterator read, and both questions are asked
            // after it, which is what a getter that changes either needs; GetIterator then takes what the read found
            // (sebastienros/jint#4426). Nothing is asked before it, since GetIterator's first step is that read
            // (https://tc39.es/ecma262/#sec-getiterator): only an array, a host ArrayLikeObject and an indexed CLR
            // collection can answer true, each array-like by its type, and anything else answers false having read
            // nothing, so a Proxy, a `length` getter or a host's GetOwnProperty is never asked for `length` ahead of the
            // iterator (sebastienros/jint#4814). A pattern that may suspend always takes the iterator: a lane picked from
            // the array's state at the start would not be the right one to resume in. A parameter reads only an array by
            // index, and takes a CLR collection of the host through its enumerator: a host sees the difference when the
            // collection changes while the pattern binds.
            JsValue? iteratorMethod = null;
            if (!MaySuspend
                && argument is ObjectInstance obj
                && (!IsParameter || obj is JsArray)
                && obj.HasOriginalIterator(out iteratorMethod)
                && (!engine._builtinIteratorChainMayHaveReturn || IndexReadsCloseNothing(obj, realm)))
            {
                array = obj as JsArray;
                if (array is null)
                {
                    arrayOperations = ArrayOperations.For(obj, forWrite: false);
                }
            }
            else if (!argument.TryGetIteratorFromRead(realm, iteratorMethod, out iterator))
            {
                // GetIterator is over the value, and not over the object ToObject would make of it.
                Throw.TypeError(realm, IsParameter ? "object is not iterable" : "The value is not iterable");
            }
        }

        // "If iteratorRecord.[[Done]] is false, return ? IteratorClose(iteratorRecord, result)": a normal completion and
        // an abrupt one both close the iterator. A suspension does not, since the pattern is not over.
        var completionType = CompletionType.Throw;
        var close = true;
        Exception? interruption = null;
        GeneratorReturnException? returned = null;
        try
        {
            var elements = _elements;
            for (; i < (uint) elements.Length; i++)
            {
                var element = elements[i];
                if (element is null)
                {
                    // An elision consumes a step and binds nothing. The step of an array's iterator reads the element
                    // even so.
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

                // The target comes before the step, and the initializer after it.
                if (!TryResolveTarget(context, element, environment, resumed, out var target))
                {
                    close = false;
                    Park(engine, argument, iterator!, done, i);
                    return;
                }

                var value = resumed?.PendingValue;
                if (value is null)
                {
                    if (element.IsRest)
                    {
                        value = CollectRest(engine, array, arrayOperations, iterator, i, ref done);
                    }
                    else
                    {
                        value = iterator is null
                            ? StepIndexed(array, arrayOperations, i, ref done)
                            : StepValue(iterator, ref done);
                    }
                }

                if (!TryBindElement(context, element, in target, value, resumed, environment))
                {
                    close = false;
                    Park(engine, argument, iterator!, done, i);
                    return;
                }

                // Only the element the resume started at had anything parked for it.
                resumed = null;
            }

            completionType = CompletionType.Normal;
            interruption = null;
        }
        catch (GeneratorReturnException exception)
        {
            // Thrown again below: a throw in here would keep the stack of every pattern further in.
            completionType = CompletionType.Return;
            interruption = null;
            returned = exception;
        }
        catch (Exception exception) when (Interruption.Note(exception, out interruption))
        {
            throw;
        }
        finally
        {
            if (close && !done && iterator is not null)
            {
                iterator.Close(completionType, interruption);
            }
        }

        if (returned is not null)
        {
            GeneratorReturnException.Raise(returned.Value);
        }
    }

    private void Park(Engine engine, JsValue argument, IteratorInstance iterator, bool done, uint index)
    {
        var data = Park(engine);
        data.Argument = argument;
        data.Iterator = iterator;
        data.Done = done;
        data.Index = (int) index;
    }

    private JsArray CollectRest(
        Engine engine,
        JsArray? array,
        ArrayOperations? arrayOperations,
        IteratorInstance? iterator,
        uint index,
        ref bool done)
    {
        if (iterator is not null)
        {
            return CollectRestFromIterator(engine, iterator, ref done);
        }

        // Every element before the rest made one step while the iterator was not done, so the steps reached the rest's own
        // index; once done, the rest takes none and is empty.
        return array is not null
            ? CollectRestFromArray(engine, array, index, done)
            : CollectRestFromArrayLike(engine, arrayOperations!, index, done);
    }

    /// <summary>
    /// IteratorStepValue (https://tc39.es/ecma262/#sec-iteratorstepvalue) under the
    /// <c>If iteratorRecord.[[Done]] is false</c> guard that every element form of
    /// IteratorDestructuringAssignmentEvaluation (https://tc39.es/ecma262/#sec-runtime-semantics-iteratordestructuringassignmentevaluation)
    /// and IteratorBindingInitialization (https://tc39.es/ecma262/#sec-runtime-semantics-iteratorbindinginitialization)
    /// is wrapped in: an iterator that has already reported done is never stepped again, and the
    /// element takes <c>undefined</c> instead. Every abrupt completion — the <c>next</c> call, the
    /// <c>done</c> read or the <c>value</c> read, all behind <see cref="IteratorInstance.TryStepValue"/> —
    /// sets <paramref name="done"/>, so the caller's <c>finally</c> does not close an iterator the spec
    /// already considers done. It is set before the step and taken back for a value, as
    /// <see cref="IteratorRecord.TryIteratorStepValue"/> does.
    /// <para>
    /// Out of line for the reason <see cref="StepIndexed"/> is.
    /// </para>
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private JsValue StepValue(IteratorInstance it, ref bool done)
    {
        if (done)
        {
            return JsValue.Undefined;
        }

        CheckLimitsBeforeStep(it);
        done = true;
        if (!it.TryStepValue(out var value))
        {
            return JsValue.Undefined;
        }

        done = false;
        return value;
    }

    /// <summary>
    /// The patterns of parameters count their steps for the whole entry, because a built-in can call a function with one
    /// many times and no statement runs in between. <c>done</c> is not set yet, so a limit closes the iterator.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void CheckLimitsBeforeStep(IteratorInstance it)
    {
        if (IsParameter)
        {
            it.Engine.CheckConstraintsPeriodically();
        }
    }

    /// <summary>
    /// IteratorStep (https://tc39.es/ecma262/#sec-iteratorstep) under the same <c>If iteratorRecord.[[Done]] is false</c>
    /// guard, for <c>Elision : ,</c> of IteratorDestructuringAssignmentEvaluation
    /// (https://tc39.es/ecma262/#sec-runtime-semantics-iteratordestructuringassignmentevaluation), which an array
    /// pattern's holes all reach: the step is made and discarded, so the result's <c>value</c> is never read, where
    /// <see cref="StepValue"/> reads it. An abrupt step sets <paramref name="done"/> as it does there.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private void StepElision(IteratorInstance it, ref bool done)
    {
        if (!done)
        {
            CheckLimitsBeforeStep(it);
            done = true;
            done = !it.TryStepWithoutValue();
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
    /// <see cref="Bind"/> past the JIT's budget for the binding each form makes after its step.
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
    /// exact-size list the rest array takes. The ownership-taking
    /// constructor validates no length, so the copy checks <c>MaxArraySize</c> itself, as every array the engine
    /// creates is bounded.
    /// </summary>
    private static JsArray CollectRestFromArray(Engine engine, JsArray array, uint position, bool done)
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

    /// <summary>
    /// AssignmentRestElement / BindingRestElement: "Repeat, while iteratorRecord.[[Done]] is false". An iterator a
    /// preceding element already drove to done contributes nothing and is not stepped at all. A built-in iterator's
    /// steps cross no statement boundary, so the loop checks the constraints itself, as IteratorProtocol.Execute does,
    /// unless the steps do (<see cref="CheckLimitsBeforeStep"/>);
    /// the pattern's <c>finally</c> closes the iterator if one throws.
    /// </summary>
    private JsArray CollectRestFromIterator(Engine engine, IteratorInstance iterator, ref bool done)
    {
        var array = engine.Realm.Intrinsics.Array.ArrayCreate(0);
        uint index = 0;
        var iterations = 0;
        while (!done)
        {
            if (!IsParameter && ++iterations % Engine.ConstraintCheckInterval == 0)
            {
                engine.Constraints.Check();
            }

            var value = StepValue(iterator, ref done);
            if (done)
            {
                break;
            }

            array.SetIndexValue(index++, value, updateLength: false);
        }

        array.SetLength(index);
        return array;
    }
}
