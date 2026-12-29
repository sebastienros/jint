using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using Jint.Native.Promise;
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

        // Done until the step has answered a value, so it stays so for a step that throws and for one that reports done
        // (IteratorStep step 5.a).
        Done = true;
        if (!Iterator.TryStepValue(out value))
        {
            return false;
        }

        Done = false;
        return true;
    }

    /// <summary>
    /// Steps the iterator to its end and gives each value to <paramref name="process"/>. When that throws, for whatever
    /// reason, the iterator is closed; a step that throws closes nothing.
    /// <para>
    /// This is the loop of every WebIDL sequence conversion
    /// (https://webidl.spec.whatwg.org/#create-sequence-from-iterable) and of the promise combinators. A built-in with an
    /// end of its own, or one that must not make a delegate, writes the loop out.
    /// </para>
    /// </summary>
    internal void ForEach(Action<JsValue> process)
    {
        Exception? interruption = null;
        try
        {
            while (TryIteratorStepValue(out var value))
            {
                process(value);
            }
        }
        catch (Exception e) when (Interruption.Note(e, out interruption))
        {
            throw;
        }
        finally
        {
            CloseIfNotDone(CompletionType.Throw, interruption);
        }
    }

    /// <summary>The list of what <paramref name="convert"/> makes of each value, read as <see cref="ForEach"/> does.</summary>
    internal List<T> ConvertAll<T>(Func<JsValue, T> convert)
    {
        var result = new List<T>();
        ForEach(value => result.Add(convert(value)));
        return result;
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

        Done = true;
        if (!Iterator.TryStepWithoutValue())
        {
            return false;
        }

        Done = false;
        return true;
    }

    /// <summary>
    /// Checks the constraints before a step, and closes the iterator when one fails, as a <c>for</c>-<c>of</c> does.
    /// Not every consumer has something to close it with; one that has finds the record done.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private void CheckConstraintsBetweenSteps()
    {
        var passed = false;
        Exception? interruption = null;
        try
        {
            Iterator.Engine.Constraints.Check();
            passed = true;
        }
        catch (Exception e) when (Interruption.Note(e, out interruption))
        {
            throw;
        }
        finally
        {
            if (!passed)
            {
                Close(CompletionType.Throw, interruption);
            }
        }
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-iteratorclose
    /// IteratorClose, guarded by the record's [[Done]] — the shape the spec writes as
    /// "If <c>iteratorRecord</c>.[[Done]] is <c>false</c>, ... IteratorClose". A step that already
    /// failed (or already reported done) leaves nothing to close.
    /// <para>
    /// A loop over the record closes it from a <c>finally</c>, with a throw completion. It needs no other sign that it
    /// failed: when it has run to its end, or left early after a <see cref="Close"/>, the record is done. From a
    /// <c>catch</c> that throws again it would keep every frame below on the stack, and a limit or a host exception on
    /// its way out of a recursion through such loops would overflow it. The filter
    /// <see cref="Interruption.Note"/> beside the <c>finally</c> tells it the <paramref name="interruption"/> that is
    /// leaving, if it is one (<see cref="IteratorInstance.CloseDiscards"/>). What the filter noted for an exception that was
    /// replaced further in and never came here does no harm: without an exception, the loop leaves the record done.
    /// </para>
    /// </summary>
    internal void CloseIfNotDone(CompletionType completion, Exception? interruption)
    {
        if (!Done)
        {
            Close(completion, interruption);
        }
    }

    /// <summary>
    /// IteratorClose for a consumer that knows the record is not done: it is processing a value it was just given. The
    /// record is done from here on, also when <c>return</c> throws, so nothing closes it twice.
    /// </summary>
    internal void Close(CompletionType completion, Exception? interruption = null)
    {
        Done = true;
        Iterator.Close(completion, interruption);
    }
}
