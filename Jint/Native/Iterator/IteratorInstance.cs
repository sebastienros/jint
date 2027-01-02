using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using Jint.Native.Generator;
using Jint.Native.Object;
using Jint.Native.Promise;
using Jint.Native.RegExp;
using Jint.Native.String;
using Jint.Runtime;

namespace Jint.Native.Iterator;

internal abstract partial class IteratorInstance : ObjectInstance
{
    /// <summary>
    /// Which concrete prototype's <c>next</c> may step this iterator (sebastienros/jint#4451), fixed at creation. That
    /// <c>next</c> compares it (<see cref="IteratorPrototype.Next"/>), and so does the native lane, which stands in for a
    /// call to it (<see cref="IteratorPrototype.ToIteratorRecord"/>).
    /// </summary>
    internal readonly IteratorBrand _brand;

    // An iterator that inherits %ArrayIteratorPrototype% carries its brand, IteratorBrand.Array, the zero value.
    protected IteratorInstance(Engine engine) : base(engine)
    {
        _prototype = engine.Realm.Intrinsics.ArrayIteratorPrototype;
    }

    private protected IteratorInstance(Engine engine, IteratorBrand brand) : this(engine)
    {
        _brand = brand;
    }

    private protected IteratorInstance(Engine engine, ObjectInstance prototype, IteratorBrand brand) : base(engine)
    {
        _prototype = prototype;
        _brand = brand;
    }

    public override object ToObject()
    {
        Throw.NotImplementedException();
        return null;
    }

    public abstract bool TryIteratorStep(out ObjectInstance nextItem);

    /// <summary>
    /// GetIteratorFromMethod (https://tc39.es/ecma262/#sec-getiteratorfrommethod) step 3, GetIteratorDirect steps 1-2,
    /// for a built-in iterator the @@iterator method handed back: read <c>next</c> off it once, and build the iterator
    /// record around what was read, which every step then calls. Answers this instance when the read found the very
    /// built-in function its native stepping implements, so the record steps it natively and skips both the read and
    /// the calls; otherwise an <see cref="ObjectIterator"/> that drives the iteration through the replacement.
    /// <see cref="JsValue.TryGetIterator"/> asks this of every built-in iterator it is handed.
    /// <para>
    /// The default asks the instance's prototype, which captured its built-in <c>next</c> when it was set up
    /// (<see cref="IteratorPrototype.ToIteratorRecord"/>). For an instance with no own property the answer needs
    /// no property read: a cached descriptor and the prototype's own-property version give it, and the
    /// <see cref="ObjectIterator"/> then makes the one read. A prototype that is not a built-in iterator prototype,
    /// or that captured nothing, gets the <see cref="ObjectIterator"/>: slower, never wrong. Where the answer did
    /// take the read, the <see cref="ObjectIterator"/> is handed what it read rather than reading again, since a
    /// getter or a Proxy trap sees every read (sebastienros/jint#4408). Until sebastienros/jint#4392 the default
    /// adopted every instance, so a replaced <c>next</c> on any iterator but an array's was never called.
    /// </para>
    /// </summary>
    internal virtual IteratorInstance ToIteratorRecord()
        => _prototype is IteratorPrototype prototype ? prototype.ToIteratorRecord(this) : WrapReadingNext(this);

    /// <summary>
    /// GetIterator(obj, sync) (https://tc39.es/ecma262/#sec-getiterator) for a built-in iterator object itself - the
    /// operand of <c>for (x of arr.values())</c>, a spread of <c>map.keys()</c>. Steps 1-2 read <c>@@iterator</c> and
    /// call it, and GetIteratorFromMethod (https://tc39.es/ecma262/#sec-getiteratorfrommethod) step 3 reads
    /// <c>next</c> off what it answered. While the instance has no own symbol-keyed property and its prototype's
    /// lookup finds %Iterator.prototype%'s own built-in <c>@@iterator</c>, which answers its receiver, neither of the
    /// first two is observable, and the record is what the cheap <c>next</c> check answers: neither check reads a
    /// property (<see cref="IteratorPrototype.InheritsOriginalIteratorMethod"/>,
    /// <see cref="IteratorPrototype.ToIteratorRecord"/>). Anything else takes the specified path, which calls a
    /// replaced <c>@@iterator</c> and throws for a missing or unusable one. Until sebastienros/jint#4405 a sync
    /// <c>for…of</c> adopted the instance as its record without either read, so it ignored both.
    /// </summary>
    internal override bool TryGetIterator(
        Realm realm,
        [NotNullWhen(true)] out IteratorInstance? iterator,
        GeneratorKind hint = GeneratorKind.Sync,
        ICallable? method = null)
    {
        if (hint == GeneratorKind.Sync
            && method is null
            && !HasSymbolProperties
            && _prototype is IteratorPrototype prototype
            && prototype.InheritsOriginalIteratorMethod())
        {
            // The prototype's check, not the virtual ToIteratorRecord(): this skips the ArrayIterator and
            // ArrayLikeIterator overrides, which read `next` where the prototype's cached answer needs no read. That
            // check compares this iterator's brand with the prototype's own, so an iterator moved onto another kind's
            // prototype is wrapped, as the overrides wrap it: that kind's `next` refuses it, and native stepping would
            // skip the TypeError (sebastienros/jint#4451).
            iterator = prototype.ToIteratorRecord(this);
            return true;
        }

        return base.TryGetIterator(realm, out iterator, hint, method);
    }

    /// <summary>
    /// GetIteratorDirect (https://tc39.es/ecma262/#sec-getiteratordirect): reads <c>next</c> off <paramref name="iterator"/>
    /// once and answers the record around it. A built-in iterator is its own record while that read finds its built-in
    /// <c>next</c>, whose behaviour its native stepping is, so a step calls no function and makes no result object. Otherwise
    /// the replacement drives the iteration (<see cref="ToIteratorRecord"/>).
    /// <para>
    /// A caller that hands the answer of <c>next</c> on to the script, as the wrapper of <c>Iterator.from</c> does, needs the
    /// <see cref="NextMethod"/> and makes an <see cref="ObjectIterator"/> instead.
    /// </para>
    /// </summary>
    internal static IteratorInstance GetIteratorDirect(ObjectInstance iterator)
        => iterator is IteratorInstance builtIn ? builtIn.ToIteratorRecord() : new ObjectIterator(iterator);

    /// <summary>
    /// The record for an iterator <see cref="ToIteratorRecord"/> may not step natively and has not read <c>next</c>
    /// off: the <see cref="ObjectIterator"/> makes GetIteratorFromMethod's one read. Out of line, so the lanes that
    /// adopt the iterator keep the size they had.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static ObjectIterator WrapReadingNext(ObjectInstance iterator) => new(iterator);

    /// <summary>
    /// The record for an iterator whose <c>next</c> <see cref="ToIteratorRecord"/> has already read and found
    /// replaced: the <see cref="ObjectIterator"/> holds what was read and does not read again.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static ObjectIterator WrapReplacedNext(ObjectInstance iterator, JsValue next) => new(iterator, next);

    /// <summary>
    /// <see cref="TryStepValue"/> for a step whose value nobody wants. A built-in iterator's result has no observable
    /// <c>value</c> to skip, so the default is the step it already makes without an <c>IteratorResult</c>; only an
    /// iterator the script drives through its own <c>next</c> has a result whose <c>value</c> can be a getter or a
    /// Proxy trap, and that one overrides this to read <c>done</c> alone.
    /// </summary>
    internal virtual bool TryStepWithoutValue() => TryStepValue(out _);

    /// <summary>
    /// Steps the iterator and hands back the value directly, letting concrete iterators skip
    /// the per-step IteratorResult object when nothing user-visible needs it. For a built-in iterator nothing
    /// does: its <c>next</c> answers a fresh object with two data properties, which only a caller of <c>next</c>
    /// sees, and it is its own record only when <see cref="ToIteratorRecord"/> found that <c>next</c> in place.
    /// The default wraps <see cref="TryIteratorStep"/> with exactly the read the for-in/of
    /// loop used to perform, so behavior is unchanged for every other iterator.
    /// </summary>
    internal virtual bool TryStepValue([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out JsValue? value)
    {
        if (!TryIteratorStep(out var result))
        {
            value = null;
            return false;
        }

        value = result.Get(CommonProperties.Value);
        return true;
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-iteratornext
    /// IteratorNext with an optional value argument, using the cached [[NextMethod]].
    /// </summary>
    public virtual ObjectInstance IteratorNext(JsValue? value = null)
    {
        // Default implementation for built-in iterators that don't support value passing
        TryIteratorStep(out var result);
        return result;
    }

    /// <summary>
    /// The cached [[NextMethod]] from the iterator record.
    /// Returns null for built-in iterators that don't have a cached callable.
    /// </summary>
    public virtual ICallable? NextMethod => null;

    /// <summary>
    /// IteratorNext step 1 (https://tc39.es/ecma262/#sec-iteratornext) as the async consumers take it: call the record's
    /// [[NextMethod]] on its [[Iterator]] and answer the result unchecked, since a <c>for await</c> loop and
    /// Array.fromAsync await it before they look at it. Neither may read <c>next</c> again: the record holds what
    /// GetIteratorFromMethod read once (sebastienros/jint#4410). <c>yield*</c> steps through it too wherever the record
    /// has no <see cref="NextMethod"/> to call with the value it was sent (sebastienros/jint#4424).
    /// <para>
    /// This record steps natively, which <see cref="ToIteratorRecord"/> allowed because <c>next</c> resolved to the
    /// built-in function the prototype captured. That function is the [[NextMethod]], and all it does is this step
    /// (<see cref="IteratorPrototype.Next"/>), so a <c>next</c> the script assigns afterwards is never reached.
    /// </para>
    /// </summary>
    internal virtual JsValue CallNextMethod()
    {
        TryIteratorStep(out var result);
        return result;
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-iteratorclose
    /// IteratorClose for the record this built-in iterator is, which a consumer steps natively: GetMethod reads
    /// <c>return</c> off the iterator (step 3), and a <c>return</c> found is called (step 4.c). No built-in iterator
    /// prototype has one, so a <c>return</c> is one a script added somewhere on the chain. After it, or in its place
    /// when there is none (step 4.b), the close releases whatever native state the iterator holds
    /// (<see cref="CloseNativeState"/>).
    /// <para>
    /// The read is skipped while it cannot find anything: the iterator has no own property, and its prototype's cached
    /// lookup still finds no <c>return</c> on the chain (<see cref="IteratorPrototype.InstancesInheritNoReturnMethod"/>).
    /// That is every close of an iterator nobody touched, the common case on every <c>break</c>, and it reads no
    /// property. Until sebastienros/jint#4406 the close was empty, so a script's <c>return</c> was never called.
    /// </para>
    /// </summary>
    public virtual void Close(CompletionType completion, Exception? interruption = null)
    {
        if (InheritsNoReturnMethod())
        {
            CloseNativeState(completion, interruption);
            return;
        }

        IteratorClose(this, completion, interruption);
    }

    /// <summary>
    /// Whether GetMethod(this, "return") answers <c>undefined</c> without reading anything: no own property can hold
    /// it, and the prototype's cached lookup found none above. Anything else, a Proxy or a host object on the chain
    /// included, is <see langword="false"/>, and the caller reads <c>return</c> as specified.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private bool InheritsNoReturnMethod()
        => _properties is null && _prototype is IteratorPrototype prototype && prototype.InstancesInheritNoReturnMethod();

    /// <summary>
    /// The native state a built-in iterator holds, released when the iterator is closed: a wrapped CLR collection's
    /// iterator disposes its host enumerator here, and every other built-in iterator holds nothing. IteratorClose
    /// reaches it whether or not it found a <c>return</c> to call. Without one there is nothing else to do (step 4.b);
    /// with one it runs after the <c>return</c>, however that ended, since the consumer is done with the iterator either
    /// way and a script's <c>return</c> has no means of releasing the host's enumerator itself. When
    /// <paramref name="completion"/>, the completion leaving the close, is a throw, it wins over a host exception that
    /// the release raises (IteratorClose step 5), and over a limit only if it is the <paramref name="interruption"/> of
    /// another one (<see cref="IsKeptFrom"/>).
    /// </summary>
    private protected virtual void CloseNativeState(CompletionType completion, Exception? interruption)
    {
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-iteratorclose steps 3-7 for <paramref name="iterator"/>, with the
    /// <paramref name="completion"/> the consumer leaves with, and the <paramref name="interruption"/> if that is what
    /// leaves. <see cref="CloseDiscards"/> says what the close drops under a throw completion (step 5); otherwise what
    /// <c>return</c> throws propagates, and an answer that is not an object is a
    /// <c>TypeError</c> (step 7). A built-in iterator's native state is released last, whatever happened
    /// (<see cref="CloseNativeState"/>), and is told a throw completion whenever a throw is leaving the close, so that a
    /// host's <c>Dispose</c> cannot replace it. Out of line: a natively stepped record reaches it only once a script has
    /// added a <c>return</c> somewhere.
    /// </summary>
    /// <remarks>
    /// So a close under a throw completion raises nothing but what the host has to see, which is what lets a caller close
    /// with one and propagate whatever comes out, with no <c>catch</c> of its own.
    /// <para>
    /// An argument that is refused before GetIteratorDirect has read <c>next</c> is closed with this, because there is no
    /// record yet.
    /// </para>
    /// </remarks>
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static void IteratorClose(ObjectInstance iterator, CompletionType completion, Exception? interruption = null)
    {
        // The completion leaving the close, as the native release is told it: a throw until the steps below are known
        // to have completed.
        var leaving = CompletionType.Throw;
        Exception? raised = null;
        try
        {
            // Step 3: Let innerResult be Completion(GetMethod(iterator, "return")).
            ICallable? callable;
            try
            {
                callable = iterator.GetMethod(CommonProperties.Return);
            }
            catch (Exception e) when (CloseDiscards(completion, interruption, e))
            {
                // Step 5: If completion is a throw completion, return ? completion.
                raised = null;
                return;
            }

            // Step 4.b: with no `return` there is nothing to call, and only the native release below is left.
            if (callable is not null)
            {
                JsValue innerResult;
                try
                {
                    innerResult = CallKeepingNode(iterator.Engine, callable, iterator, Arguments.Empty);
                }
                catch (Exception e) when (CloseDiscards(completion, interruption, e))
                {
                    // Step 5: If completion is a throw completion, return ? completion.
                    raised = null;
                    return;
                }

                if (completion != CompletionType.Throw && !innerResult.IsObject())
                {
                    Throw.TypeError(iterator.Engine.Realm, "Iterator returned non-object");
                }
            }

            leaving = completion;
            raised = null;
        }
        catch (Exception e) when (Interruption.Note(e, out raised))
        {
            throw;
        }
        finally
        {
            // A built-in iterator - the record itself, or the one an ObjectIterator wraps because its `next` was replaced -
            // releases its native state, such as a host enumerator to dispose, after the `return` or in its place
            // (sebastienros/jint#4406).
            CloseNatively(iterator, leaving, raised ?? interruption);
        }
    }

    /// <summary>
    /// Whether a close under <paramref name="completion"/> drops <paramref name="raised"/>, which reading or calling
    /// <c>return</c> raised. Step 5 of https://tc39.es/ecma262/#sec-iteratorclose and of
    /// https://tc39.es/ecma262/#sec-asynciteratorclose lets the throw completion that closes the iterator win over
    /// another throw completion (<see cref="ThrowCompletion"/>). What is none, a limit, a cancellation or the exception
    /// of a host function, script cannot catch, and a close does not drop it either: it goes to the host.
    /// <para>
    /// When an <paramref name="interruption"/> closes the iterator, the host gets that one, which came first and says why
    /// the run ended. A limit or a cancellation (<see cref="Throw.MustPropagateHostException"/>) still takes the place of a
    /// host exception, so that the host always hears of one. It does not take the place of another limit: a new exception
    /// out of the <c>finally</c> of every level of a recursion would keep the frames below on the stack, until it overflows.
    /// </para>
    /// </summary>
    internal static bool CloseDiscards(CompletionType completion, Exception? interruption, Exception raised)
        => completion == CompletionType.Throw
           && (interruption is null
               ? ThrowCompletion.Is(raised)
               : IsKeptFrom(interruption, raised));

    /// <summary>
    /// Whether what leaves a close stays when a clean-up raises <paramref name="raised"/>. A limit takes the place of
    /// everything but another limit, which only an <paramref name="interruption"/> can be.
    /// </summary>
    private protected static bool IsKeptFrom(Exception? interruption, Exception raised)
        => !Throw.MustPropagateHostException(raised)
           || (interruption is not null && Throw.MustPropagateHostException(interruption));

    /// <summary>
    /// https://tc39.es/ecma262/#sec-iteratorcloseall over what is still <paramref name="open"/>, which is in reverse
    /// List order (step 1). Each iterator leaves <paramref name="open"/> before it is closed, so nothing closes it twice.
    /// <para>
    /// An <see cref="Interruption"/> out of a <c>return</c> ends the operation, and what is open then is closed for that.
    /// It ends at the next limit, also when a close would drop that one: script can put a limit into every <c>return</c> of
    /// a long List.
    /// </para>
    /// </summary>
    internal static void CloseAll(IteratorInstance?[] open, CompletionType completion, Exception? interruption = null)
    {
        Exception? error = null;
        Exception? raised = null;
        var limitIsLeaving = interruption is not null && Throw.MustPropagateHostException(interruption);
        try
        {
            for (var i = open.Length - 1; i >= 0; i--)
            {
                if (open[i] is not { } iterator)
                {
                    continue;
                }

                open[i] = null;
                Exception? thrown = null;
                try
                {
                    // Without the limit that is leaving, the close raises the next one instead of dropping it.
                    iterator.Close(completion, limitIsLeaving ? null : interruption);
                }
                catch (Exception e) when (limitIsLeaving && ExceptionFilter.Keep(e, ref thrown))
                {
                    if (Throw.MustPropagateHostException(thrown))
                    {
                        return;
                    }
                }
                catch (Exception e) when (completion != CompletionType.Throw && ThrowCompletion.Is(e, ref thrown))
                {
                    // The completion of the operation from here on, so the closes that follow drop what they throw.
                    error = thrown;
                    completion = CompletionType.Throw;
                }
            }

            raised = null;
        }
        catch (Exception e) when (Interruption.Note(e, out raised))
        {
            throw;
        }
        finally
        {
            if (raised is not null && interruption is null)
            {
                CloseAll(open, CompletionType.Throw, raised);
            }
        }

        if (error is not null)
        {
            throw error;
        }
    }

    /// <summary>
    /// IteratorClose step 4.b (https://tc39.es/ecma262/#sec-iteratorclose), AsyncIteratorClose step 4.b
    /// (https://tc39.es/ecma262/#sec-asynciteratorclose) and %AsyncFromSyncIteratorPrototype%.return step 8
    /// (https://tc39.es/ecma262/#sec-%asyncfromsynciteratorprototype%.return), for a caller that has read
    /// <c>return</c> itself and found none: nothing script-visible happens, and a built-in iterator releases the native
    /// state only its own <see cref="CloseNativeState"/> can. This reaches that method from every record around a
    /// built-in iterator: the iterator itself, an <see cref="ObjectIterator"/> built because its <c>next</c> was
    /// replaced (<see cref="ToIteratorRecord"/>), and the sync record behind a CreateAsyncFromSyncIterator wrapper,
    /// whichever of the two that is. It never reads <c>return</c> again.
    /// </summary>
    internal void CloseWithoutReturn(CompletionType completion, Exception? interruption = null)
        => CloseNatively(Instance, completion, interruption);

    /// <summary>
    /// The native release an asynchronous close owes once the <c>return</c> it called has settled
    /// (https://tc39.es/ecma262/#sec-asynciteratorclose step 4.d): after the Await rather than at the call, so that a
    /// <c>return</c> still using the iterator until its promise settles finds it whole. A consumer that awaits nothing
    /// releases it as soon as the call returns. <paramref name="leaving"/> is the completion the close ends with: a
    /// throw whenever steps 5-7 leave by one, and <paramref name="interruption"/> what leaves if that is no completion. A
    /// <c>for await</c> over a sync iterable holds the
    /// CreateAsyncFromSyncIterator wrapper, and the release reaches the sync iterator behind it. <c>yield*</c> releases
    /// its delegate this way when a return() or a throw() it forwards ends the delegation (sebastienros/jint#4429,
    /// sebastienros/jint#4440).
    /// </summary>
    internal void CloseNativeStateAfterReturn(CompletionType leaving, Exception? interruption = null)
        => CloseNatively(Instance, leaving, interruption);

    private static void CloseNatively(ObjectInstance iterator, CompletionType completion, Exception? interruption)
    {
        // A CreateAsyncFromSyncIterator wrapper holds no native state of its own; its sync iterator may.
        if (iterator is AsyncFromSyncIterator wrapper)
        {
            iterator = wrapper.SyncIterator.Instance;
        }

        if (iterator is IteratorInstance native and not ObjectIterator)
        {
            native.CloseNativeState(completion, interruption);
        }
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-asynciteratorclose
    /// AsyncIteratorClose steps 3 and 4.a-4.c: read the iterator's <c>return</c> method and call it,
    /// handing back the value whose Await — step 4.d — the caller still owes. Answers
    /// <see langword="false"/> for step 4.b ("If return is undefined, return ? completion"), where
    /// there is nothing to await and nothing to check.
    /// <para>
    /// Step 4.d is deliberately not performed here: awaiting suspends the surrounding async function
    /// or async generator, which only the interpreter can do. The caller resumes on the settlement
    /// and performs steps 5-8 itself, which is why this is split out of <see cref="Close"/> rather
    /// than being another completion type <see cref="Close"/> understands.
    /// </para>
    /// <para>
    /// An abrupt completion of either step propagates. Step 5 — the one that would swallow it —
    /// applies only when the caller's own completion is a throw completion, and a caller holding one
    /// catches it there and skips the Await (<see cref="CloseDiscards"/>). <paramref name="completion"/> is that
    /// completion, which the native release has to know: under a throw it drops what a host's <c>Dispose</c> throws. An
    /// interruption closes with <see cref="Close"/> instead: it goes on, so nothing waits for what <c>return</c> answers.
    /// </para>
    /// <para>
    /// This record is a built-in iterator stepped natively, the loop's record when a script's <c>@@asyncIterator</c>
    /// answered one. It reads <c>return</c> exactly as <see cref="Close"/> does, skipping the read on the same cached
    /// answer, and with none releases its native state. With one, the native state is released once what it answered
    /// has settled (<see cref="CloseNativeStateAfterReturn"/>, which the caller owes), or at once if reading or calling
    /// it throws. Until sebastienros/jint#4406 it released that state without reading <c>return</c>, so a script's
    /// <c>return</c> on the iterator was never called.
    /// </para>
    /// </summary>
    internal virtual bool TryStartAsyncClose(CompletionType completion, out JsValue innerResult)
    {
        if (InheritsNoReturnMethod())
        {
            CloseNativeState(completion, interruption: null);
            innerResult = Undefined;
            return false;
        }

        return TryStartAsyncClose(this, completion, out innerResult);
    }

    /// <summary>
    /// AsyncIteratorClose steps 3 and 4.a-4.c (https://tc39.es/ecma262/#sec-asynciteratorclose) for
    /// <paramref name="iterator"/>; see <see cref="TryStartAsyncClose(CompletionType, out JsValue)"/>.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool TryStartAsyncClose(
        ObjectInstance iterator,
        CompletionType completion,
        out JsValue innerResult)
    {
        ICallable? callable;
        var started = false;
        Exception? raised = null;
        try
        {
            // Step 3: Let innerResult be Completion(GetMethod(iterator, "return")).
            callable = iterator.GetMethod(CommonProperties.Return);
            if (iterator is AsyncFromSyncIterator wrapper)
            {
                wrapper.ClosingCompletion = completion;
            }

            // Step 4.c: Set innerResult to Completion(Call(return, iterator)). The caller awaits it, and releases the
            // native state once it has settled (CloseNativeStateAfterReturn).
            innerResult = callable is null ? Undefined : CallKeepingNode(iterator.Engine, callable, iterator, Arguments.Empty);
            started = true;
        }
        catch (Exception e) when (Interruption.Note(e, out raised))
        {
            throw;
        }
        finally
        {
            if (!started)
            {
                // Reading or calling `return` threw, so the close has nothing to await and that throw is what leaves it:
                // the native state is released at once, told a throw completion, so that a host's Dispose cannot
                // replace it.
                CloseNatively(iterator, CompletionType.Throw, raised);
            }
        }

        if (callable is null)
        {
            // Step 4.b: If return is undefined, return ? completion. A built-in iterator still releases its native
            // state, as a sync close does at the same step.
            CloseNatively(iterator, completion, interruption: null);
            return false;
        }

        return true;
    }

    /// <summary>
    /// Gets the underlying iterator object instance.
    /// For object iterators, this is the wrapped object. For built-in iterators, this is self.
    /// Used by yield* to call methods like "return" and "throw" on the iterator.
    /// </summary>
    public virtual ObjectInstance Instance => this;

    /// <summary>
    /// https://tc39.es/ecma262/#sec-createiterresultobject
    /// </summary>
    private IteratorResult CreateIterResultObject(JsValue value, bool done)
    {
        return new IteratorResult(_engine, value, JsBoolean.Create(done));
    }

    internal sealed class ObjectIterator : IteratorInstance
    {
        private readonly ObjectInstance _target;
        private readonly ICallable? _nextMethod;

        // Whether _target is a generator and _nextMethod its built-in next, so that TryStep may resume it. One byte beside
        // the inherited _brand, where it makes no iterator larger.
        private readonly bool _resumesTarget;

        public override ObjectInstance Instance => _target;
        public override ICallable? NextMethod => _nextMethod;

        public ObjectIterator(ObjectInstance target) : base(target.Engine)
        {
            _target = target;
            // Don't check for 'next' method here - it's only required when actually iterating
            // This allows iterators with only 'return' method to be created (e.g., for closing)
            if (target.Get(CommonProperties.Next) is ICallable callable)
            {
                _nextMethod = callable;
                _resumesTarget = target is GeneratorInstance generator && generator.IsOriginalNext(callable);
            }
        }

        /// <summary>
        /// The record GetIteratorDirect step 2 builds around <paramref name="nextMethod"/>, the value its step 1 read
        /// off <paramref name="target"/> (GetIteratorFromMethod step 3,
        /// https://tc39.es/ecma262/#sec-getiteratorfrommethod). For a caller that has already made that read, so that a
        /// getter or a Proxy trap sees it once (sebastienros/jint#4408). Kept apart from the constructor above rather
        /// than chained from it: chaining made the JIT inline that one into every caller,
        /// <see cref="JsValue.TryGetIterator"/> among them, which grew the method the array lane runs in.
        /// </summary>
        internal ObjectIterator(ObjectInstance target, JsValue nextMethod) : base(target.Engine)
        {
            _target = target;
            _nextMethod = nextMethod as ICallable;
        }

        public override bool TryIteratorStep(out ObjectInstance result)
        {
            result = IteratorNextInternal(null);
            return !IsDone(result);
        }

        /// <summary>https://tc39.es/ecma262/#sec-iteratorcomplete</summary>
        private static bool IsDone(ObjectInstance result)
        {
            var done = result.Get(CommonProperties.Done);
            return !done.IsUndefined() && TypeConverter.ToBoolean(done);
        }

        /// <summary>
        /// IteratorStep (https://tc39.es/ecma262/#sec-iteratorstep) for a consumer that does not hand the result object on.
        /// A generator whose <c>next</c> was the built-in one when this record read it is resumed here, as that
        /// <c>next</c> would do, and makes no result object. <paramref name="result"/> is the object that still has to be
        /// asked for its <c>value</c>, or <see langword="null"/> when <paramref name="value"/> is already known.
        /// </summary>
        private bool TryStep(out JsValue value, out ObjectInstance? result)
        {
            if (_resumesTarget)
            {
                // As CallKeepingNode does for a call of next.
                var node = _engine._lastSyntaxElement;
                var step = ((GeneratorInstance) _target).GeneratorResume(Undefined, generatorBrand: null);
                _engine._lastSyntaxElement = node;

                // As after a call of next: what the consumer ran since the last step may have been native.
                _engine.CheckAmortizedConstraintsAfterNativeStep();

                value = step.Value;
                result = step.DelegateResult;
                return result is null ? !step.Done : !IsDone(result);
            }

            value = Undefined;
            return TryIteratorStep(out result);
        }

        internal override bool TryStepValue([NotNullWhen(true)] out JsValue? value)
        {
            if (!TryStep(out value, out var result))
            {
                value = null;
                return false;
            }

            if (result is not null)
            {
                value = result.Get(CommonProperties.Value);
            }

            return true;
        }

        /// <summary>
        /// IteratorStep's <c>next</c> call and <c>done</c> read (https://tc39.es/ecma262/#sec-iteratorstep) without the
        /// <c>value</c> read that follows them in IteratorStepValue. The result is the script's own object here, so
        /// the read is observable.
        /// </summary>
        internal override bool TryStepWithoutValue() => TryStep(out _, out _);

        /// <summary>
        /// https://tc39.es/ecma262/#sec-iteratornext
        /// Uses the cached [[NextMethod]] and forwards the optional value argument.
        /// </summary>
        public override ObjectInstance IteratorNext(JsValue? value = null)
        {
            return IteratorNextInternal(value);
        }

        private ObjectInstance IteratorNextInternal(JsValue? value)
        {
            // Check for 'next' method when actually trying to iterate
            if (_nextMethod is null)
            {
                Throw.TypeError(_target.Engine.Realm, "Iterator does not have a next method");
                return null!;
            }

            var jsValue = CallKeepingNode(_target.Engine, _nextMethod, _target, value is not null ? [value] : Arguments.Empty);

            // Both next and the callback a consumer ran since the last step may be native, and then this is the
            // only place the loop over them is sure to pass.
            _target.Engine.CheckAmortizedConstraintsAfterNativeStep();

            var instance = jsValue as ObjectInstance;
            if (instance is null)
            {
                Throw.TypeError(_target.Engine.Realm, $"Iterator result {jsValue} is not an object");
            }

            return instance;
        }

        /// <summary>
        /// IteratorNext step 1 through the [[NextMethod]] this record captured, never a fresh read of <c>next</c>; a
        /// value that was not callable fails here, as the Call would.
        /// </summary>
        internal override JsValue CallNextMethod()
        {
            if (_nextMethod is null)
            {
                Throw.TypeError(_target.Engine.Realm, "Iterator does not have a next method");
                return null!;
            }

            return CallKeepingNode(_target.Engine, _nextMethod, _target, Arguments.Empty);
        }

        /// <summary>
        /// https://tc39.es/ecma262/#sec-iteratorclose, always reading <c>return</c> off the object this record holds.
        /// </summary>
        public override void Close(CompletionType completion, Exception? interruption = null) => IteratorClose(_target, completion, interruption);

        /// <summary>
        /// https://tc39.es/ecma262/#sec-asynciteratorclose steps 3 and 4.a-4.c, always reading <c>return</c> off the
        /// object this record holds.
        /// </summary>
        internal override bool TryStartAsyncClose(CompletionType completion, out JsValue innerResult)
            => TryStartAsyncClose(_target, completion, out innerResult);
    }

    /// <summary>
    /// The iterator of https://tc39.es/ecma262/#sec-createstringiterator: each step yields one code point, as
    /// <c>CodePointAt</c> (https://tc39.es/ecma262/#sec-codepointat) reads it — two code units for a surrogate pair, one
    /// for anything else, a lone surrogate included. Never a grapheme cluster: a CRLF, a letter and its combining mark,
    /// and the parts of an emoji sequence joined by U+200D are separate steps (sebastienros/jint#4228).
    /// </summary>
    internal sealed class StringIterator : IteratorInstance
    {
        private readonly string _string;
        private int _position;

        // Both StringIteratorPrototype lanes hand in themselves: the iterator a string primitive's lane builds natively
        // stands in for the CreateStringIterator object (https://tc39.es/ecma262/#sec-createstringiterator), so closing
        // it finds a `return` where that object's close would - on %StringIteratorPrototype% or above it, never on the
        // %ArrayIteratorPrototype% the base constructor assigns (sebastienros/jint#4406).
        public StringIterator(Engine engine, string str, ObjectInstance prototype) : base(engine, prototype, IteratorBrand.String)
        {
            _string = str;
        }

        public override bool TryIteratorStep(out ObjectInstance nextItem)
        {
            var value = Step();
            if (value is null)
            {
                nextItem = IteratorResult.CreateKeyValueIteratorPosition(_engine);
                return false;
            }

            nextItem = IteratorResult.CreateValueIteratorPosition(_engine, value);
            return true;
        }

        /// <summary>
        /// The same step without the result object, which only a caller of <c>next</c> sees.
        /// </summary>
        internal override bool TryStepValue([NotNullWhen(true)] out JsValue? value)
        {
            value = Step();
            return value is not null;
        }

        /// <summary>
        /// One step of %StringIteratorPrototype%.next (https://tc39.es/ecma262/#sec-%stringiteratorprototype%.next): the next
        /// code point, or <see langword="null"/> once the iterator is finished.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private JsString? Step()
        {
            var s = _string;
            var position = _position;
            if ((uint) position < (uint) s.Length)
            {
                var codeUnitCount = StringPrototype.CodePointAt(s, position).CodeUnitCount;
                _position = position + codeUnitCount;
                return codeUnitCount == 1 ? JsString.Create(s[position]) : JsString.Create(s.Substring(position, 2));
            }

            // A finished iterator stays finished: the position only grows, so a later step lands here again.
            return null;
        }
    }

    internal sealed class RegExpStringIterator : IteratorInstance
    {
        private readonly JsRegExp _iteratingRegExp;
        private readonly string _s;
        private readonly bool _global;
        private readonly bool _unicode;

        private bool _done;

        public RegExpStringIterator(Engine engine, ObjectInstance iteratingRegExp, string iteratedString, bool global, bool unicode) : base(engine, IteratorBrand.RegExpString)
        {
            var r = iteratingRegExp as JsRegExp;
            if (r is null)
            {
                Throw.TypeError(engine.Realm);
            }

            _iteratingRegExp = r;
            _s = iteratedString;
            _global = global;
            _unicode = unicode;
        }

        public override bool TryIteratorStep(out ObjectInstance nextItem)
        {
            if (_done)
            {
                nextItem = CreateIterResultObject(Undefined, true);
                return false;
            }

            var match = RegExpPrototype.RegExpExec(_iteratingRegExp, _s);
            if (match.IsNull())
            {
                _done = true;
                nextItem = CreateIterResultObject(Undefined, true);
                return false;
            }

            if (_global)
            {
                var macthStr = TypeConverter.ToString(match.Get(JsString.NumberZeroString));
                if (macthStr == "")
                {
                    var thisIndex = TypeConverter.ToLength(_iteratingRegExp.Get(JsRegExp.PropertyLastIndex));
                    var nextIndex = RegExpPrototype.AdvanceStringIndex(_s, thisIndex, _unicode);
                    _iteratingRegExp.Set(JsRegExp.PropertyLastIndex, nextIndex, true);
                }
            }
            else
            {
                _done = true;
            }

            nextItem = CreateIterResultObject(match, false);
            return true;
        }
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-enumerate-object-properties
    /// for-in key enumerator: walks own string keys level by level up the prototype chain,
    /// probing presence and enumerability per key at step time (a key deleted before its turn
    /// is skipped). Keys seen as present on shallower levels are tracked in a plain list; the
    /// hash set that shadow-filters deeper levels materializes only when a deeper level
    /// actually produces a present key — enumerating an object whose prototypes contribute
    /// nothing (the common case: every Object.prototype / Array.prototype member is
    /// non-enumerable... but present, so they still probe) allocates no per-step result
    /// objects and no nested per-level iterator machinery.
    /// </summary>
    internal sealed class ForInIterator : IteratorInstance
    {
        private ObjectInstance? _current;
        private IReadOnlyList<JsValue> _keys;
        private int _index;
        private bool _deeperLevel;
        private List<CompletedLevel>? _completedLevels;
        private HashSet<JsValue>? _visited;

        // Array index mode: a dense JsArray with no named own props whose prototype chain provably
        // contributes no enumerable keys enumerates its present indices lazily — no key list, no
        // per-step string->index parse, and (indices < 1024) no per-key JsString. The chain was
        // clean at head evaluation, so the enumeration ends when the index range is exhausted; the
        // level/shadowing machinery below never engages. Everything else takes the exact path.
        private JsArray? _fastArray;
        private uint _fastArrayBound;
        private uint _fastArrayIndex;

        // Shape-mode fast path: a plain JsObject in ShapeMode has exclusively enumerable own string
        // keys stored in its immutable Shape, so steps read straight out of _keys (a JsValue[] from
        // Shape.TryGetOrderedKeyStrings) without per-key ProbeOwnPropertyChecked. When the keys run out
        // and the prototype chain contributes nothing (no [[Prototype]], or an Object.prototype / plain
        // object that ends the chain and has no enumerable string keys), the enumeration ends without
        // walking it. The chain is examined then rather than at loop entry, so what the body did to the
        // [[Prototype]] or to a prototype member is honoured, and a loop left by break never scans it. A
        // shape change mid-enumeration, or a chain that may contribute, clears _fastShape and resumes
        // the general loop at the exact (_current, _keys, _index) cursor.
        private Shape? _fastShape;

        // Keys of the level currently being walked that probed Missing at their turn (deleted or
        // absent before they were reached). Usually null — populated only when a key vanishes
        // mid-enumeration. A shadow set, when it is later built, must treat these as never-present:
        // a key visited then deleted still shadows deeper levels, but a key deleted before its turn
        // does not — a distinction a live re-probe cannot make (both read Missing afterwards).
        private HashSet<JsValue>? _levelAbsent;

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Auto)]
        private readonly record struct CompletedLevel(IReadOnlyList<JsValue> Keys, HashSet<JsValue>? Absent);

        public ForInIterator(Engine engine, ObjectInstance target) : base(engine)
        {
            _keys = System.Array.Empty<JsValue>();
            InitializeEnumeration(target);
        }

        /// <summary>
        /// The iterator EnumerateObjectProperties answers is never closed: for the enumerate kind,
        /// ForIn/OfBodyEvaluation returns its result before it reaches IteratorClose
        /// (https://tc39.es/ecma262/#sec-runtime-semantics-forin-div-ofbodyevaluation-lhs-stmt-iterator-lhskind-labelset).
        /// Nothing reads a <c>return</c>, however the prototype this instance happens to inherit is dressed.
        /// </summary>
        public override void Close(CompletionType completion, Exception? interruption = null)
        {
        }

        private void InitializeEnumeration(ObjectInstance target)
        {
            _fastShape = null;

            if (target is JsObject shapeObj
                && (shapeObj._type & InternalTypes.ShapeMode) != InternalTypes.Empty
                && shapeObj.ShapeOf.TryGetOrderedKeyStrings(out var shapeKeys))
            {
                _fastArray = null;
                _current = shapeObj;
                _keys = shapeKeys;
                _fastShape = shapeObj.ShapeOf;
                return;
            }

            if (target is JsArray array
                && array.TryStartForInIndexMode(out var bound)
                && PrototypeChainHasNoEnumerableStringKeys(array))
            {
                _fastArray = array;
                _fastArrayBound = bound;
                _fastArrayIndex = 0;
                _current = null;
                _keys = System.Array.Empty<JsValue>();
                return;
            }

            _fastArray = null;
            _current = target;
            // matches the previous lazy enumerator's first step closely enough: no user code
            // can observe between head evaluation and the first step, so the ownKeys order
            // for proxies is preserved; GetPrototypeOf is deliberately NOT consulted here
            // (a proxy trap must not fire before the first level is exhausted). Shape/builtin-shape
            // objects hand back a shared, memoized key array (no per-entry List/JsString allocation);
            // exotic objects (proxies) still route through the ownKeys-trapping GetOwnPropertyKeys.
            _keys = target.GetForInStringKeys();
        }

        /// <summary>
        /// True when every object on <paramref name="target"/>'s prototype chain proves it has no
        /// enumerable own string keys. Walks the raw prototype fields: an object is only advanced
        /// through after it passed the check, and everything that can pass is ordinary (a proxy's
        /// GetPrototypeOf trap can therefore never fire here — the proxy itself fails the check
        /// first).
        /// </summary>
        private static bool PrototypeChainHasNoEnumerableStringKeys(ObjectInstance target)
        {
            var proto = target._prototype;
            while (proto is not null)
            {
                if (!proto.HasNoEnumerableOwnStringKeys())
                {
                    return false;
                }

                proto = proto._prototype;
            }

            return true;
        }

        internal override bool TryStepValue([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out JsValue? value)
        {
            var fastShape = _fastShape;
            if (fastShape is not null)
            {
                var shapeObj = Unsafe.As<JsObject>(_current!);
                if (ReferenceEquals(shapeObj.ShapeOfOrNull, fastShape))
                {
                    var fastKeys = Unsafe.As<JsValue[]>(_keys);
                    var fastIdx = _index;
                    if ((uint) fastIdx < (uint) fastKeys.Length)
                    {
                        _index = fastIdx + 1;
                        value = fastKeys[fastIdx];
                        return true;
                    }

                    var proto = shapeObj._prototype;
                    if (proto is null
                        || (proto is ObjectPrototype or JsObject
                            && proto._prototype is null
                            && proto.HasNoEnumerableOwnStringKeys()))
                    {
                        _fastShape = null;
                        _current = null;
                        value = null;
                        return false;
                    }
                }

                // Shape mutated mid-enumeration or prototype chain needs to be walked:
                // _current, _keys, and _index are already positioned for the general loop.
                _fastShape = null;
            }

            var fastArray = _fastArray;
            if (fastArray is not null)
            {
                if (fastArray.TryFastForInStep(ref _fastArrayIndex, _fastArrayBound, out value))
                {
                    return true;
                }

                // exhausted; the prototype chain was clean at head evaluation, so nothing deeper
                // can contribute — the enumeration is complete
                _fastArray = null;
                return false;
            }

            while (_current is not null)
            {
                var current = _current;
                var keys = _keys;
                while (_index < keys.Count)
                {
                    var key = keys[_index++];
                    var probe = current.ProbeOwnPropertyChecked(key);
                    if (probe == OwnPropertyProbe.Missing)
                    {
                        // absent before its turn — not visited, does not shadow. Record it so a
                        // shadow set built later reconstructs this level's membership from the
                        // retained key list minus these, rather than re-probing the mutated object.
                        if (_visited is null)
                        {
                            (_levelAbsent ??= []).Add(key);
                        }
                        continue;
                    }

                    if (_deeperLevel)
                    {
                        if (_visited is null)
                        {
                            if (probe != OwnPropertyProbe.Enumerable)
                            {
                                // present but non-enumerable: never yields, and its shadowing
                                // of still-deeper levels is reconstructed from the retained
                                // level snapshots if a set is ever needed
                                continue;
                            }

                            _visited = BuildVisited(keys, _index - 1, _levelAbsent);
                        }

                        if (!_visited.Add(key))
                        {
                            continue; // shadowed by a shallower level
                        }
                    }

                    if (probe == OwnPropertyProbe.Enumerable)
                    {
                        value = key;
                        return true;
                    }
                }

                var proto = current.GetPrototypeOf();
                if (proto is null)
                {
                    _current = null;
                    break;
                }

                if (_visited is null)
                {
                    // retain the exhausted level's snapshot (a list reference, no copy) plus any
                    // keys that vanished before their turn, so a later set build reconstructs
                    // exactly what this level shadowed without re-probing the mutated object
                    (_completedLevels ??= []).Add(new CompletedLevel(keys, _levelAbsent));
                }

                _levelAbsent = null;
                _deeperLevel = true;
                _current = proto;
                _keys = proto.GetForInStringKeys();
                _index = 0;
            }

            value = null;
            return false;
        }

        /// <summary>
        /// First enumerable candidate on a deeper level: build the shadow set from every
        /// shallower level's retained snapshot plus the already-processed prefix of the
        /// current level, taking each key that was present when this enumeration reached it
        /// (its snapshot minus the keys recorded absent at their turn). Prototype members are
        /// overwhelmingly non-enumerable, so most enumerations never get here.
        /// </summary>
        private HashSet<JsValue> BuildVisited(IReadOnlyList<JsValue> currentKeys, int processedCount, HashSet<JsValue>? currentAbsent)
        {
            var set = new HashSet<JsValue>();
            if (_completedLevels is not null)
            {
                foreach (var level in _completedLevels)
                {
                    AddPresentAtTurn(set, level.Keys, level.Keys.Count, level.Absent);
                }

                _completedLevels = null;
            }

            AddPresentAtTurn(set, currentKeys, processedCount, currentAbsent);

            return set;
        }

        // A key shadows deeper levels iff it was present when this level reached it: every key in
        // the retained snapshot except those recorded absent at their turn. Reconstructing from the
        // turn-time record (not a live re-probe) keeps a visited-then-deleted key in the shadow set.
        private static void AddPresentAtTurn(HashSet<JsValue> set, IReadOnlyList<JsValue> keys, int count, HashSet<JsValue>? absent)
        {
            for (var i = 0; i < count; i++)
            {
                var key = keys[i];
                if (absent is null || !absent.Contains(key))
                {
                    set.Add(key);
                }
            }
        }

        public override bool TryIteratorStep(out ObjectInstance nextItem)
        {
            if (TryStepValue(out var value))
            {
                nextItem = IteratorResult.CreateValueIteratorPosition(_engine, value);
                return true;
            }

            nextItem = IteratorResult.CreateValueIteratorPosition(_engine, done: JsBoolean.True);
            return false;
        }

        /// <summary>
        /// True when this iterator was created by <paramref name="engine"/>. That holds for every iterator a
        /// for-in handler has parked, because the handler belongs to one engine: engines that run one
        /// <c>Prepared&lt;Script&gt;</c> share its syntax tree and not its handlers.
        /// </summary>
        internal bool BelongsTo(Engine engine) => ReferenceEquals(_engine, engine);

        /// <summary>
        /// Re-arms a parked iterator to enumerate <paramref name="target"/>, reusing (clearing, not
        /// reallocating) the retained level snapshots and shadow set so a pooled instance allocates nothing
        /// per loop entry. Never called on an iterator that is mid-enumeration (the pool hands out at most
        /// one live reference per statement — see JintForInForOfStatement).
        /// </summary>
        internal void ResetForReuse(ObjectInstance target)
        {
            _index = 0;
            _deeperLevel = false;
            _completedLevels?.Clear();
            // Null, not Clear: _visited being null is the "shadow set not built yet" sentinel that
            // drives level-snapshot retention and own-key seeding; a non-null empty set would skip
            // both and let a deeper key shadow-collide on the next enumeration. _levelAbsent is a
            // per-level scratch set carried into CompletedLevel — it must not leak across reuses.
            _visited = null;
            _levelAbsent = null;
            InitializeEnumeration(target);
        }

        /// <summary>
        /// Drops references to the just-finished enumeration's object, keys, level snapshots and shadow set
        /// before the iterator is parked, so a cached instance never roots them. The backing List/HashSet
        /// storage is retained (cleared) for the next reuse.
        /// </summary>
        internal void ClearForPark()
        {
            _current = null;
            _keys = System.Array.Empty<JsValue>();
            _index = 0;
            _deeperLevel = false;
            _completedLevels?.Clear();
            // see ResetForReuse: null is the sentinel, and _levelAbsent must not survive parking
            _visited = null;
            _levelAbsent = null;
            _fastArray = null;
            _fastArrayBound = 0;
            _fastArrayIndex = 0;
            _fastShape = null;
        }
    }

    internal sealed class EnumerableIterator : IteratorInstance
    {
        private readonly IEnumerator<JsValue> _enumerable;

        public EnumerableIterator(Engine engine, IEnumerable<JsValue> obj) : base(engine)
        {
            _enumerable = obj.GetEnumerator();
        }

        public override bool TryIteratorStep(out ObjectInstance nextItem)
        {
            if (_enumerable.MoveNext())
            {
                nextItem = IteratorResult.CreateValueIteratorPosition(_engine, _enumerable.Current);
                return true;
            }

            nextItem = IteratorResult.CreateValueIteratorPosition(_engine, done: JsBoolean.True);
            return false;
        }
    }

    internal sealed class GeneratorIterator : IteratorInstance
    {
        private readonly GeneratorInstance _generator;

        public GeneratorIterator(Engine engine, GeneratorInstance generator) : base(engine)
        {
            _generator = generator;
        }

        public override bool TryIteratorStep(out ObjectInstance nextItem)
        {
            nextItem = IteratorResult.CreateValueIteratorPosition(_engine, done: JsBoolean.True);
            return false;
        }
    }

}
