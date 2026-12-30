using System.Collections;
using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using Jint.Native;
using Jint.Native.Array;
using Jint.Native.Iterator;
using Jint.Native.Object;
using Jint.Native.Symbol;
using Jint.Runtime.Descriptors;
using Jint.Runtime.Descriptors.Specialized;
using Jint.Runtime.Interop.Reflection;

namespace Jint.Runtime.Interop;

/// <summary>
/// Wraps a CLR instance
/// </summary>
public class ObjectWrapper : ObjectInstance, IObjectWrapper, IEquatable<ObjectWrapper>
{
    internal readonly TypeDescriptor _typeDescriptor;
    private bool _lengthPropertyPending;

    /// <summary>
    /// Whether the host declared <see cref="Target"/>'s type immutable for the crossing
    /// (<see cref="Options.InteropOptions.ImmutableCrossingTypes"/>). Fixed for the wrapper's lifetime.
    /// </summary>
    private readonly bool _immutableCrossing;

    /// <summary>
    /// Memoized results of the dictionary-key lane, populated only while <see cref="_immutableCrossing"/> —
    /// the host's promise that the target's key set and values do not change is the whole warrant for it.
    /// <para>
    /// Deliberately a store of its own rather than the inherited <c>_properties</c>. That keeps every existing
    /// observable of the wrapper untouched: the memo is invisible to <see cref="GetOwnPropertyKeys"/> (which
    /// stays live from the target), never bumps <c>_propertiesVersion</c> so no unrelated inline cache is
    /// invalidated as keys are memoized, and stays unambiguously distinguishable from a descriptor a script
    /// actually defined — which is what lets a write evict exactly the memo and nothing else. It also cannot
    /// shadow <c>_properties</c>: a key is only memoized once that store has been shown not to hold it, and
    /// every path that can add one afterwards drops the memo first.
    /// </para>
    /// </summary>
    private PropertyDictionary? _crossingMemo;

    /// <summary>
    /// Whether this wrapper lists a key of its own beside its target's keys. Each such property's descriptor carries
    /// <see cref="PropertyDescriptor.ListedOnWrapper"/>, and a wrapper that has none pays this one test in
    /// <see cref="GetOwnPropertyKeys"/>. Never cleared: a deleted property takes its descriptor, and so its mark, with
    /// it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Three things are marked:
    /// <list type="bullet">
    /// <item>A property the script creates: a key no CLR member, element, entry or projection answered for when it was
    /// defined (<see cref="SetOwnProperty"/>).</item>
    /// <item>A projection the script redefines through <c>[[DefineOwnProperty]]</c>, which may have made it
    /// non-configurable, and <c>[[OwnPropertyKeys]]</c> must list every non-configurable own property
    /// (<see cref="DefineOwnProperty"/>).</item>
    /// <item>Every projection, once the wrapper is non-extensible, because <c>[[OwnPropertyKeys]]</c> must then list
    /// exactly the own properties <c>[[GetOwnProperty]]</c> answers (<see cref="PreventExtensions"/>).</item>
    /// </list>
    /// The projections are what the wrapper makes itself and its target does not report: the <c>length</c> forwarder,
    /// <c>toJSON</c>, <c>@@iterator</c>, <c>@@dispose</c> and <c>@@asyncDispose</c> (<see cref="IsProjection"/>).
    /// An untouched projection of an extensible wrapper stays unmarked and unlisted, so what that wrapper lists does
    /// not depend on which of them happened to be read.
    /// </para>
    /// <para>
    /// The mark is needed because <c>_properties</c> holds those beside entries the wrapper stores itself and never
    /// lists: the descriptor of every CLR member <see cref="GetOwnProperty(JsValue)"/> resolves, cached under
    /// whatever name the script spelled, and the projections while they are untouched. Nothing else tells them apart:
    /// a method and a script property are both plain <see cref="PropertyDescriptor"/>s. Asking the CLR side again at
    /// enumeration time would answer a different question, about now rather than about the moment of creation, and
    /// would get three cases wrong:
    /// <list type="bullet">
    /// <item>A projection the wrapper never rebuilds, if the script deleted it and then defined it again, is the
    /// script's. Those are <c>@@dispose</c>, <c>@@asyncDispose</c>, and a <c>length</c> forwarder no member of that
    /// name answers.</item>
    /// <item>A host's <c>DefineOwnPropertyUnchecked</c> store is not the script's.</item>
    /// <item>Under <c>PreferJsPrototypeMethods</c>, telling a callable from a getter on the prototype would mean running
    /// the getter.</item>
    /// </list>
    /// </para>
    /// <para>
    /// A flag in padding and a bit on the descriptor, rather than a list, because every CLR object that crosses into
    /// script gets a wrapper. A reference field would add 8 bytes to each, and a side table would cost each extended
    /// wrapper a dependent handle and a list, which every instance of a JS class extending a CLR type is.
    /// </para>
    /// </remarks>
    private bool _hasListedOwnKeys;

    /// <summary>
    /// Whether a <c>[[DefineOwnProperty]]</c> or a host <see cref="SetOwnProperty"/> has stored a property on this
    /// wrapper. Such a property outranks the dictionary entry of the same key, so the lanes that read a
    /// non-string-keyed dictionary by a number key have to ask <c>_properties</c> first - but only once something can
    /// be there to find. Never cleared; in padding, as <see cref="_hasListedOwnKeys"/> is.
    /// </summary>
    private bool _storesDefinedProperties;

    /// <summary>
    /// Which projections the script has taken over, so that the lanes that would make one from the CLR side leave it
    /// alone. <see cref="ProjectionTakeover.None"/> for nearly every wrapper, and read only on a <c>length</c> read or
    /// write, and where a projection or a member would be made again.
    /// </summary>
    /// <remarks>
    /// Without it a projection came back after the script took it over (sebastienros/jint#4528's follow-up). Two
    /// lanes did that. The <c>length</c> read and write lanes of a collection answered from <c>Count</c> without
    /// looking at the property the script stored, so <c>[[Get]]</c> disagreed with <c>[[GetOwnProperty]]</c>. And
    /// <see cref="GetOwnProperty(JsValue)"/> made <c>@@iterator</c> again, and resolved <c>toJSON</c> or an array's
    /// <c>Length</c> again, after the script deleted one from a non-extensible wrapper, which may not gain a property
    /// (https://tc39.es/ecma262/#sec-invariants-of-the-essential-internal-methods). A reflected member, such as a
    /// method, came back the same way (sebastienros/jint#4682). A byte in padding, as <see cref="_hasListedOwnKeys"/>
    /// is, and for the same reason.
    /// </remarks>
    private ProjectionTakeover _projectionTakeover;

    /// <summary>
    /// The projections the script has taken over on one wrapper; see <see cref="_projectionTakeover"/>.
    /// </summary>
    [Flags]
    private enum ProjectionTakeover : byte
    {
        None = 0,

        /// <summary>
        /// <c>length</c> is not the forwarder: the script redefined it, or deleted it from a non-extensible
        /// wrapper. Reads and writes reach the property that is there, or the prototype, and never <c>Count</c>.
        /// </summary>
        Length = 1,

        /// <summary>The <c>length</c> forwarder was deleted from a non-extensible wrapper.</summary>
        LengthDeleted = 2,

        /// <summary><c>toJSON</c> was deleted from a non-extensible wrapper.</summary>
        ToJsonDeleted = 4,

        /// <summary><c>@@iterator</c> was deleted from a non-extensible wrapper.</summary>
        IteratorDeleted = 8,

        /// <summary>
        /// A member resolved from the CLR type, such as a method, was deleted from a non-extensible wrapper. Its name
        /// is in <see cref="_membersDeletedWhileNonExtensible"/>.
        /// </summary>
        MemberDeleted = 16,
    }

    /// <summary>
    /// The names of the members the script deleted from a wrapper once it was non-extensible, which
    /// <see cref="GetOwnProperty(JsValue)"/> must therefore not resolve from the CLR type again.
    /// </summary>
    /// <remarks>
    /// A table beside the wrappers rather than a field on each, because every CLR object that crosses into script gets
    /// a wrapper and almost none is ever made non-extensible and then has a member deleted. Only a wrapper carrying
    /// <see cref="ProjectionTakeover.MemberDeleted"/> has an entry, so no other wrapper ever looks it up.
    /// </remarks>
    private static readonly ConditionalWeakTable<ObjectWrapper, HashSet<string>> _membersDeletedWhileNonExtensible = new();

    internal ObjectWrapper(
        Engine engine,
        object obj,
        Type? type = null)
        // Member access resolves against the wrapped CLR object, not ordinary own-property-then-prototype
        // lookup, so the prototype-method inline cache must skip this receiver and any object whose
        // prototype is a wrapper. See InternalTypes.ExoticGet. Stated through the internal constructor rather
        // than derived from the type: wrapping is hot enough that even a cached per-instance type lookup is
        // not worth paying for an answer that is fixed for the whole hierarchy.
        : base(engine, ObjectClass.Object, InternalTypes.Object | InternalTypes.ExoticGet)
    {
        Target = obj;
        ClrType = GetClrType(obj, type);
        _typeDescriptor = TypeDescriptor.Get(ClrType);

        // The promise is about instances, so it is the runtime type that is asked rather than the exposed
        // one: an object handed over under an interface view still is what it is. Costs one null check when
        // no host declared anything, and one memoized type probe when one did.
        _immutableCrossing = engine._immutableCrossingFilter?.Claims(obj.GetType()) == true;

        if (_typeDescriptor.LengthProperty is not null)
        {
            // the "length" forwarder (produced from Count or Length) is materialized lazily on first
            // own-property consultation: plain length reads are served by the ICollection fast path in
            // Get, so most wrappers never observe the descriptor itself
            _lengthPropertyPending = true;

            if (_typeDescriptor.IsArrayLike && engine.Options.Interop.AttachArrayPrototype)
            {
                // if we have array-like object, we can attach array prototype
                _prototype = engine.Intrinsics.Array.PrototypeObject;
            }
        }

        // The three members below are the only ones this constructor builds eagerly, and each is a function
        // of the realm this wrapper is being created in — the same realm ObjectInstance's constructor just
        // took this object's own prototype from, and the one ArrayLikeWrapper takes Array.prototype from a
        // few lines above. That is what an ObjectWrapper answers with: not a realm of its own, but whichever
        // one is running when it is built, which ShadowRealm.SetValue brackets deliberately (#3367).
        //
        // The public ClrFunction(Engine, string, …) constructor is the wrong one here, and not by accident:
        // it pins engine._originalIntrinsics so that a function a *host* wires up against an engine belongs
        // to the principal realm whatever was constructed since (#2893, HostClrFunctionRealmTests). Used
        // here it made these three principal-realm functions hanging off a shadow-realm object, so
        // `handle.Dispose instanceof Function` was true while `handle[Symbol.dispose] instanceof Function`
        // was false on the same object — every lazily resolved member reads engine.Realm at materialization
        // and was already right (#3365).
        var realm = engine.Realm;

        if (_typeDescriptor.IsDisposable)
        {
            SetProperty(GlobalSymbolRegistry.Dispose, new PropertyDescriptor(new ClrFunction(engine, realm, "dispose", static (thisObject, _) =>
            {
                ((thisObject as ObjectWrapper)?.Target as IDisposable)?.Dispose();
                return Undefined;
            }, 0), PropertyFlag.NonEnumerable));
        }

#if SUPPORTS_ASYNC_DISPOSE
        if (_typeDescriptor.IsAsyncDisposable)
        {
            SetProperty(GlobalSymbolRegistry.AsyncDispose, new PropertyDescriptor(new ClrFunction(engine, realm, "asyncDispose", (thisObject, _) =>
            {
                var target = ((thisObject as ObjectWrapper)?.Target as IAsyncDisposable)?.DisposeAsync();
                if (target is not null)
                {
                    return ConvertAwaitableToPromise(engine, target);
                }
                return Undefined;
            }, 0), PropertyFlag.NonEnumerable));
        }
#endif

        if (_typeDescriptor.ToJsonMethod is not null)
        {
            // Wrap the toJSON method in a ClrFunction with the expected signature for JSON.stringify
            var toJsonFunction = new ClrFunction(engine, realm, "toJSON", (thisObject, arguments) =>
            {
                var wrapper = thisObject as ObjectWrapper;
                if (wrapper is null)
                {
                    return Undefined;
                }

                try
                {
                    // Call the CLR toJSON method with no arguments (as expected by JSON.stringify)
                    var result = HostException.Invoke(engine, _typeDescriptor.ToJsonMethod, wrapper.Target, []);
                    return FromObject(engine, result);
                }
                catch (TargetInvocationException exception)
                {
                    HostException.EndCall(engine, exception);
                    return Undefined;
                }
            }, 0);

            // toJSON should be writable, configurable, and non-enumerable to match JavaScript standard
            // (e.g., Date.prototype.toJSON has these same flags)
            SetProperty("toJSON", new PropertyDescriptor(toJsonFunction, PropertyFlag.Writable | PropertyFlag.Configurable | PropertyFlag.NonEnumerable));
        }
    }

    /// <summary>
    /// Creates a new object wrapper for given object instance and exposed type.
    /// </summary>
    /// <remarks>
    /// Everything this projects is resolved from <paramref name="target"/>'s runtime type by reflection.
    /// Neither parameter can say so to the trimmer — <c>object</c> cannot carry
    /// <c>[DynamicallyAccessedMembers]</c> at all, and the optional <c>type</c> is a hint about which type
    /// to expose rather than a promise that its members survive.
    /// </remarks>
    [RequiresUnreferencedCode(CreateRequiresUnreferencedCodeMessage)]
    public static ObjectInstance Create(Engine engine, object target, Type? type = null) =>
        HostInterop.Instance.CreateObjectWrapper(engine, target, type);

    // One message for the public entry point and every HostInterop member behind it, so the analyzer
    // enforces the requirement along the whole chain instead of a suppression asserting it.
    internal const string CreateRequiresUnreferencedCodeMessage = "Members are resolved from target's runtime type by reflection and cannot be preserved by the trimmer from this signature; a removed one reads as undefined rather than as an error. Root the type, or project it through Engine.SetValue<T> / TypeReference.CreateTypeReference<T>, which annotate what they reflect over.";

    /// <summary>
    /// The reflection body of <see cref="Create"/>, reached only through
    /// <see cref="ReflectionHostInterop.CreateObjectWrapper"/>.
    /// </summary>
    [RequiresUnreferencedCode(CreateRequiresUnreferencedCodeMessage)]
    internal static ObjectInstance CreateWithReflection(Engine engine, object target, Type? type)
    {
        if (target == null)
        {
            Throw.ArgumentNullException(nameof(target));
        }

        // A declared object names nothing about the target, and System.Text.Json's JsonNode nothing a JsonObject or a
        // JsonArray is to script, so either is exposed as the runtime type - which GetClrType, and so the wrapper's
        // ClrType, already says. Wrapping a List<int> typed object as object took the non-generic list view, whose
        // writes handed the list a script value it refused.
        if (type is null || type == typeof(object) || SystemTextJsonNodes.IsJsonNode(type))
        {
            type = target.GetType();
        }

        var resolution = ResolveExposure(type);
        var listViewAllowed = true;

        // A declared type that is not an explicit list contract may not pick the view of a list whose runtime type
        // is something else (#4524): a JObject typed JToken or JContainer is the keyed object it is as JObject, one
        // typed IDictionary<string, JToken> keeps that exposure without a list view, and a JArray typed JToken is the
        // list it is as JArray. ExposureResolution says which declared types may defer. One that cannot pays a flag
        // test, and one crossing as its own type a reference comparison more. A target that is no IList is asked
        // about only under a declared collection, whose view a generic-only entry list would otherwise take.
        if (resolution.RuntimeTypeMayDecide)
        {
            var runtimeType = target.GetType();
            if (!ReferenceEquals(runtimeType, type) && (target is IList || resolution.NonListTargetsMayDefer))
            {
                if (!resolution.TryGetMemoized(runtimeType, out var exposure))
                {
                    exposure = resolution.Decide(runtimeType, TypeDescriptor.Get(runtimeType));
                }

                if (exposure == DeclaredTypeExposure.Runtime)
                {
                    type = runtimeType;
                    resolution = ResolveExposure(type);
                }
                else if (exposure == DeclaredTypeExposure.DeclaredWithoutListView)
                {
                    listViewAllowed = false;
                }
            }
        }

        if (listViewAllowed && TryBuildArrayLikeWrapper(engine, target, type, resolution.Factory, out var wrapper))
        {
            return wrapper;
        }

        return new ObjectWrapper(engine, target, type);
    }

    private static readonly ConcurrentDictionary<Type, ExposureResolution> _exposureResolution = new();

    /// <summary>
    /// What wrapping a target under <paramref name="type"/> needs resolved once: the array-like view factory, and
    /// whether the target's runtime type may decide the exposure instead.
    /// </summary>
    /// <remarks>
    /// Resolved once per exposed type: reflection (interface scan + generic instantiation + Activator) runs only on
    /// the first sighting, every later wrapper creation is a dictionary read. Deliberately not GetOrAdd with a
    /// lambda: a lambda parameter carries no [DynamicallyAccessedMembers], so <paramref name="type"/>'s annotation
    /// is lost at the closure boundary and the interface scan inside reads as unannotated in every trimming build.
    /// </remarks>
    internal static ExposureResolution ResolveExposure(
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.Interfaces | DynamicallyAccessedMemberTypes.PublicMethods | DynamicallyAccessedMemberTypes.PublicProperties)] Type type)
    {
        if (_exposureResolution.TryGetValue(type, out var resolution))
        {
            return resolution;
        }

        var descriptor = TypeDescriptor.Get(type);
        ArrayLikeWrapperFactory? factory;
        if (descriptor.IsAddressedByKeyOnly)
        {
            // a dictionary whose list holds its entries (JObject's JProperty nodes) is an object to script,
            // not a view of that list: no factory is built, and the IList fallback below is not taken (#4501)
            factory = NoArrayLikeViewFactory.Instance;
        }
        else
        {
            try
            {
                var factoryType = ResolveArrayLikeWrapperFactoryType(type);
                factory = factoryType is null ? null : (ArrayLikeWrapperFactory) Activator.CreateInstance(factoryType)!;
            }
            catch (Exception e) when (IsMissingGenericInstantiation(e))
            {
                // no typed factory on this runtime; the caller degrades to the non-generic ListWrapper,
                // or to a plain ObjectWrapper when the target is not even an IList
                factory = null;
            }
        }

        // GetOrAdd's value overload rather than TryAdd, so that a race still hands every caller the
        // same resolution the dictionary holds - which is what the factory overload guaranteed.
        return _exposureResolution.GetOrAdd(type, new ExposureResolution(type, descriptor, factory));
    }

    /// <summary>
    /// Whether <paramref name="wrapper"/> is what wrapping its target under <paramref name="exposedType"/> builds,
    /// although its <see cref="ClrType"/> is another type: the runtime type that exposure defers to (#4524).
    /// </summary>
    /// <remarks>
    /// The identity caches match a wrapper to the type its target is crossing as, and for a deferring exposure that
    /// is not the wrapper's own type. Asked only once a cached wrapper's type has already differed, so an ordinary
    /// lookup never reaches it.
    /// </remarks>
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static bool IsDeferredExposureOf(ObjectWrapper wrapper, Type exposedType)
    {
        var runtimeType = wrapper.ClrType;
        if (!ReferenceEquals(runtimeType, wrapper.Target.GetType()))
        {
            return false;
        }

        if (!_exposureResolution.TryGetValue(exposedType, out var resolution))
        {
            // JsonNode is never resolved: CreateWithReflection exposes every node as its runtime type
            return SystemTextJsonNodes.IsJsonNode(exposedType);
        }

        if (!resolution.RuntimeTypeMayDecide
            || (wrapper.Target is not IList && !resolution.NonListTargetsMayDefer))
        {
            return false;
        }

        if (!resolution.TryGetMemoized(runtimeType, out var exposure))
        {
            // the wrapper's own descriptor is the runtime type's, which is what Decide reads
            exposure = resolution.Decide(runtimeType, wrapper._typeDescriptor);
        }

        return exposure == DeclaredTypeExposure.Runtime;
    }

    private static bool TryBuildArrayLikeWrapper(
        Engine engine,
        object target,
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.Interfaces | DynamicallyAccessedMemberTypes.PublicMethods | DynamicallyAccessedMemberTypes.PublicProperties)] Type type,
        ArrayLikeWrapperFactory? factory,
        [NotNullWhen(true)] out ArrayLikeWrapper? result)
    {
        result = null;

        // IsInstanceOfType is what keeps the factory's cast honest. Every factory casts the target to the
        // contract the exposed type named - (T[]), (IList<T>), (IReadOnlyList<T>) - and until the exposed
        // type itself was considered (#3421) a factory could only be found by scanning the target's own
        // interface set, so the cast could not fail. A host is free to hand Create a type its target does
        // not implement, and that exposure keeps the answer it has always had rather than becoming an
        // InvalidCastException out of a wrapper creation.
        if (factory is not null && type.IsInstanceOfType(target))
        {
            // null from NoArrayLikeViewFactory, and the caller wraps the target as an ordinary object
            result = factory.Create(engine, target, type);
        }
        else if (target is IList list)
        {
            // least specific
            result = new ListWrapper(engine, list, type);
        }
        else if (engine.Options.Interop.EnumerableConversion == EnumerableConversionMode.Snapshot
                 && target is IEnumerable enumerable
                 && target is not string)
        {
            // Everything above had a count and an indexer to build a view from. A sequence that has neither -
            // a LINQ iterator, a generator method's result - can only be given one by enumerating it, which
            // the host has to ask for because it is eager and one-shot (#2987). Deliberately narrow: the type
            // descriptor must report neither array-like nor dictionary, so an ICollection<T> such as
            // HashSet<T> keeps its live exposure and a Dictionary<K, V> is not mistaken for a sequence of
            // pairs merely because it enumerates as one.
            var descriptor = TypeDescriptor.Get(type);
            if (!descriptor.IsArrayLike && !descriptor.IsDictionary)
            {
                result = ResolveEnumerableSnapshotFactory(type).Create(engine, enumerable);
            }
        }

        return result is not null;
    }

    /// <summary>
    /// The closed factory type for <paramref name="t"/>, or <see langword="null"/> when it is not array-like.
    /// Split out of the resolution above so that the instantiation and the activation sit under one
    /// <c>try</c>: both are ways of asking for a generic instantiation, and either can be the one a runtime
    /// declines.
    /// </summary>
    [UnconditionalSuppressMessage("AotAnalysis", "IL3050:RequiresDynamicCode",
        Justification = "The sole caller wraps this call and the activation of its result in a catch that " +
                        "degrades to the non-generic ListWrapper, or to a plain ObjectWrapper when the target " +
                        "is not an IList. Jint.AotExample's List<int>, int[] and IReadOnlyList<double> probes " +
                        "assert the degraded answers on a published native binary, so a runtime with no code " +
                        "for the instantiation is handled rather than merely tolerated. See " +
                        "IsMissingGenericInstantiation.")]
    [UnconditionalSuppressMessage("Trimming", "IL2055:MakeGenericType",
        Justification = "The three factories are Jint's own internal sealed types, so the only instantiation a " +
                        "trimmer can remove is one over an element type it also removed; Activator.CreateInstance " +
                        "then raises MissingMethodException, which the same catch degrades. See " +
                        "IsMissingGenericInstantiation.")]
    [return: DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)]
    private static Type? ResolveArrayLikeWrapperFactoryType(
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.Interfaces)] Type t)
    {
        // single-rank zero-based CLR arrays (T[]) get a fixed-size live wrapper; T[] implements
        // IList<T> and would otherwise flow into GenericListWrapper<T> below, whose growth paths
        // call IList<T>.Add and would leak NotSupportedException from the underlying array.
        // IsSZArray intentionally excludes multi-rank (T[,]) and non-zero-based (T[*]) arrays, which keep
        // their previous handling.
        if (t.IsSZArray && t.GetElementType() is { } elementType)
        {
            return typeof(ArrayWrapperFactory<>).MakeGenericType(elementType);
        }

        // The exposed type itself, ahead of its interfaces. An interface is not among its own
        // GetInterfaces() - typeof(IList<int>) yields ICollection<int>, IEnumerable<int> and IEnumerable,
        // and never IList<int> - so exposing a collection *as* one of the two contracts this method is
        // written to recognize found nothing at all, and the caller fell back to a wrapper the exposure had
        // not named: a plain ObjectWrapper for a target that is not an IList, and a target-writable
        // ListWrapper for one that is. Both are exposures a WrapObjectDelegate writes and the member lane
        // produces for a declared IList<T> / IReadOnlyList<T> property (#3421).
        var ownContract = TypedFactoryTypeFor(t);
        if (ownContract is not null)
        {
            return ownContract;
        }

        // check for generic interfaces
        foreach (var i in t.GetInterfaces())
        {
            var factoryType = TypedFactoryTypeFor(i);
            if (factoryType is not null)
            {
                return factoryType;
            }
        }

        return null;
    }

    /// <summary>
    /// The closed factory type for one contract, or <see langword="null"/> when it names neither of the two
    /// the typed wrappers are written for. Shared by the exposed type and its interfaces, which is what
    /// makes the two answer identically.
    /// </summary>
    [UnconditionalSuppressMessage("AotAnalysis", "IL3050:RequiresDynamicCode",
        Justification = "Reached only from ResolveArrayLikeWrapperFactoryType, whose caller wraps it and the " +
                        "activation of its result in a catch that degrades. See IsMissingGenericInstantiation.")]
    [UnconditionalSuppressMessage("Trimming", "IL2055:MakeGenericType",
        Justification = "The two factories are Jint's own internal sealed types, so the only instantiation a " +
                        "trimmer can remove is one over an element type it also removed; Activator.CreateInstance " +
                        "then raises MissingMethodException, which the caller's catch degrades.")]
    [return: DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)]
    private static Type? TypedFactoryTypeFor(Type contract)
    {
        if (!contract.IsGenericType)
        {
            return null;
        }

        var definition = contract.GetGenericTypeDefinition();

        if (definition == typeof(IList<>))
        {
            return typeof(GenericListWrapperFactory<>).MakeGenericType(contract.GenericTypeArguments[0]);
        }

        if (definition == typeof(IReadOnlyList<>))
        {
            return typeof(ReadOnlyListWrapperFactory<>).MakeGenericType(contract.GenericTypeArguments[0]);
        }

        return null;
    }

    /// <summary>
    /// Whether <paramref name="e"/> is a runtime refusing to produce a generic instantiation it was not
    /// built with, which is the one failure the typed-factory sites above are allowed to degrade from.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <see cref="MissingMethodException"/> is the trimmed-assembly case the original <c>catch</c> was
    /// written for: the closed factory survived but its constructor did not. It never fired on the runtime
    /// that actually needs it. Native AOT shares one canonical body across every reference-type argument,
    /// so <c>GenericListWrapperFactory&lt;string&gt;</c> works while <c>GenericListWrapperFactory&lt;int&gt;</c>
    /// needs native code only a compile-time sighting would have produced — and asking for it raises
    /// <see cref="NotSupportedException"/> ("is missing native code or metadata"), which walked straight past
    /// a <c>catch (MissingMethodException)</c> and into script (#3299).
    /// </para>
    /// <para>
    /// Neither exception can mean anything else at these two sites, which is what makes catching them safe:
    /// the argument is a type that already crossed into the engine, the factories are Jint's own internal
    /// sealed types, and each has a public parameterless constructor that does nothing. Anything a factory's
    /// constructor could itself throw arrives wrapped in a <see cref="TargetInvocationException"/> and is not
    /// caught here. This is deliberately not applied to <c>MethodInfoFunction.ResolveMethod</c> or to
    /// <c>DefaultTypeConverter.GetFromResultMethod</c>, where there is no non-generic answer to degrade to
    /// and swallowing the failure would produce a wrong result rather than a slower one.
    /// </para>
    /// </remarks>
    private static bool IsMissingGenericInstantiation(Exception e)
        => e is NotSupportedException or MissingMethodException;

    private static readonly ConcurrentDictionary<Type, EnumerableSnapshotFactory> _enumerableSnapshotResolution = new();

    [UnconditionalSuppressMessage("AotAnalysis", "IL3050:RequiresDynamicCode",
        Justification = "MakeGenericType and the activation beside it are both under a catch that degrades to " +
                        "ObjectEnumerableSnapshotFactory when the runtime has no code for the instantiation, and " +
                        "Jint.AotExample's IEnumerable<int> snapshot probe asserts that degraded answer on a " +
                        "published native binary. See IsMissingGenericInstantiation.")]
    [UnconditionalSuppressMessage("Trimming", "IL2055:MakeGenericType",
        Justification = "EnumerableSnapshotFactory<> is Jint's own internal sealed type, so the only instantiation " +
                        "a trimmer can remove is one over an element type it also removed; Activator.CreateInstance " +
                        "then raises MissingMethodException, which the same catch degrades. See " +
                        "IsMissingGenericInstantiation.")]
    private static EnumerableSnapshotFactory ResolveEnumerableSnapshotFactory(
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.Interfaces)] Type type)
    {
        // resolved out of the lambda for the reason ResolveExposure's is: an annotated Type does
        // not survive the closure boundary, so the interface scan below read as unannotated.
        if (_enumerableSnapshotResolution.TryGetValue(type, out var cached))
        {
            return cached;
        }

        EnumerableSnapshotFactory factory = ObjectEnumerableSnapshotFactory.Instance;
        foreach (var i in type.GetInterfaces())
        {
            if (i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IEnumerable<>))
            {
                try
                {
                    var factoryType = typeof(EnumerableSnapshotFactory<>).MakeGenericType(i.GenericTypeArguments[0]);
                    factory = (EnumerableSnapshotFactory) Activator.CreateInstance(factoryType)!;
                }
                catch (Exception e) when (IsMissingGenericInstantiation(e))
                {
                    // trimmed, or Native AOT with no code for this instantiation: snapshot as
                    // objects instead. See IsMissingGenericInstantiation for why both exceptions.
                }

                // a type implementing IEnumerable<T> more than once takes the first one, the same arbitrary
                // choice every other interface scan on this path makes
                break;
            }
        }

        // GetOrAdd's value overload rather than TryAdd, so that a race still hands every caller the same
        // factory the dictionary holds - which is what the factory overload guaranteed.
        return _enumerableSnapshotResolution.GetOrAdd(type, factory);
    }

    public object Target { get; }
    public Type ClrType { get; }

    internal bool IsArrayLike => _typeDescriptor.IsArrayLike;

    /// <summary>
    /// Whether reading indices <c>0..length-1</c> off this wrapper produces the target's elements.
    /// </summary>
    /// <remarks>
    /// <see cref="TypeDescriptor.IsArrayLike"/> answers the weaker question of whether the target has a
    /// <c>Count</c>, and <see cref="ICollection"/>, <see cref="ICollection{T}"/> and
    /// <see cref="IReadOnlyCollection{T}"/> are all count-and-enumerate contracts with no index in them:
    /// <see cref="Queue{T}"/>, <see cref="Stack{T}"/>, <see cref="LinkedList{T}"/> and
    /// <see cref="HashSet{T}"/> are every one of them array-like with no element at index 0. An indexed lane
    /// must gate on this rather than on array-likeness (#3302). A list addressed by its keys alone, such as
    /// Newtonsoft's <c>JObject</c>, has none either, although its target is an <see cref="IList"/> (#4501).
    /// </remarks>
    internal virtual bool HasIndexedElements
        => (_typeDescriptor.IsIntegerIndexed || (Target is IList && !_typeDescriptor.IsAddressedByKeyOnly)) && IndexedElementsExposed;

    /// <summary>
    /// Whether the host's <see cref="TypeResolver.MemberFilter"/> admits the indexer an indexed lane would
    /// reach <see cref="Target"/>'s elements through. A filter that hides a member hides it from every lane,
    /// and an element lane that answers from a view rather than from a resolved accessor is the one place
    /// that has to ask on its own behalf (#3558).
    /// </summary>
    private protected bool IndexedElementsExposed
        => _engine.Options.Interop.TypeResolver.ExposesIndexedElements(_engine, ClrType, _typeDescriptor.IntegerIndexerProperty);

    // A wrapper's Symbol.iterator is never the array iterator — it enumerates the CLR target — so the
    // index-reading fast path this enables (array destructuring) is indistinguishable from running that
    // iterator only where index reads reproduce what enumeration yields. For a countable but non-indexable
    // collection they do not: [...queue] yields the elements while every index reads undefined. Nor do they
    // once %ArrayIteratorPrototype%.next is replaced: the iterator inherits it, so every other lane over the
    // wrapper calls the replacement (sebastienros/jint#4418). Until a script touches one, that is one byte test. Nor
    // once a script has given the wrapper a Symbol.iterator of its own, which GetIterator reads and calls
    // (sebastienros/jint#4427); until anything has stored a symbol on the wrapper, or a value with it as a weak key,
    // that is one null test. It reads no @@iterator, so it hands the caller's GetIterator nothing.
    internal override bool HasOriginalIterator(out JsValue? iteratorMethod)
    {
        iteratorMethod = null;
        return IsArrayLike
               && HasIndexedElements
               && (_symbols is null || OwnIteratorIsMaterialized())
               && (!_engine._arrayIteratorNextMayBeReplaced || _engine.Realm.Intrinsics.Array.PrototypeObject.ArrayIteratorsStepNatively());
    }

    /// <summary>
    /// Whether the <c>@@iterator</c> GetIterator (https://tc39.es/ecma262/#sec-getiterator) would read off this wrapper
    /// is the one <see cref="GetOwnProperty(JsValue)"/> materializes: none is stored, so the read would materialize it,
    /// or a data property holds a function over <see cref="Iterator"/>, which enumerates whatever wrapper it is called
    /// on. An accessor answers false without being run, so its getter runs once, in the caller's GetIterator
    /// (sebastienros/jint#4427).
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private bool OwnIteratorIsMaterialized()
    {
        if (!_symbols!.TryGetValue(GlobalSymbolRegistry.Iterator, out var descriptor))
        {
            // unless it was deleted from a non-extensible wrapper, when the read reaches the prototype instead
            return (_projectionTakeover & ProjectionTakeover.IteratorDeleted) == ProjectionTakeover.None;
        }

        return !descriptor.IsAccessorDescriptor()
               && descriptor.Value is ClrFunction function
               && ReferenceEquals(function._func, _iteratorFunction);
    }

    internal override bool IsIntegerIndexedArray => _typeDescriptor.IsIntegerIndexed;

    /// <summary>
    /// What a property key names on a wrapped indexed collection. Every element lane is keyed on the
    /// <em>index</em> rather than on how script spelled it: <c>x[3]</c> and <c>x["3"]</c> are one property
    /// key, because <see href="https://tc39.es/ecma262/#sec-topropertykey">ToPropertyKey</see> turns both
    /// into the String <c>"3"</c>. Answering the two spellings from different lanes is answering one
    /// question twice, and the lane that used to serve the string spelling was the reflected indexer, which
    /// reaches the collection with whatever index it parses out of the key (#3384).
    /// </summary>
    /// <remarks>
    /// It lives on the base class rather than on <see cref="ArrayLikeWrapper"/> because a plain wrapper over
    /// a bounded collection asks the same question of the same keys — it simply has no array-like view to
    /// answer it (#3422). A second definition of "index-shaped key" is the thing that would drift.
    /// </remarks>
    private protected enum ElementKey
    {
        /// <summary>Not a position: a member name, a symbol, a fractional number, or any string key of a dictionary-shaped target.</summary>
        None,

        /// <summary>A position the target could address. May be at or past the collection's current count.</summary>
        Position,

        /// <summary>Index-shaped but never a position: negative, non-canonical (<c>"08"</c>, <c>"+3"</c>), or past what the target can address.</summary>
        OutOfBand,
    }

    /// <summary>
    /// The highest position an element lane will address, one below <see cref="int.MaxValue"/> so that
    /// growing to <c>index + 1</c> cannot overflow.
    /// </summary>
    private protected const int MaxPosition = int.MaxValue - 1;

    private protected ElementKey ClassifyElementKey(JsValue property, out int index)
    {
        index = 0;

        if (property is JsNumber number)
        {
            var value = number._value;
            if (!TypeConverter.IsIntegralNumber(value))
            {
                return ElementKey.None;
            }

            if (value < 0 || value > MaxPosition)
            {
                return ElementKey.OutOfBand;
            }

            index = (int) value;
            return ElementKey.Position;
        }

        // a symbol names no position, and a dictionary-shaped target (both IDictionary<string,_> and a list of
        // its values) answers a string key from its own keys rather than by index
        if (property is not JsString jsString || _typeDescriptor.IsDictionary)
        {
            return ElementKey.None;
        }

        var member = jsString.ToString();
        var parsed = ArrayInstance.ParseArrayIndex(member);
        if (parsed != uint.MaxValue)
        {
            if (parsed > MaxPosition)
            {
                return ElementKey.OutOfBand;
            }

            index = (int) parsed;
            return ElementKey.Position;
        }

        // One character rules out every ordinary member name that reaches a wrapper — "length", "Count",
        // "push" — which would otherwise pay a whole long.TryParse only to be rejected by it.
        if (member.Length == 0 || !IsIntegerShapedStart(member[0]))
        {
            return ElementKey.None;
        }

        // an integer-shaped but non-canonical key ("-1", "08") is not a position either, and must not fall
        // through to the reflected indexer, which parses one out of it and reaches the collection with an
        // index the collection rejects
        return long.TryParse(member, NumberStyles.Integer, CultureInfo.InvariantCulture, out _)
            ? ElementKey.OutOfBand
            : ElementKey.None;
    }

    /// <summary>
    /// Whether <paramref name="c"/> can begin something <see cref="NumberStyles.Integer"/> parses: a digit,
    /// a sign, or the leading white space it tolerates.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsIntegerShapedStart(char c)
        => (uint) (c - '0') <= 9 || c == '-' || c == '+' || char.IsWhiteSpace(c);

    /// <summary>
    /// Whether <paramref name="property"/> spells a position <see cref="Target"/> cannot address, resolving
    /// the member lane itself. For callers that have already resolved it, see the overload below.
    /// </summary>
    private bool IsUnaddressablePosition(JsValue property)
    {
        if (!_typeDescriptor.IsArrayLike)
        {
            return false;
        }

        var key = ClassifyElementKey(property, out var index);
        return key != ElementKey.None
               && IsUnaddressablePosition(key, index, ResolveMemberAccessor(property.ToString(), MemberResolutionRequirement.None));
    }

    /// <summary>
    /// Whether <paramref name="property"/> spells a position <see cref="Target"/> cannot address, on a
    /// wrapper whose element lane is <paramref name="accessor"/>.
    /// </summary>
    /// <remarks>
    /// Two facts have to hold at once and neither is enough alone. The target must be <em>bounded</em>:
    /// <see cref="TypeDescriptor.IsArrayLike"/> means it has a <c>Count</c> and is not a dictionary, and a
    /// dictionary is exactly where a key outside what it holds is a legitimate add — <c>d[99] = "x"</c> on a
    /// <c>Dictionary&lt;int, string&gt;</c> must keep working. And the member being resolved must be an
    /// indexer keyed by an integer, so that a string-keyed indexer on an array-like target — a
    /// <c>NameValueCollection</c> asked for <c>x["3"]</c> — goes on answering for its own key.
    /// </remarks>
    private bool IsUnaddressablePosition(JsValue property, ReflectionAccessor accessor)
    {
        if (!_typeDescriptor.IsArrayLike)
        {
            return false;
        }

        var key = ClassifyElementKey(property, out var index);
        return key != ElementKey.None && IsUnaddressablePosition(key, index, accessor);
    }

    private bool IsUnaddressablePosition(ElementKey key, int index, ReflectionAccessor accessor)
    {
        if (accessor is not IndexerAccessor indexer
            || !IsIntegerIndexParameter(indexer.FirstIndexParameter.ParameterType))
        {
            return false;
        }

        // a negative, non-canonical or unaddressable index is a position no collection can hold, so it
        // needs no count read to be refused
        return key == ElementKey.OutOfBand
               || (TryGetTargetCount(out var count) && (uint) index >= (uint) count);
    }

    /// <summary>
    /// Whether an indexer parameter of this type addresses a position. Anything else — a
    /// <see cref="string"/>, an enum, a host key type — names something that is not one, and is none of the
    /// bound check's business.
    /// </summary>
    internal static bool IsIntegerIndexParameter(Type parameterType)
        => parameterType == typeof(int)
           || parameterType == typeof(long)
           || parameterType == typeof(short)
           || parameterType == typeof(sbyte)
           || parameterType == typeof(uint)
           || parameterType == typeof(ulong)
           || parameterType == typeof(ushort)
           || parameterType == typeof(byte);

    /// <summary>
    /// The number of positions <see cref="Target"/> currently has. Only ever asked of an array-like target,
    /// which is what says there is a count to read at all; <see langword="false"/> means it could not be
    /// read, and the caller then refuses nothing.
    /// </summary>
    private bool TryGetTargetCount(out int count)
    {
        if (Target is ICollection collection)
        {
            count = collection.Count;
            _engine.CheckAmortizedConstraintsAtHostBoundary();
            return true;
        }

        // ICollection<T> and IReadOnlyCollection<T> carry a Count with no non-generic ICollection behind it.
        if (ReadLengthProperty() is int length)
        {
            _engine.CheckAmortizedConstraintsAtHostBoundary();
            count = length;
            return true;
        }

        count = 0;
        return false;
    }

    public override bool Set(JsValue property, JsValue value, JsValue receiver)
    {
        // check if we can take shortcuts for empty object, no need to generate properties
        if (property is JsString stringKey)
        {
            var member = stringKey.ToString();

            // A write must never be answered from the memo afterwards. The host promised the target does
            // not change, so in principle nothing here can invalidate it - this is insurance for the host
            // that was wrong, not a licence to be, and it costs one probe on a path that is about to run
            // a CLR write anyway. Only the memo is dropped: _properties is untouched, so everything below
            // (the accessor fast path, freeze, an expando added by a previous extend) behaves exactly as
            // it did before the memo existed.
            _crossingMemo?.Remove(member);

            if (_lengthPropertyPending && string.Equals(member, "length", StringComparison.Ordinal))
            {
                MaterializeLengthProperty();
            }
            if (_properties is null || !_properties.ContainsKey(member))
            {
                // can try utilize fast path
                var accessor = ResolveMemberAccessor(member, MemberResolutionRequirement.Writable);

                if (IsUnaddressablePosition(property, accessor))
                {
                    // The indexer below takes the index straight to the collection, which is where the
                    // CLR's own ArgumentOutOfRangeException came from - invisible to a script try/catch and
                    // to a host catch (JavaScriptException) alike. There is no position to write to, so the
                    // answer owed is the ordinary [[Set]] refusal: silent outside strict mode, a TypeError
                    // inside it (#3422).
                    return false;
                }

                if (ReferenceEquals(accessor, ConstantValueAccessor.NullAccessor))
                {
                    // The writable-filtered resolution answers with the same NullAccessor for "no such
                    // member" and for "the member exists but nothing writable answers for it", so probe
                    // again without the requirement before treating this as an unknown name. A member
                    // that exists but cannot be written must behave like a non-writable ordinary
                    // property - [[Set]] returns false, which PutValue turns into a silent no-op in
                    // sloppy mode and a TypeError in strict mode - rather than being shadowed by a
                    // JS-side own property that hides the CLR member from every later read.
                    // https://tc39.es/ecma262/#sec-ordinarysetwithowndescriptor
                    // https://tc39.es/ecma262/#sec-putvalue
                    if (!ReferenceEquals(ResolveMemberAccessor(member, MemberResolutionRequirement.None), ConstantValueAccessor.NullAccessor))
                    {
                        return false;
                    }

                    if (_engine.Options.Interop.ThrowOnUnresolvedMember)
                    {
                        throw TypeResolver.CreateMissingMemberException(_engine, ClrType, member);
                    }

                    // there's no such property, but we can allow extending by calling base
                    // which will add properties, this allows for example JS class to extend a CLR type
                    return base.Set(property, value, receiver);
                }

                // CanPut logic
                if (!accessor.Writable || !_engine.Options.Interop.AllowWrite)
                {
                    // a name the dictionary cannot hold as a key resolves to an indexer that writes nothing
                    return accessor is IndexerAccessor { KeyCannotBeAnEntry: true }
                           && _engine.Options.Interop.AllowWrite
                           && SetKeyTheDictionaryCannotHold(property, member, value, receiver);
                }

                if (!Extensible)
                {
                    // object is frozen/sealed, cannot add new properties
                    return false;
                }

                // false when a dictionary refused the entry as read-only
                return accessor.SetValue(_engine, Target, member, value);
            }
        }
        else if (property is JsSymbol jsSymbol)
        {
            // symbol addition will never hit any known CLR object properties, so if write is allowed, allow writing symbols too
            if (_engine.Options.Interop.AllowWrite)
            {
                return base.Set(jsSymbol, value, receiver);
            }

            return false;
        }
        else if (ReferenceEquals(receiver, this) && _typeDescriptor.IsNonStringKeyedGenericDictionary && !StoresDefinedProperty(property))
        {
            // non-string-keyed CLR generic dictionary (e.g. Dictionary<TestModel, string>).
            // Matches the receiver gate in Get: when [[Set]] arrives via Proxy/Reflect.set with a
            // different receiver, fall through to the spec-compliant slow path instead of mutating
            // the underlying dict directly.
            if (!_engine.Options.Interop.AllowWrite || !Extensible)
            {
                return false;
            }

            var keyType = _typeDescriptor.GenericDictionaryKeyType!;
            var valueType = _typeDescriptor.GenericDictionaryValueType!;
            if (!TryConvertJsValueToDictionaryKey(property, keyType, out var clrKey)
                || !TryConvertJsValueToDictionaryValue(value, valueType, out var clrValue))
            {
                return false;
            }

            var written = _typeDescriptor.TrySetDictionaryValue(Target, clrKey!, clrValue);
            _engine.CheckAmortizedConstraintsAtHostBoundary();
            return written;
        }

        // A number key and its string spelling are one property key, and the lane below resolves the same
        // reflected indexer by member name - so the bound the string lane above just applied has to be
        // applied here too, before SetSlow reaches it (#3422).
        if (!property.IsSymbol() && IsUnaddressablePosition(property))
        {
            return false;
        }

        return SetSlow(property, value);
    }

    /// <summary>
    /// [[Set]] under <see cref="Options.InteropOptions.AllowWrite"/> for a name a non-string-keyed dictionary
    /// cannot hold as a key, such as <c>"expando"</c> on a <c>Dictionary&lt;int, string&gt;</c> (#4518). It
    /// cannot be an entry, so it is what a name the CLR type has no member for is on any wrapper: a property of
    /// the wrapper itself, through the ordinary algorithm
    /// (https://tc39.es/ecma262/#sec-ordinarysetwithowndescriptor). That is also what a symbol key is on the same
    /// wrapper, and what the name is on a dictionary that implements only the generic contract.
    /// </summary>
    /// <remarks>
    /// Two things differ from the <see cref="ConstantValueAccessor.NullAccessor"/> lane in <see cref="Set"/>.
    /// It is reached only under <c>AllowWrite</c>, so without it the write stays refused, as every write to a
    /// string-keyed dictionary is. And <see cref="Options.InteropOptions.ThrowOnUnresolvedMember"/> raises
    /// nothing, as it raises nothing for the same name's read on a dictionary.
    /// </remarks>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private bool SetKeyTheDictionaryCannotHold(JsValue property, string member, JsValue value, JsValue receiver)
    {
        // The writable-filtered resolution passes over a CLR member that cannot be written and lands on the
        // indexer, so ask again without the requirement, as the NullAccessor lane does: a member answering
        // the name (Count) refuses the write like a non-writable property would.
        var answering = ResolveMemberAccessor(member, MemberResolutionRequirement.None);
        if (answering is not IndexerAccessor { KeyCannotBeAnEntry: true }
            && !ReferenceEquals(answering, ConstantValueAccessor.NullAccessor))
        {
            return false;
        }

        return base.Set(property, value, receiver);
    }

    /// <summary>
    /// Resolves the accessor the write lane in <see cref="Set"/> consults, under the given
    /// <paramref name="requirement"/>. Falls back to the runtime type when the exposed type differs,
    /// mirroring <see cref="GetOwnProperty(JsValue, MemberResolutionRequirement, bool)"/>.
    /// </summary>
    private ReflectionAccessor ResolveMemberAccessor(string member, MemberResolutionRequirement requirement)
    {
        var typeResolver = _engine.Options.Interop.TypeResolver;
        var accessor = typeResolver.GetAccessor(_engine, ClrType, member, requirement, throwOnError: false);

        var actualType = Target.GetType();
        if (ClrType == actualType)
        {
            return accessor;
        }

        // When the declared type differs from the actual runtime type:
        // If only an indexer was found, check if the runtime type has a direct property/field/method
        // that should take precedence over the indexer
        if (accessor is IndexerAccessor)
        {
            var runtimeAccessor = typeResolver.GetAccessor(_engine, actualType, member, requirement, throwOnError: false);
            if (runtimeAccessor is not IndexerAccessor && runtimeAccessor != ConstantValueAccessor.NullAccessor)
            {
                accessor = runtimeAccessor;
            }
        }
        else if (ReferenceEquals(accessor, ConstantValueAccessor.NullAccessor))
        {
            accessor = typeResolver.GetAccessor(_engine, actualType, member, requirement, throwOnError: false);
        }

        return accessor;
    }

    private bool SetSlow(JsValue property, JsValue value)
    {
        if (!CanPut(property))
        {
            return false;
        }

        var ownDesc = GetOwnProperty(property);
        if (ownDesc is ReflectionDescriptor reflected)
        {
            // a read stores an indexer's descriptor here, and the dictionary behind it may refuse the write as
            // read-only, which the Value setter below cannot report (#4518)
            return reflected.TrySetValue(value);
        }

        ownDesc.Value = value;
        return true;
    }

    public override bool DefineOwnProperty(JsValue property, PropertyDescriptor desc)
    {
        // whatever this defines lands in _properties, which is consulted ahead of the dictionary lane from
        // here on, so the memo must not answer for it any more
        DropCrossingMemo();
        _storesDefinedProperties = true;

        if (_typeDescriptor.IsGenericDictionary && property.IsString() && !TryGetProperty(property, out _))
        {
            // For dictionary-backed objects, GetOwnProperty returns fresh descriptors that are not stored
            // in _properties. ValidateAndApplyPropertyDescriptor mutates descriptors in-place, so mutations
            // (e.g. from Object.freeze/seal) would be lost without pre-storing the descriptor.
            var current = GetOwnProperty(property);
            if (current != PropertyDescriptor.Undefined)
            {
                SetProperty(property, current);
            }
        }

        if (!base.DefineOwnProperty(property, desc))
        {
            return false;
        }

        ListIfProjection(property);
        return true;
    }

    /// <summary>
    /// Makes the wrapper non-extensible, after which it lists every property it projects among its own keys, and a
    /// collection view or a dictionary lists its members as well.
    /// </summary>
    /// <remarks>
    /// The projections are the <c>length</c> forwarder of a collection, <c>toJSON</c>, <c>Symbol.iterator</c>,
    /// <c>Symbol.dispose</c> and <c>Symbol.asyncDispose</c>. An extensible wrapper lists one only after the script
    /// redefines it, and an extensible view or dictionary lists only its contents, so <c>Object.freeze</c>,
    /// <c>Object.seal</c>, <c>Object.isFrozen</c> and <c>Object.isSealed</c> reach all of them.
    /// </remarks>
    public override bool PreventExtensions()
    {
        // https://tc39.es/ecma262/#sec-ordinarypreventextensions. A non-extensible object's [[OwnPropertyKeys]] must
        // list exactly the own properties its [[GetOwnProperty]] answers
        // (https://tc39.es/ecma262/#sec-invariants-of-the-essential-internal-methods), and SetIntegrityLevel and
        // TestIntegrityLevel read that list right after this returns. The lazy projections are made here, once, while
        // the wrapper is still the extensible one they belong to; a later call only marks what is stored, so it never
        // brings back a projection the script deleted from a non-extensible wrapper.
        var wasExtensible = Extensible;
        if (!base.PreventExtensions())
        {
            return false;
        }

        ListEveryProjection(materialize: wasExtensible);
        if (KeysAreContents)
        {
            // the members join the keys in GetOwnPropertyKeysWithListedOwnKeys
            _hasListedOwnKeys = true;
        }

        return true;
    }

    /// <summary>
    /// Whether the target's own keys are its contents rather than its members: a dictionary's entries, or a
    /// collection view's positions. A member of such a wrapper is non-enumerable, and is listed among its keys only
    /// once the wrapper is non-extensible.
    /// </summary>
    /// <remarks>
    /// <see cref="ArrayLikeWrapper"/> is the only type deriving from this one, which is what lets the exact type test
    /// stand for it: the JIT folds it to one method-table comparison.
    /// </remarks>
    private bool KeysAreContents => _typeDescriptor.IsDictionary || GetType() != typeof(ObjectWrapper);

    /// <summary>
    /// Whether <paramref name="property"/> names a property this wrapper projects itself, which its target does not
    /// report: the <c>length</c> forwarder, <c>toJSON</c>, <c>@@iterator</c>, <c>@@dispose</c> or
    /// <c>@@asyncDispose</c>.
    /// </summary>
    private bool IsProjection(JsValue property)
    {
        if (property is JsSymbol)
        {
            return (property == GlobalSymbolRegistry.Iterator && _typeDescriptor.Iterable)
                   || (property == GlobalSymbolRegistry.Dispose && _typeDescriptor.IsDisposable)
                   || (property == GlobalSymbolRegistry.AsyncDispose && _typeDescriptor.IsAsyncDisposable);
        }

        return property is JsString name
               && ((_typeDescriptor.LengthProperty is not null && CommonProperties.Length.Equals(name))
                   || (_typeDescriptor.ToJsonMethod is not null && string.Equals(name.ToString(), "toJSON", StringComparison.Ordinal)));
    }

    /// <summary>
    /// Lists the projection <paramref name="property"/> names, if it is one, after a <c>[[DefineOwnProperty]]</c> that
    /// succeeded on it. Out of line: <see cref="DefineOwnProperty"/> calls it for every key it defines, and only a
    /// projection's name gets past the first test.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private void ListIfProjection(JsValue property)
    {
        if (!IsProjection(property))
        {
            return;
        }

        if (TryGetProperty(property, out var stored))
        {
            if (CommonProperties.Length.Equals(property) && !IsLengthForwarder(stored))
            {
                // Of the projections only length has lanes that answer without asking what is stored: toJSON is read
                // like any member, and the symbols are only ever read from the store. A define that leaves the
                // forwarder's getter in place, which is what Object.freeze and Object.seal do, keeps those lanes:
                // the getter answers what they do.
                _projectionTakeover |= ProjectionTakeover.Length;
            }

            ListAsOwnKey(stored);
        }
    }

    /// <summary>
    /// Whether <paramref name="descriptor"/> is an accessor over the <c>length</c> forwarder's getter, which answers
    /// the count of whatever wrapper it is called on.
    /// </summary>
    private static bool IsLengthForwarder(PropertyDescriptor descriptor)
        => descriptor.IsAccessorDescriptor()
           && descriptor.Get is ClrFunction getter
           && ReferenceEquals(getter._func, _lengthFunction);

    /// <summary>
    /// The bit recording that <paramref name="property"/>, a projection this wrapper makes again on a read, was
    /// deleted from it; <see cref="ProjectionTakeover.None"/> for anything else.
    /// </summary>
    private ProjectionTakeover DeletedProjectionBit(JsValue property)
    {
        if (property is JsSymbol)
        {
            return property == GlobalSymbolRegistry.Iterator && _typeDescriptor.Iterable
                ? ProjectionTakeover.IteratorDeleted
                : ProjectionTakeover.None;
        }

        if (property is not JsString name)
        {
            return ProjectionTakeover.None;
        }

        if (_typeDescriptor.LengthProperty is not null && CommonProperties.Length.Equals(name))
        {
            return ProjectionTakeover.LengthDeleted;
        }

        return _typeDescriptor.ToJsonMethod is not null && string.Equals(name.ToString(), "toJSON", StringComparison.Ordinal)
            ? ProjectionTakeover.ToJsonDeleted
            : ProjectionTakeover.None;
    }

    /// <summary>
    /// Whether <paramref name="property"/> names a projection or a member the script deleted from this wrapper once it
    /// was non-extensible, which <see cref="GetOwnProperty(JsValue)"/> must therefore not make or resolve again.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private bool WasDeletedWhileNonExtensible(JsValue property)
    {
        var bit = DeletedProjectionBit(property);
        if (bit != ProjectionTakeover.None)
        {
            return (_projectionTakeover & bit) != ProjectionTakeover.None;
        }

        return (_projectionTakeover & ProjectionTakeover.MemberDeleted) != ProjectionTakeover.None
               && property is JsString name
               && _membersDeletedWhileNonExtensible.TryGetValue(this, out var names)
               && names.Contains(name.ToString());
    }

    /// <summary>
    /// Records what removing <paramref name="property"/> from the wrapper did to its projections and members. Called
    /// once the removal happened, by every lane that removes.
    /// </summary>
    /// <remarks>
    /// An extensible wrapper makes a deleted projection again on the next read, as it always has, and a deleted
    /// <c>length</c> reads the count again; a deleted member is resolved from the CLR type again. A non-extensible one
    /// may not gain a property (https://tc39.es/ecma262/#sec-invariants-of-the-essential-internal-methods), so it
    /// remembers which projection or member is gone, and a read reaches the prototype from then on. Nothing can define
    /// the name again on it, so the record is never cleared.
    /// </remarks>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private void NoteRemoved(JsValue property)
    {
        var bit = DeletedProjectionBit(property);
        if (bit == ProjectionTakeover.None)
        {
            if (!Extensible && property is JsString name)
            {
                NoteMemberRemoved(name.ToString());
            }

            return;
        }

        if (Extensible)
        {
            if (bit == ProjectionTakeover.LengthDeleted)
            {
                _projectionTakeover &= ~ProjectionTakeover.Length;
            }

            return;
        }

        _projectionTakeover |= bit;
        if (bit == ProjectionTakeover.LengthDeleted)
        {
            _projectionTakeover |= ProjectionTakeover.Length;
        }

        // a plain wrapper's target reports a toJSON method among its keys, which the listed lane leaves out from now
        // on; every projection of a non-extensible wrapper is listed already, so this is normally set
        _hasListedOwnKeys = true;
    }

    /// <summary>
    /// Records that <paramref name="member"/> was removed from this non-extensible wrapper, when the name is one
    /// <see cref="GetOwnProperty(JsValue)"/> would otherwise resolve from the CLR type again: a method, the only kind
    /// of member reported configurable, or a member the script had redefined.
    /// </summary>
    /// <remarks>
    /// A name the CLR type has no member for needs no record, nothing being there to resolve, and neither does an
    /// indexer's: what it answers for is an entry or an element, which the removal took from the target itself, or
    /// which the host may add back to it.
    /// </remarks>
    private void NoteMemberRemoved(string member)
    {
        var accessor = ResolveMemberAccessor(member, MemberResolutionRequirement.None);
        if (ReferenceEquals(accessor, ConstantValueAccessor.NullAccessor) || accessor is IndexerAccessor)
        {
            return;
        }

        _membersDeletedWhileNonExtensible.GetValue(this, static _ => new HashSet<string>(StringComparer.Ordinal)).Add(member);
        _projectionTakeover |= ProjectionTakeover.MemberDeleted;

        // a plain wrapper's target reports the member among its keys, which the listed lane leaves out from now on
        _hasListedOwnKeys = true;
    }

    /// <summary>
    /// Lists every projection this wrapper stores, first making the lazy ones (the <c>length</c> forwarder and
    /// <c>@@iterator</c>) when <paramref name="materialize"/> says the wrapper has only now stopped being extensible.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private void ListEveryProjection(bool materialize)
    {
        if (materialize)
        {
            if (_lengthPropertyPending)
            {
                MaterializeLengthProperty();
            }

            if (_typeDescriptor.Iterable && !TryGetProperty(GlobalSymbolRegistry.Iterator, out _))
            {
                // the read materializes it, as it would have on any later read
                GetOwnProperty(GlobalSymbolRegistry.Iterator);
            }
        }

        if (_typeDescriptor.LengthProperty is not null)
        {
            ListIfStored(CommonProperties.Length);
        }

        if (_typeDescriptor.ToJsonMethod is not null)
        {
            ListIfStored(JsString.Create("toJSON"));
        }

        if (_typeDescriptor.Iterable)
        {
            ListIfStored(GlobalSymbolRegistry.Iterator);
        }

        if (_typeDescriptor.IsDisposable)
        {
            ListIfStored(GlobalSymbolRegistry.Dispose);
        }

        if (_typeDescriptor.IsAsyncDisposable)
        {
            ListIfStored(GlobalSymbolRegistry.AsyncDispose);
        }
    }

    private void ListIfStored(JsValue property)
    {
        if (TryGetProperty(property, out var stored))
        {
            ListAsOwnKey(stored);
        }
    }

    private void ListAsOwnKey(PropertyDescriptor descriptor)
    {
        descriptor._flags |= PropertyDescriptor.ListedOnWrapper;
        _hasListedOwnKeys = true;
    }

    public override object ToObject() => Target;

    protected internal override void SetOwnProperty(JsValue property, PropertyDescriptor desc)
    {
        // same reason as DefineOwnProperty: a descriptor in _properties outranks the memo from now on
        DropCrossingMemo();
        _storesDefinedProperties = true;

        // ValidateAndApplyPropertyDescriptor stores through here for two things: a property GetOwnProperty did not
        // answer, which it is creating, and one it did, which a redefinition replaces (data to accessor and back, or an
        // accessor given a new get or set, which arrives as a copy). Only the first is a key of the script's own, so
        // only a creation is marked here. A replacement keeps whatever the entry it replaces was: the script's stays the
        // script's, because the copy constructors carry the attributes and nothing else; a listed projection stays
        // listed; and a CLR member, element or entry stays the wrapper's. Each of those is stored before anything can
        // redefine it: GetOwnProperty caches a member it resolves, DefineOwnProperty stores a dictionary entry first,
        // and a projection is stored when it is made, all through SetProperty, which never reaches here. A projection
        // the script redefines is listed by DefineOwnProperty once the redefinition succeeds, whichever way it was
        // applied: in place, or through a replacement stored here.
        if (TryGetProperty(property, out var current))
        {
            desc._flags |= current._flags & PropertyDescriptor.ListedOnWrapper;
        }
        else
        {
            desc._flags |= PropertyDescriptor.ListedOnWrapper;
            _hasListedOwnKeys = true;
        }

        base.SetOwnProperty(property, desc);
    }

    /// <summary>
    /// Deletes the property as an ordinary object does, and refuses an entry the wrapped dictionary will not remove.
    /// </summary>
    public override bool Delete(JsValue property)
    {
        // https://tc39.es/ecma262/#sec-ordinarydelete, except that an entry a read-only dictionary refuses to
        // remove is refused rather than reported deleted
        var descriptor = GetOwnProperty(property);
        if (ReferenceEquals(descriptor, PropertyDescriptor.Undefined))
        {
            return true;
        }

        // ObjectInstance.Delete calls RemoveOwnProperty virtually. This calls its body directly, which skips
        // nothing because RemoveOwnProperty is sealed here, and the body can report a refusal.
        return descriptor.Configurable && RemoveOwnPropertyUnlessRefused(property);
    }

    /// <summary>
    /// Removes the property, and under <see cref="Options.InteropOptions.AllowWrite"/> the dictionary entry it
    /// names. Nothing is removed when the dictionary holds the entry and refuses to remove it.
    /// </summary>
    /// <remarks>
    /// Sealed so that <see cref="Delete"/> may call the body directly: no subclass outside the assembly can
    /// exist, the constructor being internal, and none inside it overrides this.
    /// </remarks>
    public sealed override void RemoveOwnProperty(JsValue property) => RemoveOwnPropertyUnlessRefused(property);

    /// <summary>
    /// <see cref="RemoveOwnProperty"/>, answering <see langword="false"/>, with nothing removed, when the
    /// dictionary holds the entry and refuses to remove it.
    /// </summary>
    private bool RemoveOwnPropertyUnlessRefused(JsValue property)
    {
        ForgetResolvedProperty(property);

        if (_engine.Options.Interop.AllowWrite)
        {
            if (property is JsString jsString && _typeDescriptor.IsStringKeyedGenericDictionary)
            {
                if (!RemoveEntryUnlessRefused(jsString.ToString()))
                {
                    return false;
                }
            }
            else if (property is JsString name && _typeDescriptor.IsNonStringKeyedGenericDictionary)
            {
                // "5" on a Dictionary<int, T> names the entry GetOwnProperty describes, so it is the entry that goes
                if (TryGetEntryKey(ResolveMemberAccessor(name.ToString(), MemberResolutionRequirement.None), out var entryKey)
                    && !RemoveEntryUnlessRefused(entryKey))
                {
                    return false;
                }
            }
            else if (!property.IsString()
                && !property.IsSymbol()
                && _typeDescriptor.IsNonStringKeyedGenericDictionary
                && TryConvertJsValueToDictionaryKey(property, _typeDescriptor.GenericDictionaryKeyType!, out var clrKey)
                && !RemoveEntryUnlessRefused(clrKey!))
            {
                return false;
            }
        }

        // also remove from _properties cache to avoid stale entries
        base.RemoveOwnProperty(property);
        NoteRemoved(property);
        return true;
    }

    /// <summary>
    /// Removes the dictionary's entry under <paramref name="key"/>, answering <see langword="false"/> only when it
    /// holds one and refuses to remove it.
    /// </summary>
    private bool RemoveEntryUnlessRefused(object key)
    {
        var removed = _typeDescriptor.TryRemoveDictionaryValue(Target, key);
        _engine.CheckAmortizedConstraintsAtHostBoundary();
        return removed || !HoldsDictionaryKey(key);
    }

    /// <summary>
    /// Whether a dictionary that refused a removal holds <paramref name="key"/>: only an entry is refused, and a
    /// property the script defined on the wrapper is removed as on any object.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private bool HoldsDictionaryKey(object key)
    {
        var contains = _typeDescriptor.ContainsDictionaryKey(Target, key);
        _engine.CheckAmortizedConstraintsAtHostBoundary();
        return contains;
    }

    /// <summary>
    /// Removes an own property from this wrapper alone, leaving the target untouched: what
    /// <see cref="RemoveOwnProperty"/> does when <see cref="Options.InteropOptions.AllowWrite"/> is off. For a
    /// lane that must not change the target whatever the options say.
    /// </summary>
    private protected void RemoveOwnPropertyFromWrapper(JsValue property)
    {
        ForgetResolvedProperty(property);
        base.RemoveOwnProperty(property);
        NoteRemoved(property);
    }

    /// <summary>
    /// Whether <c>length</c> is not the forwarder any more, so a lane that would answer it from the collection's
    /// count must leave it to the property that is there.
    /// </summary>
    private protected bool LengthTakenOver => (_projectionTakeover & ProjectionTakeover.Length) != ProjectionTakeover.None;

    private void ForgetResolvedProperty(JsValue property)
    {
        if (property is JsString removedKey)
        {
            _crossingMemo?.Remove(removedKey.ToString());
        }

        if (_lengthPropertyPending && CommonProperties.Length.Equals(property))
        {
            // an explicit removal of the not-yet-materialized forwarder must behave like removing the
            // eagerly-created one did: the property is gone and does not come back
            _lengthPropertyPending = false;
        }
    }

    public override bool HasProperty(JsValue property)
    {
        if (!property.IsString()
            && !property.IsSymbol()
            && _typeDescriptor.IsNonStringKeyedGenericDictionary
            && !StoresDefinedProperty(property)
            && TryConvertJsValueToDictionaryKey(property, _typeDescriptor.GenericDictionaryKeyType!, out var clrKey))
        {
            // Prototype chain is intentionally skipped: non-string non-symbol keys can't resolve
            // to Object.prototype members (which are all string/symbol-keyed). Same rationale as Get.
            var contains = _typeDescriptor.ContainsDictionaryKey(Target, clrKey!);
            _engine.CheckAmortizedConstraintsAtHostBoundary();
            return contains;
        }

        return base.HasProperty(property);
    }

    private bool TryConvertJsValueToDictionaryKey(JsValue property, Type keyType, out object? key)
    {
        var raw = property.ToObject();
        if (raw is null)
        {
            // standard Dictionary<,> throws ArgumentNullException on null keys; bail before invoking
            key = null;
            return false;
        }

        if (keyType.IsInstanceOfType(raw))
        {
            key = raw;
            return true;
        }
        return _engine._typeConverter.TryConvert(raw, keyType, CultureInfo.InvariantCulture, out key);
    }

    private bool TryConvertJsValueToDictionaryValue(JsValue value, Type valueType, out object? converted)
    {
        // Pass the JsValue through only for an exact JsValue target. A broader IsAssignableFrom check
        // would also match Dictionary<_, object>, where callers expect the unwrapped CLR value.
        if (valueType == typeof(JsValue))
        {
            converted = value;
            return true;
        }

        var raw = value.ToObject();
        if (raw is null)
        {
            if (!valueType.IsValueType || Nullable.GetUnderlyingType(valueType) is not null)
            {
                converted = null;
                return true;
            }
            converted = null;
            return false;
        }

        if (valueType.IsInstanceOfType(raw))
        {
            converted = raw;
            return true;
        }

        return _engine._typeConverter.TryConvert(raw, valueType, CultureInfo.InvariantCulture, out converted);
    }

    public override JsValue Get(JsValue property, JsValue receiver)
    {
        // check fast path before producing properties
        if (ReferenceEquals(receiver, this) && property.IsString())
        {
            // try some fast paths
            if (!_typeDescriptor.IsDictionary)
            {
                if (Target is ICollection c
                    && CommonProperties.Length.Equals(property)
                    // the script's length, if it took the forwarder over, is read below like any stored property
                    && (_projectionTakeover & ProjectionTakeover.Length) == ProjectionTakeover.None)
                {
                    var count = c.Count;
                    _engine.CheckAmortizedConstraintsAtHostBoundary();
                    return JsNumber.Create(count);
                }
            }
            else
            {
                if (_typeDescriptor.IsStringKeyedGenericDictionary)
                {
                    var member = property.ToString();

                    // Immutability promise: a memoized key answers with no dictionary probe, no conversion
                    // and no host boundary crossing at all - there is no host code left to run.
                    if (_crossingMemo is not null && _crossingMemo.TryGetValue(member, out var memoized))
                    {
                        return UnwrapJsValue(memoized, receiver);
                    }

                    var found = _typeDescriptor.TryGetDictionaryValue(Target, member, out var value);
                    if (found)
                    {
                        // the miss path needs no check here: it falls through to GetOwnProperty,
                        // whose dictionary lane re-probes and checks
                        _engine.CheckAmortizedConstraintsAtHostBoundary();
                        // Check stored properties first - frozen/sealed objects have descriptors in _properties
                        // that must be respected to return the same (frozen) instance
                        if (TryGetProperty(property, out var stored))
                        {
                            return UnwrapJsValue(stored, receiver);
                        }

                        var converted = FromObject(_engine, value);
                        if (_immutableCrossing)
                        {
                            // reached only once _properties has been shown not to hold the key, so the memo
                            // can never shadow a descriptor a script defined
                            MemoizeDictionaryValue(member, converted);
                        }

                        return converted;
                    }
                }
                else if (_typeDescriptor.IsNonStringKeyedGenericDictionary && TryGetEntryValue(property, out var entry))
                {
                    // "5" on a Dictionary<int, T>: the entry's value, with no descriptor built for it, as the
                    // string-keyed lane above answers; a miss takes the slow path below, as it always has
                    return entry;
                }
            }
        }
        else if (ReferenceEquals(receiver, this)
            && _typeDescriptor.IsNonStringKeyedGenericDictionary
            && !property.IsSymbol()
            && !property.IsString()
            && !StoresDefinedProperty(property)
            && TryConvertJsValueToDictionaryKey(property, _typeDescriptor.GenericDictionaryKeyType!, out var clrKey))
        {
            // Prototype chain is intentionally skipped on miss: non-string non-symbol keys can't
            // resolve to Object.prototype members (which are all string/symbol-keyed).
            var found = _typeDescriptor.TryGetDictionaryValue(Target, clrKey!, out var raw);
            _engine.CheckAmortizedConstraintsAtHostBoundary();
            return found ? FromObject(_engine, raw) : Undefined;
        }

        // slow path requires us to create a property descriptor that might get cached or not
        // suppress ThrowOnUnresolvedMember here so we can fall back to the prototype chain
        // (e.g. valueOf/toString from Object.prototype during implicit coercion)
        var desc = GetOwnProperty(property, MemberResolutionRequirement.Readable, throwOnError: false);
        if (desc != PropertyDescriptor.Undefined)
        {
            return UnwrapJsValue(desc, receiver);
        }

        var protoResult = Undefined;
        if (Prototype is { } prototype)
        {
            // A hand-over, and the one forward in this type that cannot be flattened: the result is
            // post-processed for ThrowOnUnresolvedMember below, so this is not a tail call and the link
            // cannot join the loop ObjectInstance's own [[Get]] walks the chain with. A hop to an
            // *ordinary* link re-enters that loop and costs nothing further, but a hop to another wrapper
            // is a native frame with no probe between the two, and a chain of wrappers is buildable from
            // script (ObjectWrapper does not override SetPrototypeOf), so its depth is an input. The probe
            // turns twenty thousand links from a native stack overflow no catch sees into a catchable
            // RangeError, on the same terms as every other hand-over (sebastienros/jint#4087, after #4076).
            //
            // It is the only site of that shape in this directory: Set and HasProperty end in base.<op>,
            // which *is* that loop; Delete and GetOwnProperty ask own-property questions and walk nothing;
            // TypeReference forwards no operation to its prototype and NamespaceReference.Get resolves a
            // path rather than a chain. And it is deliberately not named in the IL pin
            // StackOverflowGuardTests.ExactlyTheInteropAndForwardingFunctionsProbeTheNativeStack, which
            // enumerates Function subclasses' Call: a hand-over probe is held in place by the depth cases in
            // Jint.Tests.PublicInterface/HostNativeRecursionGuardTests, which end the host without it.
            _engine._stackGuard.EnsureNativeStackHeadroom();
            protoResult = prototype.Get(property, receiver);
        }

        if (protoResult.IsUndefined()
            && property is JsString
            && !_typeDescriptor.IsDictionary
            && _engine.Options.Interop.ThrowOnUnresolvedMember
            // an index outside a bounded collection is a hole, not a member the host forgot to declare:
            // GetOwnProperty refused it rather than failing to resolve it (#3422)
            && !IsUnaddressablePosition(property))
        {
            throw TypeResolver.CreateMissingMemberException(_engine, ClrType, property.ToString());
        }

        return protoResult;
    }

    /// <summary>
    /// The target's keys (its members, a collection's positions or a dictionary's entries), then the keys the wrapper
    /// lists of its own: the projections the script redefined, or all of them once the wrapper is non-extensible, and
    /// the properties the script created on it.
    /// </summary>
    public override List<JsValue> GetOwnPropertyKeys(Types types = Types.Empty | Types.String | Types.Symbol)
        => _hasListedOwnKeys ? GetOwnPropertyKeysWithListedOwnKeys(types) : [.. EnumerateOwnPropertyKeys(types)];

    /// <summary>
    /// <see cref="GetOwnPropertyKeys"/> for a wrapper that lists keys of its own, out of line. Nearly every wrapper
    /// never does, and for those <see cref="GetOwnPropertyKeys"/> is the body it had before such keys were listed
    /// plus a single test, with no local kept live across a call.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private List<JsValue> GetOwnPropertyKeysWithListedOwnKeys(Types types)
    {
        List<JsValue> targetKeys = [.. EnumerateOwnPropertyKeys(types)];
        if (_projectionTakeover > ProjectionTakeover.Length)
        {
            // a plain wrapper's target reports its members by name, a public toJSON method among them, and one may
            // have been deleted
            targetKeys.RemoveAll(WasDeletedWhileNonExtensible);
        }

        var targetKeyCount = targetKeys.Count;
        if ((types & Types.String) != Types.Empty
            && !Extensible
            && KeysAreContents
            && ReferenceEquals(_engine.Options.Interop.ObjectWrapperReportedPropertyKeys, Options.InteropOptions._defaultReportedPropertyKeys))
        {
            AddMembersOfANonExtensibleWrapper(targetKeys);
        }

        return AddListedOwnKeys(targetKeys, types, targetKeyCount);
    }

    /// <summary>
    /// Adds the members a non-extensible view or dictionary describes to <paramref name="targetKeys"/>, after its
    /// contents, in the order a plain wrapper lists its members.
    /// </summary>
    /// <remarks>
    /// <para>
    /// An extensible view or dictionary lists its contents alone, and leaves its members out, as an array lists its
    /// positions and not its methods. A non-extensible one may not: its <c>[[OwnPropertyKeys]]</c> must list exactly
    /// the own properties <c>[[GetOwnProperty]]</c> answers
    /// (https://tc39.es/ecma262/#sec-invariants-of-the-essential-internal-methods), and it answers for every member
    /// the CLR type has.
    /// </para>
    /// <para>
    /// A member is listed only when <see cref="GetOwnProperty(JsValue)"/> answers it, which leaves out one the script
    /// deleted, and a key the target reports already is not listed again: an entry spelled like a member, which is
    /// what the wrapper answers for that name. The projections and the script's own keys are listed after this, so a
    /// public <c>toJSON</c> method, which the wrapper projects, and a name the script created are left to them. A host
    /// that replaced <see cref="Options.InteropOptions.ObjectWrapperReportedPropertyKeys"/> owns the key set, and the
    /// caller does not reach this.
    /// </para>
    /// </remarks>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private void AddMembersOfANonExtensibleWrapper(List<JsValue> targetKeys)
    {
        HashSet<JsValue>? reported = null;
        foreach (var name in EnumerateOwnPropertyKeys(Types.String, membersOnly: true))
        {
            if (IsProjection(name) || (reported ??= [.. targetKeys]).Contains(name))
            {
                continue;
            }

            var descriptor = GetOwnProperty(name, MemberResolutionRequirement.None, throwOnError: false);
            if (ReferenceEquals(descriptor, PropertyDescriptor.Undefined)
                || (descriptor._flags & PropertyDescriptor.ListedOnWrapper) != PropertyFlag.None)
            {
                continue;
            }

            targetKeys.Add(name);
            reported.Add(name);
        }
    }

    /// <summary>
    /// Adds the keys this wrapper lists of its own to <paramref name="targetKeys"/>, in
    /// <see href="https://tc39.es/ecma262/#sec-ordinaryownpropertykeys">OrdinaryOwnPropertyKeys</see> order over
    /// both lists, with the target's keys taken as the oldest and the projections as older than the script's keys.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The target's own keys are never reordered. When they are already in that order the result is exactly that
    /// order: an array-like view's positions, a plain wrapper's member names (never an array index), and a
    /// dictionary that enumerates its numeric keys first and ascending. The script's array indices join the
    /// target's leading run of ascending indices, and lead the list when it has none. The listed projections follow
    /// the target's keys, strings with the strings and symbols with the symbols, each in the order the wrapper made
    /// them: they belong to the wrapper from its creation, as an array's <c>length</c> does, so which was read first
    /// does not move them. The script's other strings follow, and its symbols come last, each in creation order. A
    /// dictionary that enumerates its keys in some other order keeps it.
    /// </para>
    /// <para>
    /// A view never contributes an index of the script's: its positions are its elements, and
    /// <see cref="ArrayLikeWrapper.DefineOwnProperty"/> refuses every other index. No key is listed twice: one the
    /// target reports as well, such as an entry a host added to a dictionary after the script defined that key,
    /// keeps the target's place. Every key listed is one <see cref="GetOwnProperty(JsValue)"/> answers, which is
    /// what lets <c>Object.seal</c> and <c>Object.freeze</c> redefine each of them.
    /// </para>
    /// <para>
    /// <paramref name="targetKeyCount"/> is how many of <paramref name="targetKeys"/> the target reported, ahead of
    /// the members a non-extensible view or dictionary lists after them; for a view, that is its positions.
    /// </para>
    /// </remarks>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private List<JsValue> AddListedOwnKeys(List<JsValue> targetKeys, Types types, int targetKeyCount)
    {
        var includeStrings = (types & Types.String) != Types.Empty;
        var includeSymbols = (types & Types.Symbol) != Types.Empty;

        // The marked entries, strings then symbols, each store in its insertion order, which is creation order: a
        // deleted entry leaves no slot an add would reuse, so a property defined again comes after every one it now
        // follows. The projections are taken ahead of the rest, keeping that order among themselves. Collected
        // before anything below asks GetOwnProperty, so no store is walked while it is read.
        List<JsValue>? projections = null;
        List<JsValue>? others = null;
        if (includeStrings && _properties is not null)
        {
            foreach (var pair in _properties)
            {
                if ((pair.Value._flags & PropertyDescriptor.ListedOnWrapper) != PropertyFlag.None)
                {
                    JsValue key = JsString.Create(pair.Key.Name);
                    if (IsProjection(key))
                    {
                        (projections ??= []).Add(key);
                    }
                    else
                    {
                        (others ??= []).Add(key);
                    }
                }
            }
        }

        if (includeSymbols && _symbols is not null)
        {
            foreach (var pair in _symbols)
            {
                if ((pair.Value._flags & PropertyDescriptor.ListedOnWrapper) != PropertyFlag.None)
                {
                    if (IsProjection(pair.Key))
                    {
                        (projections ??= []).Add(pair.Key);
                    }
                    else
                    {
                        (others ??= []).Add(pair.Key);
                    }
                }
            }
        }

        var listedKeys = projections;
        if (listedKeys is null)
        {
            listedKeys = others;
        }
        else if (others is not null)
        {
            listedKeys.AddRange(others);
        }

        if (listedKeys is null)
        {
            // every property the wrapper listed has been deleted again
            return targetKeys;
        }

        // A view reports the positions 0..n-1 and nothing else, unless the host replaced its key set, so a key of the
        // script's can repeat one only by being such a position, and the view needs no set of its keys to tell.
        var targetReportsOnlyPositions = this is ArrayLikeWrapper
                                         && !_typeDescriptor.IsDictionary
                                         && ReferenceEquals(_engine.Options.Interop.ObjectWrapperReportedPropertyKeys, Options.InteropOptions._defaultReportedPropertyKeys);
        HashSet<JsValue>? reported = null;

        List<uint>? indices = null;
        List<JsValue>? names = null;
        List<JsValue>? symbols = null;

        foreach (var key in listedKeys)
        {
            var isSymbol = key.IsSymbol();
            if (isSymbol ? !includeSymbols : !includeStrings)
            {
                continue;
            }

            var index = isSymbol ? uint.MaxValue : ArrayInstance.ParseArrayIndex(key.ToString());
            if (targetReportsOnlyPositions)
            {
                // a name is never one of the positions, and AddMembersOfANonExtensibleWrapper leaves a listed one out
                if (index < (uint) targetKeyCount)
                {
                    continue;
                }
            }
            else if ((reported ??= [.. targetKeys]).Contains(key))
            {
                continue;
            }

            if (ReferenceEquals(GetOwnProperty(key), PropertyDescriptor.Undefined))
            {
                // a position of the script's on a view that has since shrunk below it
                continue;
            }

            if (isSymbol)
            {
                (symbols ??= []).Add(key);
            }
            else if (index != uint.MaxValue)
            {
                (indices ??= []).Add(index);
            }
            else
            {
                (names ??= []).Add(key);
            }
        }

        var keys = targetKeys;
        if (indices is not null)
        {
            keys = MergeScriptDefinedIndices(targetKeys, indices);
        }

        if (names is not null)
        {
            keys.AddRange(names);
        }

        if (symbols is not null)
        {
            keys.AddRange(symbols);
        }

        return keys;
    }

    /// <summary>
    /// Merges the script's array <paramref name="indices"/> into the leading run of ascending indices
    /// <paramref name="targetKeys"/> starts with, leaving every target key where the target put it.
    /// </summary>
    private static List<JsValue> MergeScriptDefinedIndices(List<JsValue> targetKeys, List<uint> indices)
    {
        indices.Sort();

        var run = 0;
        var previous = -1L;
        while (run < targetKeys.Count)
        {
            var index = targetKeys[run] is JsString key ? ArrayInstance.ParseArrayIndex(key.ToString()) : uint.MaxValue;
            if (index == uint.MaxValue || index <= previous)
            {
                break;
            }

            previous = index;
            run++;
        }

        var merged = new List<JsValue>(targetKeys.Count + indices.Count);
        var next = 0;
        for (var i = 0; i < run; i++)
        {
            var targetIndex = ArrayInstance.ParseArrayIndex(targetKeys[i].ToString());
            while (next < indices.Count && indices[next] < targetIndex)
            {
                merged.Add(JsString.Create(indices[next++]));
            }

            merged.Add(targetKeys[i]);
        }

        while (next < indices.Count)
        {
            merged.Add(JsString.Create(indices[next++]));
        }

        for (var i = run; i < targetKeys.Count; i++)
        {
            merged.Add(targetKeys[i]);
        }

        return merged;
    }

    /// <summary>
    /// The target's own keys: a dictionary's entries, a view's positions, or a plain wrapper's members; or, with
    /// <paramref name="membersOnly"/>, the members whatever the target is.
    /// </summary>
    private IEnumerable<JsValue> EnumerateOwnPropertyKeys(Types types, bool membersOnly = false)
    {
        // prefer object order, add possible other properties after
        var includeStrings = (types & Types.String) != Types.Empty;

        // the contents a dictionary or a view reports in place of its members
        var includeContents = includeStrings && !membersOnly;

        if (includeContents)
        {
            var customKeys = _engine.Options.Interop.ObjectWrapperReportedPropertyKeys(_engine, Target);
            if (customKeys is not null)
            {
                // each step pulls from the user-supplied sequence
                foreach (var key in customKeys)
                {
                    _engine.CheckAmortizedConstraintsAtHostBoundary();
                    yield return key;
                }
                yield break; // non-null replaces the default key set
            }
        }

        if (includeContents && _typeDescriptor.IsStringKeyedGenericDictionary) // expando object for instance
        {
            // IReadOnlyDictionary<,>.Keys is the one the descriptor may have found, and what ImmutableDictionary and
            // ImmutableSortedDictionary return through it is an iterator, not a collection. The collection test comes
            // first because IEnumerable<out T> is variant, so a cast to it costs a CastCache probe where the exact
            // ICollection<T> test is an interface-map scan, and a Dictionary's keys are a collection.
            var keysValue = HostException.InvokeEntryMember(_typeDescriptor.KeysAccessor!.GetMethod!, Target)!;
            IEnumerable<string> keys = keysValue as ICollection<string> ?? (IEnumerable<string>) keysValue;
            _engine.CheckAmortizedConstraintsAtHostBoundary();
            // each step pulls from the user dictionary's key enumerator
            foreach (var key in keys)
            {
                _engine.CheckAmortizedConstraintsAtHostBoundary();
                yield return JsString.Create(key);
            }
        }
        else if (includeContents && Target is IDictionary dictionary)
        {
            // we take values exposed as dictionary keys only; each step pulls from the user enumerator
            foreach (var key in dictionary.Keys)
            {
                _engine.CheckAmortizedConstraintsAtHostBoundary();
                object? stringKey = key as string;
                if (stringKey is not null
                    || _engine._typeConverter.TryConvert(key, typeof(string), CultureInfo.InvariantCulture, out stringKey))
                {
                    yield return JsString.Create((string) stringKey!);
                }
            }
        }
        else if (includeContents && _typeDescriptor.IsNonStringKeyedGenericDictionary && _typeDescriptor.KeysAccessor is { } keysAccessor)
        {
            // a non-string-keyed dictionary implementing only the generic contracts lists its keys as the branch
            // above does, not its CLR members: every other lane answers the keys (#4527)
            var keys = (IEnumerable) HostException.InvokeEntryMember(keysAccessor.GetMethod!, Target)!;
            _engine.CheckAmortizedConstraintsAtHostBoundary();
            foreach (var key in keys)
            {
                _engine.CheckAmortizedConstraintsAtHostBoundary();
                if (key is not null
                    && _engine._typeConverter.TryConvert(key, typeof(string), CultureInfo.InvariantCulture, out var stringKey))
                {
                    yield return JsString.Create((string) stringKey!);
                }
            }
        }
        else if (includeContents && this is ArrayLikeWrapper arrayLike)
        {
            // array-like views enumerate like JS arrays: index keys, not reflected CLR member names —
            // Object.keys / for-in / spread over a wrapped array or list must yield "0".."n-1"
            // (members like Length or Count stay accessible, they just don't enumerate). Dictionary-shaped
            // targets (both IDictionary<string,_> and a list of their values) are handled by the dictionary
            // branches above. A view whose indexer the host's member filter rejects has no element properties
            // to report, which is the answer Object.keys already gave - every key it yielded was dropped again
            // by the enumerability probe (#3558).
            var length = arrayLike.HasIndexedElements ? arrayLike.Length : 0;
            for (var i = 0; i < length; i++)
            {
                yield return JsString.Create(i);
            }
        }
        else if (includeStrings)
        {
            var interopOptions = _engine.Options.Interop;

            // we take properties, fields and methods, each name once: a method's overloads, and a member a derived type
            // hides with `new`, are one property (https://tc39.es/ecma262/#sec-invariants-of-the-essential-internal-methods).
            // Only a name reflection returns more than once is checked, so a type with none lists as it always has.
            if ((interopOptions.ObjectWrapperReportedMemberTypes & MemberTypes.Property) == MemberTypes.Property)
            {
                var flags = interopOptions.ObjectWrapperReportedPropertyBindingFlags;
                var properties = InDeclarationOrder(ClrType.GetProperties(flags));
                var repeated = RepeatedNames(MemberTypes.Property, flags, properties);
                for (var i = 0; i < properties.Length; i++)
                {
                    if (IsReportedMember(properties[i]) && (repeated is null || !IsReportedEarlier(properties, i, repeated)))
                    {
                        yield return JsString.Create(properties[i].Name);
                    }
                }
            }

            if ((interopOptions.ObjectWrapperReportedMemberTypes & MemberTypes.Field) == MemberTypes.Field)
            {
                var flags = interopOptions.ObjectWrapperReportedFieldBindingFlags;
                var fields = InDeclarationOrder(ClrType.GetFields(flags));
                var repeated = RepeatedNames(MemberTypes.Field, flags, fields);
                for (var i = 0; i < fields.Length; i++)
                {
                    if (IsReportedMember(fields[i]) && (repeated is null || !IsReportedEarlier(fields, i, repeated)))
                    {
                        yield return JsString.Create(fields[i].Name);
                    }
                }
            }

            if ((interopOptions.ObjectWrapperReportedMemberTypes & MemberTypes.Method) == MemberTypes.Method)
            {
                var flags = interopOptions.ObjectWrapperReportedMethodBindingFlags;
                var methods = InDeclarationOrder(ClrType.GetMethods(flags));
                var repeated = RepeatedNames(MemberTypes.Method, flags, methods);
                for (var i = 0; i < methods.Length; i++)
                {
                    if (IsReportedMember(methods[i]) && (repeated is null || !IsReportedEarlier(methods, i, repeated)))
                    {
                        yield return JsString.Create(methods[i].Name);
                    }
                }
            }
        }
    }

    /// <summary>
    /// For each type, member kind and binding flags, the names reflection returns more than once, or
    /// <see langword="null"/> when every name is returned once.
    /// </summary>
    /// <remarks>
    /// Answered from what reflection returns, before the host's member filter, so it does not depend on the engine and
    /// is shared process-wide, as the type descriptors are. It is a superset of the names the listing can repeat.
    /// </remarks>
    private static readonly ConcurrentDictionary<(Type Type, MemberTypes Kind, BindingFlags Flags), HashSet<string>?> _repeatedMemberNames = new();

    /// <summary>
    /// The names <paramref name="members"/>, which reflection returned for this wrapper's type, a member kind and
    /// <paramref name="flags"/>, holds more than once: a method's overloads, and a member a derived type hides with
    /// <c>new</c>. <see langword="null"/> when there is none, which is the common case.
    /// </summary>
    private HashSet<string>? RepeatedNames(MemberTypes kind, BindingFlags flags, MemberInfo[] members)
    {
        if (members.Length < 2)
        {
            return null;
        }

        var key = (ClrType, kind, flags);
        if (!_repeatedMemberNames.TryGetValue(key, out var names))
        {
            names = FindRepeatedNames(members);
            _repeatedMemberNames.TryAdd(key, names);
        }

        return names;
    }

    private static HashSet<string>? FindRepeatedNames(MemberInfo[] members)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        HashSet<string>? repeated = null;
        foreach (var member in members)
        {
            if (!seen.Add(member.Name))
            {
                (repeated ??= new HashSet<string>(StringComparer.Ordinal)).Add(member.Name);
            }
        }

        return repeated;
    }

    /// <summary>
    /// Whether the member key enumeration reports <paramref name="member"/>: one the host's member filter admits, and
    /// for a property one that is not an indexer, for a method one not declared on <see cref="object"/> and not a
    /// property or event accessor.
    /// </summary>
    private bool IsReportedMember(MemberInfo member)
    {
        // we won't report anything from base object as it would usually not be something to expect from JS perspective
        if (member is MethodInfo method && (method.DeclaringType == typeof(object) || method.IsSpecialName))
        {
            return false;
        }

        if (!_engine.Options.Interop.TypeResolver.Filter(_engine, ClrType, member))
        {
            return false;
        }

        return member is not PropertyInfo property || property.GetIndexParameters().Length == 0;
    }

    /// <summary>
    /// Whether a member ahead of <c>members[index]</c> has its name and is reported, so that the name was listed
    /// already. Looks only when the name is one of the <paramref name="repeated"/> names, and asks the reported test
    /// only of a member spelled the same, which is an overload or a hidden member.
    /// </summary>
    private bool IsReportedEarlier(MemberInfo[] members, int index, HashSet<string> repeated)
    {
        var name = members[index].Name;
        if (!repeated.Contains(name))
        {
            return false;
        }

        for (var i = 0; i < index; i++)
        {
            if (string.Equals(members[i].Name, name, StringComparison.Ordinal) && IsReportedMember(members[i]))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Orders reflected members the most-derived declaring type first, then by metadata token, which is the order
    /// .NET reports them in.
    /// </summary>
    /// <remarks>
    /// <c>GetProperties</c>, <c>GetFields</c> and <c>GetMethods</c> promise no order, and .NET Framework keeps none:
    /// its member cache is held weakly and refilled in the order members are next asked for by name, so
    /// <c>Reflect.ownKeys</c> over one wrapper answered differently before and after a <c>ContainsKey</c> call
    /// once a collection ran in between. The returned array is the caller's own copy, so it is sorted in place.
    /// </remarks>
    private static T[] InDeclarationOrder<T>(T[] members) where T : MemberInfo
    {
        if (members.Length > 1)
        {
            Array.Sort(members, MemberDeclarationOrder<T>.Comparison);
        }

        return members;
    }

    private static class MemberDeclarationOrder<T> where T : MemberInfo
    {
        internal static readonly Comparison<T> Comparison = static (left, right) =>
        {
            if (ReferenceEquals(left.DeclaringType, right.DeclaringType))
            {
                return left.MetadataToken.CompareTo(right.MetadataToken);
            }

            // the deeper declaring type is the more derived one, and .NET lists its members first
            var depth = InheritanceDepth(right.DeclaringType).CompareTo(InheritanceDepth(left.DeclaringType));
            return depth != 0 ? depth : left.MetadataToken.CompareTo(right.MetadataToken);
        };

        private static int InheritanceDepth(Type? type)
        {
            var depth = 0;
            for (; type is not null; type = type.BaseType)
            {
                depth++;
            }

            return depth;
        }
    }

    /// <summary>
    /// Existence and enumerability of a string-keyed generic dictionary's key, answered by the target's own
    /// <c>ContainsKey</c> instead of by building the descriptor <see cref="GetOwnProperty(JsValue)"/> would.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A dictionary member is the one kind this wrapper never caches: <see cref="GetOwnProperty(JsValue)"/> stores the
    /// descriptor it resolves for a reflected member in <c>_properties</c>, so a second question about that
    /// name is a bag lookup, but it deliberately does not for a dictionary key — the dictionary can change
    /// under the wrapper. So every existence question re-ran the whole read: <c>TryGetValue</c>, then
    /// <c>FromObject</c> on the value — which for an object value builds a whole <see cref="ObjectWrapper"/>
    /// of its own — then a <see cref="PropertyDescriptor"/> around it, and then discarded both, purely to
    /// learn that the key is there. <c>Object.keys</c> over a wrapped document paid that once per key, and
    /// <c>for..in</c>, <c>in</c>, <c>hasOwnProperty</c>, <c>Object.assign</c>, spread and
    /// <c>JSON.stringify</c> all reach it through the same probe.
    /// </para>
    /// <para>
    /// The lane only ever <em>answers</em>; it never decides a key is missing. A <see langword="false"/> from
    /// <c>ContainsKey</c> falls through to the descriptor path, because a dictionary wrapper still resolves
    /// CLR members (<c>Count</c> and friends) for names the dictionary does not carry, and that arm is not
    /// this method's to reproduce. So the only way the probe and <see cref="GetOwnProperty(JsValue)"/> can disagree is
    /// a target whose <c>ContainsKey</c> and <c>TryGetValue</c> disagree with each other, which the compiled
    /// dictionary lanes already trust everywhere else.
    /// </para>
    /// <para>
    /// The three things that outrank a dictionary key are checked in <see cref="GetOwnProperty(JsValue)"/>'s own
    /// order: a stored descriptor (<c>Object.freeze</c>, <c>Object.defineProperty</c>, a host
    /// <c>SetOwnProperty</c>, or the memoized descriptor an immutability promise put in <c>_properties</c>'
    /// place), the pending <c>length</c> forwarder, and a symbol key. The crossing memo needs no check of its
    /// own — it holds descriptors for keys the dictionary has, with the flags
    /// <see cref="DictionaryMemberFlags"/> gives every dictionary member, so it can only agree with this
    /// answer.
    /// </para>
    /// </remarks>
    protected internal override OwnPropertyProbe ProbeOwnProperty(JsValue property)
    {
        if (property is JsString jsString
            && _typeDescriptor.IsStringKeyedGenericDictionary
            && _typeDescriptor.CanTestDictionaryKey
            && !(_lengthPropertyPending && CommonProperties.Length.Equals(property))
            && !TryGetProperty(property, out _))
        {
            var contains = _typeDescriptor.ContainsDictionaryKey(Target, jsString.ToString());
            _engine.CheckAmortizedConstraintsAtHostBoundary();
            if (contains)
            {
                // DictionaryMemberFlags is Enumerable for every key; only writability and configurability vary.
                return OwnPropertyProbe.Enumerable;
            }
        }

        return base.ProbeOwnProperty(property);
    }

    public override PropertyDescriptor GetOwnProperty(JsValue property)
    {
        // we do not know if we need to read or write
        return GetOwnProperty(property, MemberResolutionRequirement.None);
    }

    private PropertyDescriptor GetOwnProperty(JsValue property, MemberResolutionRequirement requirement, bool throwOnError = true)
    {
        if (TryGetProperty(property, out var x))
        {
            return x;
        }

        if (_lengthPropertyPending && CommonProperties.Length.Equals(property))
        {
            return MaterializeLengthProperty();
        }

        // if we have array-like or dictionary or expando, we can provide iterator
        if (property.IsSymbol())
        {
            if (property == GlobalSymbolRegistry.Iterator
                && _typeDescriptor.Iterable
                && (_projectionTakeover & ProjectionTakeover.IteratorDeleted) == ProjectionTakeover.None)
            {
                var iteratorFunction = new ClrFunction(
                    Engine,
                    "iterator",
                    _iteratorFunction,
                    1,
                    PropertyFlag.Configurable);

                var iteratorProperty = new PropertyDescriptor(iteratorFunction, PropertyFlag.Configurable | PropertyFlag.Writable);
                SetProperty(GlobalSymbolRegistry.Iterator, iteratorProperty);
                return iteratorProperty;
            }

            // not that safe
            return PropertyDescriptor.Undefined;
        }

        if (!property.IsString() && _typeDescriptor.IsNonStringKeyedGenericDictionary)
        {
            // non-string-keyed CLR generic dictionary — resolve via underlying CLR key, not string
            return TryConvertJsValueToDictionaryKey(property, _typeDescriptor.GenericDictionaryKeyType!, out var clrKey)
                ? DescribeEntry(clrKey!)
                : PropertyDescriptor.Undefined;
        }

        var member = property.ToString();

        // if type is dictionary, we cannot enumerate anything other than keys
        // and we cannot store accessors as dictionary can change dynamically

        var isDictionary = _typeDescriptor.IsStringKeyedGenericDictionary;
        if (isDictionary)
        {
            // see the matching lane in Get: under the immutability promise the memoized descriptor is the
            // answer, and it is the same instance every read, so this path stops allocating one per access
            if (_crossingMemo is not null && _crossingMemo.TryGetValue(member, out var memoized))
            {
                return memoized;
            }

            var found = _typeDescriptor.TryGetDictionaryValue(Target, member, out var value);
            _engine.CheckAmortizedConstraintsAtHostBoundary();
            if (found)
            {
                var converted = FromObject(_engine, value);
                if (_immutableCrossing)
                {
                    return MemoizeDictionaryValue(member, converted);
                }

                return new PropertyDescriptor(converted, DictionaryMemberFlags());
            }
        }

        if (!isDictionary
            && _engine.Options.Interop.PreferJsPrototypeMethods
            && _prototype is not null
            && !ReferenceEquals(_prototype, _engine.Realm.Intrinsics.Object.PrototypeObject)
            && _prototype.Get(property, this) is { } protoValue
            && protoValue.HasCall)
        {
            // Let outer Get fall through to the attached prototype (Array.prototype, etc.)
            // rather than dispatching to a same-named CLR method whose semantics may differ.
            return PropertyDescriptor.Undefined;
        }

        if (_projectionTakeover > ProjectionTakeover.Length && WasDeletedWhileNonExtensible(property))
        {
            // toJSON, or an array's length, which resolution below would answer from the CLR type again
            return PropertyDescriptor.Undefined;
        }

        var result = Engine.Options.Interop.MemberAccessor(Engine, Target, member);
        Engine.CheckAmortizedConstraintsAtHostBoundary();
        if (result is not null)
        {
            return new PropertyDescriptor(result, PropertyFlag.OnlyEnumerable);
        }

        var accessor = _engine.Options.Interop.TypeResolver.GetAccessor(_engine, ClrType, member, requirement, throwOnError);
        var actualType = Target.GetType();
        if (ClrType != actualType)
        {
            // When the declared type differs from the actual runtime type:
            // - If no accessor was found, fall back to the runtime type (original behavior)
            // - If only an indexer was found, check if the runtime type has a direct property/field/method
            //   that should take precedence over the indexer
            if (accessor == ConstantValueAccessor.NullAccessor)
            {
                accessor = _engine.Options.Interop.TypeResolver.GetAccessor(_engine, actualType, member, requirement, throwOnError);
            }
            else if (accessor is IndexerAccessor)
            {
                var runtimeAccessor = _engine.Options.Interop.TypeResolver.GetAccessor(_engine, actualType, member, requirement, throwOnError);
                if (runtimeAccessor is not IndexerAccessor && runtimeAccessor != ConstantValueAccessor.NullAccessor)
                {
                    // Prefer direct property/field/method from runtime type over indexer from declared type
                    accessor = runtimeAccessor;
                }
            }
        }

        if (IsUnaddressablePosition(property, accessor))
        {
            // Reading the indexer at this position is the collection's own ArgumentOutOfRangeException, and
            // reporting a descriptor for it is what made `3 in x` and hasOwnProperty answer true for a
            // position that cannot be read at all. There is no element here, so there is no property (#3422).
            return PropertyDescriptor.Undefined;
        }

        if (_typeDescriptor.IsNonStringKeyedGenericDictionary && TryGetEntryKey(accessor, out var entryKey))
        {
            // The name spells one of the dictionary's keys, "5" on a Dictionary<int, T>: what it answers for is an
            // entry, which is a data property as a string-keyed dictionary's entry is, and never the indexer's
            // accessor pair. It is not stored either: the dictionary is asked each time, so an entry the host has
            // removed since is no longer an own property.
            return DescribeEntry(entryKey);
        }

        // A member resolving purely to registered extension methods must not shadow a same-named
        // Array.prototype native on an indexed array-like view (#2976): return Undefined WITHOUT
        // caching, so the outer Get falls through to the attached prototype and a later mutation of
        // Array.prototype stays observable. The probe is an exact-case own-property read on the
        // prototype itself - a chain Get would also see the extension attachments living on
        // Object.prototype and defer names like Sum that Array.prototype never carried. The type
        // tests keep non-indexed array-likes (e.g. HashSet<T>), whose elements the index-driven
        // natives cannot see, and replaced prototypes on today's extension-first behavior.
        if (!isDictionary
            && accessor is MethodAccessor { AllExtensionMethods: true }
            && this is ArrayLikeWrapper
            && _prototype is ArrayPrototype arrayPrototype)
        {
            var protoDesc = arrayPrototype.GetOwnProperty(property);
            if (!ReferenceEquals(protoDesc, PropertyDescriptor.Undefined)
                && protoDesc.Value is { HasCall: true })
            {
                return PropertyDescriptor.Undefined;
            }
        }

        var descriptor = accessor.CreatePropertyDescriptor(_engine, Target, member, enumerable: !isDictionary && IsEnumerableMember(accessor, member));
        if (descriptor is ReflectionDescriptor reflectionDescriptor)
        {
            reflectionDescriptor.AttachOwner(this);
        }
        if (!isDictionary
            && !ReferenceEquals(descriptor, PropertyDescriptor.Undefined)
            && requirement.IsSatisfiedBy(accessor))
        {
            // cache the accessor for faster subsequent accesses
            SetProperty(member, descriptor);
        }

        return descriptor;
    }

    /// <summary>
    /// Whether the descriptor <paramref name="accessor"/> makes for <paramref name="member"/> is enumerable: always on a
    /// wrapper whose keys are its members, and on one whose keys are its contents only when the name reads an entry.
    /// </summary>
    /// <remarks>
    /// A view enumerates its positions and a dictionary its entries, and a non-extensible one lists its members among
    /// its keys, so a member is non-enumerable there, as an array's methods are; a string-keyed dictionary's caller
    /// answers that without asking. The exception is a member whose accessor probes an indexer taking the name first,
    /// as on a <see cref="Hashtable"/>: when the target holds an entry under the name, that entry is what the name
    /// reads, and it is enumerable. An indexer's own descriptor, an element or an entry, is enumerable whatever this
    /// says.
    /// </remarks>
    private bool IsEnumerableMember(ReflectionAccessor accessor, string member)
        => !KeysAreContents || accessor.IndexerAnswers(_engine, Target, member);

    /// <summary>
    /// The flags a dictionary entry is reported with, whatever its key type: enumerable, and writable and configurable
    /// exactly when script may change the entry - <see cref="Options.InteropOptions.AllowWrite"/> is on and the
    /// dictionary accepts writes (<see cref="TypeDescriptor.AcceptsEntryWrites"/>). That is what the wrapper's own
    /// [[Set]] and [[Delete]] do with the entry, so <c>Object.freeze</c>, <c>Object.isFrozen</c> and
    /// <c>Object.defineProperty</c> read the same answer they act on
    /// (https://tc39.es/ecma262/#sec-validateandapplypropertydescriptor).
    /// </summary>
    private PropertyFlag DictionaryMemberFlags()
        => _engine.Options.Interop.AllowWrite && _typeDescriptor.AcceptsEntryWrites(Target)
            ? PropertyFlag.ConfigurableEnumerableWritable
            : PropertyFlag.Enumerable;

    /// <summary>
    /// The descriptor of the entry a non-string-keyed dictionary holds under <paramref name="key"/>, or
    /// <see cref="PropertyDescriptor.Undefined"/> when it holds none.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private PropertyDescriptor DescribeEntry(object key)
    {
        var found = _typeDescriptor.TryGetDictionaryValue(Target, key, out var raw);
        _engine.CheckAmortizedConstraintsAtHostBoundary();
        return found
            ? new PropertyDescriptor(FromObject(_engine, raw), DictionaryMemberFlags())
            : PropertyDescriptor.Undefined;
    }

    /// <summary>
    /// Whether <paramref name="property"/> names a property stored on the wrapper by <c>[[DefineOwnProperty]]</c> -
    /// <c>Object.defineProperty</c>, <c>Object.freeze</c>, <c>Object.seal</c> - or by the host, which the number-key
    /// lanes of a non-string-keyed dictionary leave to the ordinary path, as the string-key lanes do.
    /// </summary>
    private bool StoresDefinedProperty(JsValue property) => _storesDefinedProperties && TryGetProperty(property, out _);

    /// <summary>
    /// The key of the entry <paramref name="accessor"/> stands for: on a non-string-keyed generic dictionary, a name
    /// that resolved to an indexer with a key of the dictionary's own key type, as <c>"5"</c> does on a
    /// <c>Dictionary&lt;int, T&gt;</c>. The name was converted to that key by the resolver, once per type and name.
    /// </summary>
    private bool TryGetEntryKey(ReflectionAccessor accessor, [NotNullWhen(true)] out object? key)
    {
        if (accessor is IndexerAccessor { KeyCannotBeAnEntry: false, Key: { } candidate }
            && _typeDescriptor.GenericDictionaryKeyType!.IsInstanceOfType(candidate))
        {
            key = candidate;
            return true;
        }

        key = null;
        return false;
    }

    /// <summary>
    /// [[Get]]'s lane for an entry of a non-string-keyed dictionary named by a string, such as <c>x[5]</c> on a
    /// <c>Dictionary&lt;int, T&gt;</c>: the entry's value, read without building its descriptor. Declines, leaving the
    /// answer to <see cref="GetOwnProperty(JsValue, MemberResolutionRequirement, bool)"/> wherever that would consult
    /// something else first - a host member accessor, a prototype method preferred - and for a key the dictionary does
    /// not hold. A property stored on the wrapper answers first, as it does there.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private bool TryGetEntryValue(JsValue property, out JsValue value)
    {
        if (TryGetProperty(property, out var stored))
        {
            // what the slow path answers first, a member resolved earlier included, answered here without asking twice
            value = UnwrapJsValue(stored, this);
            return true;
        }

        var interop = _engine.Options.Interop;
        if (!interop.PreferJsPrototypeMethods
            && ReferenceEquals(interop.MemberAccessor, Options.InteropOptions._defaultMemberAccessor)
            && TryGetEntryKey(ResolveMemberAccessor(property.ToString(), MemberResolutionRequirement.Readable), out var key))
        {
            var found = _typeDescriptor.TryGetDictionaryValue(Target, key, out var raw);
            _engine.CheckAmortizedConstraintsAtHostBoundary();
            if (found)
            {
                value = FromObject(_engine, raw);
                return true;
            }
        }

        value = Undefined;
        return false;
    }

    /// <summary>
    /// Records the descriptor a dictionary key resolves to, so every later read of that key on this wrapper
    /// answers from it. Only ever called while <see cref="_immutableCrossing"/>, and only for a key
    /// <c>_properties</c> has been shown not to carry.
    /// </summary>
    private PropertyDescriptor MemoizeDictionaryValue(string member, JsValue value)
    {
        var descriptor = new PropertyDescriptor(value, DictionaryMemberFlags());
        (_crossingMemo ??= new PropertyDictionary())[member] = descriptor;
        return descriptor;
    }

    /// <summary>
    /// Drops the whole crossing memo. Called from every path that can put a descriptor for an arbitrary key
    /// into <c>_properties</c>, which must win over the memo from then on — <c>Object.freeze</c>,
    /// <c>Object.defineProperty</c> and a direct host <see cref="SetOwnProperty"/>. Dropping everything
    /// rather than one key is deliberate: these are rare, and a key whose descriptor now lives in
    /// <c>_properties</c> is answered from there before the dictionary lane is reached again, so it simply
    /// never re-enters the memo.
    /// <para>
    /// Also the escape hatch for a subclass whose write path does not reach <see cref="Set"/>'s per-key
    /// eviction — <see cref="ArrayLikeWrapper"/> serves length and fixed-size index writes itself. Such a
    /// target only ever carries a memo when it is dictionary-shaped as well, which is exactly when a length write
    /// can invalidate arbitrary keys. Newtonsoft's <c>JObject</c> is not such a target: it is wrapped as an ordinary
    /// object (#4501).
    /// </para>
    /// </summary>
    private protected void DropCrossingMemo() => _crossingMemo = null;

    /// <summary>
    /// Per-AST-node inline-cache support (see the wrapper member lane in
    /// <see cref="Runtime.Interpreter.Expressions.JintMemberExpression"/>): returns the already-stored own
    /// descriptor a member read/write would consult, when — and only when — caching it per call site is
    /// sound. The result is exactly what <see cref="Get"/> / <see cref="Set"/> resolve through
    /// <c>TryGetProperty</c> once <see cref="GetOwnProperty(JsValue)"/> has stored the member (a live
    /// <see cref="Descriptors.Specialized.ReflectionDescriptor"/> for CLR properties/fields, so every use
    /// still flows through the CLR accessors), making a receiver-identity + <c>_propertiesVersion</c>
    /// guard sufficient: any define/redefine/delete on the wrapper bumps the version and invalidates.
    /// </summary>
    /// <remarks>
    /// Bails with <c>null</c> when:
    /// <list type="bullet">
    /// <item>the receiver is a subclass (e.g. <see cref="ArrayLikeWrapper"/> overrides Get/Set with its own semantics),</item>
    /// <item>the target is a dictionary (member values are dynamic; descriptors are created fresh per access),</item>
    /// <item>a custom <see cref="Options.InteropOptions.MemberAccessor"/> is configured (stay conservative),</item>
    /// <item>the name is <c>length</c> on an <see cref="ICollection"/> target (<see cref="Get"/> serves the live count ahead of any stored descriptor),</item>
    /// <item>the member has not been resolved-and-stored yet — the caller's slow path performs the store (bumping the version) so a later populate succeeds,</item>
    /// <item>the descriptor's write can be refused (a dictionary's indexer, see <see cref="ReflectionDescriptor.WriteCanBeRefused"/>), which only <see cref="Set"/> can report.</item>
    /// </list>
    /// </remarks>
    internal PropertyDescriptor? TryGetInlineCacheableDescriptor(JsString property)
    {
        if (GetType() != typeof(ObjectWrapper)
            || _typeDescriptor.IsDictionary
            || _properties is null
            || !ReferenceEquals(_engine.Options.Interop.MemberAccessor, Options.InteropOptions._defaultMemberAccessor))
        {
            return null;
        }

        if (Target is ICollection && CommonProperties.Length.Equals(property))
        {
            return null;
        }

        if (!_properties.TryGetValue(property.ToString(), out var descriptor))
        {
            return null;
        }

        return CacheableOrNull(descriptor);
    }

    /// <summary>
    /// <paramref name="descriptor"/>, or <see langword="null"/> when it is <see cref="PropertyDescriptor.Undefined"/>
    /// or a write through it can be refused, which the member lane, writing through <c>Value</c>, cannot report.
    /// </summary>
    /// <remarks>
    /// A dictionary is declined before this, but a member resolved against the runtime type (the exposed type
    /// having none) can still be a dictionary's indexer, so the descriptor is asked as well. This runs when the
    /// lane populates: once per call site and wrapper, or per access at a site that sees a different stored
    /// wrapper each time. The read lane populates through here too, so reads of that rare shape also go uncached;
    /// they still answer correctly, through <see cref="Get"/>. Out of line, and with the <c>Undefined</c> test
    /// that used to be inline, because <see cref="TryGetInlineCacheableDescriptor"/> is inlined into the
    /// interpreter's member read lane, which every wrapper read runs, a dictionary's included: the inlined copy
    /// stays no larger than before the refusal test, so that lane keeps its size and its code placement (#4518).
    /// </remarks>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static PropertyDescriptor? CacheableOrNull(PropertyDescriptor descriptor)
        => ReferenceEquals(descriptor, PropertyDescriptor.Undefined) || descriptor is ReflectionDescriptor { WriteCanBeRefused: true }
            ? null
            : descriptor;

    // need to be public for advanced cases like RavenDB yielding properties from CLR objects
    public static PropertyDescriptor GetPropertyDescriptor(Engine engine, object target, MemberInfo member)
    {
        // fast path which uses slow search if not found for some reason
        ReflectionAccessor? Factory()
        {
            return member switch
            {
                PropertyInfo pi => new PropertyAccessor(pi, TypeResolver.AllowNonPublicSetter(engine)),
                MethodBase mb => new MethodAccessor(target.GetType(), MethodDescriptor.Build(new[] { mb })),
                FieldInfo fi => new FieldAccessor(fi),
                _ => null
            };
        }

        var accessor = engine.Options.Interop.TypeResolver.GetAccessor(engine, target.GetType(), member.Name, MemberResolutionRequirement.None, accessorFactory: Factory);
        return accessor.CreatePropertyDescriptor(engine, target, member.Name);
    }

    internal static Type GetClrType(object obj, Type? type)
    {
        if (type is null || type == typeof(object))
        {
            return obj.GetType();
        }

        var underlyingType = Nullable.GetUnderlyingType(type);
        if (underlyingType is not null)
        {
            return underlyingType;
        }

        return type;
    }

    /// <summary>
    /// The one delegate every wrapper's materialized <c>@@iterator</c> calls, which is how
    /// <see cref="OwnIteratorIsMaterialized"/> recognizes that function.
    /// </summary>
    private static readonly JsCallDelegate _iteratorFunction = Iterator;

    private static JsValue Iterator(JsValue thisObject, JsCallArguments arguments)
    {
        var wrapper = UnwrapReceiver(thisObject, "[Symbol.iterator]");

        return wrapper._typeDescriptor.IsDictionary
            ? new DictionaryIterator(wrapper._engine, wrapper)
            : new EnumerableIterator(wrapper._engine, (IEnumerable) wrapper.Target);
    }

    private GetSetPropertyDescriptor MaterializeLengthProperty()
    {
        _lengthPropertyPending = false;
        // create a forwarder to produce length from Count or Length if one of them is present
        var functionInstance = new ClrFunction(_engine, "length", _lengthFunction);
        var descriptor = new GetSetPropertyDescriptor(functionInstance, Undefined, PropertyFlag.Configurable);
        SetProperty(KnownKeys.Length, descriptor);
        return descriptor;
    }

    /// <summary>
    /// The <c>length</c> forwarder's getter, one delegate for every wrapper so that <see cref="IsLengthForwarder"/>
    /// can recognize it.
    /// </summary>
    private static readonly JsCallDelegate _lengthFunction = GetLength;

    private static JsNumber GetLength(JsValue thisObject, JsCallArguments arguments)
    {
        var wrapper = UnwrapReceiver(thisObject, "length");
        return JsNumber.Create((int) (wrapper.ReadLengthProperty() ?? 0));
    }

    /// <summary>
    /// The value of the exposed type's <see cref="TypeDescriptor.LengthProperty"/>, or <see langword="null"/> when it
    /// has none.
    /// </summary>
    /// <remarks>
    /// <see cref="Create(Engine, object, Type)"/> takes any type, also one the target does not implement. Such a
    /// target has no length to read, which is a TypeError and not the <see cref="TargetException"/> of the reflected
    /// read, which script could not catch.
    /// </remarks>
    private object? ReadLengthProperty()
    {
        var property = _typeDescriptor.LengthProperty;
        if (property is null)
        {
            return null;
        }

        if (!property.DeclaringType!.IsInstanceOfType(Target))
        {
            Throw.TypeError(_engine.Realm, "Cannot read the length of a host object that does not implement the type it is exposed as");
        }

        return HostException.InvokeEntryMember(property.GetMethod!, Target);
    }

    /// <summary>
    /// Resolves the <see cref="ObjectWrapper"/> receiver for the host helper functions above (the
    /// Symbol.iterator implementation and the length getter). Script code can extract these functions
    /// and re-target them (e.g. <c>f.call({})</c>) or invoke them through a (possibly revoked) Proxy,
    /// so a foreign or revoked receiver must surface as a JavaScript TypeError instead of a CLR crash.
    /// </summary>
    private static ObjectWrapper UnwrapReceiver(JsValue thisObject, string functionName)
    {
        var current = thisObject;
        while (JsProxy.TryAs(current, out var proxy))
        {
            if (proxy.IsRevoked)
            {
                Throw.TypeError(proxy.Engine.Realm, $"Cannot perform '{functionName}' on a proxy that has been revoked");
            }

            current = proxy._target;
        }

        if (current is ObjectWrapper wrapper)
        {
            return wrapper;
        }

        var message = $"Method '{functionName}' called on incompatible receiver";
        if (current is ObjectInstance objectInstance)
        {
            Throw.TypeError(objectInstance.Engine.Realm, message);
        }

        // primitive receiver, no engine reachable - converted to a JS TypeError by the interpreter
        Throw.TypeErrorNoEngine(message);
        return null!;
    }

    internal override ulong GetSmallestIndex(ulong length)
    {
        return Target is ICollection ? 0 : base.GetSmallestIndex(length);
    }

    public override bool Equals(object? obj) => Equals(obj as ObjectWrapper);

    public override bool Equals(JsValue? other) => Equals(other as ObjectWrapper);

    public bool Equals(ObjectWrapper? other)
    {
        if (ReferenceEquals(null, other))
        {
            return false;
        }

        if (ReferenceEquals(this, other))
        {
            return true;
        }

        return Equals(Target, other.Target);
    }

    public override int GetHashCode() => Target.GetHashCode();

    private sealed class DictionaryIterator : IteratorInstance
    {
        private readonly ObjectWrapper _target;
        private readonly IEnumerator<JsValue> _enumerator;
        private bool _released;

        public DictionaryIterator(Engine engine, ObjectWrapper target) : base(engine)
        {
            _target = target;
            _enumerator = target.EnumerateOwnPropertyKeys(Types.String).GetEnumerator();
        }

        /// <summary>
        /// The native close IteratorClose reaches when a loop over the dictionary is left early, after a <c>return</c>
        /// or in place of one (https://tc39.es/ecma262/#sec-iteratorclose): the key sequence is suspended inside its
        /// <c>foreach</c> over the host's keys, and disposing it is what disposes the host's key enumerator
        /// (sebastienros/jint#4410, sebastienros/jint#4406). One that runs to the end needs nothing more, since the
        /// sequence's own <c>foreach</c> has disposed it by then. Once only: a close through a CreateAsyncFromSyncIterator
        /// wrapper can reach it from the wrapper's <c>return</c> and from the loop's close both.
        /// </summary>
        private protected override void CloseNativeState(CompletionType completion)
        {
            if (_released)
            {
                return;
            }

            _released = true;
            try
            {
                _enumerator.Dispose();
            }
            catch (Exception e) when (completion == CompletionType.Throw && !Throw.MustPropagateHostException(e))
            {
                // IteratorClose step 5: the throw that is closing the iterator wins over the host's.
            }
        }

        public override bool TryIteratorStep(out ObjectInstance nextItem)
        {
            var completed = false;
            try
            {
                var hasNext = _enumerator.MoveNext();
                _engine.CheckAmortizedConstraintsAtHostBoundary();
                if (hasNext)
                {
                    var key = _enumerator.Current;
                    nextItem = IteratorResult.CreateKeyValueIteratorPosition(_engine, key, _target.Get(key));
                    completed = true;
                    return true;
                }

                completed = true;
            }
            finally
            {
                // A step that throws completes IteratorStepValue abruptly, which marks the record done, so no
                // IteratorClose follows: dispose the key sequence here, as a foreach would (sebastienros/jint#4410).
                // A failed key read has disposed it already; a failed value read leaves it suspended in its foreach.
                // The native close, never IteratorClose: no `return` is read or called for a step that failed.
                if (!completed)
                {
                    CloseNativeState(CompletionType.Throw);
                }
            }

            nextItem = IteratorResult.CreateKeyValueIteratorPosition(_engine);
            return false;
        }
    }

    private sealed class EnumerableIterator : IteratorInstance
    {
        // The host's enumerator until it is released, then ReleasedEnumerator.Instance, which answers done; a step
        // after the release therefore costs what any step costs and touches nothing the host has disposed.
        private IEnumerator _enumerator;

        public EnumerableIterator(Engine engine, IEnumerable target) : base(engine)
        {
            _enumerator = target.GetEnumerator();
        }

        // The native close IteratorClose reaches when the iterator is left early, after a `return` or in place of one
        // (sebastienros/jint#4406). Release disposes once, however often this is reached.
        private protected override void CloseNativeState(CompletionType completion)
        {
            try
            {
                Release();
            }
            catch (Exception e) when (completion == CompletionType.Throw && !Throw.MustPropagateHostException(e))
            {
                // IteratorClose step 5 (https://tc39.es/ecma262/#sec-iteratorclose): the throw that is closing the
                // iterator wins over one from the host's Dispose.
            }
        }

        public override bool TryIteratorStep(out ObjectInstance nextItem)
        {
            var completed = false;
            try
            {
                var hasNext = _enumerator.MoveNext();
                _engine.CheckAmortizedConstraintsAtHostBoundary();
                if (hasNext)
                {
                    nextItem = IteratorResult.CreateValueIteratorPosition(_engine, FromObject(_engine, _enumerator.Current));
                    completed = true;
                    return true;
                }

                completed = true;
            }
            finally
            {
                // A step that throws - the host's MoveNext or Current, the conversion, a constraint - completes
                // IteratorStepValue abruptly, which marks the record done, so no IteratorClose follows: dispose the
                // host's enumerator here, as a foreach does when MoveNext throws (sebastienros/jint#4410). The native
                // close, never IteratorClose: no `return` is read or called for a step that failed.
                if (!completed)
                {
                    CloseNativeState(CompletionType.Throw);
                }
            }

            // Done. IteratorClose runs only for an abrupt completion (https://tc39.es/ecma262/#sec-iteratorclose), so
            // nothing else releases the host's enumerator, which a C# foreach disposes at this point too
            // (sebastienros/jint#4410).
            Release();
            nextItem = IteratorResult.CreateKeyValueIteratorPosition(_engine);
            return false;
        }

        // Disposes the host's enumerator once, whichever of the end, a close or a failed step comes first. Out of line,
        // so the step that every iteration takes keeps the size it had.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private void Release()
        {
            var enumerator = _enumerator;
            if (enumerator is not ReleasedEnumerator)
            {
                _enumerator = ReleasedEnumerator.Instance;
                (enumerator as IDisposable)?.Dispose();
            }
        }

        private sealed class ReleasedEnumerator : IEnumerator
        {
            internal static readonly ReleasedEnumerator Instance = new();

            // Never read: MoveNext answers false.
            public object Current => Undefined;

            public bool MoveNext() => false;

            public void Reset()
            {
            }
        }
    }
}
