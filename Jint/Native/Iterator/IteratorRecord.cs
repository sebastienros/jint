using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using Jint.Runtime;

namespace Jint.Native.Iterator;

/// <summary>
/// The iterator record (https://tc39.es/ecma262/#sec-iterator-records) of one consumer, which
/// <see cref="JsValue.GetIterator"/> answers: the iterator, and whether this consumer has seen its end.
/// <para>
/// An iterator that Jint steps natively is one object for every consumer that takes it
/// (<see cref="IteratorInstance.ToIteratorRecord"/>), so <see cref="Done"/> is kept here and not on it. Keep a record in
/// a local variable or a field that is not <see langword="readonly"/>: a step changes it, and a copy does not see that.
/// </para>
/// </summary>
internal struct IteratorRecord
{
    internal IteratorRecord(IteratorInstance iterator)
    {
        Iterator = iterator;
    }

    /// <summary>
    /// The iterator with the <c>next</c> that was read from it. A consumer that steps it directly has to know by itself
    /// when it is done.
    /// </summary>
    internal readonly IteratorInstance Iterator;

    /// <summary>
    /// The record's [[Done]] field.
    /// <para>
    /// IteratorNext (steps 3.a and 6.a), IteratorStep (steps 3.a and 5.a) and IteratorStepValue
    /// (step 4.a) set it for <em>every</em> abrupt completion the step itself produces —
    /// <c>next()</c> throwing, <c>next()</c> answering a non-object, and the <c>done</c>/<c>value</c>
    /// reads — plus for the step that reports done. Callers propagate such a completion with
    /// <c>?</c>, so IteratorClose is never reached for any of them; <see cref="CloseIfNotDone"/> is
    /// how that reads here. Only the consumer's own abrupt completion closes.
    /// </para>
    /// </summary>
    internal bool Done { get; private set; }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-iteratorstepvalue
    /// Steps the iterator, produces the step's value and maintains <see cref="Done"/>. Returns
    /// <c>false</c> for the spec's ~done~ result. Every consumer that loops an iterator and closes it
    /// on failure should step through this and close through <see cref="CloseIfNotDone"/>, so that
    /// "abrupt while stepping" and "abrupt while processing" cannot be confused — and so that the
    /// distinction is re-established on every iteration rather than only on the first.
    /// <para>
    /// It makes the periodic constraint check of such a loop as well (<see cref="Engine.CountBuiltInStep"/>).
    /// </para>
    /// </summary>
    internal bool TryIteratorStepValue([NotNullWhen(true)] out JsValue? value)
    {
        if (Iterator.Engine.CountBuiltInStep())
        {
            CheckConstraintsBetweenSteps();
        }

        try
        {
            if (!Iterator.TryStepValue(out value))
            {
                // IteratorStep step 5.a: a done result sets [[Done]] as well.
                Done = true;
                return false;
            }
        }
        catch
        {
            Done = true;
            throw;
        }

        return true;
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-iteratorstep
    /// Steps the iterator for a consumer that discards the result and maintains <see cref="Done"/> exactly as
    /// <see cref="TryIteratorStepValue"/> does, but never reads the result's <c>value</c>: an array pattern's
    /// elision performs IteratorStep, not IteratorStepValue
    /// (https://tc39.es/ecma262/#sec-runtime-semantics-iteratordestructuringassignmentevaluation). Returns
    /// <c>false</c> for the spec's ~done~ result.
    /// </summary>
    internal bool TryIteratorStepWithoutValue()
    {
        if (Iterator.Engine.CountBuiltInStep())
        {
            CheckConstraintsBetweenSteps();
        }

        try
        {
            if (!Iterator.TryStepWithoutValue())
            {
                // IteratorStep step 5.a: a done result sets [[Done]] as well.
                Done = true;
                return false;
            }
        }
        catch
        {
            Done = true;
            throw;
        }

        return true;
    }

    /// <summary>
    /// Checks the constraints before a step, and closes the iterator when one fails, as a <c>for</c>-<c>of</c> does.
    /// Not every consumer has something to close it with; one that has finds the record done.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private void CheckConstraintsBetweenSteps()
    {
        try
        {
            Iterator.Engine.Constraints.Check();
        }
        catch
        {
            Done = true;
            Iterator.Close(CompletionType.Throw);
            throw;
        }
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-iteratorclose
    /// IteratorClose, guarded by the record's [[Done]] — the shape the spec writes as
    /// "If <c>iteratorRecord</c>.[[Done]] is <c>false</c>, ... IteratorClose". A step that already
    /// failed (or already reported done) leaves nothing to close.
    /// </summary>
    internal readonly void CloseIfNotDone(CompletionType completion)
    {
        if (!Done)
        {
            Iterator.Close(completion);
        }
    }

    /// <summary>
    /// IteratorClose for a consumer that knows the record is not done: it is processing a value it was just given.
    /// </summary>
    internal readonly void Close(CompletionType completion) => Iterator.Close(completion);
}
