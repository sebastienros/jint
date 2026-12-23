using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using Jint.Native;
using Jint.Native.Array;
using Jint.Native.Function;
using Jint.Native.Object;
using Jint.Runtime.Descriptors;
using Jint.Runtime.Environments;
using Jint.Runtime.Interop;

namespace Jint.Runtime.Interpreter.Expressions;

/// <summary>
/// http://www.ecma-international.org/ecma-262/5.1/#sec-11.2.1
/// </summary>
internal sealed class JintMemberExpression : JintExpression
{
    /// <summary>
    /// How many links may sit between a cached receiver and the holder of the member it reads. It bounds two
    /// things and nothing else: the array one warmed site allocates, and the reference-plus-integer comparisons
    /// a warm hit runs before it may trust the entry — both of which stay far below the <c>GetOwnProperty</c>
    /// per level they replace, which is why the bound is generous rather than tight. Eight covers what real
    /// hierarchies reach: a DOM member declared on <c>EventTarget.prototype</c> and read off an
    /// <c>HTMLParagraphElement</c> sits four links up, and a <c>class</c> hierarchy rarely reaches three. A
    /// chain longer than this still resolves — <see cref="ReadAfterOwnMissUncached"/> hands the rest of the walk
    /// to the deepest link it reached — it simply resolves uncached, every time.
    /// </summary>
    private const int MaxCachedPrototypeChainLinks = 8;

    private readonly MemberExpression _memberExpression;
    private readonly JintExpression _objectExpression;
    private readonly JintExpression? _propertyExpression;
    private readonly JsValue? _determinedProperty;
    private readonly bool _objectExpressionCanShortCircuit;
    private readonly bool _computedReadEligible;
    private readonly JintIdentifierExpression? _computedIndexIdentifier;
    private readonly bool _hasDeterminedArrayIndex;
    private readonly uint _determinedArrayIndex;
    // Not readonly: a call or a tagged template whose callee this is clears it at build time (see
    // HandsOnBaseAsReceiver).
    private bool _objectReadKeepsRawEnvironmentWalk;
    private ObjectInstance? _cachedReadObject;
    private PropertyDescriptor? _cachedReadDescriptor;
    private uint _cachedReadVersion;

    // Shape-keyed inline cache for shape-mode receivers (read / member-call / write share these because
    // a member node serves a single role and reads the same property name). A Shape is immutable, so a
    // matching shape reference proves the slot index is still valid — no version check, and the cache
    // hits across *all* objects of the same layout, not just the previously-seen instance.
    private Shape? _cachedShape;
    private int _cachedShapeSlot;

    // Shape-add transition inline cache for constructor-style property initialization (`this.x = v` on
    // a ShapeBuilding JsObject where `x` is not yet an own property). Lazily allocated only on sites
    // that actually add properties to ShapeBuilding objects so read-only member nodes stay compact.
    private ShapeAddCache? _shapeAddCache;

    private sealed class ShapeAddCache
    {
        public Shape FromShape = null!;
        public Shape ToShape = null!;
        public int Slot;
        public ObjectInstance? Proto0;
        public uint Proto0Version;
        public ObjectInstance? Proto1;
        public uint Proto1Version;
    }

    // Prototype-member inline cache: resolves `obj.member` where `member` lives anywhere on obj's prototype
    // chain (arr.push, date.getTime, and — since the chain form below — a getter or method a
    // `class C extends B extends A` declares on A.prototype, or a DOM member declared on Node.prototype and
    // read off an element three interfaces below it). The own-property caches above only handle own
    // properties, so without this every such read/call re-walks the chain and probes each level's dictionary.
    //
    // Validity: same receiver (so a per-site monomorphic hit), receiver own-shape unchanged (no own property
    // added that would shadow), the chain from receiver to holder still linked exactly as recorded (nothing
    // re-pointed by [[SetPrototypeOf]], nothing inserted or removed), no intermediate link having gained an
    // own property of this name, and the holder's own-property shape unchanged (member not redefined or
    // removed). Exotic receivers and links (Proxy/TypedArray/IteratorResult) are excluded via
    // InternalTypes.ExoticGet, and every object whose _propertiesVersion cannot witness this property name is
    // excluded by CanCacheAgainstReceiverVersion and ObjectInstance.VersionWitnessesOwnProperty.
    private ObjectInstance? _cachedProtoReceiver;
    private uint _cachedProtoReceiverVersion;
    private ObjectInstance? _cachedProtoHolder;
    private uint _cachedProtoHolderVersion;
    private PropertyDescriptor? _cachedProtoDescriptor;

    // The links STRICTLY BETWEEN the receiver and the holder, nearest-first, each paired with the
    // _propertiesVersion it carried when the entry was created. Null when the holder is the receiver's direct
    // prototype — the shape every entry had before deep chains were cacheable, and the one the validity check
    // still serves without touching this field beyond a single null test.
    private PrototypeChainLink[]? _cachedProtoChain;

    // String-receiver method cache for member calls (str.slice(...)): a primitive string receiver has no
    // own properties beyond `length` and index-coercible names, and those are excluded at build time
    // (_stringReceiverCallEligible), so resolution is prototype-only — the method descriptor is read
    // straight off the realm's %String.prototype% and cached under the same holder-identity +
    // _propertiesVersion guard as the prototype-method cache above. The receiver itself is never boxed
    // or materialized (no ToString/Length touch on lazy CustomString implementations).
    private ObjectInstance? _cachedStringProtoHolder;
    private uint _cachedStringProtoHolderVersion;
    private PropertyDescriptor? _cachedStringProtoDescriptor;
    private readonly bool _stringReceiverCallEligible;

    // Whether this node reads the literal name `length`, decided once at build time so that the host
    // array-like lane below costs every other member node a single field test rather than a type check.
    private readonly bool _readsLengthName;

    // Member-call eligibility is a pure function of this node's shape, so it is decided once in the
    // constructor instead of re-deriving four type tests on every call this node is the callee of —
    // JintCallExpression probes it before every member call it dispatches.
    private readonly bool _fastCallEligible;

    // ObjectWrapper member cache: interop receivers carry InternalTypes.ExoticGet (members resolve against
    // the wrapped CLR object), so none of the caches above apply and every host.value read/write walks
    // ObjectWrapper.Get/Set → GetOwnProperty → dictionary probe → reflection accessor. But once
    // ObjectWrapper.GetOwnProperty has resolved a member it stores the descriptor in the wrapper's own
    // _properties and every subsequent Get/Set consults that stored instance first — so receiver identity +
    // _propertiesVersion prove the stored descriptor is still exactly what the wrapper would hand back, and
    // reads/writes can go straight through it. The cached descriptor stays live: a CLR property's
    // ReflectionDescriptor re-invokes the CLR getter/setter on every use, so host-side value changes remain
    // visible and JS-side writes reach the CLR setter. Any define/redefine/delete on the wrapper bumps the
    // version and re-resolves. Population is gated by ObjectWrapper.TryGetInlineCacheableDescriptor (exact
    // ObjectWrapper type only, no dictionary targets, no ICollection `length`, no custom member accessor);
    // _cachedWrapperDescriptor is non-null whenever _cachedWrapper is.
    private ObjectWrapper? _cachedWrapper;
    private uint _cachedWrapperVersion;
    private PropertyDescriptor? _cachedWrapperDescriptor;

    private static readonly JsValue _nullMarker = new JsString("NULL MARKER");

    // Set by the next link of the same optional chain (see JintExpression.EnableShortCircuitPropagation):
    // true means this node's short circuit is consumed by its parent link, false means this node is the
    // outermost link and its short circuit is the chain's value, i.e. a real undefined.
    private bool _propagatesShortCircuit;

    public JintMemberExpression(MemberExpression expression) : base(expression)
    {
        _memberExpression = (MemberExpression) _expression;
        _objectExpression = Build(_memberExpression.Object);
        _objectExpressionCanShortCircuit = CanShortCircuit(_memberExpression.Object);
        _objectReadKeepsRawEnvironmentWalk = _objectExpression is JintIdentifierExpression { HasEvalOrArguments: true };

        // A ChainExpression object is a chain of its own whose value has already been taken (`(a?.b).c`),
        // so its short circuit is a real undefined and this member access must run against it — that is the
        // whole difference the parentheses make. Anything else is the same chain continuing.
        if (_objectExpressionCanShortCircuit && _memberExpression.Object.Type != NodeType.ChainExpression)
        {
            _objectExpression.EnableShortCircuitPropagation();
        }

        // Computed reads like a[i] / a[i][j] / a[0] (but not super[i] or optional a?.[i]) can take a
        // dense-array fast path in GetValue that resolves base+index without a Reference rent.
        _computedReadEligible = _memberExpression.Computed
            && !_memberExpression.Optional
            && !_objectExpressionCanShortCircuit
            && _objectExpression is not JintSuperExpression;

        var determined = _expression.UserData as JsValue ?? InitializeDeterminedProperty(_memberExpression, cache: false);

        if (ReferenceEquals(determined, _nullMarker))
        {
            _propertyExpression = Build(_memberExpression.Property);
            _determinedProperty = null;
            if (_computedReadEligible && _propertyExpression is JintIdentifierExpression computedIndexIdentifier)
            {
                _computedIndexIdentifier = computedIndexIdentifier;
            }
        }
        else
        {
            _determinedProperty = determined;
            if (_computedReadEligible
                && determined is JsNumber determinedNumber
                && ArrayInstance.IsArrayIndex(determinedNumber, out var determinedArrayIndex))
            {
                _hasDeterminedArrayIndex = true;
                _determinedArrayIndex = determinedArrayIndex;
            }
        }

        _fastCallEligible = _propertyExpression is null
                            && _determinedProperty is JsString
                            && !_memberExpression.Optional
                            && !_objectExpressionCanShortCircuit
                            && _objectExpression is not JintSuperExpression;

        _stringReceiverCallEligible = _fastCallEligible && !CanBeOwnStringInstanceProperty((JsString) _determinedProperty!);

        _readsLengthName = _propertyExpression is null
                           && _determinedProperty is JsString determinedName
                           && CommonProperties.Length.Equals(determinedName);
    }

    /// <summary>
    /// Whether a literal property name can resolve to an OWN property of a boxed string: <c>length</c>,
    /// or any name whose <c>ToNumber</c> coercion is a non-negative int32 — <see cref="Native.String.StringInstance"/>.GetOwnProperty
    /// coerces the name, so "0", "01", "0x1", "1e1", " 1", "-0" and even "" can all address a character.
    /// Such names shadow the prototype on string receivers and must never engage the prototype-only
    /// string-method call cache.
    /// </summary>
    private static bool CanBeOwnStringInstanceProperty(JsString name)
    {
        if (CommonProperties.Length.Equals(name))
        {
            return true;
        }

        // Mirrors StringInstance.IsInt32 + the index >= 0 probe; the < length half is receiver-specific,
        // so any non-negative int32 coercion is (conservatively) treated as a possible own index.
        // NaN/Infinity/fractional/negative coercions can never address a character; -0 compares >= 0
        // and is correctly denied.
        var number = TypeConverter.ToNumber(name);
        return number >= 0 && number <= int.MaxValue && (int) number == number;
    }

    /// <summary>
    /// Build-time probe for the comparison lane's member-bound form: a non-computed, non-optional
    /// `.length` read off a plain identifier (`i &lt; arr.length` / `i &lt; s.length`).
    /// </summary>
    internal bool TryGetIdentifierLengthShape([NotNullWhen(true)] out JintIdentifierExpression? baseIdentifier)
    {
        baseIdentifier = null;
        if (_memberExpression.Computed
            || _memberExpression.Optional
            || _objectExpressionCanShortCircuit
            || _objectExpression is not JintIdentifierExpression identifierBase
            || _determinedProperty is not JsString name
            || !string.Equals(name.ToString(), "length", StringComparison.Ordinal))
        {
            return false;
        }

        baseIdentifier = identifierBase;
        return true;
    }

    /// <summary>
    /// Build-time probe for arithmetic-lane leaves: a computed read whose index is an identifier
    /// or a numeric constant. The returned object expression lets the lane compose chains
    /// (`m[i][j]` probes the outer member, then its inner member, down to an identifier base) —
    /// shapes it can later read purely via slot-resolved dense access.
    /// </summary>
    internal bool TryGetComputedIndexShape(
        [NotNullWhen(true)] out JintExpression? objectExpression,
        out JintIdentifierExpression? indexIdentifier,
        out uint constantIndex)
    {
        objectExpression = null;
        indexIdentifier = null;
        constantIndex = 0;

        if (!_computedReadEligible)
        {
            return false;
        }

        if (_determinedProperty is JsNumber determinedNumber
            && ArrayInstance.IsArrayIndex(determinedNumber, out constantIndex))
        {
            objectExpression = _objectExpression;
            return true;
        }

        if (_propertyExpression is JintIdentifierExpression identifierIndex)
        {
            objectExpression = _objectExpression;
            indexIdentifier = identifierIndex;
            return true;
        }

        return false;
    }

    internal static JsValue InitializeDeterminedProperty(MemberExpression expression, bool cache)
    {
        JsValue? property = null;
        if (!expression.Computed)
        {
            if (expression.Property is Identifier identifier)
            {
                property = cache ? JsString.CachedCreate(identifier.Name) : JsString.Create(identifier.Name);
            }
        }
        else if (expression.Property.Type == NodeType.Literal)
        {
            property = JintLiteralExpression.ConvertToJsValue((Literal) expression.Property);
        }

        return property ?? _nullMarker;
    }

    internal override void EnableShortCircuitPropagation() => _propagatesShortCircuit = true;

    /// <summary>
    /// Called at build time by a call or a tagged template whose callee this is. The base becomes the callee's
    /// <c>this</c> (https://tc39.es/ecma262/#sec-evaluatecall), so an <c>arguments</c> base is handed on rather
    /// than only read from, and has to be resolved through the identifier read that marks the object as having
    /// escaped the frame instead of the raw walk that keeps it poolable.
    /// </summary>
    internal void HandsOnBaseAsReceiver() => _objectReadKeepsRawEnvironmentWalk = false;

    /// <summary>
    /// What this link returns when the chain short-circuits here or below: the signal when the next link
    /// is waiting for it, and the chain's actual value — <c>undefined</c> — when this is the outermost
    /// link. Only ever reached from a link that can short-circuit, which is exactly the shape whose fast
    /// paths <see cref="_objectExpressionCanShortCircuit"/> and <c>_memberExpression.Optional</c> disarm.
    /// </summary>
    private JsValue ShortCircuit() => _propagatesShortCircuit ? ShortCircuited : JsValue.Undefined;

    protected override object EvaluateInternal(EvaluationContext context)
    {
        JsValue? actualThis = null;
        object? baseReferenceName = null;
        JsValue? baseValue = null;

        // Non-null only for `super[expr]`, whose super base must not be resolved until after `expr`
        // has been evaluated - see the comment on the super branch below.
        FunctionEnvironment? deferredSuperEnvironment = null;

        var engine = context.Engine;
        ref readonly var executionContext = ref engine.ExecutionContext;
        var strict = executionContext.Strict;
        var suspendable = executionContext.Suspendable;

        // A super base is derived from the running execution context, not from evaluating the object
        // side, so a resume re-derives it rather than reading it back - which is also what keeps the
        // deferral below intact across `super[await x]`.
        if (suspendable is { IsResuming: true }
            && _objectExpression is not JintSuperExpression
            && suspendable.Data.TryGet(this, out MemberExpressionSuspendData? suspendData))
        {
            // Resume: reuse the previously-resolved object state so a side-effectful
            // object expression (e.g. getObj()[await x]) doesn't run twice.
            baseValue = suspendData!.BaseValue;
            baseReferenceName = suspendData.BaseReferenceName;
            actualThis = suspendData.ActualThis;
        }
        else
        {
            if (_objectExpression is JintIdentifierExpression identifierExpression)
            {
                baseReferenceName = identifierExpression.Identifier.Key.Name;
                if (_objectReadKeepsRawEnvironmentWalk)
                {
                    // `arguments[i]` / `eval.x`: GetValue's HandOn would materialize the arguments object and
                    // permanently opt the frame's JsArguments out of pooling; the raw walk
                    // returns the live object and mapped-index reads stay on the parameter map. Sound only
                    // because the object goes no further than this access: a callee is told otherwise
                    // (HandsOnBaseAsReceiver), and a closure's late read is answered by a snapshot taken at
                    // instantiation (State.ArgumentsMayOutliveCall).
                    var env = engine.ExecutionContext.LexicalEnvironment;
                    JintEnvironment.TryGetIdentifierEnvironmentWithBindingValue(
                        env,
                        identifierExpression.Identifier,
                        strict,
                        out _,
                        out baseValue);
                }
                else
                {
                    // Route through the identifier node's slot/global caches instead of walking
                    // the environment chain on every evaluation; unresolvable and TDZ bases
                    // throw the same ReferenceError the generic fallback would produce.
                    baseValue = identifierExpression.GetValue(context);
                }
            }
            else if (_objectExpression is JintThisExpression thisExpression)
            {
                baseValue = (JsValue?) thisExpression.GetValue(context);
            }
            else if (_objectExpression is JintSuperExpression)
            {
                // https://tc39.es/ecma262/#sec-super-keyword-runtime-semantics-evaluation
                // `super [ Expression ]` evaluates Expression (steps 3-4) and only then calls
                // MakeSuperPropertyReference, whose GetSuperBase reads [[HomeObject]].[[Prototype]].
                // So a side effect in Expression that re-points the home object's prototype - the
                // whole point of staging/sm/class/superPropOrdering.js - is observed by the lookup.
                // `super . IdentifierName` has no such expression and resolves its base immediately.
                var env = (FunctionEnvironment) engine.ExecutionContext.GetThisEnvironment();
                actualThis = env.GetThisBinding();
                if (_propertyExpression is null)
                {
                    baseValue = env.GetSuperBase();
                }
                else
                {
                    deferredSuperEnvironment = env;
                }
            }

            if (baseValue is null && deferredSuperEnvironment is null)
            {
                // fast checks failed
                var baseReference = _objectExpression.Evaluate(context);
                if (context.IsSuspended())
                {
                    // The object-side expression itself suspended (e.g. it's a call
                    // expression with an awaiting argument). Do NOT save suspend data:
                    // on resume we re-evaluate _objectExpression so it produces the
                    // real result via its own resume mechanism.
                    //
                    // What comes back is a sentinel Reference(undefined, undefined), and it is only ever a
                    // placeholder for the shape of the answer: every caller owes an IsSuspended() check
                    // before it reads one. That used to be asserted here as though it held; it did not, and
                    // completing the read through Reference(undefined, undefined) raised a TypeError inside
                    // a frame that was already suspended, which then wiped the statement-list resume
                    // position on its way out and replayed the whole body (sebastienros/jint#4086). The
                    // checks are in JintMemberExpression.GetValue (both lanes) and GetCalleeForCall,
                    // JintCallExpression (callee and argument list), JintUnaryExpression (typeof, delete),
                    // JintUpdateExpression, JintAssignmentExpression (both forms),
                    // DestructuringPatternAssignmentExpression and JintTaggedTemplateExpression - a new
                    // consumer of an evaluated member reference owes one too.
                    return context.Engine._referencePool.Rent(JsValue.Undefined, JsValue.Undefined, strict, thisValue: null);
                }
                if (ReferenceEquals(ShortCircuited, baseReference))
                {
                    // A link below short-circuited. Stop here without evaluating the property expression
                    // — `undefined?.x[y + 1]` must not evaluate `y + 1` — and hand the signal on.
                    return ShortCircuit();
                }
                if (baseReference is Reference reference)
                {
                    baseReferenceName = reference.ReferencedName;
                    baseValue = engine.GetValue(reference, returnReferenceToPool: true);
                }
                else
                {
                    baseValue = engine.GetValue(baseReference, returnReferenceToPool: false);
                }
            }

            // Only this link's own `?.` short-circuits. An object expression that merely *contains* one
            // (`({})?.a` in `({})?.a['b']`) has already decided not to short-circuit and produced a
            // genuine undefined, so this access must run against it and throw. A deferred super base
            // leaves baseValue null here but cannot reach this test: bare `super` is not a
            // MemberExpression, so `super?.x` is a SyntaxError and Optional is always false for one.
            if (_memberExpression.Optional && baseValue!.IsNullOrUndefined())
            {
                return ShortCircuit();
            }
        }

        var property = _determinedProperty ?? _propertyExpression!.GetValue(context);

        // Unconditional, suspension included: GetSuperBase reads [[HomeObject]].[[Prototype]], and a
        // [[HomeObject]] is always an ordinary object, so this is a field read with nothing observable
        // about when it happens - only about what it happens *after*. A suspended pass still needs a
        // base for the Reference it hands back, and the resumed pass re-derives it after re-evaluating
        // the property expression, which is where the ordering guarantee actually has to hold.
        if (deferredSuperEnvironment is not null)
        {
            baseValue = deferredSuperEnvironment.GetSuperBase();
        }

        if (context.IsSuspended())
        {
            // Property-side suspended. Save the resolved object state so resume
            // doesn't re-evaluate the (potentially side-effectful) object side.
            if (suspendable is not null && _objectExpression is not JintSuperExpression)
            {
                var data = suspendable.Data.GetOrCreate<MemberExpressionSuspendData>(this);
                data.BaseValue = baseValue!;
                data.BaseReferenceName = baseReferenceName;
                data.ActualThis = actualThis;
            }
        }
        else
        {
            suspendable?.Data.Clear(this);
        }

        if (property.IsPrivateName())
        {
            return MakePrivateReference(engine, baseValue!, property);
        }

        return context.Engine._referencePool.Rent(baseValue!, property, strict, thisValue: actualThis);
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-makeprivatereference
    /// </summary>
    private static Reference MakePrivateReference(Engine engine, JsValue baseValue, JsValue privateIdentifier)
    {
        var privEnv = engine.ExecutionContext.PrivateEnvironment;
        var privateName = privEnv!.ResolvePrivateIdentifier(privateIdentifier.ToString());
        return engine._referencePool.Rent(baseValue, privateName!, strict: true, thisValue: null);
    }

    /// <summary>
    /// Override GetValue to provide proper error location when base is null/undefined.
    /// For read operations, the error should be thrown with the property node's location.
    /// </summary>
    public override JsValue GetValue(EvaluationContext context)
    {
        // Fast path for common property reads (e.g. obj.prop) where we can avoid creating and resolving a Reference.
        var engine = context.Engine;
        if (_propertyExpression is null
            && _determinedProperty is JsString determinedProperty
            && !_memberExpression.Optional
            && !_objectExpressionCanShortCircuit
            && !engine._resolverWatchesValueBase
            && _objectExpression is not JintSuperExpression)
        {
            var baseValue = _objectExpression.GetValue(context);
            if (context.IsSuspended())
            {
                return JsValue.Undefined;
            }

            if (baseValue.IsNullOrUndefined())
            {
                if (engine._nullishPropagatesInline)
                {
                    // The recognized NullPropagatingReferenceResolver yields the base itself for a nullish
                    // base. Serving it here is what the whole recognition is for: no Reference rent, no
                    // interface call, and no error message built only to be discarded. Returning a value is
                    // mandatory rather than merely faster — merely suppressing the throw would fall through to
                    // GetV, whose ToObject(null) raises a different and worse error.
                    return baseValue;
                }

                if (engine._resolverWatchesNullishBase)
                {
                    // A resolver subscribed to null/undefined bases can substitute a value for this read
                    // (the null-propagation use case), and only Engine.GetValue's TryPropertyReference lane
                    // offers it that chance. Complete through a Reference rented from the already-resolved
                    // base — the base is not re-evaluated, so nothing observable happens twice.
                    var nullishBaseReference = engine._referencePool.Rent(baseValue, determinedProperty, engine.ExecutionContext.Strict, thisValue: null);
                    return CompleteReadFromReference(context, engine, nullishBaseReference);
                }

                TypeConverter.CheckObjectCoercible(engine, baseValue, _memberExpression.Property, Throw.SafeToDisplayString(determinedProperty));
            }

            context.LastSyntaxElement = _expression;

            if (baseValue.IsObject())
            {
                var baseObject = baseValue.AsObjectNoTypeCheck();
                // One AND against the pair, then two compares against it. Testing the pair rather than
                // ShapeMode alone is what keeps the plain arm below identical to what it was before lazy
                // layout slots existed: an object with no lazy slots takes the same single AND+CMP it always
                // did, and only an object that can actually hold an unmaterialized slot pays the checked read.
                var shapeFlags = baseObject._type & (InternalTypes.ShapeMode | InternalTypes.HasLazySlots);
                if (shapeFlags == InternalTypes.ShapeMode)
                {
                    // Shape-keyed read: a matching shape proves the slot index; read it straight out of
                    // the slot array (no descriptor, no dictionary). Misses re-resolve the slot for the
                    // new shape; an own-property miss (inherited / absent) falls to the full Get.
                    var shapeObj = Unsafe.As<JsObject>(baseObject);
                    var shape = shapeObj.ShapeOf;
                    if (ReferenceEquals(shape, _cachedShape))
                    {
                        return shapeObj.GetSlot(_cachedShapeSlot);
                    }

                    if (shape.TryGetSlot(determinedProperty.ToString(), out var slot))
                    {
                        _cachedShape = shape;
                        _cachedShapeSlot = slot;
                        return shapeObj.GetSlot(slot);
                    }

                    // Slot miss ⇒ no own string property (any non-shapeable property would have deopted).
                    return ReadAfterOwnMiss(baseObject, determinedProperty, ownMissConfirmed: true);
                }

                if (shapeFlags == (InternalTypes.ShapeMode | InternalTypes.HasLazySlots))
                {
                    // Same cache, same slot indices, one checked read: a slot still holding an
                    // unmaterialized lazy layout slot runs its factory here and memoizes into the slot.
                    // _cachedShape/_cachedShapeSlot are deliberately SHARED with the plain arm: a shape maps
                    // names to slots identically whatever the object's slots currently hold — a lazy layout's
                    // shape is the very shape an object literal of the same keys interns — and an object
                    // carrying the flag can never enter the plain arm, so a hit resolved by either arm is
                    // valid for the other. Once every lazy slot is materialized the flag clears and the
                    // object is served by the plain arm, indistinguishable from a literal.
                    var lazyObj = Unsafe.As<JsObject>(baseObject);
                    var lazyShape = lazyObj.ShapeOf;
                    if (ReferenceEquals(lazyShape, _cachedShape))
                    {
                        return lazyObj.GetSlotForRead(_cachedShapeSlot);
                    }

                    if (lazyShape.TryGetSlot(determinedProperty.ToString(), out var lazySlot))
                    {
                        _cachedShape = lazyShape;
                        _cachedShapeSlot = lazySlot;
                        return lazyObj.GetSlotForRead(lazySlot);
                    }

                    return ReadAfterOwnMiss(baseObject, determinedProperty, ownMissConfirmed: true);
                }

                if ((baseObject._type & (InternalTypes.PlainObject | InternalTypes.BuiltinShapeMode)) != InternalTypes.Empty)
                {
                    // Version-based inline cache: as long as the same object is read and its own-property
                    // shape (descriptor add/replace/remove) hasn't changed since we cached, the previously
                    // resolved descriptor reference is still valid — even for configurable properties.
                    if (ReferenceEquals(baseObject, _cachedReadObject)
                        && baseObject._propertiesVersion == _cachedReadVersion
                        && _cachedReadDescriptor is not null)
                    {
                        return ObjectInstance.UnwrapJsValue(_cachedReadDescriptor, baseObject);
                    }

                    var ownDescriptor = baseObject.GetOwnProperty(determinedProperty);
                    if (!ReferenceEquals(ownDescriptor, PropertyDescriptor.Undefined))
                    {
                        _cachedReadObject = baseObject;
                        _cachedReadVersion = baseObject._propertiesVersion;
                        _cachedReadDescriptor = ownDescriptor;

                        return ObjectInstance.UnwrapJsValue(ownDescriptor, baseObject);
                    }

                    // GetOwnProperty already proved the own-property miss for this receiver.
                    _cachedReadObject = null;
                    _cachedReadDescriptor = null;
                    return ReadAfterOwnMiss(baseObject, determinedProperty, ownMissConfirmed: true);
                }

                _cachedReadObject = null;
                _cachedReadDescriptor = null;
                return ReadFromNonPlainReceiver(baseObject, determinedProperty);
            }

            // JsString primitive: skip ToObject's StringInstance allocation for the hot `s.length`
            // case. `for (var i = 0; i < data.length; i++)` re-reads .length every iteration —
            // observed in dromaeo-string-base64 / sunspider string-base64.
            //
            // Other paths fall through to GetV (which allocates a wrapper but is correct) — the
            // wrapper is needed for spec-compliant numeric-index lookup like t['0'] returning
            // the indexed char via StringInstance.GetOwnProperty's ToNumber coercion. v4.8.0
            // allocated for these too via Engine.GetValue's ToObject path.
            if (baseValue.IsString() && CommonProperties.Length.Equals(determinedProperty))
            {
                return JsNumber.Create((uint) baseValue.AsStringNoTypeCheck().Length);
            }

            return baseValue.GetV(engine.Realm, determinedProperty);
        }

        // Fast path for computed dense-array element reads (a[i], a[i][j], a[0]) in non-suspendable
        // contexts: resolve the base (recursively via GetValue, so chained reads stay rent-free) and
        // the index once, then read the dense slot directly. A miss rents a Reference from the
        // already-resolved operands — no re-evaluation — and completes through the normal path. The
        // Suspendable==null gate means neither operand can suspend, so no suspend bookkeeping is needed.
        // The dense-array hit below only fires for an object (JsArray) base; every other outcome —
        // including a null/undefined base — completes through the rented Reference, which still reaches
        // CheckCoercible and TryPropertyReference. So only a resolver watching non-nullish bases has to
        // disarm this lane.
        if (_computedReadEligible
            && !engine._resolverWatchesValueBase
            && engine.ExecutionContext.Suspendable is null)
        {
            var baseValue = _objectExpression.GetValue(context);

            if (_determinedProperty is null && baseValue is JsArray unboxedFastArray && unboxedFastArray.CanUseFastAccess)
            {
                var propVal = _propertyExpression!.EvaluateNumberOrValue(context, out var propNum);
                context.LastSyntaxElement = _expression;
                if (propVal is null)
                {
                    if (propNum >= 0 && propNum < uint.MaxValue)
                    {
                        var fastIdx = (uint) propNum;
                        if (fastIdx == propNum && unboxedFastArray.TryGetValueFast(fastIdx, out var fastVal))
                        {
                            return fastVal;
                        }
                    }

                    propVal = JsNumber.Create(propNum);
                }

                var unboxedRentedRef = engine._referencePool.Rent(baseValue, propVal, engine.ExecutionContext.Strict, thisValue: null);
                return CompleteReadFromReference(context, engine, unboxedRentedRef);
            }

            var property = _determinedProperty ?? _propertyExpression!.GetValue(context);
            context.LastSyntaxElement = _expression;

            if (baseValue is JsArray genericArray
                && genericArray.CanUseFastAccess
                && property is JsNumber fastIndexNumber
                && ArrayInstance.IsArrayIndex(fastIndexNumber, out var genericIndex)
                && genericArray.TryGetValueFast(genericIndex, out var genericValue))
            {
                return genericValue;
            }

            // Same lane for a host array-like: one virtual TryGetIndex, no Reference and no key object. Sits
            // after the JsArray hit so array traffic is untouched. A false is an authoritative own miss and
            // falls through to the Reference path below, which keeps prototype-resolved indices and
            // out-of-range reads on the full pipeline.
            if (baseValue is ArrayLikeObject genericArrayLike
                && property is JsNumber arrayLikeIndexNumber
                && ArrayInstance.IsArrayIndex(arrayLikeIndexNumber, out var arrayLikeIndex)
                && genericArrayLike.ReadIndex(arrayLikeIndex, out var genericArrayLikeValue))
            {
                return genericArrayLikeValue;
            }

            var rentedReference = engine._referencePool.Rent(baseValue, property, engine.ExecutionContext.Strict, thisValue: null);
            return CompleteReadFromReference(context, engine, rentedReference);
        }

        var result = Evaluate(context);

        // Before the `is not Reference` test rather than after it, because a suspended pass can hand back
        // either kind and neither may be used. A suspension on the object side produces the sentinel
        // Reference(undefined, undefined), and completing that read is what raised a TypeError inside an
        // already-suspended frame (sebastienros/jint#4086); one on the property side produces
        // Reference(base, undefined), whose completion is an observable `base[undefined]` probe that a
        // Proxy or a getter sees. Testing first also keeps a non-Reference signal from escaping as a value.
        // Returns Undefined exactly as the guarded fast lane above does; the caller discards it after its
        // own IsSuspended() check.
        if (context.IsSuspended())
        {
            // Resume re-evaluates this node and rents its own reference, so this one is done with.
            engine._referencePool.Return(result as Reference);
            return JsValue.Undefined;
        }

        if (result is not Reference reference)
        {
            // see JintExpression.GetValue: not a Reference means the protocol guarantees a JsValue
            return Unsafe.As<JsValue>(result);
        }

        return CompleteReadFromReference(context, engine, reference);
    }

    /// <summary>
    /// Completes a read from an already-resolved <see cref="Reference"/>: string-character and
    /// dense-array element fast paths, then the null-base coercibility check, then the full
    /// <see cref="Engine.GetValue(Reference, bool)"/> pipeline. The reference is always returned to
    /// the pool.
    /// </summary>
    private JsValue CompleteReadFromReference(EvaluationContext context, Engine engine, Reference reference)
    {
        // Fast path for string character access: str[intIndex] inside the string. An index outside it is no own
        // property of the string, and is read from the prototype by the full pipeline below (sebastienros/jint#4759).
        if (_memberExpression.Computed
            && reference.Base is JsString str
            && reference.ReferencedName is JsNumber num
            && num.IsInteger())
        {
            var index = num.AsInteger();
            if ((uint) index < (uint) str.Length)
            {
                engine._referencePool.Return(reference);
                return JsString.Create(str[index]);
            }
        }

        // Fast path for dense array element access: arr[intIndex] with a clean prototype chain.
        // Skips Engine.GetValue's property pipeline; holes / out-of-range / sparse arrays fall
        // through (TryGetValueFast returns false) so prototype-chain and length semantics are kept.
        if (_memberExpression.Computed
            && reference.Base is JsArray array
            && array.CanUseFastAccess
            && reference.ReferencedName is JsNumber arrayIndexNumber
            && ArrayInstance.IsArrayIndex(arrayIndexNumber, out var arrayIndex)
            && array.TryGetValueFast(arrayIndex, out var arrayValue))
        {
            engine._referencePool.Return(reference);
            return arrayValue;
        }

        // Host array-like element access, reached when the read arrived here with an already-rented Reference
        // (the non-computed-eligible shapes: optional chaining, super bases, short-circuitable object
        // expressions). Same authoritative-miss rule as the branch in GetValue — a false keeps the read on the
        // full pipeline below.
        if (_memberExpression.Computed
            && reference.Base is ArrayLikeObject arrayLike
            && reference.ReferencedName is JsNumber arrayLikeIndexNumber
            && ArrayInstance.IsArrayIndex(arrayLikeIndexNumber, out var arrayLikeIndex)
            && arrayLike.ReadIndex(arrayLikeIndex, out var arrayLikeValue))
        {
            engine._referencePool.Return(reference);
            return arrayLikeValue;
        }

        // Check if base is null/undefined before calling Engine.GetValue
        // This ensures the error has the correct location (the property access)
        // Per ECMAScript spec, ToObject(base) must happen before ToPropertyKey(property),
        // so we must NOT try to convert property to string for the error message if it's an object.
        // The recognized NullPropagatingReferenceResolver is excluded: the read is completed by
        // Engine.GetValue's matching branch, which returns the nullish base, so nothing may throw on the way
        // there — and the error message this block would build is never used. (Were it reached anyway, the
        // resolver's own CheckCoercible accepts a nullish value, so it still would not throw.)
        if (reference.Base.IsNullOrUndefined() && !engine._nullishPropagatesInline)
        {
            var property = reference.ReferencedName;
            // Only use property for error message if it's already a primitive (won't trigger ToPropertyKey).
            // The rendering goes through the safe helper because a Symbol *is* primitive and
            // TypeConverter.ToString throws for one, which replaced this TypeError with
            // "Cannot convert a Symbol value to a string" for every `nullishBase[someSymbol]` read.
            var referenceName = property.IsPrimitive()
                ? Throw.SafeToDisplayString(property)
                : null;

            TypeConverter.CheckObjectCoercible(engine, reference.Base, _memberExpression.Property, referenceName);
        }

        return engine.GetValue(reference, returnReferenceToPool: true);
    }

    /// <summary>
    /// Whether this member expression can serve as a call's callee via <see cref="GetCalleeForCall"/>
    /// without renting a <see cref="Reference"/>: a non-computed, non-optional literal-name property
    /// access on a non-short-circuiting, non-<c>super</c> base. The base is evaluated once; non-object
    /// misses return <see langword="null"/> so the caller completes via a rented <see cref="Reference"/>
    /// built from the already-evaluated base without double-evaluating anything.
    /// </summary>
    internal bool IsFastCallEligible => _fastCallEligible;

    /// <summary>The statically known string property name; valid whenever <see cref="IsFastCallEligible"/> is true.</summary>
    internal JsString DeterminedPropertyString => (JsString) _determinedProperty!;

    /// <summary>
    /// Resolves a member call's callee and receiver (<paramref name="thisObject"/>) without renting a
    /// <see cref="Reference"/> on the hot object / primitive-string paths. Returns the resolved callee
    /// (which may be non-callable; the caller rents a <see cref="Reference"/> for error reporting without
    /// re-evaluating the base), or <see langword="null"/> when the base was a non-object that missed the
    /// string-method cache (with <paramref name="thisObject"/> holding the already-evaluated base so the
    /// caller completes via <see cref="Engine.GetValue(Reference, bool)"/> with no double evaluation).
    /// </summary>
    internal JsValue? GetCalleeForCall(EvaluationContext context, out JsValue thisObject)
    {
        var determinedProperty = (JsString) _determinedProperty!;

        var baseValue = _objectExpression.GetValue(context);
        if (context.IsSuspended())
        {
            thisObject = JsValue.Undefined;
            return JsValue.Undefined;
        }

        context.LastSyntaxElement = _expression;

        // Object receivers take the own-property/prototype cache path below; primitive string receivers
        // take the prototype-only string-method cache further down. Every other base (undefined, null,
        // number, boolean, ...) and a string whose method misses that cache falls out of the bottom with
        // a null callee and the already-evaluated base in thisObject: the caller completes the call through
        // a Reference it builds from that value, so the base — which may be any expression, a getter
        // included — is evaluated exactly once and never again on the fallback.
        if (baseValue.IsObject())
        {
            var baseObject = baseValue.AsObjectNoTypeCheck();
            thisObject = baseObject;

            // See the read lane: testing the pair keeps the plain arm byte-equivalent, and the sibling arm
            // below serves the objects that can hold an unmaterialized lazy layout slot.
            var shapeFlags = baseObject._type & (InternalTypes.ShapeMode | InternalTypes.HasLazySlots);
            if (shapeFlags == InternalTypes.ShapeMode)
            {
                var shapeObj = Unsafe.As<JsObject>(baseObject);
                var shape = shapeObj.ShapeOf;
                if (ReferenceEquals(shape, _cachedShape))
                {
                    return shapeObj.GetSlot(_cachedShapeSlot);
                }

                if (shape.TryGetSlot(determinedProperty.ToString(), out var slot))
                {
                    _cachedShape = shape;
                    _cachedShapeSlot = slot;
                    return shapeObj.GetSlot(slot);
                }

                // Slot miss ⇒ no own string property (any non-shapeable property would have deopted).
                return ReadAfterOwnMiss(baseObject, determinedProperty, ownMissConfirmed: true);
            }

            if (shapeFlags == (InternalTypes.ShapeMode | InternalTypes.HasLazySlots))
            {
                // A member call whose callee is a lazy member (`e.body.toString()` resolves the base through
                // the read lane; `e.decode()` resolves the callee here) materializes it like any other value
                // observation. Cache fields shared with the plain arm — see the read lane's note.
                var lazyObj = Unsafe.As<JsObject>(baseObject);
                var lazyShape = lazyObj.ShapeOf;
                if (ReferenceEquals(lazyShape, _cachedShape))
                {
                    return lazyObj.GetSlotForRead(_cachedShapeSlot);
                }

                if (lazyShape.TryGetSlot(determinedProperty.ToString(), out var lazySlot))
                {
                    _cachedShape = lazyShape;
                    _cachedShapeSlot = lazySlot;
                    return lazyObj.GetSlotForRead(lazySlot);
                }

                return ReadAfterOwnMiss(baseObject, determinedProperty, ownMissConfirmed: true);
            }

            if ((baseObject._type & (InternalTypes.PlainObject | InternalTypes.BuiltinShapeMode)) != InternalTypes.Empty)
            {
                if (ReferenceEquals(baseObject, _cachedReadObject)
                    && baseObject._propertiesVersion == _cachedReadVersion
                    && _cachedReadDescriptor is not null)
                {
                    return ObjectInstance.UnwrapJsValue(_cachedReadDescriptor, baseObject);
                }

                var ownDescriptor = baseObject.GetOwnProperty(determinedProperty);
                if (!ReferenceEquals(ownDescriptor, PropertyDescriptor.Undefined))
                {
                    _cachedReadObject = baseObject;
                    _cachedReadVersion = baseObject._propertiesVersion;
                    _cachedReadDescriptor = ownDescriptor;
                    return ObjectInstance.UnwrapJsValue(ownDescriptor, baseObject);
                }

                // GetOwnProperty already proved the own-property miss for this receiver.
                _cachedReadObject = null;
                _cachedReadDescriptor = null;
                return ReadAfterOwnMiss(baseObject, determinedProperty, ownMissConfirmed: true);
            }

            return ReadFromNonPlainReceiver(baseObject, determinedProperty);
        }

        if (_stringReceiverCallEligible && baseValue.IsString())
        {
            var jsString = baseValue.AsStringNoTypeCheck();

            // Primitive-string member call (str.slice(...)): the name can never be an own property of a
            // boxed string (build-time proof), so resolve straight off the realm's %String.prototype% —
            // the same object and receiver-binding Engine.GetValue's string lane uses — guarded by
            // holder identity + _propertiesVersion, exactly like the prototype-method cache above.
            // The receiver is passed through untouched (no boxing, no materialization); `this` is the
            // primitive itself, matching Reference.ThisValue on the slow path. In-place method
            // replacement (String.prototype.slice = fn) mutates the cached descriptor's value and is
            // picked up by UnwrapJsValue; define/delete bump the version and re-resolve. A miss on the
            // direct prototype (absent, or found deeper like Object.prototype.hasOwnProperty) and
            // accessor-backed slots fall back to the Reference path so getter side effects run exactly
            // once even when the result is non-callable.
            thisObject = jsString;

            var stringPrototype = context.Engine.Realm.Intrinsics.String.PrototypeObject;
            if (ReferenceEquals(stringPrototype, _cachedStringProtoHolder)
                && stringPrototype._propertiesVersion == _cachedStringProtoHolderVersion)
            {
                return ObjectInstance.UnwrapJsValue(_cachedStringProtoDescriptor!, jsString);
            }

            var descriptor = stringPrototype.GetOwnProperty(determinedProperty);
            if (!ReferenceEquals(descriptor, PropertyDescriptor.Undefined)
                && (descriptor._flags & PropertyFlag.NonData) == PropertyFlag.None)
            {
                _cachedStringProtoHolder = stringPrototype;
                _cachedStringProtoHolderVersion = stringPrototype._propertiesVersion;
                _cachedStringProtoDescriptor = descriptor;
                return ObjectInstance.UnwrapJsValue(descriptor, jsString);
            }
        }

        thisObject = baseValue;
        return null;
    }

    /// <summary>
    /// Read completion for receivers outside the shape / plain-object lanes. A host object resolved to
    /// <see cref="PropertyAccessSemantics.Ordinary"/> resolves from a single own-property probe, which also
    /// re-establishes the own miss the prototype-method cache needs — or, when the host overrides
    /// <see cref="ObjectInstance.TryGetOwnPropertyValue"/>, from that hook instead, which answers the same
    /// question and produces the same value with no descriptor. Otherwise an
    /// <see cref="ObjectWrapper"/> receiver consults the wrapper member cache: on a hit (same wrapper instance,
    /// unchanged <c>_propertiesVersion</c>) the stored descriptor is still exactly what <c>ObjectWrapper.Get</c>'s
    /// own-property probe would return, so it unwraps directly — for a CLR property that re-invokes the CLR
    /// getter through the live <c>ReflectionDescriptor</c>, identical to the full path. Everything else —
    /// and any wrapper bail — funnels into <see cref="ReadAfterOwnMiss"/>, whose full <c>Get</c> resolves
    /// and stores the wrapper member so the next populate attempt succeeds.
    /// </summary>
    private JsValue ReadFromNonPlainReceiver(ObjectInstance baseObject, JsString property)
    {
        // A host collection's `length`, answered from its own O(1) count with no descriptor and no accessor
        // invocation - but only while ArrayLikeObject's guard proves that read is the one [[Get]] would make.
        // The build-time name test is what keeps this off every other member node.
        if (_readsLengthName
            && baseObject is ArrayLikeObject arrayLikeReceiver
            && arrayLikeReceiver.TryReadLength(out var arrayLikeLength))
        {
            return JsNumber.Create(arrayLikeLength);
        }

        if ((baseObject._type & InternalTypes.OrdinaryGet) != InternalTypes.Empty)
        {
            // A host-defined object with ordinary [[Get]]. Its own properties live in the host, not in the
            // engine's property bag, so nothing moves _propertiesVersion when that set changes and the version
            // cannot stand in for "this receiver still has no own property of this name" — a projected member
            // that appears after a prototype read was cached must shadow it from the very next read.
            //
            // So the own-property question is asked again on every read, and the prototype-method cache is
            // consulted only once it has been answered "no". That order is also the whole reason such a
            // receiver may be cached at all: this is the only lane that reaches the cache with one, and it
            // re-establishes the own miss before every consult (see CanCacheAgainstReceiverVersion).
            //
            // A host that overrides TryGetOwnPropertyValue answers it without a descriptor — one that projects
            // from native storage would otherwise allocate one per read purely for UnwrapJsValue to discard.
            // The hook answers the *same* question, so the ordering above is untouched: a false is an
            // authoritative own miss, exactly what the discarded descriptor would have proved, re-established
            // on this read like every other.
            if ((baseObject._type & InternalTypes.OwnValueHook) != InternalTypes.Empty)
            {
                if (baseObject.TryGetOwnPropertyValue(property, baseObject, out var projectedValue))
                {
                    if (HostContractVerification.Enabled)
                    {
                        ObjectInstance.AssertOwnValueAgreesWithDescriptor(baseObject, property, baseObject, answered: true, projectedValue);
                        AssertOrdinaryGetAgrees(baseObject, property, projectedValue);
                    }

                    return projectedValue;
                }

                if (HostContractVerification.Enabled)
                {
                    ObjectInstance.AssertOwnValueAgreesWithDescriptor(baseObject, property, baseObject, answered: false, JsValue.Undefined);
                }

                var projectedMiss = ReadAfterOwnMiss(baseObject, property, ownMissConfirmed: true);
                if (HostContractVerification.Enabled)
                {
                    AssertOrdinaryGetAgrees(baseObject, property, projectedMiss);
                }

                return projectedMiss;
            }

            var ownDescriptor = baseObject.GetOwnProperty(property);
            if (!ReferenceEquals(ownDescriptor, PropertyDescriptor.Undefined))
            {
                // The probe that proves the own property exists *is* the read: the descriptor no longer has to
                // be materialized a second time inside Get (ObjectInstance.Get's fast path needs PlainObject,
                // which such an object cannot claim because it stores nothing in _properties).
                var ownValue = ObjectInstance.UnwrapJsValue(ownDescriptor, baseObject);
                if (HostContractVerification.Enabled)
                {
                    AssertOrdinaryGetAgrees(baseObject, property, ownValue);
                }

                return ownValue;
            }

            var inheritedValue = ReadAfterOwnMiss(baseObject, property, ownMissConfirmed: true);
            if (HostContractVerification.Enabled)
            {
                AssertOrdinaryGetAgrees(baseObject, property, inheritedValue);
            }

            return inheritedValue;
        }

        if (ReferenceEquals(baseObject, _cachedWrapper)
            && baseObject._propertiesVersion == _cachedWrapperVersion)
        {
            return ObjectInstance.UnwrapJsValue(_cachedWrapperDescriptor!, baseObject);
        }

        if (baseObject is ObjectWrapper wrapper)
        {
            var descriptor = wrapper.TryGetInlineCacheableDescriptor(property);
            if (descriptor is not null)
            {
                _cachedWrapper = wrapper;
                _cachedWrapperVersion = wrapper._propertiesVersion;
                _cachedWrapperDescriptor = descriptor;
                return ObjectInstance.UnwrapJsValue(descriptor, wrapper);
            }
        }

        return ReadAfterOwnMiss(baseObject, property, ownMissConfirmed: false);
    }

    /// <summary>
    /// Verifier for the <see cref="PropertyAccessSemantics.Ordinary"/> contract a host object declares but Jint
    /// cannot check statically: the value the descriptor-driven lane produced must equal what the object's own
    /// <c>Get</c> returns. Gated on <see cref="HostContractVerification.Enabled"/>, so an integration suite run
    /// against a Debug Jint — or against the shipped Release package with the
    /// <c>Jint.EnableHostContractVerification</c> switch set — becomes the checker, and every other process
    /// pays nothing. The recomputation is skipped whenever it could be observable — an accessor, a
    /// custom-valued descriptor, or an exotic holder anywhere on the chain — so enabling it never changes what
    /// a script sees.
    /// </summary>
    private static void AssertOrdinaryGetAgrees(ObjectInstance baseObject, JsString property, JsValue value)
    {
        for (var o = (ObjectInstance?) baseObject; o is not null; o = o.GetPrototypeOf())
        {
            if ((o._type & InternalTypes.ExoticGet) != InternalTypes.Empty)
            {
                return;
            }

            var descriptor = o.GetOwnProperty(property);
            if (ReferenceEquals(descriptor, PropertyDescriptor.Undefined))
            {
                continue;
            }

            if ((descriptor._flags & (PropertyFlag.NonData | PropertyFlag.CustomJsValue)) != PropertyFlag.None)
            {
                return;
            }

            break;
        }

        if (!JsValue.SameValue(baseObject.Get(property, baseObject), value))
        {
            HostContractVerification.Fail($"{baseObject.GetType()} declared PropertyAccessSemantics.Ordinary but its Get('{property}') disagrees with UnwrapJsValue(GetOwnProperty('{property}')). Declare PropertyAccessSemantics.Exotic instead, or make Get ordinary.");
        }
    }

    /// <summary>
    /// Resolves a member read from <paramref name="baseObject"/> after the own-property fast paths have
    /// missed: tries the prototype-member inline cache, then walks the prototype chain
    /// (<see cref="ReadAfterOwnMissUncached"/>), which serves the read and records an entry for it when it can.
    /// <paramref name="ownMissConfirmed"/> is <c>true</c> when the caller already proved the receiver has no
    /// own property of this name (a shape slot miss or a <c>GetOwnProperty</c> that returned undefined), so
    /// the walk can skip re-probing it.
    /// </summary>
    private JsValue ReadAfterOwnMiss(ObjectInstance baseObject, JsString property, bool ownMissConfirmed)
    {
        var holder = _cachedProtoHolder;
        if (holder is not null && TryReadFromPrototypeCache(baseObject, holder, out var value))
        {
            return value;
        }

        return ReadAfterOwnMissUncached(baseObject, property, ownMissConfirmed);
    }

    /// <summary>
    /// The prototype-member inline cache's validity check, split out so the ordinary-semantics lane can consult
    /// it after probing the receiver. <paramref name="holder"/> is the already-loaded <c>_cachedProtoHolder</c>,
    /// non-null. Every version comparison is only meaningful because
    /// <see cref="CanCacheAgainstReceiverVersion"/> and <see cref="ObjectInstance.VersionWitnessesOwnProperty"/>
    /// between them refused to create an entry any of whose versions cannot witness the name.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private bool TryReadFromPrototypeCache(ObjectInstance baseObject, ObjectInstance holder, out JsValue value)
    {
        if (ReferenceEquals(baseObject, _cachedProtoReceiver)
            && baseObject._propertiesVersion == _cachedProtoReceiverVersion)
        {
            // GetPrototypeOf(), not the _prototype field: a subclass may shadow the field and override
            // [[GetPrototypeOf]] (e.g. interop instances), and base Get walks via the same accessor. The
            // receiver is pinned by identity, so this is a pure field read for ordinary objects and never
            // the proxy trap (proxies carry ExoticGet and are never cached as the receiver).
            var reached = baseObject.GetPrototypeOf();

            // Null for a direct-prototype entry, so the common shape costs one predictable field test and
            // the call below is never made.
            var chain = _cachedProtoChain;
            if (chain is not null)
            {
                reached = RevalidateChain(reached, chain);
            }

            if (ReferenceEquals(reached, holder)
                && holder._propertiesVersion == _cachedProtoHolderVersion)
            {
                value = ObjectInstance.UnwrapJsValue(_cachedProtoDescriptor!, baseObject);
                return true;
            }
        }

        value = JsValue.Undefined;
        return false;
    }

    /// <summary>
    /// Walks the recorded intermediate links and returns what the chain reaches past the last of them, or
    /// <see langword="null"/> if it no longer runs as recorded. Two facts are re-proved per link, and they are
    /// the two ways a chain stops meaning what it meant: the link is still the object that occupied this
    /// position (so nothing was re-pointed by <c>[[SetPrototypeOf]]</c>, inserted or removed), and its
    /// <c>_propertiesVersion</c> is unmoved (so it has not gained an own property of this name, which would
    /// shadow the holder's from here on). A <see langword="null"/> return can never be mistaken for success:
    /// the caller compares it against a non-null holder.
    /// </summary>
    private static ObjectInstance? RevalidateChain(ObjectInstance? reached, PrototypeChainLink[] chain)
    {
        foreach (var recorded in chain)
        {
            var link = recorded.Link;
            if (!ReferenceEquals(reached, link) || link._propertiesVersion != recorded.Version)
            {
                return null;
            }

            reached = link.GetPrototypeOf();
        }

        return reached;
    }

    /// <summary>
    /// The uncached completion of a member read whose receiver has no own property of that name: walk the
    /// prototype chain the way <c>[[Get]]</c> would, serve the read, and record an entry for it when every
    /// link on the way can still be proved on a later read.
    /// <para>
    /// The walk is this lane's own rather than a call back into <see cref="ObjectInstance.Get(JsValue, JsValue)"/>
    /// because the caller has already established the receiver's own miss: re-entering <c>Get</c> would re-probe
    /// the receiver and then walk the very links this method has to walk anyway to find the holder. It hands
    /// the rest of the walk to a link the instant it reaches one it may not walk itself — an exotic
    /// <c>[[Get]]</c>, a host's own-value hook, or the depth past which an entry would no longer be recorded —
    /// by calling that link's <c>Get</c> with the original receiver, which is exactly the continuation an
    /// ordinary <c>[[Get]]</c> makes at that point.
    /// </para>
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private JsValue ReadAfterOwnMissUncached(ObjectInstance baseObject, JsString property, bool ownMissConfirmed)
    {
        // Only ordinary receivers: a Proxy / TypedArray / IteratorResult / interop wrapper has a custom
        // [[Get]] / [[GetOwnProperty]] this lane must not bypass. And no own property on the receiver (which
        // would shadow the prototype's) — the caller usually already established that (shape slot miss /
        // GetOwnProperty undefined), so re-probe only when it didn't (a non-plain receiver reached here
        // unchecked).
        if ((baseObject._type & InternalTypes.ExoticGet) != InternalTypes.Empty
            || (!ownMissConfirmed && baseObject.ProbeOwnPropertyChecked(property) != OwnPropertyProbe.Missing))
        {
            return baseObject.Get(property, baseObject);
        }

        var link = baseObject.GetPrototypeOf();
        if (link is null)
        {
            return JsValue.Undefined;
        }

        // Decided once, then narrowed by every link the walk passes through. A false only stops the entry
        // being recorded; the walk itself stays correct and still serves the read.
        var cacheable = CanCacheAgainstReceiverVersion(baseObject, property);

        var intermediates = 0;
        while (true)
        {
            // A link whose [[Get]] deviates, or which answers own reads from its own storage through
            // TryGetOwnPropertyValue, must resolve the rest of the read itself: probing it with
            // GetOwnProperty would run the wrong algorithm for the first and materialize a descriptor the
            // second exists to avoid. Tested BEFORE the probe, so handing over costs nothing that has
            // already been paid.
            if ((link._type & (InternalTypes.ExoticGet | InternalTypes.OwnValueHook)) != InternalTypes.Empty)
            {
                return link.Get(property, baseObject);
            }

            var descriptor = link.GetOwnProperty(property);
            if (!ReferenceEquals(descriptor, PropertyDescriptor.Undefined))
            {
                if (cacheable && ObjectInstance.VersionWitnessesOwnProperty(link, property))
                {
                    PopulatePrototypeCache(baseObject, link, descriptor, intermediates);
                }

                return ObjectInstance.UnwrapJsValue(descriptor, baseObject);
            }

            // Only now does this link become an intermediate — one whose *absence* of the name the entry
            // would have to keep proving, which is what its version has to witness.
            cacheable = cacheable && ObjectInstance.VersionWitnessesOwnProperty(link, property);

            var next = link.GetPrototypeOf();
            if (next is null)
            {
                // The whole chain was walked with ordinary semantics and nothing owns the name.
                return JsValue.Undefined;
            }

            if (++intermediates > MaxCachedPrototypeChainLinks)
            {
                // Past the recordable depth: finish the read on the normal path, uncached. Nothing above
                // has been skipped, so this is a continuation and not a restart.
                return next.Get(property, baseObject);
            }

            link = next;
        }
    }

    /// <summary>
    /// Records an entry for a resolved (receiver, chain, holder) triple. The intermediate links are re-walked
    /// rather than accumulated during the search, so the search allocates nothing on the paths that do not end
    /// in an entry — a name absent from the whole chain, or a chain carrying a link no version can witness.
    /// <para>
    /// <b>The array is reused whenever the previous entry recorded a chain of the same length</b>, which is
    /// what keeps this affordable on a site that is *polymorphic* over instances of one class. Such a site
    /// re-caches on every receiver change, and allocating per read would be a new cost the direct-prototype
    /// form never had — whereas instances of one hierarchy all sit at the same depth, so after the first read
    /// the same array is overwritten. Every slot is written below before the entry is published.
    /// </para>
    /// <para>
    /// The re-walk must land on <paramref name="holder"/>, and the entry is dropped rather than recorded if it
    /// does not — dropped, not merely left alone, because the half-written array may be the live entry's own.
    /// Only a materializing <c>GetOwnProperty</c> ran between the two walks — never script, since the
    /// descriptor is unwrapped after this returns — but a host factory is still host code, and an entry whose
    /// chain was written down from a chain that had already moved is the one failure this cache must not have.
    /// </para>
    /// </summary>
    private void PopulatePrototypeCache(ObjectInstance baseObject, ObjectInstance holder, PropertyDescriptor descriptor, int intermediates)
    {
        PrototypeChainLink[]? chain = null;
        if (intermediates > 0)
        {
            chain = _cachedProtoChain;
            if (chain is null || chain.Length != intermediates)
            {
                chain = new PrototypeChainLink[intermediates];
            }

            var link = baseObject.GetPrototypeOf();
            for (var i = 0; i < intermediates; i++)
            {
                if (link is null)
                {
                    DropPrototypeCacheEntry();
                    return;
                }

                chain[i] = new PrototypeChainLink(link, link._propertiesVersion);
                link = link.GetPrototypeOf();
            }

            if (!ReferenceEquals(link, holder))
            {
                DropPrototypeCacheEntry();
                return;
            }
        }

        _cachedProtoReceiver = baseObject;
        _cachedProtoReceiverVersion = baseObject._propertiesVersion;
        _cachedProtoChain = chain;
        _cachedProtoHolder = holder;
        _cachedProtoHolderVersion = holder._propertiesVersion;
        _cachedProtoDescriptor = descriptor;
    }

    /// <summary>
    /// Disarms the entry. <see cref="ReadAfterOwnMiss"/> consults the cache only for a non-null holder, so
    /// clearing that field is what stops it being read; the rest is cleared so nothing is retained by a site
    /// that is no longer serving from it.
    /// </summary>
    private void DropPrototypeCacheEntry()
    {
        _cachedProtoReceiver = null;
        _cachedProtoHolder = null;
        _cachedProtoChain = null;
        _cachedProtoDescriptor = null;
    }

    /// <summary>
    /// One recorded link of a cached prototype chain: the object that occupied the position, and the
    /// <c>_propertiesVersion</c> it carried when the entry was created.
    /// </summary>
    private readonly struct PrototypeChainLink
    {
        internal readonly ObjectInstance Link;
        internal readonly uint Version;

        internal PrototypeChainLink(ObjectInstance link, uint version)
        {
            Link = link;
            Version = version;
        }
    }

    /// <summary>
    /// Whether an entry may be created for this (receiver, chain, holder, name) tuple — that is, whether the
    /// <c>_propertiesVersion</c> comparisons <see cref="TryReadFromPrototypeCache"/> makes can still prove, on a
    /// later read, that the name is absent from the receiver, absent from every link between it and the holder,
    /// and owned by the holder.
    /// <para>
    /// A version only witnesses the own properties the engine stores itself. Two kinds of object keep some of
    /// theirs elsewhere and move no version when that part of the set changes: an <b>array</b>, whose elements
    /// live in its own dense/sparse storage and are written straight there by the hot element paths, and a
    /// <b>host-defined subclass</b> with ordinary reads, whose whole own-property set lives outside the engine.
    /// So an array must not be validated by its version for an index-like name, and a host object must not be
    /// validated by its version for any name. <see cref="ObjectInstance.VersionWitnessesOwnProperty"/> is that
    /// predicate, and it is asked of <b>every</b> link — each intermediate one as the walk leaves it behind,
    /// and the holder before the entry is recorded.
    /// </para>
    /// <para>
    /// Only the receiver is exempt, and this method is where that exemption lives.
    /// <see cref="ReadFromNonPlainReceiver"/> is the only lane that reaches this cache with a host receiver, and
    /// it establishes the own miss anew before every consult — with a real <c>GetOwnProperty</c> probe, or with
    /// a <c>false</c> from <see cref="ObjectInstance.TryGetOwnPropertyValue"/>, which states the same thing — so
    /// that receiver's frozen version is never load-bearing. <b>No intermediate link has such a lane</b>: nothing
    /// re-establishes that a link three levels up still lacks the name, so an unwitnessable one is refused
    /// outright exactly as a holder is. That asymmetry is the whole reason a host prototype cannot sit in the
    /// middle of a cached chain any more than it can hold one.
    /// </para>
    /// </summary>
    private static bool CanCacheAgainstReceiverVersion(ObjectInstance receiver, JsString property)
        => (receiver._type & InternalTypes.OrdinaryGet) != InternalTypes.Empty
           || ObjectInstance.VersionWitnessesOwnProperty(receiver, property);

    /// <summary>
    /// Write-side counterpart of <see cref="GetValue"/>'s inline cache for <c>obj.prop = rhs</c>. Reuses the
    /// same version-gated own-property cache slots: when the receiver is a <see cref="InternalTypes.PlainObject"/>
    /// whose shape is unchanged and the own property is a <em>live</em> writable, non-accessor, non-custom data
    /// descriptor, the new value is written straight into the descriptor (no Reference rent, no property-key hash,
    /// no dictionary lookup) — exactly the in-place store <see cref="ObjectInstance.Set(JsValue,JsValue,JsValue)"/>
    /// performs, which by design does not bump <c>_propertiesVersion</c>.
    /// <para>
    /// The method returns <c>false</c> only from the eligibility gate, having evaluated nothing, so the caller's
    /// unchanged slow path runs. Once the base and right-hand side have been evaluated (each exactly once, in spec
    /// order) it always completes the assignment and returns <c>true</c>: either the in-place store, or — for an
    /// absent / accessor / read-only / custom-value property, or a non-<see cref="ObjectInstance"/> base — a
    /// fallback through <see cref="Engine.PutValue"/> rented from the already-resolved base+key (so a side-effecting
    /// base or RHS is never evaluated twice and prototype-setter / CreateDataProperty / strict read-only semantics
    /// are preserved).
    /// </para>
    /// </summary>
    internal bool TryAssignFast(
        EvaluationContext context,
        JintExpression right,
        JintBinaryExpression.SumOfProductsLane? rightSumOfProducts,
        out JsValue result)
    {
        var engine = context.Engine;

        // Computed dense-array write lane (`arr[i] = rhs`, `arr[0] = rhs`, `arr[expr] = rhs`):
        // avoids Reference rent/return, JintMemberExpression.EvaluateInternal, and boxing an
        // unboxed loop counter when the index is a number-slot identifier.
        if (_computedReadEligible)
        {
            if (!_objectReadKeepsRawEnvironmentWalk && engine.ExecutionContext.Suspendable is null)
            {
                return TryAssignComputedFast(context, engine, right, rightSumOfProducts, out result);
            }

            result = JsValue.Undefined;
            return false;
        }

        // Same eligibility as GetValue's primary fast path, minus its custom-resolver gate, plus the
        // computed-read path's Suspendable==null gate: a static string-named, non-optional,
        // non-short-circuiting, non-super property write in a context where neither operand can suspend
        // (so no generator/async bookkeeping is needed).
        //
        // Unlike the read path, this one needs no custom-resolver gate: IReferenceResolver has no write-side
        // member, and none of its four methods is consulted while completing a property store —
        // Engine.PutValue reaches the resolver on none of its branches. The base is still evaluated through
        // the normal read path (which does consult the resolver, including for an unresolvable base), and a
        // nullish base is not an ObjectInstance so it flows to the PutValue fallback and throws there exactly
        // as the slow path would.
        if (_propertyExpression is not null
            || _determinedProperty is not JsString determinedProperty
            || _memberExpression.Optional
            || _objectExpressionCanShortCircuit
            || _objectExpression is JintSuperExpression
            || engine.ExecutionContext.Suspendable is not null)
        {
            result = JsValue.Undefined;
            return false;
        }

        // Evaluate base, then RHS — each exactly once, preserving base→key→rhs spec order. A null/undefined base
        // is simply not a PlainObject and flows to the fallback, where PutValue→ToObject throws after the RHS.
        var baseValue = _objectExpression.GetValue(context);
        var rval = rightSumOfProducts is not null && rightSumOfProducts.TryEvaluate(context, out var unboxedProductSum)
            ? JsNumber.Create(unboxedProductSum)
            : right.GetValue(context);

        context.LastSyntaxElement = _expression;

        if (baseValue.IsObject())
        {
            var baseObject = baseValue.AsObjectNoTypeCheck();
            if ((baseObject._type & InternalTypes.ShapeMode) != InternalTypes.Empty)
            {
                // Shape-keyed write: shape-mode properties are always writable data, so a slot match is
                // an in-place store with no descriptor, no hash, no version bump. An absent own property
                // on a ShapeBuilding object uses the cached shape-add transition when the prototype chain
                // is proved free of setters/non-writable properties, otherwise falls through to PutValue.
                var shapeObj = Unsafe.As<JsObject>(baseObject);
                var shape = shapeObj.ShapeOf;
                if (ReferenceEquals(shape, _cachedShape))
                {
                    shapeObj.SetSlot(_cachedShapeSlot, rval);
                    result = rval;
                    return true;
                }

                var addCache = _shapeAddCache;
                if (addCache is not null
                    && ReferenceEquals(shape, addCache.FromShape)
                    && TryApplyCachedShapeAdd(addCache, shapeObj, rval))
                {
                    result = rval;
                    return true;
                }

                if (shape.TryGetSlot(determinedProperty.ToString(), out var slot))
                {
                    _cachedShape = shape;
                    _cachedShapeSlot = slot;
                    shapeObj.SetSlot(slot, rval);
                    result = rval;
                    return true;
                }

                if (TryPopulateAndApplyShapeAdd(shapeObj, shape, determinedProperty, rval))
                {
                    result = rval;
                    return true;
                }
            }
            else if ((baseObject._type & (InternalTypes.PlainObject | InternalTypes.BuiltinShapeMode)) != InternalTypes.Empty)
            {
                PropertyDescriptor? descriptor;
                if (ReferenceEquals(baseObject, _cachedReadObject)
                    && baseObject._propertiesVersion == _cachedReadVersion
                    && _cachedReadDescriptor is not null)
                {
                    descriptor = _cachedReadDescriptor;
                }
                else
                {
                    var ownDescriptor = baseObject.GetOwnProperty(determinedProperty);
                    if (ReferenceEquals(ownDescriptor, PropertyDescriptor.Undefined))
                    {
                        // Absent own property: inherited-setter / CreateDataProperty semantics — handled by fallback.
                        _cachedReadObject = null;
                        _cachedReadDescriptor = null;
                        descriptor = null;
                    }
                    else
                    {
                        _cachedReadObject = baseObject;
                        _cachedReadVersion = baseObject._propertiesVersion;
                        _cachedReadDescriptor = ownDescriptor;
                        descriptor = ownDescriptor;
                    }
                }

                // Re-read the flags live every store: Object.defineProperty flips Writable in place on the same
                // descriptor without bumping the version, so the writability decision must never be cached. The mask
                // must equal exactly Writable — i.e. writable, not an accessor (NonData), not custom-valued, and not one
                // whose owner must see the write (WritesThroughDefineOwnProperty, sebastienros/jint#4418).
                if (descriptor is not null
                    && (descriptor._flags & (PropertyFlag.NonData | PropertyFlag.CustomJsValue | PropertyFlag.Writable | PropertyDescriptor.WritesThroughDefineOwnProperty)) == PropertyFlag.Writable)
                {
                    descriptor._value = rval;
                    result = rval;
                    return true;
                }
            }
            else
            {
                // ObjectWrapper member lane: a stored member means ObjectWrapper.Set would route through
                // SetSlow (ContainsKey ⇒ CanPut + `ownDesc.Value = value`), and the receiver-identity +
                // _propertiesVersion guard proves the cached descriptor is that stored instance. Mirror
                // SetSlow exactly: CanPut's own-descriptor branch with live flag/accessor reads
                // (defineProperty can mutate the same instance without a version bump), then store through
                // the descriptor — a ReflectionDescriptor forwards to the CLR setter, keeping conversion
                // and exception semantics. SetSlow differs only for a descriptor whose write a read-only
                // dictionary can refuse, which it asks through ReflectionDescriptor.TrySetValue because the
                // Value setter cannot report a refusal; TryGetInlineCacheableDescriptor never hands this lane
                // one (it declines dictionaries and ReflectionDescriptor.WriteCanBeRefused), so for everything
                // the lane holds the two are the same. Non-writable members (e.g. read-only CLR properties, whose
                // ReflectionDescriptor exposes no setter when not writable or interop writes are disabled)
                // fall through to the PutValue fallback so strict/sloppy failure behavior stays identical.
                // Population only consumes descriptors a read has already stored; it never resolves members
                // itself, so unstored writes keep ObjectWrapper.Set's accessor fast path untouched.
                PropertyDescriptor? descriptor;
                if (ReferenceEquals(baseObject, _cachedWrapper)
                    && baseObject._propertiesVersion == _cachedWrapperVersion)
                {
                    descriptor = _cachedWrapperDescriptor;
                }
                else if (baseObject is ObjectWrapper wrapper
                    && (descriptor = wrapper.TryGetInlineCacheableDescriptor(determinedProperty)) is not null)
                {
                    _cachedWrapper = wrapper;
                    _cachedWrapperVersion = wrapper._propertiesVersion;
                    _cachedWrapperDescriptor = descriptor;
                }
                else
                {
                    descriptor = null;
                }

                if (descriptor is not null)
                {
                    bool canPut;
                    if (descriptor.IsAccessorDescriptor())
                    {
                        var set = descriptor.Set;
                        canPut = set is not null && !set.IsUndefined();
                    }
                    else
                    {
                        canPut = descriptor.Writable;
                    }

                    if (canPut)
                    {
                        descriptor.Value = rval;
                        result = rval;
                        return true;
                    }
                }
            }
        }

        // Fallback: complete via the normal pipeline from the already-resolved base + key (no re-evaluation).
        var reference = engine._referencePool.Rent(baseValue, determinedProperty, engine.ExecutionContext.Strict, thisValue: null);
        engine.PutValue(reference, rval);
        engine._referencePool.Return(reference);
        result = rval;
        return true;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private bool TryAssignComputedFast(
        EvaluationContext context,
        Engine engine,
        JintExpression right,
        JintBinaryExpression.SumOfProductsLane? rightSumOfProducts,
        out JsValue result)
    {
        var baseValue = _objectExpression.GetValue(context);

        if (_computedIndexIdentifier is { } idxId && idxId.TryReadNumber(context, out var rawIdx))
        {
            var rval = rightSumOfProducts is not null && rightSumOfProducts.TryEvaluate(context, out var sum)
                ? JsNumber.Create(sum)
                : right.GetValue(context);

            context.LastSyntaxElement = _expression;

            if (baseValue is JsArray fastArray
                && fastArray.CanUseFastAccess
                && ArrayInstance.TryGetArrayIndex(rawIdx, out var fastIndex)
                && (fastArray.TryWriteExistingDense(fastIndex, rval) || fastArray.TryAppendDense(fastIndex, rval)))
            {
                result = rval;
                return true;
            }

            var fallbackRef = engine._referencePool.Rent(baseValue, JsNumber.Create(rawIdx), engine.ExecutionContext.Strict, thisValue: null);
            engine.PutValue(fallbackRef, rval);
            engine._referencePool.Return(fallbackRef);
            result = rval;
            return true;
        }

        if (_hasDeterminedArrayIndex)
        {
            var rval = rightSumOfProducts is not null && rightSumOfProducts.TryEvaluate(context, out var sum)
                ? JsNumber.Create(sum)
                : right.GetValue(context);

            context.LastSyntaxElement = _expression;

            if (baseValue is JsArray fastArray
                && fastArray.CanUseFastAccess
                && (fastArray.TryWriteExistingDense(_determinedArrayIndex, rval) || fastArray.TryAppendDense(_determinedArrayIndex, rval)))
            {
                result = rval;
                return true;
            }

            var fallbackRef = engine._referencePool.Rent(baseValue, _determinedProperty!, engine.ExecutionContext.Strict, thisValue: null);
            engine.PutValue(fallbackRef, rval);
            engine._referencePool.Return(fallbackRef);
            result = rval;
            return true;
        }

        var property = _determinedProperty ?? _propertyExpression!.GetValue(context);
        var rvalGeneric = rightSumOfProducts is not null && rightSumOfProducts.TryEvaluate(context, out var sumGeneric)
            ? JsNumber.Create(sumGeneric)
            : right.GetValue(context);

        context.LastSyntaxElement = _expression;

        if (baseValue is JsArray genericArray
            && genericArray.CanUseFastAccess
            && property is JsNumber indexNumber
            && ArrayInstance.IsArrayIndex(indexNumber, out var arrayIndex)
            && (genericArray.TryWriteExistingDense(arrayIndex, rvalGeneric) || genericArray.TryAppendDense(arrayIndex, rvalGeneric)))
        {
            result = rvalGeneric;
            return true;
        }

        var reference = engine._referencePool.Rent(baseValue, property, engine.ExecutionContext.Strict, thisValue: null);
        engine.PutValue(reference, rvalGeneric);
        engine._referencePool.Return(reference);
        result = rvalGeneric;
        return true;
    }

    /// <summary>
    /// Compound-assignment fast lane for member targets (<c>obj.prop op= rhs</c> and <c>arr[idx] op= rhs</c>)
    /// in non-suspendable frames without operator overloading: reuses this node's shape/descriptor/dense-array
    /// caches to read, compute, and store without renting a <see cref="Reference"/> or entering
    /// <see cref="Engine.GetValue(Reference, bool)"/> / <see cref="Engine.PutValue(Reference, JsValue)"/>.
    /// Returns <c>false</c> only before evaluating anything; once base/key have been evaluated it always
    /// completes (falling back to a rented Reference on miss or if the RHS mutated the receiver's shape/array).
    /// </summary>
    internal bool TryCompoundAssignFast(
        EvaluationContext context,
        JintAssignmentExpression assignment,
        out JsValue result)
    {
        var engine = context.Engine;

        if (_computedReadEligible)
        {
            if (!_objectReadKeepsRawEnvironmentWalk && !engine._resolverWatchesValueBase)
            {
                return TryCompoundAssignComputedFast(context, engine, assignment, out result);
            }

            result = JsValue.Undefined;
            return false;
        }

        if (_propertyExpression is not null
            || _determinedProperty is not JsString determinedProperty
            || _memberExpression.Optional
            || _objectExpressionCanShortCircuit
            || _objectExpression is JintSuperExpression
            || _objectReadKeepsRawEnvironmentWalk
            || engine._resolverWatchesValueBase)
        {
            result = JsValue.Undefined;
            return false;
        }

        var baseValue = _objectExpression.GetValue(context);
        context.LastSyntaxElement = _expression;

        if (baseValue.IsObject())
        {
            var baseObject = baseValue.AsObjectNoTypeCheck();
            if ((baseObject._type & (InternalTypes.ShapeMode | InternalTypes.HasLazySlots)) == InternalTypes.ShapeMode)
            {
                var shapeObj = Unsafe.As<JsObject>(baseObject);
                var shape = shapeObj.ShapeOf;
                int slot;
                if (ReferenceEquals(shape, _cachedShape))
                {
                    slot = _cachedShapeSlot;
                }
                else if (shape.TryGetSlot(determinedProperty.ToString(), out slot))
                {
                    _cachedShape = shape;
                    _cachedShapeSlot = slot;
                }
                else
                {
                    slot = -1;
                }

                if (slot >= 0)
                {
                    var oldVal = shapeObj.GetSlot(slot);
                    var rval = assignment.RightExpression.GetValue(context);
                    var newVal = assignment.ComputeCompoundValue(context, oldVal, rval);

                    if ((shapeObj._type & InternalTypes.ShapeMode) != InternalTypes.Empty
                        && ReferenceEquals(shapeObj.ShapeOf, shape))
                    {
                        shapeObj.SetSlot(slot, newVal);
                        result = newVal;
                        return true;
                    }

                    var mutatedRef = engine._referencePool.Rent(baseValue, determinedProperty, engine.ExecutionContext.Strict, thisValue: null);
                    engine.PutValue(mutatedRef, newVal);
                    engine._referencePool.Return(mutatedRef);
                    result = newVal;
                    return true;
                }
            }
            else if ((baseObject._type & (InternalTypes.PlainObject | InternalTypes.BuiltinShapeMode)) != InternalTypes.Empty)
            {
                PropertyDescriptor? descriptor;
                if (ReferenceEquals(baseObject, _cachedReadObject)
                    && baseObject._propertiesVersion == _cachedReadVersion
                    && _cachedReadDescriptor is not null)
                {
                    descriptor = _cachedReadDescriptor;
                }
                else
                {
                    var ownDescriptor = baseObject.GetOwnProperty(determinedProperty);
                    if (ReferenceEquals(ownDescriptor, PropertyDescriptor.Undefined))
                    {
                        _cachedReadObject = null;
                        _cachedReadDescriptor = null;
                        descriptor = null;
                    }
                    else
                    {
                        _cachedReadObject = baseObject;
                        _cachedReadVersion = baseObject._propertiesVersion;
                        _cachedReadDescriptor = ownDescriptor;
                        descriptor = ownDescriptor;
                    }
                }

                const PropertyFlag WritablePlainDataMask =
                    PropertyFlag.NonData | PropertyFlag.CustomJsValue | PropertyFlag.Writable | PropertyDescriptor.WritesThroughDefineOwnProperty;

                if (descriptor is not null && (descriptor._flags & WritablePlainDataMask) == PropertyFlag.Writable)
                {
                    // A host-constructed data descriptor may hold null, which every read turns into undefined.
                    var oldVal = descriptor._value ?? JsValue.Undefined;
                    var versionBefore = baseObject._propertiesVersion;
                    var rval = assignment.RightExpression.GetValue(context);
                    var newVal = assignment.ComputeCompoundValue(context, oldVal, rval);

                    if (baseObject._propertiesVersion == versionBefore
                        && (descriptor._flags & WritablePlainDataMask) == PropertyFlag.Writable)
                    {
                        descriptor._value = newVal;
                        result = newVal;
                        return true;
                    }

                    var mutatedRef = engine._referencePool.Rent(baseValue, determinedProperty, engine.ExecutionContext.Strict, thisValue: null);
                    engine.PutValue(mutatedRef, newVal);
                    engine._referencePool.Return(mutatedRef);
                    result = newVal;
                    return true;
                }
            }
        }

        // Fallback: complete via the normal Reference pipeline without re-evaluating base.
        var reference = engine._referencePool.Rent(baseValue, determinedProperty, engine.ExecutionContext.Strict, thisValue: null);
        var fallbackOld = engine.GetValue(reference, returnReferenceToPool: false);
        var fallbackRval = assignment.RightExpression.GetValue(context);
        var fallbackNew = assignment.ComputeCompoundValue(context, fallbackOld, fallbackRval);
        engine.PutValue(reference, fallbackNew);
        engine._referencePool.Return(reference);
        result = fallbackNew;
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryApplyCachedShapeAdd(ShapeAddCache cache, JsObject shapeObj, JsValue value)
    {
        if ((shapeObj._type & InternalTypes.ShapeBuilding) == InternalTypes.Empty
            || !shapeObj.IsOrdinaryExtensible)
        {
            return false;
        }

        var proto0 = cache.Proto0;
        if (!ReferenceEquals(shapeObj._prototype, proto0))
        {
            return false;
        }

        if (proto0 is not null)
        {
            if (proto0._propertiesVersion != cache.Proto0Version)
            {
                return false;
            }

            var proto1 = cache.Proto1;
            if (!ReferenceEquals(proto0._prototype, proto1))
            {
                return false;
            }

            if (proto1 is not null && (proto1._propertiesVersion != cache.Proto1Version || proto1._prototype is not null))
            {
                return false;
            }
        }

        shapeObj.ApplyCachedShapeAdd(cache.ToShape, cache.Slot, value);
        return true;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private bool TryCompoundAssignComputedFast(
        EvaluationContext context,
        Engine engine,
        JintAssignmentExpression assignment,
        out JsValue result)
    {
        var baseValue = _objectExpression.GetValue(context);
        var property = _determinedProperty ?? _propertyExpression!.GetValue(context);
        context.LastSyntaxElement = _expression;

        if (baseValue is JsArray fastArray
            && fastArray.CanUseFastAccess
            && property is JsNumber indexNumber
            && ArrayInstance.IsArrayIndex(indexNumber, out var fastIndex)
            && fastArray.TryGetValueFast(fastIndex, out var oldVal))
        {
            var rval = assignment.RightExpression.GetValue(context);
            var newVal = assignment.ComputeCompoundValue(context, oldVal, rval);

            if (fastArray.CanUseFastAccess && fastArray.TryWriteExistingDense(fastIndex, newVal))
            {
                result = newVal;
                return true;
            }

            var mutatedRef = engine._referencePool.Rent(baseValue, property, engine.ExecutionContext.Strict, thisValue: null);
            engine.PutValue(mutatedRef, newVal);
            engine._referencePool.Return(mutatedRef);
            result = newVal;
            return true;
        }

        var reference = engine._referencePool.Rent(baseValue, property, engine.ExecutionContext.Strict, thisValue: null);
        var fallbackOld = engine.GetValue(reference, returnReferenceToPool: false);
        var fallbackRval = assignment.RightExpression.GetValue(context);
        var fallbackNew = assignment.ComputeCompoundValue(context, fallbackOld, fallbackRval);
        engine.PutValue(reference, fallbackNew);
        engine._referencePool.Return(reference);
        result = fallbackNew;
        return true;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private bool TryPopulateAndApplyShapeAdd(JsObject shapeObj, Shape fromShape, JsString determinedProperty, JsValue value)
    {
        if ((shapeObj._type & InternalTypes.ShapeBuilding) == InternalTypes.Empty
            || !shapeObj.IsOrdinaryExtensible)
        {
            return false;
        }

        var keyName = determinedProperty.ToString();
        if (Shape.IsIntegerIndexLikeKey(keyName))
        {
            return false;
        }

        var proto0 = shapeObj._prototype;
        if (proto0?._prototype?._prototype is not null)
        {
            return false; // chain too long to cache; don't probe
        }

        ObjectInstance? proto1 = null;
        uint proto0Version = 0;
        uint proto1Version = 0;

        if (proto0 is not null)
        {
            if (!CanCacheShapeAddPrototypeLink(proto0, determinedProperty))
            {
                return false;
            }

            proto0Version = proto0._propertiesVersion;
            proto1 = proto0._prototype;
            if (proto1 is not null)
            {
                if (!CanCacheShapeAddPrototypeLink(proto1, determinedProperty)
                    || proto1._prototype is not null)
                {
                    return false;
                }

                proto1Version = proto1._propertiesVersion;
            }
        }

        Key key = keyName;
        if (!shapeObj.TryShapeAdd(in key, value))
        {
            return false;
        }

        var cache = _shapeAddCache ??= new ShapeAddCache();
        cache.FromShape = fromShape;
        cache.ToShape = shapeObj.ShapeOf;
        cache.Slot = fromShape.SlotCount;
        cache.Proto0 = proto0;
        cache.Proto0Version = proto0Version;
        cache.Proto1 = proto1;
        cache.Proto1Version = proto1Version;
        return true;
    }

    private static bool CanCacheShapeAddPrototypeLink(ObjectInstance link, JsString property)
    {
        return (link is JsObject or Prototype || Function.IsDefaultPrototypeObject(link))
               && (link._type & (InternalTypes.ExoticGet | InternalTypes.OwnValueHook)) == InternalTypes.Empty
               && ObjectInstance.VersionWitnessesOwnProperty(link, property)
               && ReferenceEquals(link.GetOwnProperty(property), PropertyDescriptor.Undefined);
    }
}
