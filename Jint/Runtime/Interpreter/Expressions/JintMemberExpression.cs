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
    private readonly bool _namedReadEligible;
    private readonly bool _computedReadEligible;
    // Not readonly: a call or a tagged template whose callee this is clears it at build time (see
    // HandsOnBaseAsReceiver).
    private bool _objectReadKeepsRawEnvironmentWalk;

    // Whether the last base a computed read met was a typed array. Only then does EvaluateNumberOrValue read the
    // element itself; every other site keeps the lanes of GetValue.
    private bool _readsTypedArray;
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

    private FirstPropertyState _firstProperty;

    /// <summary>What this write has learned about first properties; see <see cref="TryAddFirstProperty"/>.</summary>
    private enum FirstPropertyState : byte
    {
        NotAdded,
        Added,

        /// <summary>No shape can start with this name, or there is no room for one. The write does not ask again.</summary>
        Refused,
    }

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
    // Validity: the receiver has no own property of the name, the chain from receiver to holder is still linked
    // exactly as recorded (nothing re-pointed by [[SetPrototypeOf]], nothing inserted or removed), no intermediate
    // link has gained an own property of this name, and the holder's own-property shape is unchanged (member not
    // redefined or removed). Exotic receivers and links (Proxy/TypedArray/IteratorResult) are excluded via
    // InternalTypes.ExoticGet, and every object whose _propertiesVersion cannot witness this property name is
    // excluded by CanCacheAgainstReceiverVersion and ObjectInstance.VersionWitnessesOwnProperty.
    //
    // What proves the first of these is the key, and there are two kinds of it:
    // - a Shape, for a receiver in shape mode. A shape is immutable and says which own names there are, so the entry
    //   serves every object of the layout, needs no version of the receiver, and does not keep the receiver alive. A
    //   shape does not say what the prototype is ([[SetPrototypeOf]] keeps it and moves no version), so the compare of
    //   the receiver's _prototype with the first recorded object is what makes such an entry sound.
    // - the receiver itself together with its _propertiesVersion, for every other receiver, and for one in shape mode
    //   whose chain has an object that is not known to keep all of its own properties in the engine
    //   (KeepsOwnPropertiesInEngine).
    //
    // A site that reads objects of two layouts in turn has an entry for each (RecordInherited says which goes where).
    private InheritedEntry _inherited;

    // Null until a site with an entry of a shape records another one, so a site with one layout has only this field.
    private SecondInheritedEntry? _secondInherited;

    /// <summary>Whether the first entry is that of one object. Tests ask it.</summary>
    internal bool HasInheritedEntryOf(ObjectInstance receiver) => ReferenceEquals(receiver, _inherited.Key);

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

    /// <summary>The handler of a member access: this one, or the one of a private name.</summary>
    internal static JintExpression Build(MemberExpression expression)
        => JintPrivateMemberExpression.IsPrivateMember(expression)
            ? new JintPrivateMemberExpression(expression)
            : new JintMemberExpression(expression);

    private JintMemberExpression(MemberExpression expression) : base(expression)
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
        // dense-array fast path in GetValue that resolves base+index without a Reference rent, and
        // without the bookkeeping that an operand which can suspend needs. A read of the arguments
        // object has a lane of its own (TryReadArguments).
        _computedReadEligible = _memberExpression.Computed
            && !SuspensionPoints.MaySuspend(expression)
            && !_objectReadKeepsRawEnvironmentWalk
            && !_memberExpression.Optional
            && !_objectExpressionCanShortCircuit
            && _objectExpression is not JintSuperExpression;

        var determined = _expression.UserData as JsValue ?? InitializeDeterminedProperty(_memberExpression, cache: false);

        if (ReferenceEquals(determined, _nullMarker))
        {
            _propertyExpression = Build(_memberExpression.Property);
            _determinedProperty = null;
        }
        else
        {
            _determinedProperty = determined;
        }

        _fastCallEligible = _propertyExpression is null
                            && _determinedProperty is JsString
                            && !_memberExpression.Optional
                            && !_objectExpressionCanShortCircuit
                            && _objectExpression is not JintSuperExpression;

        _namedReadEligible = _fastCallEligible && !_objectReadKeepsRawEnvironmentWalk;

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
            && suspendable.Data.TryTake(this, out MemberExpressionSuspendData? suspendData))
        {
            // Resume: reuse the previously-resolved object state so a side-effectful
            // object expression (e.g. getObj()[await x]) doesn't run twice.
            baseValue = suspendData.BaseValue;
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
                    baseValue = ReadBaseWithoutHandingItOn(engine, identifierExpression);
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
                    // DestructuringPatternHandler and JintTaggedTemplateExpression - a new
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

        return context.Engine._referencePool.Rent(baseValue!, property, strict, thisValue: actualThis);
    }

    /// <summary>
    /// The base of <c>arguments[i]</c> or <c>eval.x</c>, or null when the name has no initialized binding. The
    /// identifier read (<c>JintIdentifierExpression.HandOn</c>) would take the frame's arguments object out of its pool
    /// and copy the values behind it. That is not needed while the object goes no further than this access: a callee is
    /// told otherwise (<see cref="HandsOnBaseAsReceiver"/>), an inherited getter gets an object that has left the pool
    /// (<see cref="JsArguments.Get(JsValue, JsValue)"/>), and a closure's late read is answered by a snapshot taken at
    /// instantiation (<c>State.ArgumentsMayOutliveCall</c>).
    /// </summary>
    private static JsValue? ReadBaseWithoutHandingItOn(Engine engine, JintIdentifierExpression identifier)
    {
        ref readonly var executionContext = ref engine.ExecutionContext;
        JintEnvironment.TryGetIdentifierEnvironmentWithBindingValue(
            executionContext.LexicalEnvironment,
            identifier.Identifier,
            executionContext.Strict,
            out _,
            out var value);
        return value;
    }

    /// <summary>
    /// Reads a member straight off the frame's arguments object: no <see cref="Reference"/>, and the object stays in
    /// its pool. Declines before it has evaluated anything with an effect: for a binding of that name that holds
    /// something else, and for a key that may suspend.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private bool TryReadArguments(EvaluationContext context, Engine engine, [NotNullWhen(true)] out JsValue? result)
    {
        result = null;
        if (engine._resolverWatchesValueBase
            || (_determinedProperty is null && engine.ExecutionContext.Suspendable is not null)
            || ReadBaseWithoutHandingItOn(engine, (JintIdentifierExpression) _objectExpression) is not JsArguments arguments)
        {
            return false;
        }

        var property = _determinedProperty ?? _propertyExpression!.GetValue(context);
        context.LastSyntaxElement = _expression;
        if ((property._type & (InternalTypes.String | InternalTypes.Integer)) == InternalTypes.Empty)
        {
            property = TypeConverter.ToPropertyKey(property);
        }

        result = arguments.Get(property, arguments);
        return true;
    }

    /// <summary>
    /// Override GetValue to provide proper error location when base is null/undefined.
    /// For read operations, the error should be thrown with the property node's location.
    /// </summary>
    public override JsValue GetValue(EvaluationContext context)
    {
        // Fast path for common property reads (e.g. obj.prop) where we can avoid creating and resolving a Reference.
        var engine = context.Engine;
        if (_namedReadEligible && !engine._resolverWatchesValueBase)
        {
            var determinedProperty = Unsafe.As<JsString>(_determinedProperty)!;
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
                return ReadMember(baseValue.AsObjectNoTypeCheck(), determinedProperty);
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

        // Fast path for computed dense-array element reads (a[i], a[i][j], a[0]): resolve the base
        // (recursively via GetValue, so chained reads stay rent-free) and the index once, then read the
        // dense slot directly. A miss rents a Reference from the already-resolved operands — no
        // re-evaluation — and completes through the normal path.
        // The dense-array hit below only fires for an object (JsArray) base; every other outcome —
        // including a null/undefined base — completes through the rented Reference, which still reaches
        // CheckCoercible and TryPropertyReference. So only a resolver watching non-nullish bases has to
        // disarm this lane.
        if (_computedReadEligible
            && !engine._resolverWatchesValueBase)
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

            // Behind the dense hit above, and for a literal key behind the one below, so that neither pays for it.
            if (_determinedProperty is null && baseValue is JsTypedArray typedArray)
            {
                return ReadTypedArrayBoxed(context, engine, typedArray);
            }

            var property = _determinedProperty ?? _propertyExpression!.GetValue(context);
            context.LastSyntaxElement = _expression;

            if (baseValue is JsArray fastArray
                && fastArray.CanUseFastAccess
                && property is JsNumber fastIndexNumber
                && ArrayInstance.IsArrayIndex(fastIndexNumber, out var fastIndex)
                && fastArray.TryGetValueFast(fastIndex, out var fastValue))
            {
                return fastValue;
            }

            if (baseValue is JsTypedArray typedArrayOfLiteralKey)
            {
                return ReadTypedArrayBoxed(context, engine, typedArrayOfLiteralKey);
            }

            // Same lane for a host array-like: one virtual TryGetIndex, no Reference and no key object. Sits
            // after the JsArray hit so array traffic is untouched. A false is an authoritative own miss and
            // falls through to the Reference path below, which keeps prototype-resolved indices and
            // out-of-range reads on the full pipeline.
            if (baseValue is ArrayLikeObject fastArrayLike
                && property is JsNumber arrayLikeIndexNumber
                && ArrayInstance.IsArrayIndex(arrayLikeIndexNumber, out var arrayLikeIndex)
                && fastArrayLike.ReadIndex(arrayLikeIndex, out var arrayLikeValue))
            {
                return arrayLikeValue;
            }

            var rentedReference = engine._referencePool.Rent(baseValue, property, engine.ExecutionContext.Strict, thisValue: null);
            return CompleteReadFromReference(context, engine, rentedReference);
        }

        if (_objectReadKeepsRawEnvironmentWalk && TryReadArguments(context, engine, out var argumentsValue))
        {
            return argumentsValue;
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

    internal override JsValue? EvaluateNumberOrValue(EvaluationContext context, out double number)
    {
        if (!_readsTypedArray || context.Engine._resolverWatchesValueBase)
        {
            return NumberOrValue(GetValue(context), out number);
        }

        // Only a computed read that GetValue took through its lane sets the flag, so what follows is that lane.
        var engine = context.Engine;
        var baseValue = _objectExpression.GetValue(context);
        if (baseValue is JsTypedArray typedArray)
        {
            return ReadTypedArray(context, engine, typedArray, out number);
        }

        _readsTypedArray = false;
        var property = _determinedProperty ?? _propertyExpression!.GetValue(context);
        context.LastSyntaxElement = _expression;
        var reference = engine._referencePool.Rent(baseValue, property, engine.ExecutionContext.Strict, thisValue: null);
        return NumberOrValue(CompleteReadFromReference(context, engine, reference), out number);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private JsValue ReadTypedArrayBoxed(EvaluationContext context, Engine engine, JsTypedArray typedArray)
    {
        _readsTypedArray = true;
        return ReadTypedArray(context, engine, typedArray, out var number) ?? JsNumber.Create(number);
    }

    /// <summary>
    /// <c>typedArray[key]</c>, once the base is evaluated: the element in <paramref name="number"/> and null for an
    /// index in range of a Number array, and the ordinary read for everything else.
    /// https://tc39.es/ecma262/#sec-typedarray-get
    /// </summary>
    private JsValue? ReadTypedArray(EvaluationContext context, Engine engine, JsTypedArray typedArray, out double number)
    {
        double index;
        var key = _determinedProperty is null
            ? _propertyExpression!.EvaluateNumberOrValue(context, out index)
            : NumberOrValue(_determinedProperty, out index);
        context.LastSyntaxElement = _expression;

        if (key is null && typedArray.TryReadNumber(index, out number))
        {
            return null;
        }

        var reference = engine._referencePool.Rent(typedArray, key ?? JsNumber.Create(index), engine.ExecutionContext.Strict, thisValue: null);
        return NumberOrValue(CompleteReadFromReference(context, engine, reference), out number);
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

            return ReadMember(baseObject, determinedProperty);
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
    /// The read of a member of an object, for the read lane (<see cref="GetValue"/>) and the call lane
    /// (<see cref="GetCalleeForCall"/>): the own-property caches first, then the inherited one.
    /// <para>
    /// It is inlined because it is most of both callers, which run for almost every member a script touches; before
    /// they shared it, each had a copy of these lines. What a hit does not need is behind a call.
    /// </para>
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private JsValue ReadMember(ObjectInstance baseObject, JsString property)
    {
        // One AND against the pair, then two compares against it. Testing the pair rather than
        // ShapeMode alone is what keeps the plain arm below identical to what it was before lazy
        // layout slots existed: an object with no lazy slots takes the same single AND+CMP it always
        // did, and only an object that can actually hold an unmaterialized slot pays the checked read.
        var shapeFlags = baseObject._type & (InternalTypes.ShapeMode | InternalTypes.HasLazySlots);
        if (shapeFlags == InternalTypes.ShapeMode)
        {
            // Shape-keyed read: a matching shape proves the slot index; read it straight out of
            // the slot array (no descriptor, no dictionary).
            var shapeObj = Unsafe.As<JsObject>(baseObject);
            return ReferenceEquals(shapeObj.ShapeOf, _cachedShape)
                ? shapeObj.GetSlot(_cachedShapeSlot)
                : ReadShapedMember(shapeObj, property);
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
            return ReferenceEquals(lazyObj.ShapeOf, _cachedShape)
                ? lazyObj.GetSlotForRead(_cachedShapeSlot)
                : ReadShapedMember(lazyObj, property);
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

            TryCacheOwnDescriptor(baseObject, property, out var ownDescriptor);
            if (ownDescriptor is not null)
            {
                return ObjectInstance.UnwrapJsValue(ownDescriptor, baseObject);
            }

            // GetOwnProperty already proved the own-property miss for this receiver.
            return ReadAfterOwnMiss(baseObject, property, ownMissConfirmed: true);
        }

        _cachedReadObject = null;
        _cachedReadDescriptor = null;
        return ReadFromNonPlainReceiver(baseObject, property);
    }

    /// <summary>
    /// Looks the own property up and makes it the entry of the version-based own-property cache. Returns
    /// <see langword="false"/> when there is no entry to make: the property is absent
    /// (<paramref name="descriptor"/> is <see langword="null"/>), or it is an element of <c>Array.prototype</c>, whose
    /// descriptor can be replaced without a new version (<see cref="ObjectInstance.VersionWitnessesOwnProperty"/>)
    /// and serves this one read only.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private bool TryCacheOwnDescriptor(ObjectInstance baseObject, JsString property, out PropertyDescriptor? descriptor)
    {
        var ownDescriptor = baseObject.GetOwnProperty(property);
        descriptor = ReferenceEquals(ownDescriptor, PropertyDescriptor.Undefined) ? null : ownDescriptor;
        if (descriptor is null || !ObjectInstance.VersionWitnessesOwnProperty(baseObject, property))
        {
            _cachedReadObject = null;
            _cachedReadDescriptor = null;
            return false;
        }

        _cachedReadObject = baseObject;
        _cachedReadVersion = baseObject._propertiesVersion;
        _cachedReadDescriptor = descriptor;
        return true;
    }

    /// <summary>
    /// The rest of a read whose receiver is in shape mode and has not the shape of the cached slot: the member is
    /// inherited, absent, or in a slot of a shape that this site has not cached. The inherited entry comes first,
    /// because its check is a few compares and the slot lookup hashes the name. The checked slot read serves both arms
    /// of <see cref="ReadMember"/>.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private JsValue ReadShapedMember(JsObject receiver, JsString property)
    {
        var shape = receiver.ShapeOf;
        if (TryReadInherited(receiver, shape, out var value))
        {
            return value;
        }

        if (shape.TryGetSlot(property.ToString(), out var slot))
        {
            _cachedShape = shape;
            _cachedShapeSlot = slot;
            return receiver.GetSlotForRead(slot);
        }

        // Slot miss ⇒ no own string property (any non-shapeable property would have deopted).
        return ReadAfterOwnMiss(receiver, property, ownMissConfirmed: true, shape);
    }

    /// <summary>
    /// Reads the member from the entry of <paramref name="shape"/>, the shape of <paramref name="receiver"/>, if one of
    /// the two still holds. <c>Object.setPrototypeOf</c> keeps the shape, so objects of one shape can have two prototypes:
    /// the second entry is also asked when the key of the first matches and the rest of it does not.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool TryReadInherited(JsObject receiver, Shape shape, out JsValue value)
    {
        if (ReferenceEquals(shape, _inherited.Key)
            && _inherited.TryRead(receiver, receiver._prototype, out value))
        {
            return true;
        }

        var second = _secondInherited;
        if (second is not null
            && ReferenceEquals(shape, second.Entry.Key)
            && TryReadSecondInherited(receiver, second) is { } found)
        {
            value = found;
            return true;
        }

        value = JsValue.Undefined;
        return false;
    }

    /// <summary>
    /// The value from the second entry, or <see langword="null"/> if that no longer holds. It is a call of its own and
    /// has no out parameter, so that the second check adds next to nothing to the code around the first.
    /// <para>
    /// If the first place has the entry of a receiver, the second entry moves there and replaces it. Otherwise a site
    /// that goes on with this layout alone would never record again, and would keep that receiver alive. It stays for a
    /// receiver with another prototype, which may be the one that the first entry is for.
    /// </para>
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private JsValue? TryReadSecondInherited(JsObject receiver, SecondInheritedEntry second)
    {
        JsValue value;
        if (_inherited.Key is Shape)
        {
            return second.Entry.TryRead(receiver, receiver._prototype, out value) ? value : null;
        }

        if (!second.Entry.IsFor(receiver.ShapeOf, receiver._prototype))
        {
            return null;
        }

        _inherited = second.Entry;
        second.Entry = default;
        return _inherited.TryRead(receiver, receiver._prototype, out value) ? value : null;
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
    /// Resolves a member read from <paramref name="baseObject"/> after the own-property fast paths have missed: tries
    /// the prototype-member inline cache for an entry of this very receiver, then walks the prototype chain
    /// (<see cref="ReadAfterOwnMissUncached"/>), which serves the read and records an entry for it when it can.
    /// <paramref name="ownMissConfirmed"/> is <c>true</c> when the caller already proved the receiver has no
    /// own property of this name (a <c>GetOwnProperty</c> that returned undefined), so the walk can skip
    /// re-probing it. <paramref name="shape"/> is the shape that proved it for a receiver in shape mode, whose
    /// entry of the shape <see cref="ReadShapedMember"/> has tried before.
    /// </summary>
    private JsValue ReadAfterOwnMiss(ObjectInstance baseObject, JsString property, bool ownMissConfirmed, Shape? shape = null)
    {
        // GetPrototypeOf(), not the _prototype field: a subclass may shadow the field and override
        // [[GetPrototypeOf]] (e.g. interop instances), and base Get walks via the same accessor. The
        // receiver is pinned by identity, so this is a pure field read for ordinary objects and never
        // the proxy trap (proxies carry ExoticGet and are never cached as the receiver).
        if (ReferenceEquals(baseObject, _inherited.Key)
            && baseObject._propertiesVersion == _inherited.ReceiverVersion
            && _inherited.TryRead(baseObject, baseObject.GetPrototypeOf(), out var value))
        {
            return value;
        }

        return ReadAfterOwnMissUncached(baseObject, property, ownMissConfirmed, shape);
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
    /// <para>
    /// <paramref name="shape"/> is the shape that proved the own miss of a receiver in shape mode, and the key of the
    /// entry when every link allows it (<see cref="KeepsOwnPropertiesInEngine"/>). It is passed in rather than read
    /// again, because the walk can run a host's lazy value, and that can change the receiver. For any other receiver it
    /// is <see langword="null"/>.
    /// </para>
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private JsValue ReadAfterOwnMissUncached(ObjectInstance baseObject, JsString property, bool ownMissConfirmed, Shape? shape)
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
        var record = shape is null || ShouldRecordEntry(shape, link);
        var cacheable = record && CanCacheAgainstReceiverVersion(baseObject, property);

        // The same for the shape as the key. An entry of the shape serves objects that this walk has not seen, so it
        // asks more of the links. Without it the entry is the receiver's own.
        var shapeCacheable = record && shape is not null;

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
                    shapeCacheable = shapeCacheable && KeepsOwnPropertiesInEngine(link, property);
                    RecordInherited(baseObject, shape, shapeCacheable, link, descriptor, intermediates);
                }

                return ObjectInstance.UnwrapJsValue(descriptor, baseObject);
            }

            // Only now does this link become an intermediate — one whose *absence* of the name the entry
            // would have to keep proving, which is what its version has to witness.
            cacheable = cacheable && ObjectInstance.VersionWitnessesOwnProperty(link, property);
            shapeCacheable = shapeCacheable && KeepsOwnPropertiesInEngine(link, property);

            var next = link.GetPrototypeOf();
            if (next is null)
            {
                // The whole chain was walked with ordinary semantics and nothing owns the name.
                if (shapeCacheable)
                {
                    RecordInherited(baseObject, shape, keyedOnShape: true, link, descriptor: null, intermediates);
                }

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
    /// Whether a read that both entries missed should record its own, for a receiver of <paramref name="shape"/> whose
    /// prototype is <paramref name="prototype"/>. It does while an entry is free, and when an entry for the two is there
    /// and missed, because then the chain has changed. Otherwise it does only if the miss before this one, whatever hits
    /// lie between them, had the same layout and prototype: a site that reads more than two of them in turn would
    /// otherwise record on each read an entry that the next reads cannot use.
    /// </summary>
    private bool ShouldRecordEntry(Shape shape, ObjectInstance prototype)
    {
        var second = _secondInherited;
        if (_inherited.Key is not Shape
            || second is null
            || second.Entry.Key is null
            || _inherited.IsFor(shape, prototype)
            || second.Entry.IsFor(shape, prototype))
        {
            return true;
        }

        // Two pairs may share a number: then an entry is recorded a read early, and nothing else follows from it.
        var identity = unchecked(((uint) RuntimeHelpers.GetHashCode(shape) * 31) + (uint) RuntimeHelpers.GetHashCode(prototype));
        if (second.LastMissed == identity)
        {
            return true;
        }

        second.LastMissed = identity;
        return false;
    }

    /// <summary>
    /// Records an entry for a read that both entries missed (see <see cref="InheritedEntry.Record"/>), and chooses its
    /// place. <paramref name="shape"/> is the shape of a receiver in shape mode, and the key of the entry when
    /// <paramref name="keyedOnShape"/> says so.
    /// <para>
    /// An entry that ended because its chain changed is written again where it is. The first place is taken while it has
    /// no entry of a shape, then the second. When both are taken, the new entry becomes the first, and the first moves to
    /// the second place. Only an entry of a shape is ever in the second place, and one of a receiver leaves the first at
    /// the next read of a shape that has an entry or records one: it would keep the receiver alive for as long as the
    /// site reads objects of other layouts.
    /// </para>
    /// </summary>
    private void RecordInherited(
        ObjectInstance baseObject,
        Shape? shape,
        bool keyedOnShape,
        ObjectInstance holder,
        PropertyDescriptor? descriptor,
        int intermediates)
    {
        var key = keyedOnShape ? (object) shape! : baseObject;
        var prototype = baseObject.GetPrototypeOf();
        if (_inherited.Key is Shape && !_inherited.IsFor(shape, prototype))
        {
            var second = _secondInherited ??= new SecondInheritedEntry();
            if (keyedOnShape && (second.Entry.Key is null || second.Entry.IsFor(shape, prototype)))
            {
                second.Entry.Record(key, baseObject, holder, descriptor, intermediates);
                return;
            }

            // Exchanged rather than copied, so that each entry keeps an array of its own to write its chain to.
            (_inherited, second.Entry) = (second.Entry, _inherited);
        }

        _inherited.Record(key, baseObject, holder, descriptor, intermediates);
    }

    /// <summary>
    /// The second entry of a site, which exists only where a first one was not enough.
    /// </summary>
    private sealed class SecondInheritedEntry
    {
        internal InheritedEntry Entry;

        /// <summary>The layout and prototype that missed last while both entries were taken, as one number.</summary>
        internal uint LastMissed;
    }

    /// <summary>
    /// What a site remembers about an inherited or absent member. The comment on <see cref="_inherited"/> says what
    /// proves that it still holds.
    /// </summary>
    private struct InheritedEntry
    {
        /// <summary>
        /// The <see cref="Shape"/> or the receiver the entry is for. It is only ever set together with a holder.
        /// </summary>
        internal object? Key;

        /// <summary>The version of the receiver, when that is the key. A shape needs none.</summary>
        internal uint ReceiverVersion;

        private uint _holderVersion;
        private ObjectInstance? _holder;

        /// <summary>
        /// Null in an entry for a name that no object of the chain has, which only a shape can be the key of. The holder
        /// is then the last object of the chain.
        /// </summary>
        private PropertyDescriptor? _descriptor;

        /// <summary>
        /// The links STRICTLY BETWEEN the receiver and the holder, nearest-first, each paired with the
        /// <c>_propertiesVersion</c> it carried when the entry was created. Null until an entry is recorded here whose
        /// holder is not the receiver's direct prototype, so the validity check of the common entry is a single null
        /// test. After that the array stays and is written again; the first element without a link ends the chain.
        /// </summary>
        private PrototypeChainLink[]? _chain;

        /// <summary>
        /// Whether the entry was recorded for objects of <paramref name="shape"/> whose prototype is
        /// <paramref name="prototype"/>. If a read of such an object missed it, the chain has changed.
        /// </summary>
        internal readonly bool IsFor(Shape? shape, ObjectInstance? prototype)
            => ReferenceEquals(Key, shape)
               && ReferenceEquals(prototype, _chain?[0].Link ?? _holder);

        /// <summary>
        /// The validity check from the receiver's <paramref name="prototype"/> on, and the read. The caller has matched
        /// the key, which proves that <paramref name="baseObject"/> has no own property of the name and that there is a
        /// holder. Every version comparison is only meaningful because <see cref="CanCacheAgainstReceiverVersion"/>,
        /// <see cref="ObjectInstance.VersionWitnessesOwnProperty"/> and <see cref="KeepsOwnPropertiesInEngine"/> between
        /// them refused to create an entry any of whose versions cannot witness the name.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal readonly bool TryRead(ObjectInstance baseObject, ObjectInstance? prototype, out JsValue value)
        {
            // Null at a site that has only seen direct-prototype entries, so the common entry costs one
            // predictable field test and the call below is never made.
            var chain = _chain;
            if (chain is not null)
            {
                prototype = RevalidateChain(prototype, chain);
            }

            var holder = _holder!;
            if (ReferenceEquals(prototype, holder)
                && holder._propertiesVersion == _holderVersion)
            {
                var descriptor = _descriptor;
                if (descriptor is not null)
                {
                    value = ObjectInstance.UnwrapJsValue(descriptor, baseObject);
                    return true;
                }

                // Nothing on the chain had the name. That still holds if the chain still ends here: giving the last
                // object a prototype moves no version.
                value = JsValue.Undefined;
                return holder.GetPrototypeOf() is null;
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
                if (link is null)
                {
                    break;
                }

                if (!ReferenceEquals(reached, link) || link._propertiesVersion != recorded.Version)
                {
                    return null;
                }

                reached = link.GetPrototypeOf();
            }

            return reached;
        }

        /// <summary>
        /// Records a resolved (receiver, chain, holder) triple under <paramref name="key"/>, or, without a
        /// <paramref name="descriptor"/>, a name that is absent from a chain that ends at <paramref name="holder"/>. The
        /// intermediate links are re-walked rather than accumulated during the search, so the search allocates nothing on
        /// the paths that do not end in an entry — a chain carrying a link no version can witness.
        /// <para>
        /// <b>The array is reused unless this chain is longer than any before it</b>, which is what keeps this
        /// affordable on a site that is <em>polymorphic</em> over several classes. Such a site re-caches when the class
        /// changes, and the classes can sit at different depths. Every slot is written or cleared below before the entry
        /// is published.
        /// </para>
        /// <para>
        /// The re-walk must land on <paramref name="holder"/>, and the entry is dropped rather than recorded if it
        /// does not — dropped, not merely left alone, because the half-written array may be the live entry's own.
        /// Only a materializing <c>GetOwnProperty</c> ran between the two walks — never script, since the
        /// descriptor is unwrapped after this returns — but a host factory is still host code, and an entry whose
        /// chain was written down from a chain that had already moved is the one failure this cache must not have.
        /// </para>
        /// </summary>
        internal void Record(object key, ObjectInstance baseObject, ObjectInstance holder, PropertyDescriptor? descriptor, int intermediates)
        {
            var chain = _chain;
            if (intermediates > 0)
            {
                if (chain is null || chain.Length < intermediates)
                {
                    chain = new PrototypeChainLink[intermediates];
                }

                var link = baseObject.GetPrototypeOf();
                for (var i = 0; i < intermediates; i++)
                {
                    if (link is null)
                    {
                        this = default;
                        return;
                    }

                    chain[i] = new PrototypeChainLink(link, link._propertiesVersion);
                    link = link.GetPrototypeOf();
                }

                if (!ReferenceEquals(link, holder))
                {
                    this = default;
                    return;
                }
            }

            if (chain is not null)
            {
                // Ends the chain, and lets go of what a longer one recorded.
                System.Array.Clear(chain, intermediates, chain.Length - intermediates);
            }

            Key = key;
            ReceiverVersion = baseObject._propertiesVersion;
            _chain = chain;
            _holder = holder;
            _holderVersion = holder._propertiesVersion;
            _descriptor = descriptor;
        }
    }

    /// <summary>
    /// One recorded link of a cached prototype chain: the object that occupied the position, and the
    /// <c>_propertiesVersion</c> it carried when the entry was created. An element without a link is behind the end
    /// of the recorded chain.
    /// </summary>
    private readonly struct PrototypeChainLink
    {
        internal readonly ObjectInstance? Link;
        internal readonly uint Version;

        internal PrototypeChainLink(ObjectInstance link, uint version)
        {
            Link = link;
            Version = version;
        }
    }

    /// <summary>
    /// Whether an entry may be created for this (receiver, chain, holder, name) tuple — that is, whether the
    /// <c>_propertiesVersion</c> comparisons <see cref="InheritedEntry.TryRead"/> makes can still prove, on a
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
    internal bool TryAssignFast(EvaluationContext context, JintExpression right, out JsValue result)
    {
        var engine = context.Engine;

        // Same eligibility as GetValue's primary fast path, minus its custom-resolver gate: a static
        // string-named, non-optional, non-short-circuiting, non-super property write. The caller comes
        // here only when neither operand can suspend, so no generator/async bookkeeping is needed.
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
            || _objectExpression is JintSuperExpression)
        {
            result = JsValue.Undefined;
            return false;
        }

        // Evaluate base, then RHS — each exactly once, preserving base→key→rhs spec order. A null/undefined base
        // is simply not a PlainObject and flows to the fallback, where PutValue→ToObject throws after the RHS.
        var baseValue = _objectExpression.GetValue(context);
        var rval = right.GetValue(context);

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
            else if (baseObject._properties is null && baseObject is JsObject untouched)
            {
                if (TryAddFirstProperty(engine, untouched, determinedProperty, rval))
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
                else if (!TryCacheOwnDescriptor(baseObject, determinedProperty, out descriptor))
                {
                    // An absent own property (inherited-setter / CreateDataProperty semantics) and an array element,
                    // which is not stored in its descriptor, are handled by the fallback.
                    descriptor = null;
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

    /// <summary>
    /// <c>base[key] = rhs</c> without renting a <see cref="Reference"/> for an element store, and without boxing the
    /// number that such a store takes as its key. As in <see cref="TryAssignFast"/>, <c>false</c> means that nothing
    /// was evaluated. Otherwise base, key and right-hand side are evaluated once each, in that order, and what is no
    /// element store completes through <see cref="Engine.PutValue"/>, which is where a nullish base throws and the key
    /// is converted.
    /// https://tc39.es/ecma262/#sec-assignment-operators-runtime-semantics-evaluation
    /// </summary>
    internal bool TryAssignComputedFast(
        EvaluationContext context,
        JintExpression right,
        JintBinaryExpression.SumOfProductsLane? rightSumOfProducts,
        out JsValue result)
    {
        // A literal string key names a property as `obj.prop` does, and TryAssignFast has taken it.
        if (!_computedReadEligible || (_propertyExpression is null && _determinedProperty is not JsNumber))
        {
            result = JsValue.Undefined;
            return false;
        }

        var baseValue = _objectExpression.GetValue(context);

        // A null key stands for the unboxed number. Only an element store can use one, so for any other base the key is
        // read as a value and an existing JsNumber is used again.
        JsValue? key = null;
        double number;
        if (_determinedProperty is JsNumber constantKey)
        {
            number = constantKey._value;
        }
        else if (baseValue is JsArray or JsTypedArray)
        {
            key = _propertyExpression!.EvaluateNumberOrValue(context, out number);
        }
        else
        {
            key = _propertyExpression!.GetValue(context);
            number = 0;
        }

        result = rightSumOfProducts is not null && rightSumOfProducts.TryEvaluate(context, out var sum)
            ? JsNumber.Create(sum)
            : right.GetValue(context);

        context.LastSyntaxElement = _expression;

        if (key is not null || !TryStoreElement(baseValue, number, result))
        {
            PutComputed(context.Engine, baseValue, key ?? _determinedProperty ?? JsNumber.Create(number), result);
        }

        return true;
    }

    /// <summary>
    /// Stores an element of a dense array (over one that exists, or as an append at the current length) or a Number
    /// element of a typed array when there is nothing to convert. Declines everything else, having done nothing, for
    /// <see cref="Engine.PutValue"/>: holes, growth out of order and every restricted state. To be asked only after the
    /// right-hand side has run, which may have changed the array or its prototypes.
    /// </summary>
    internal static bool TryStoreElement(JsValue baseValue, double index, JsValue value)
    {
        if (baseValue is JsArray array)
        {
            return array.CanUseFastAccess
                   && ArrayInstance.IsArrayIndex(index, out var arrayIndex)
                   && (array.TryWriteExistingDense(arrayIndex, value) || array.TryAppendDense(arrayIndex, value));
        }

        return value is JsNumber number
               && baseValue is JsTypedArray typedArray
               && typedArray.TryWriteNumber(index, number._value);
    }

    /// <summary>
    /// Compound-assignment fast lane for member targets (<c>obj.prop op= rhs</c> and <c>arr[idx] op= rhs</c>)
    /// whose operands cannot suspend, without operator overloading: reuses this node's shape/descriptor/dense-array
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
            if (!engine._resolverWatchesValueBase)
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
                    var newVal = assignment.EvaluateCompoundValue(context, oldVal);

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
                else if (!TryCacheOwnDescriptor(baseObject, determinedProperty, out descriptor))
                {
                    descriptor = null;
                }

                const PropertyFlag WritablePlainDataMask =
                    PropertyFlag.NonData | PropertyFlag.CustomJsValue | PropertyFlag.Writable | PropertyDescriptor.WritesThroughDefineOwnProperty;

                if (descriptor is not null && (descriptor._flags & WritablePlainDataMask) == PropertyFlag.Writable)
                {
                    // A host-constructed data descriptor may hold null, which every read turns into undefined.
                    var oldVal = descriptor._value ?? JsValue.Undefined;
                    var versionBefore = baseObject._propertiesVersion;
                    var newVal = assignment.EvaluateCompoundValue(context, oldVal);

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
        var fallbackNew = assignment.EvaluateCompoundValue(context, fallbackOld);
        engine.PutValue(reference, fallbackNew);
        engine._referencePool.Return(reference);
        result = fallbackNew;
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryApplyCachedShapeAdd(ShapeAddCache cache, JsObject shapeObj, JsValue value)
    {
        if ((shapeObj._type & InternalTypes.ShapeBuilding) == InternalTypes.Empty
            || !shapeObj.IsOrdinaryExtensible
            || !PrototypesAreUnchanged(cache, shapeObj))
        {
            return false;
        }

        shapeObj.ApplyCachedShapeAdd(cache.ToShape, cache.Slot, value);
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool PrototypesAreUnchanged(ShapeAddCache cache, JsObject shapeObj)
    {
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

        return true;
    }

    /// <summary>
    /// The first property of an object that <c>{}</c> created, from the second time that this write meets one: the object
    /// gets a shape, so that the writes after this one find their transitions in their caches.
    /// </summary>
    /// <remarks>
    /// The write decides it and not the literal, because an object that is used as a map starts with <c>{}</c> too, and
    /// its keys are computed. A write that runs once, as in the set-up of a script, would create shapes that nothing
    /// shares. An object with another prototype comes from a constructor, which decides for itself
    /// (<c>ScriptFunction.CheckCtorShapeEligibility</c>), or from <c>Object.create</c>.
    /// The shape starts only when this property is certain to get one: an object that stayed empty in shape mode would
    /// take its computed keys into the tree.
    /// </remarks>
    private bool TryAddFirstProperty(Engine engine, JsObject target, JsString determinedProperty, JsValue value)
    {
        if (_firstProperty == FirstPropertyState.Refused)
        {
            return false;
        }

        var objectConstructor = engine.Realm.Intrinsics.Object;
        var prototype = objectConstructor.PrototypeObject;
        if (!ReferenceEquals(target._prototype, prototype) || !target.IsVirginPlainObject)
        {
            return false;
        }

        if (_firstProperty == FirstPropertyState.NotAdded)
        {
            _firstProperty = FirstPropertyState.Added;
            return false;
        }

        var emptyShape = objectConstructor.EmptyShape;
        if (_shapeAddCache is { } addCache
            && ReferenceEquals(addCache.FromShape, emptyShape)
            && PrototypesAreUnchanged(addCache, target))
        {
            target.StartShapeBuildingWithFixedNames(emptyShape);
            target.ApplyCachedShapeAdd(addCache.ToShape, addCache.Slot, value);
            return true;
        }

        var name = determinedProperty.ToString();
        if (Shape.IsIntegerIndexLikeKey(name)
            || !CanCacheShapeAddPrototypeLink(prototype, determinedProperty)
            || !engine.TryEnsureFirstShape(prototype, name))
        {
            _firstProperty = FirstPropertyState.Refused;
            return false;
        }

        target.StartShapeBuildingWithFixedNames(emptyShape);
        return TryPopulateAndApplyShapeAdd(target, emptyShape, determinedProperty, value);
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
            result = assignment.EvaluateCompoundValue(context, oldVal);

            if (!fastArray.CanUseFastAccess || !fastArray.TryWriteExistingDense(fastIndex, result))
            {
                PutComputed(engine, baseValue, property, result);
            }

            return true;
        }

        if (baseValue is JsTypedArray typedArray
            && property is JsNumber elementIndex
            && typedArray.TryReadNumber(elementIndex._value, out var oldNumber))
        {
            // The right-hand side can detach or shrink the buffer; TryWriteNumber looks at it as it is afterwards.
            var newValue = assignment.EvaluateCompoundNumberOrValue(context, oldNumber, out var newNumber);
            result = newValue ?? JsNumber.Create(newNumber);

            if (newValue is not null || !typedArray.TryWriteNumber(elementIndex._value, newNumber))
            {
                PutComputed(engine, baseValue, property, result);
            }

            return true;
        }

        var reference = engine._referencePool.Rent(baseValue, property, engine.ExecutionContext.Strict, thisValue: null);
        var fallbackOld = engine.GetValue(reference, returnReferenceToPool: false);
        var fallbackNew = assignment.EvaluateCompoundValue(context, fallbackOld);
        engine.PutValue(reference, fallbackNew);
        engine._referencePool.Return(reference);
        result = fallbackNew;
        return true;
    }

    private static void PutComputed(Engine engine, JsValue baseValue, JsValue property, JsValue value)
    {
        var reference = engine._referencePool.Rent(baseValue, property, engine.ExecutionContext.Strict, thisValue: null);
        engine.PutValue(reference, value);
        engine._referencePool.Return(reference);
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
        return KeepsOwnPropertiesInEngine(link, property)
               && ReferenceEquals(link.GetOwnProperty(property), PropertyDescriptor.Undefined);
    }

    /// <summary>
    /// Whether <paramref name="link"/> is of a type that is known to keep every own property in the engine, so that its
    /// version moves when one of this name comes or goes. It is asked before an entry is recorded that other objects
    /// than the present receiver will use. It is stricter than <see cref="ObjectInstance.VersionWitnessesOwnProperty"/>,
    /// which trusts every type that does not say otherwise by a flag: a type that forgets the flag would here give its
    /// stale answer to every object of the layout, and not to one receiver.
    /// </summary>
    private static bool KeepsOwnPropertiesInEngine(ObjectInstance link, JsString property)
        => (link is JsObject or Prototype || Function.IsDefaultPrototypeObject(link))
           && (link._type & (InternalTypes.ExoticGet | InternalTypes.OwnValueHook)) == InternalTypes.Empty
           && ObjectInstance.VersionWitnessesOwnProperty(link, property);
}
