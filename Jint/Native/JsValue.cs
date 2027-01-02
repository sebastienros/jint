using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Diagnostics.Contracts;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using Jint.Extensions;
using Jint.Native.Generator;
using Jint.Native.Iterator;
using Jint.Native.Number;
using Jint.Native.Object;
using Jint.Native.Symbol;
using Jint.Runtime;
using Jint.Runtime.Interop;

namespace Jint.Native;

/// <summary>
/// A JavaScript value: one of the primitives, or an object. Belongs to the engine that created it and must
/// not be shared with another.
/// </summary>
public abstract partial class JsValue : IEquatable<JsValue>
{
    public static readonly JsValue Undefined = new JsUndefined();
    public static readonly JsValue Null = new JsNull();

    // Not readonly: JsObject toggles InternalTypes.ShapeMode here when it enters/leaves hidden-class
    // shape mode, so the hot property paths can discriminate shape vs dictionary storage with a single
    // flag test on the already-loaded _type. JsString.ConcatenatedString carries InternalTypes.ReadHook
    // only while a binding owns it, which no other holder can observe: the bit is cleared before the
    // string is handed on. Both are internal flags: Type masks them out, and no exact _type comparison
    // is against String or Object.
    [DebuggerBrowsable(DebuggerBrowsableState.Never)]
    internal InternalTypes _type;

    protected JsValue(Types type)
    {
        _type = (InternalTypes) type;
    }

    internal JsValue(InternalTypes type)
    {
        _type = type;
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-isarray
    /// The specification's IsArray, which is a different question from the public <see cref="IsArray"/>:
    /// it is true for every array exotic object (Array.prototype included) and follows a Proxy to its
    /// target, where the public one asks only whether this is a <see cref="JsArray"/>. Script reaches this
    /// one through Array.isArray; a host wants the other.
    /// </summary>
    [Pure]
    internal virtual bool IsSpecArray() => false;

    [DebuggerBrowsable(DebuggerBrowsableState.Never)]
    internal virtual bool IsIntegerIndexedArray => false;

    [DebuggerBrowsable(DebuggerBrowsableState.Never)]
    internal virtual bool IsConstructor => false;

    // Temporal type checks
    [DebuggerBrowsable(DebuggerBrowsableState.Never)]
    internal virtual bool IsTemporalDuration => false;

    [DebuggerBrowsable(DebuggerBrowsableState.Never)]
    internal virtual bool IsTemporalInstant => false;

    [DebuggerBrowsable(DebuggerBrowsableState.Never)]
    internal virtual bool IsTemporalPlainDate => false;

    [DebuggerBrowsable(DebuggerBrowsableState.Never)]
    internal virtual bool IsTemporalPlainDateTime => false;

    [DebuggerBrowsable(DebuggerBrowsableState.Never)]
    internal virtual bool IsTemporalPlainMonthDay => false;

    [DebuggerBrowsable(DebuggerBrowsableState.Never)]
    internal virtual bool IsTemporalPlainTime => false;

    [DebuggerBrowsable(DebuggerBrowsableState.Never)]
    internal virtual bool IsTemporalPlainYearMonth => false;

    [DebuggerBrowsable(DebuggerBrowsableState.Never)]
    internal virtual bool IsTemporalZonedDateTime => false;

    internal bool IsEmpty => ReferenceEquals(this, JsEmpty.Instance);

    [Pure]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal IteratorRecord GetIterator(Realm realm, GeneratorKind hint = GeneratorKind.Sync, ICallable? method = null)
    {
        if (!TryGetIterator(realm, out var iterator, hint, method))
        {
            Throw.TypeError(realm, "The value is not iterable");
        }

        return new IteratorRecord(iterator);
    }

    [Pure]
    internal IteratorRecord GetIteratorFromMethod(Realm realm, ICallable method)
    {
        var iterator = CallKeepingNode(realm.GlobalObject.Engine, method, this, Arguments.Empty);
        if (iterator is not ObjectInstance objectInstance)
        {
            Throw.TypeError(realm, "Result of the Symbol.iterator method is not an object");
            return default;
        }
        return new IteratorRecord(IteratorInstance.GetIteratorDirect(objectInstance));
    }

    [Pure]
    internal virtual bool TryGetIterator(
        Realm realm,
        [NotNullWhen(true)] out IteratorInstance? iterator,
        GeneratorKind hint = GeneratorKind.Sync,
        ICallable? method = null)
    {
        // GetIterator (https://tc39.es/ecma262/#sec-getiterator) reads the method with GetMethod,
        // which is GetV: the lookup goes through ToObject, but the [[Get]] receiver -- and the this
        // value GetIteratorFromMethod (https://tc39.es/ecma262/#sec-getiteratorfrommethod) then
        // calls it with -- is the *original* value. A primitive therefore reaches a strict-mode
        // @@iterator as a primitive, not as the wrapper this lookup had to build.
        var obj = TypeConverter.ToObject(realm, this);

        if (method is null)
        {
            if (hint == GeneratorKind.Async)
            {
                method = GetMethod(realm, obj, this, GlobalSymbolRegistry.AsyncIterator);
                if (method is null)
                {
                    var syncMethod = GetMethod(realm, obj, this, GlobalSymbolRegistry.Iterator);
                    if (syncMethod is null)
                    {
                        iterator = null;
                        return false;
                    }
                    var syncIteratorRecord = GetIterator(realm, GeneratorKind.Sync, syncMethod);
                    // CreateAsyncFromSyncIterator - wrap the sync iterator in an async adapter
                    var asyncFromSync = new AsyncFromSyncIterator(obj.Engine, realm, syncIteratorRecord.Iterator);
                    iterator = new IteratorInstance.ObjectIterator(asyncFromSync);
                    return true;
                }
            }
            else
            {
                method = GetMethod(realm, obj, this, GlobalSymbolRegistry.Iterator);
            }
        }

        if (method is null)
        {
            iterator = null;
            return false;
        }

        var iteratorResult = CallKeepingNode(obj.Engine, method, this, Arguments.Empty) as ObjectInstance;
        if (iteratorResult is null)
        {
            Throw.TypeError(realm, "Result of the Symbol.iterator method is not an object");
        }

        // GetIteratorFromMethod step 3.
        iterator = IteratorInstance.GetIteratorDirect(iteratorResult);

        return true;
    }

    /// <summary>
    /// GetIterator(value, sync) (https://tc39.es/ecma262/#sec-getiterator) for a lane whose check,
    /// <see cref="ObjectInstance.HasOriginalIterator"/>, may already have made the one read of <c>@@iterator</c> that
    /// GetIterator makes: <paramref name="iteratorMethod"/> is what that read found, or null when the check read nothing,
    /// in which case this is <see cref="TryGetIterator"/>. What was read goes through the rest of GetMethod
    /// (https://tc39.es/ecma262/#sec-getmethod), and GetIteratorFromMethod
    /// (https://tc39.es/ecma262/#sec-getiteratorfrommethod) calls it, without a second read (sebastienros/jint#4426).
    /// Answers false where <see cref="TryGetIterator"/> does, for undefined or null.
    /// </summary>
    [Pure]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool TryGetIteratorFromRead(Realm realm, JsValue? iteratorMethod, [NotNullWhen(true)] out IteratorInstance? iterator)
    {
        if (iteratorMethod is null)
        {
            return TryGetIterator(realm, out iterator);
        }

        return TryGetIteratorFromMethodRead(realm, iteratorMethod, out iterator);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private bool TryGetIteratorFromMethodRead(Realm realm, JsValue iteratorMethod, [NotNullWhen(true)] out IteratorInstance? iterator)
    {
        var method = AsMethod(realm, iteratorMethod, GlobalSymbolRegistry.Iterator);
        if (method is null)
        {
            iterator = null;
            return false;
        }

        return TryGetIterator(realm, out iterator, GeneratorKind.Sync, method);
    }

    /// <summary>
    /// Cached reflection lookups for Task interop to avoid repeated GetMethod/GetProperty calls.
    /// </summary>
    /// <remarks>
    /// Both lookups are keyed on a <em>constructed</em> generic type that only exists at run time, which is
    /// why neither can carry <c>[DynamicallyAccessedMembers]</c> - and why both used to warn in every
    /// trimming build without preserving anything. The member asked for belongs to the generic
    /// <em>definition</em> in both cases, so a dependency on the definition covers every instantiation and
    /// is expressible; see the attributes on the two methods below. What that fixes is not the diagnostic:
    /// a trimmed-away <c>Task&lt;T&gt;.Result</c> made an awaited host value resolve to <c>undefined</c>,
    /// silently.
    /// </remarks>
    private static readonly ConcurrentDictionary<Type, PropertyInfo?> _taskResultPropertyCache = new();
    private static readonly ConcurrentDictionary<Type, MethodInfo?> _valueTaskAsTaskMethodCache = new();

#if !NETFRAMEWORK && !NETSTANDARD2_0
    [DynamicDependency(DynamicallyAccessedMemberTypes.PublicMethods, typeof(ValueTask<>))]
    [UnconditionalSuppressMessage("Trimming", "IL2070:UnrecognizedReflectionPattern",
        Justification = "The lookup is reached only for a ValueTask<T> - every other awaitable shape is " +
                        "handled above it - and AsTask is declared on ValueTask<>, whose public methods the " +
                        "DynamicDependency preserves for every instantiation.")]
#endif
    internal static JsValue ConvertAwaitableToPromise(Engine engine, object obj)
    {
        if (obj is Task task)
        {
            return ConvertTaskToPromise(engine, task);
        }

#if !NETFRAMEWORK && !NETSTANDARD2_0
        if (obj is ValueTask valueTask)
        {
            return ConvertTaskToPromise(engine, valueTask.AsTask());
        }

        // ValueTask<T> - use cached reflection lookup
        var objType = obj.GetType();
        var asTask = _valueTaskAsTaskMethodCache.GetOrAdd(objType, static t => t.GetMethod(nameof(ValueTask<object>.AsTask)));
        if (asTask is not null)
        {
            return ConvertTaskToPromise(engine, (Task) asTask.Invoke(obj, parameters: null)!);
        }
#endif

        return FromObject(engine, JsValue.Undefined);
    }

    [DynamicDependency(DynamicallyAccessedMemberTypes.PublicProperties, typeof(Task<>))]
    [UnconditionalSuppressMessage("Trimming", "IL2070:UnrecognizedReflectionPattern",
        Justification = "The lookup is reached only for the runtime type of a Task, so the only type that can " +
                        "carry a Result property is a Task<T>, and Task<>'s public properties are preserved by " +
                        "the DynamicDependency. A non-generic Task answers null, which the caller handles.")]
    internal static JsValue ConvertTaskToPromise(Engine engine, Task task)
    {
        // The settle functions convert on the engine's thread, not on the background thread that completes
        // the Task. drainInline: false because this continuation runs ExecuteSynchronously and so can fire
        // on the engine's own thread mid-script; the waiting host or the next pump owns the drain.
        var registration = engine.CaptureEventLoopRegistration();
        var (promise, resolveClr, rejectClr) = engine.RegisterPromise(drainInline: false);
        task = task.ContinueWith(continuationAction =>
            {
                if (continuationAction.GetFailure() is { } failure)
                {
                    if (FindConstraintFailure(failure) is { } constraintFailure)
                    {
                        engine.AddTaskFailureToEventLoop(ExceptionDispatchInfo.Capture(constraintFailure), registration);
                    }
                    else
                    {
                        rejectClr(failure);
                    }
                }
                else
                {
                    // Special case: Marshal `async Task` as undefined, as this is `Task<VoidTaskResult>` at runtime
                    // See https://github.com/sebastienros/jint/pull/1567#issuecomment-1681987702
                    if (Task.CompletedTask.Equals(continuationAction))
                    {
                        resolveClr(Undefined);
                        return;
                    }

                    // Use cached reflection lookup for Task<T>.Result property
                    var taskType = continuationAction.GetType();
                    var result = _taskResultPropertyCache.GetOrAdd(taskType, static t => t.GetProperty(nameof(Task<object>.Result)));
                    if (result is not null)
                    {
                        resolveClr(result.GetValue(continuationAction));
                    }
                    else
                    {
                        resolveClr(Undefined);
                    }
                }
            },
            // Ensure continuation is completed before unwrapping Promise
            continuationOptions: TaskContinuationOptions.AttachedToParent | TaskContinuationOptions.ExecuteSynchronously);

        return promise;
    }

    private static Exception? FindConstraintFailure(Exception? exception)
    {
        if (exception is null)
        {
            return null;
        }

        // Throw.MustPropagateHostException rather than ConstraintFailure.MustPropagate: the latter adds
        // every TimeoutException and OperationCanceledException, which for a queued turn are Jint's own and
        // nothing else, but for a host Task are the two most ordinary failures there are — an HttpClient
        // timeout, a cancelled upload. Those must stay a promise rejection. Jint's own, raised through
        // Throw, are marked and match here anyway.
        if (Throw.MustPropagateHostException(exception))
        {
            return exception;
        }

        if (exception is TargetInvocationException { InnerException: { } inner })
        {
            return FindConstraintFailure(inner);
        }

        if (exception is AggregateException aggregate)
        {
            foreach (var candidate in aggregate.InnerExceptions)
            {
                if (FindConstraintFailure(candidate) is { } failure)
                {
                    return failure;
                }
            }
        }

        return null;
    }

    [DebuggerBrowsable(DebuggerBrowsableState.Never)]
    public Types Type
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => _type == InternalTypes.Integer
            ? Types.Number
            : (Types) (_type & ~InternalTypes.InternalFlags);
    }

    /// <summary>
    /// Creates a valid <see cref="JsValue"/> instance from any <see cref="Object"/> instance
    /// </summary>
    public static JsValue FromObject(Engine engine, object? value)
    {
        return FromObjectWithType(engine, value, null);
    }

    /// <summary>
    /// Wraps a delegate as a callable function exactly as <see cref="Engine.SetValue(string, Delegate)"/> does,
    /// without consulting any registered object converter.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Return it from a lazy-global factory so the materialized global is the function <c>SetValue</c> would
    /// have installed. <see cref="FromObject"/> may differ: registered converters see the delegate first, and
    /// a delegate obtained from a script function converts back to that function rather than to a wrapper.
    /// </para>
    /// <para>
    /// Property attributes belong to the registration, not the value: pass
    /// <see cref="Runtime.Descriptors.PropertyFlag.NonEnumerable"/> to match <c>SetValue</c>.
    /// </para>
    /// <para>
    /// Only a <see cref="Delegate"/>-typed argument binds to <see cref="Engine.SetValue(string, Delegate)"/>;
    /// a strongly typed one such as <c>Func&lt;int&gt;</c> binds to <c>SetValue&lt;T&gt;</c> and is converted
    /// like any other object. Each call builds a new function.
    /// </para>
    /// </remarks>
    /// <example>
    /// <code>
    /// engine.AddLazyGlobal("log", logDelegate, static (e, d) => JsValue.FromDelegate(e, d), PropertyFlag.NonEnumerable);
    /// </code>
    /// </example>
    /// <param name="engine">The engine the function belongs to.</param>
    /// <param name="value">The delegate to wrap.</param>
    /// <returns>A new function that invokes <paramref name="value"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="engine"/> or <paramref name="value"/> is
    /// <see langword="null"/>.</exception>
    public static JsValue FromDelegate(Engine engine, Delegate value)
    {
        if (engine is null)
        {
            Throw.ArgumentNullException(nameof(engine));
        }

        if (value is null)
        {
            Throw.ArgumentNullException(nameof(value));
        }

        using var ownership = engine.EnterHostCall();

        // The construction GlobalValueRegistration.RegisterDelegate performs for SetValue(string, Delegate);
        // the two must stay identical, which LazyDelegateGlobalTests pins from the embedder's side.
        return new DelegateWrapper(engine, value);
    }

    /// <summary>
    /// Creates a valid <see cref="JsValue"/> instance from any <see cref="Object"/> instance, with a type
    /// </summary>
    public static JsValue FromObjectWithType(Engine engine, object? value, Type? type)
    {
        using var ownership = engine.EnterHostCall();
        return FromObjectInHostCall(engine, value, type);
    }

    /// <summary>
    /// <see cref="FromObjectWithType"/> for a caller that has entered the engine (<see cref="Engine.EnterHostCall"/>) and
    /// converts several values.
    /// </summary>
    internal static JsValue FromObjectInHostCall(Engine engine, object? value, Type? type = null)
    {
        if (value is null)
        {
            return Null;
        }

        if (value is JsValue jsValue)
        {
            return jsValue;
        }

        if (engine._objectConverters != null)
        {
            foreach (var converter in engine._objectConverters)
            {
                if (converter.TryConvert(engine, value, out var result))
                {
                    return result;
                }
            }
        }

        return HostInterop.Instance.FromObject(engine, value, type);
    }

    internal static JsValue FromObjectWithReflection(Engine engine, object value, Type? type)
    {
        if (DefaultObjectConverter.TryConvert(engine, value, type, out var defaultConversion))
        {
            return defaultConversion;
        }

        return null!;
    }

    /// <summary>
    /// Converts a <see cref="JsValue"/> to its underlying CLR value.
    /// </summary>
    /// <remarks>
    /// Nothing bounds what this copies: every string it reaches is copied in full, including characters it
    /// shares with other strings. Convert an untrusted result with <see cref="Engine.ConvertResult"/> instead.
    /// </remarks>
    /// <returns>The underlying CLR value of the <see cref="JsValue"/> instance.</returns>
    public abstract object? ToObject();

    /// <summary>
    /// Coerces boolean value from <see cref="JsValue"/> instance.
    /// </summary>
    internal virtual bool ToBoolean() => _type > InternalTypes.Null;

    /// <summary>
    /// https://tc39.es/ecma262/#sec-getv
    /// </summary>
    internal JsValue GetV(Realm realm, JsValue property)
    {
        // Number / Boolean / BigInt primitives resolve members on the intrinsic prototype without a
        // wrapper (see PrimitiveLookupPrototypeOrNull); everything else (notably String, whose wrapper
        // owns length and the indexed characters) still boxes via ToObject.
        var o = TypeConverter.PrimitiveLookupPrototypeOrNull(realm, this) ?? TypeConverter.ToObject(realm, this);
        return o.Get(property, this);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public JsValue Get(JsValue property)
    {
        return Get(property, this);
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-get-o-p
    /// </summary>
    public virtual JsValue Get(JsValue property, JsValue receiver)
    {
        return Undefined;
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-set-o-p-v-throw
    /// </summary>
    public virtual bool Set(JsValue property, JsValue value, JsValue receiver)
    {
        Throw.NotSupportedException();
        return false;
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-instanceofoperator
    /// </summary>
    /// <remarks>
    /// A <c>@@hasInstance</c> method of the target's own — a class's <c>static [Symbol.hasInstance]</c>, one given with
    /// <c>defineProperty</c> — is a way back into this operator, so a method that asks <c>instanceof</c> of its own
    /// target is a recursion script controls, one native frame per level, and the call of it is probed. The method
    /// cannot be relied on to probe for itself: a script function does, but a built-in or a host's
    /// <see cref="Constructor"/> need not. The intrinsic <c>%Function.prototype[@@hasInstance]%</c>, which every
    /// ordinary function inherits and so nearly every <c>instanceof</c> finds, is called unprobed as it always was: its
    /// whole behaviour is <c>OrdinaryHasInstance(target, V)</c>, and <see cref="Function.BindFunction"/>'s walk probes
    /// the calls that one makes.
    /// </remarks>
    internal bool InstanceofOperator(JsValue target)
    {
        if (target is not ObjectInstance oi)
        {
            Throw.TypeErrorNoEngine("Right-hand side of 'instanceof' is not an object");
            return false;
        }

        var instOfHandler = oi.GetMethod(GlobalSymbolRegistry.HasInstance);
        if (instOfHandler is not null)
        {
            // 3. If instOfHandler is not undefined, return ToBoolean(? Call(instOfHandler, target, « V »)).
            if (!Function.FunctionPrototype.IsIntrinsicHasInstance(instOfHandler))
            {
                oi.Engine._stackGuard.EnsureNativeStackHeadroom();
            }

            return TypeConverter.ToBoolean(instOfHandler.Call(target, this));
        }

        if (!target.HasCall)
        {
            Throw.TypeErrorNoEngine("Right-hand side of 'instanceof' is not callable");
        }

        return target.OrdinaryHasInstance(this);
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-getmethod
    /// </summary>
    internal static ICallable? GetMethod(Realm realm, JsValue v, JsValue p)
    {
        // GetMethod uses GetV which converts primitives to objects
        // https://tc39.es/ecma262/#sec-getv
        var target = v is ObjectInstance obj ? obj : TypeConverter.ToObject(realm, v);
        return GetMethod(realm, target, v, p);
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-getmethod
    /// GetMethod for a caller that has already performed GetV's ToObject step. The
    /// <paramref name="receiver"/> is the original value, which is what [[Get]] takes as its
    /// receiver -- an accessor therefore sees the primitive rather than the wrapper the lookup
    /// had to build.
    /// </summary>
    internal static ICallable? GetMethod(Realm realm, ObjectInstance target, JsValue receiver, JsValue p)
        => AsMethod(realm, target.Get(p, receiver), p);

    /// <summary>
    /// Steps 2 to 4 of https://tc39.es/ecma262/#sec-getmethod, for a caller that has read <paramref name="value"/>
    /// from <paramref name="p"/> already. For a trap the <paramref name="proxyHandler"/> takes the place of the
    /// <paramref name="realm"/>, which is then looked up only for the error.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static ICallable? AsMethod(Realm? realm, JsValue value, JsValue p, ObjectInstance? proxyHandler = null)
    {
        if (value.IsNullOrUndefined())
        {
            return null;
        }

        var callable = value as ICallable;
        if (callable is null)
        {
            ThrowNotAMethod(realm, p, proxyHandler);
        }

        return callable;
    }

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowNotAMethod(Realm? realm, JsValue p, ObjectInstance? proxyHandler)
    {
        if (proxyHandler is not null)
        {
            Throw.TypeError(proxyHandler.Engine.Realm, $"'{p}' trap of proxy handler is not a function");
        }

        Throw.TypeError(realm!, $"Value returned for property '{p}' of object is not a function");
    }

    /// <summary>
    /// Calls <paramref name="method"/>, which may be script, for an operation that is none: a read through a getter, a
    /// trap, a conversion, a step of an iterator. Script moves the node errors are reported at, and what fails after the
    /// call belongs to whoever asked for the operation, so the node is put back.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static JsValue CallKeepingNode(Engine engine, ICallable method, JsValue thisObject, JsCallArguments arguments)
    {
        var node = engine._lastSyntaxElement;
        var value = method.Call(thisObject, arguments);
        engine._lastSyntaxElement = node;
        return value;
    }

    public override string ToString()
    {
        return "None";
    }

    public static bool operator ==(JsValue? a, JsValue? b)
    {
        if (a is null)
        {
            return b is null;
        }

        return b is not null && a.Equals(b);
    }

    public static bool operator !=(JsValue? a, JsValue? b)
    {
        return !(a == b);
    }

    public static implicit operator JsValue(char value)
    {
        return JsString.Create(value);
    }

    public static implicit operator JsValue(int value)
    {
        return JsNumber.Create(value);
    }

    public static implicit operator JsValue(uint value)
    {
        return JsNumber.Create(value);
    }

    public static implicit operator JsValue(double value)
    {
        return JsNumber.Create(value);
    }

    public static implicit operator JsValue(long value)
    {
        return JsNumber.Create(value);
    }

    public static implicit operator JsValue(ulong value)
    {
        return JsNumber.Create(value);
    }

    public static implicit operator JsValue(BigInteger value)
    {
        return JsBigInt.Create(value);
    }

    public static implicit operator JsValue(bool value)
    {
        return value ? JsBoolean.True : JsBoolean.False;
    }

    [DebuggerStepThrough]
    public static implicit operator JsValue(string? value)
    {
        return value == null ? Null : JsString.Create(value);
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-islooselyequal
    /// </summary>
    protected internal virtual bool IsLooselyEqual(JsValue value)
    {
        if (ReferenceEquals(this, value))
        {
            return true;
        }

        // Annex B.3.6.2: an object with the [[IsHTMLDDA]] internal slot is loosely equal to null and to
        // undefined. Only the object side reaches this body — JsNull and JsUndefined override and carry the
        // mirror halves, and the interpreter fuses the literal forms — so the test sits here rather than on
        // ObjectInstance, where it would have been a public `protected override` for one internal slot.
        if ((_type & InternalTypes.IsHTMLDDA) != InternalTypes.Empty
            && (value._type & (InternalTypes.Null | InternalTypes.Undefined)) != InternalTypes.Empty)
        {
            return true;
        }

        // TODO move to type specific IsLooselyEqual

        var x = this;
        var y = value;

        if (x.IsNumber() && y.IsString())
        {
            return x.IsLooselyEqual(TypeConverter.ToNumber(y));
        }

        if (x.IsString() && y.IsNumber())
        {
            return y.IsLooselyEqual(TypeConverter.ToNumber(x));
        }

        if (x.IsBoolean())
        {
            return y.IsLooselyEqual(TypeConverter.ToNumber(x));
        }

        if (y.IsBoolean())
        {
            return x.IsLooselyEqual(TypeConverter.ToNumber(y));
        }

        if (y.IsObject() && (x._type & InternalTypes.Primitive) != InternalTypes.Empty)
        {
            return x.IsLooselyEqual(TypeConverter.ToPrimitive(y));
        }

        if (x.IsObject() && (y._type & InternalTypes.Primitive) != InternalTypes.Empty)
        {
            return y.IsLooselyEqual(TypeConverter.ToPrimitive(x));
        }

        return false;
    }

    /// <summary>
    /// Strict equality.
    /// </summary>
    public override bool Equals(object? obj) => Equals(obj as JsValue);

    /// <summary>
    /// Strict equality.
    /// </summary>
    public virtual bool Equals(JsValue? other) => ReferenceEquals(this, other);

    public override int GetHashCode() => _type.GetHashCode();

    /// <summary>
    /// Whether this value has a [[Call]] internal method, which is what the specification's IsCallable
    /// asks. The public spelling is <see cref="IsCallable"/>, a method, so this one cannot share the name.
    /// </summary>
    [DebuggerBrowsable(DebuggerBrowsableState.Never)]
    internal virtual bool HasCall => this is ICallable;

    /// <summary>
    /// https://tc39.es/ecma262/#sec-ordinaryhasinstance
    /// </summary>
    internal virtual bool OrdinaryHasInstance(JsValue v)
    {
        if (!HasCall)
        {
            return false;
        }

        var o = v as ObjectInstance;
        if (o is null)
        {
            return false;
        }

        var p = Get(CommonProperties.Prototype);
        if (p is not ObjectInstance)
        {
            // p is proven not to be an object, so its own ToString() runs no script -- and unlike
            // TypeConverter.ToString it does not throw for a Symbol, which would replace this message.
            Throw.TypeError(o.Engine.Realm, $"Function has non-object prototype '{p}' in instanceof check");
        }

        while (true)
        {
            o = o.Prototype;

            if (o is null)
            {
                return false;
            }

            if (SameValue(p, o))
            {
                return true;
            }
        }
    }

    internal static bool SameValue(JsValue x, JsValue y)
    {
        if (ReferenceEquals(x, y))
        {
            return true;
        }

        var typea = x.Type;
        var typeb = y.Type;

        if (typea != typeb)
        {
            return false;
        }

        switch (typea)
        {
            case Types.Number:
                if (x._type == y._type && x._type == InternalTypes.Integer)
                {
                    return x.AsInteger() == y.AsInteger();
                }

                var nx = TypeConverter.ToNumber(x);
                var ny = TypeConverter.ToNumber(y);

                if (double.IsNaN(nx) && double.IsNaN(ny))
                {
                    return true;
                }

                if (nx == ny)
                {
                    if (nx == 0)
                    {
                        // +0 !== -0
                        return NumberInstance.IsNegativeZero(nx) == NumberInstance.IsNegativeZero(ny);
                    }

                    return true;
                }

                return false;
            case Types.String:
                return string.Equals(TypeConverter.ToString(x), TypeConverter.ToString(y), StringComparison.Ordinal);
            case Types.Boolean:
                return TypeConverter.ToBoolean(x) == TypeConverter.ToBoolean(y);
            case Types.Undefined:
            case Types.Null:
                return true;
            case Types.Symbol:
                return x == y;
            case Types.Object:
                return x is ObjectWrapper xo && y is ObjectWrapper yo && ReferenceEquals(xo.Target, yo.Target);
            case Types.BigInt:
                return (x is JsBigInt xBigInt && y is JsBigInt yBigInt && xBigInt.Equals(yBigInt));
            default:
                return false;
        }
    }

    internal static IConstructor AssertConstructor(Engine engine, JsValue c)
    {
        if (!c.IsConstructor)
        {
            Throw.TypeError(engine.Realm, $"{c.Type} is not a constructor");
        }

        return (IConstructor) c;
    }
}
