using Jint.Native.Object;
using Jint.Native.Symbol;
using Jint.Runtime;
using Jint.Runtime.Descriptors;
using Jint.Runtime.Descriptors.Specialized;
using Jint.Runtime.Environments;
using Jint.Runtime.Interop;

namespace Jint.Native;

/// <summary>
/// https://tc39.es/ecma262/#sec-arguments-exotic-objects
/// </summary>
public sealed class JsArguments : ObjectInstance
{
    private Function.Function _func = null!;
    private Key[] _names = null!;
    private JsValue[] _args = null!;
    private DeclarativeEnvironment _env = null!;
    private Realm _realm = null!;
    private bool _canReturnToPool;
    private bool _materialized;

    // Virtual read mode: while set, in-range index reads, length, @@iterator and (mapped) callee
    // are answered from _args/_env/_func without materializing any property descriptors — the
    // common `arguments[i]` / `arguments.length` / apply-forwarding patterns never build the
    // length/callee/iterator descriptors, the parameter-map object or its ClrAccessDescriptors.
    // Any operation that needs real properties routes through EnsureInitialized -> Initialize,
    // which clears the flag, so every materializing path stays consistent.
    private bool _virtualMode;

    // Set when the owning call returned into an environment that may be reused (see FunctionWasCalled):
    // the parameter map is detached, so mapped index reads switch from live bindings to the escaped
    // snapshot (which write-syncs while mapped), and a later materialization must not rebuild the map.
    // An environment a closure may hold keeps the map, as the spec does for every mapped object.
    private bool _mapDetached;

    internal JsArguments(Engine engine)
        : base(engine, ObjectClass.Arguments)
    {
        // Member reads must route through the virtual-mode [[Get]] instead of the
        // GetOwnProperty-first protocol (which would materialize the property surface);
        // arguments objects gain nothing from the member caches anyway — their identity
        // churns per call, so a cached receiver never re-matches. ReadHook makes an identifier
        // read materialize it before it leaves the frame (JintIdentifierExpression.HandOn).
        _type |= InternalTypes.ExoticGet | InternalTypes.ReadHook;
    }

    internal void Prepare(
        Function.Function func,
        Key[] names,
        JsValue[] args,
        DeclarativeEnvironment env)
    {
        _func = func;
        _names = names;
        _args = args;
        _env = env;
        _canReturnToPool = true;
        _virtualMode = true;
        _mapDetached = false;

        // Materialization can now be deferred past the owning call (even cross-realm queries),
        // so pin the creating realm: %ThrowTypeError% and %Array.prototype.values% are per-realm
        // intrinsics.
        var realm = _engine.Realm;
        if (!ReferenceEquals(realm, _realm))
        {
            // The pool serves every realm of the engine.
            _realm = realm;
            _prototype = realm.Intrinsics.Object.PrototypeObject;
        }

        ClearProperties();
    }

    protected override void Initialize()
    {
        _virtualMode = false;
        _canReturnToPool = false;

        // Materialization reconstructs properties that conceptually existed from the object's
        // creation; a preventExtensions/freeze that happened while still virtual must not block
        // them, so bypass the extensibility gate for the duration.
        var wasExtensible = Extensible;
        Extensible = true;
        try
        {
            InitializeCore();
        }
        finally
        {
            Extensible = wasExtensible;
        }
    }

    private void InitializeCore()
    {
        var args = _args;

        DefinePropertyOrThrow(CommonProperties.Length, new PropertyDescriptor(_args.Length, PropertyFlag.NonEnumerable));

        if (_func is null)
        {
            // unmapped
            ParameterMap = null;

            for (uint i = 0; i < (uint) args.Length; i++)
            {
                var val = args[i];
                CreateDataProperty(JsString.Create(i), val);
            }

            DefinePropertyOrThrow(CommonProperties.Callee, new GetSetPropertyDescriptor.ThrowerPropertyDescriptor(_realm, PropertyFlag.None));
        }
        else
        {
            ObjectInstance? map = null;
            if (args.Length > 0)
            {
                // index properties always materialize; the live-binding parameter map is only
                // built while the mapping is live (once FunctionWasCalled detached it, the snapshot
                // values are authoritative). https://tc39.es/ecma262/#sec-createmappedargumentsobject
                // makes the map with OrdinaryObjectCreate(null): [[GetOwnProperty]] reads it with Get,
                // and an inherited %Object.prototype% member would answer for an index, `length` or
                // `callee` the map does not hold, a getter there seeing the map as its receiver.
                if (!_mapDetached)
                {
                    map = OrdinaryObjectCreate(_engine, proto: null);
                }

                for (uint i = 0; i < (uint) args.Length; i++)
                {
                    SetOwnProperty(JsString.Create(i), new PropertyDescriptor(args[i], PropertyFlag.ConfigurableEnumerableWritable));
                    if (map is not null && TryGetMappedName(i, out var name))
                    {
                        map.SetOwnProperty(JsString.Create(i), new ClrAccessDescriptor(_env, Engine, name));
                    }
                }
            }

            ParameterMap = map;

            // step 13
            DefinePropertyOrThrow(CommonProperties.Callee, new PropertyDescriptor(_func, PropertyFlag.NonEnumerable));
        }

        // Spec (10.4.4.6 step 19) requires arguments[@@iterator] to be %Array.prototype.values%
        // — the same function object, not a fresh wrapper.
        var iteratorFunction = _realm.Intrinsics.Array.PrototypeObject.Get("values");
        DefinePropertyOrThrow(GlobalSymbolRegistry.Iterator, new PropertyDescriptor(iteratorFunction, PropertyFlag.Writable | PropertyFlag.Configurable));
    }

    private ObjectInstance? _parameterMap;

    internal ObjectInstance? ParameterMap
    {
        get
        {
            // internal consumers (and tests) expect the map to exist for a live mapped
            // arguments object; materialize on demand when still in virtual mode
            if (_virtualMode)
            {
                EnsureInitialized();
            }

            return _parameterMap;
        }
        set => _parameterMap = value;
    }

    internal override bool IsIntegerIndexedArray => true;

    public uint Length => (uint) _args.Length;

    public override JsValue Get(JsValue property, JsValue receiver)
    {
        if (_virtualMode && ReferenceEquals(this, receiver))
        {
            if (Array.ArrayInstance.IsArrayIndex(property, out var index))
            {
                if (TryGetVirtualElement(index, out var element))
                {
                    return element;
                }
            }
            else if (CommonProperties.Length.Equals(property))
            {
                return JsNumber.Create(_args.Length);
            }
            else if (CommonProperties.Callee.Equals(property) && _func is not null)
            {
                return _func;
            }
            else if (ReferenceEquals(property, GlobalSymbolRegistry.Iterator))
            {
                // spec identity: %Array.prototype.values%
                return _realm.Intrinsics.Array.PrototypeObject.Get("values");
            }

            // A key the virtual object does not own -- an index at or past `length`, `hasOwnProperty`,
            // @@toStringTag -- is an own miss, and https://tc39.es/ecma262/#sec-ordinaryget steps 2-3 send an
            // own miss to the prototype. Answering it there rather than through base.Get keeps the object
            // virtual: base.Get asks GetOwnProperty, which materializes a descriptor per argument plus the
            // parameter map and three slots, and unpools the object, only to find the key absent. The
            // default-parameter idiom `arguments[1] !== undefined` on a one-argument call did exactly that
            // tens of thousands of times in an axe-core scan (#4619). The miss is the same one
            // ProbeOwnProperty answers, under the same empty-bag premise.
            if (_properties is null or { Count: 0 }
                && !HasSymbolProperties
                && ProbeOwnProperty(property) == OwnPropertyProbe.Missing)
            {
                return GetInherited(property);
            }
        }

        return base.Get(property, receiver);
    }

    /// <summary>
    /// The prototype's half of <see cref="Get(JsValue, JsValue)"/>. An inherited getter receives this object and may
    /// keep it, so the object leaves the pool before the getter runs.
    /// </summary>
    private JsValue GetInherited(JsValue property)
    {
        if (Prototype is not { } prototype)
        {
            return Undefined;
        }

        if (_materialized)
        {
            return prototype.Get(property, this);
        }

        // Script has never had this object, so its prototype is still %Object.prototype%, which ends the chain.
        System.Diagnostics.Debug.Assert(prototype.Prototype is null);
        var descriptor = prototype.GetOwnProperty(property);
        if (ReferenceEquals(descriptor, PropertyDescriptor.Undefined))
        {
            return Undefined;
        }

        if (!descriptor.IsDataDescriptor())
        {
            Materialize();
        }

        return UnwrapJsValue(descriptor, this);
    }

    /// <summary>
    /// What the property <c>length</c> says while the object is virtual, which nothing can see being read.
    /// </summary>
    internal bool TryGetVirtualLength(out uint length)
    {
        length = (uint) _args.Length;
        return _virtualMode;
    }

    /// <summary>
    /// The element at <paramref name="index"/> while the object is virtual, which nothing can see being read.
    /// </summary>
    internal bool TryGetVirtualElement(uint index, out JsValue value)
    {
        if (!_virtualMode || index >= (uint) _args.Length)
        {
            value = Undefined;
            return false;
        }

        // the parameter map binds the LAST index carrying each name (earlier duplicates
        // read the positional argument), matching CreateMappedArgumentsObject; once the
        // call returned the map is detached and the snapshot is authoritative
        value = _func is not null && !_mapDetached && TryGetMappedName(index, out var mappedName)
            ? _env.GetBindingValue(mappedName, strict: false)
            : _args[index];
        return true;
    }

    private bool TryGetMappedName(uint index, out Key name)
    {
        var names = _names;
        if (index >= (uint) names.Length)
        {
            name = default;
            return false;
        }

        name = names[index];

        // CreateMappedArgumentsObject maps the LAST parameter of a duplicated name (it walks the
        // parameter list back to front, mapping the first name it has not yet seen). So this index
        // owns the mapping only when no later parameter repeats the same name; earlier duplicates
        // read the positional argument.
        for (var i = index + 1; i < (uint) names.Length; i++)
        {
            if (names[i] == name)
            {
                return false;
            }
        }

        return true;
    }

    // Before virtual read mode, an uninitialized arguments object was unreachable (any user
    // access materialized it first); now the enumeration surfaces must initialize explicitly
    // since they read the property bag directly.
    public override List<JsValue> GetOwnPropertyKeys(Types types = Types.String | Types.Symbol)
    {
        EnsureInitialized();
        return base.GetOwnPropertyKeys(types);
    }

    public override PropertyDescriptor GetOwnProperty(JsValue property)
    {
        EnsureInitialized();

        if (ParameterMap is not null)
        {
            var desc = base.GetOwnProperty(property);
            if (desc == PropertyDescriptor.Undefined)
            {
                return desc;
            }

            // https://tc39.es/ecma262/#sec-arguments-exotic-objects-getownproperty-p: a mapped index takes its
            // value from the map, whatever the parameter holds. Skipping undefined left the value the property
            // was created with showing through. The map has no prototype, so this finds only what it maps.
            if (ParameterMap.TryGetValue(property, out var jsValue))
            {
                desc.Value = jsValue;
            }

            return desc;
        }

        return base.GetOwnProperty(property);
    }

    /// <summary>
    /// Existence and enumerability without materializing. While virtual, the own-property set the object
    /// <em>would</em> materialize is fully determined by <c>_args</c> and <c>_func</c>, so
    /// <c>n in arguments</c> / <c>arguments.hasOwnProperty(n)</c> / <c>Reflect.has</c> answer from those
    /// instead of running <see cref="Initialize"/> — which builds the parameter map, a descriptor per
    /// argument and three more slots, and permanently unpools the object, all to answer a yes/no.
    /// Once materialized the probe still skips the parameter-map consultation, which only ever overrides
    /// a descriptor's <em>value</em> (see <see cref="GetOwnProperty"/>) and never its existence or flags —
    /// so a read-only probe no longer writes to a cached descriptor.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The virtual lane's claim is that <see cref="InitializeCore"/> would define exactly
    /// <c>[0, _args.Length)</c> (ConfigurableEnumerableWritable, in both the mapped and the unmapped
    /// shape), <c>length</c> (NonEnumerable), <c>callee</c> (the function or the %ThrowTypeError% accessor
    /// pair, non-enumerable either way) and <c>@@iterator</c> (Writable | Configurable), and nothing else.
    /// The premise of "and nothing else" is checked rather than assumed: the property bag must still be
    /// empty, because every property-adding path routes through <c>EnsureInitialized</c> first but
    /// <c>DefineOwnPropertyUnchecked</c> is public and does not, and this object is reachable from a host as a
    /// plain <c>ObjectInstance</c>. A non-empty bag falls through to the materializing path, i.e. to the previous
    /// behaviour.
    /// </para>
    /// </remarks>
    protected internal override OwnPropertyProbe ProbeOwnProperty(JsValue property)
    {
        if (_virtualMode
            && _properties is null or { Count: 0 }
            && !HasSymbolProperties)
        {
            if (Array.ArrayInstance.IsArrayIndex(property, out var index))
            {
                return index < (uint) _args.Length ? OwnPropertyProbe.Enumerable : OwnPropertyProbe.Missing;
            }

            if (CommonProperties.Length.Equals(property)
                || CommonProperties.Callee.Equals(property)
                || ReferenceEquals(property, GlobalSymbolRegistry.Iterator))
            {
                return OwnPropertyProbe.NonEnumerable;
            }

            return OwnPropertyProbe.Missing;
        }

        EnsureInitialized();

        // ObjectInstance.GetOwnProperty, called non-virtually: the ordinary bag lookup, without the
        // parameter-map value patch this type's GetOwnProperty applies on top of it.
        var desc = base.GetOwnProperty(property);
        if (ReferenceEquals(desc, PropertyDescriptor.Undefined))
        {
            return OwnPropertyProbe.Missing;
        }

        return desc.Enumerable ? OwnPropertyProbe.Enumerable : OwnPropertyProbe.NonEnumerable;
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-arguments-exotic-objects-set-p-v-receiver
    /// </summary>
    public override bool Set(JsValue property, JsValue value, JsValue receiver)
    {
        // Mapped-index writes go straight to the parameter binding (matching the
        // ClrAccessDescriptor setter the map would install); anything else materializes.
        if (_virtualMode && !_mapDetached && ReferenceEquals(this, receiver)
            && _func is not null
            && Array.ArrayInstance.IsArrayIndex(property, out var virtualIndex)
            && virtualIndex < (uint) _args.Length
            && TryGetMappedName(virtualIndex, out var virtualName))
        {
            _env.SetMutableBinding(virtualName, value, strict: true);
            if (_materialized)
            {
                // keep the escaped snapshot in sync so a later materialization captures the
                // written value (matching today's map-synced descriptor); pre-escape _args is
                // the pooled caller array and must never be written
                _args[virtualIndex] = value;
            }
            return true;
        }

        EnsureInitialized();

        // Steps 1-3: the parameter map is consulted only when the receiver IS this arguments object.
        // A write that reaches here through a *different* receiver - `var x = Object.create(arguments);
        // x[0] = 3` - must not write through to the formal parameter; OrdinarySet installs an own
        // property on the receiver instead.
        if (ReferenceEquals(this, receiver) && ParameterMap is { } map && map.HasOwnProperty(property))
        {
            // a mapped formal parameter is always writable, so this cannot fail
            map.Set(property, value, throwOnError: false);
        }

        // Step 4: OrdinarySet(args, P, V, Receiver). ObjectInstance.Set is
        // OrdinarySetWithOwnDescriptor and honors the receiver; this type's GetOwnProperty overlays
        // the (already updated) mapped value, and its DefineOwnProperty keeps the map in sync for
        // the receiver-is-this case.
        return base.Set(property, value, receiver);
    }

    /// <summary>
    /// Nothing is stored here: a mapped index leaves the parameter map, whose value would otherwise go on hiding the
    /// stored one.
    /// </summary>
    private protected override bool TrySetFieldProperty(JsValue property, PropertyDescriptor desc)
    {
        ParameterMap?.Delete(property);
        return false;
    }

    public override bool DefineOwnProperty(JsValue property, PropertyDescriptor desc)
    {
        EnsureInitialized();

        if (ParameterMap is not null)
        {
            var map = ParameterMap;
            // snapshot taken before base.DefineOwnProperty can change the map, exactly as before —
            // only existence was ever read off the descriptor
            var isMapped = map.HasOwnProperty(property);
            var allowed = base.DefineOwnProperty(property, desc);
            if (!allowed)
            {
                return false;
            }

            if (isMapped)
            {
                if (desc.IsAccessorDescriptor())
                {
                    map.Delete(property);
                }
                else
                {
                    // https://tc39.es/ecma262/#sec-arguments-exotic-objects-defineownproperty-p-desc: a descriptor
                    // that has a [[Value]] field sets it through the map, and undefined is such a value; only an
                    // absent field (a null Value) leaves the parameter alone.
                    var descValue = desc.Value;
                    if (descValue is not null)
                    {
                        map.Set(property, descValue, false);
                    }

                    if (desc.WritableSet && !desc.Writable)
                    {
                        map.Delete(property);
                    }
                }
            }

            return true;
        }

        return base.DefineOwnProperty(property, desc);
    }

    public override bool Delete(JsValue property)
    {
        EnsureInitialized();

        if (ParameterMap is not null)
        {
            var map = ParameterMap;
            var isMapped = map.HasOwnProperty(property);
            var result = base.Delete(property);
            if (result && isMapped)
            {
                map.Delete(property);
            }

            return result;
        }

        return base.Delete(property);
    }

    internal void Materialize()
    {
        if (_materialized)
        {
            // already done
            return;
        }

        _materialized = true;

        // Snapshot the (pooled, caller-owned) argument values so reads stay valid after the
        // call returns. Virtual mode keeps serving reads off the snapshot; the property
        // descriptors materialize lazily only if something actually needs them. Mapped indices are
        // still served from their live binding until the map detaches (FunctionWasCalled freezes the
        // final binding values into this snapshot), so no per-index binding read is needed here.
        var args = _args;
        var copiedArgs = new JsValue[args.Length];
        System.Array.Copy(args, copiedArgs, args.Length);
        _args = copiedArgs;

        _canReturnToPool = false;
    }

    /// <summary>
    /// A mapped index reads its live parameter binding while the owning call runs; a write through
    /// either the parameter name (<c>a = x</c>) or <c>arguments[i] = x</c> updates that binding. Just
    /// before the map detaches on return, freeze each still-mapped index's current binding value into
    /// the authoritative snapshot (the <c>_args</c> array while virtual, or the own data property once
    /// materialized), so a write made at any point during the call survives into the escaped object.
    /// Indices that were deleted or redefined away from a plain data property are no longer in the map
    /// and are left untouched.
    /// </summary>
    private void FreezeMappedBindings()
    {
        if (_virtualMode)
        {
            // Only an escaped (materialized) object is read after return; a still-pooled one is
            // unobserved. _args is a private copy once materialized, so it is safe to write. No index
            // can have been deleted while virtual — a delete routes through EnsureInitialized first.
            if (!_materialized)
            {
                return;
            }

            var args = _args;
            for (uint i = 0; i < (uint) args.Length; i++)
            {
                if (TryGetMappedName(i, out var name))
                {
                    args[i] = _env.GetBindingValue(name, strict: false);
                }
            }
        }
        else if (_parameterMap is { } map)
        {
            // Materialized to real descriptors: the live map overlaid mapped reads during the call.
            // Bake the final binding value into each own data property that is still mapped (present
            // in the map) before the overlay is dropped. Update the value in place so a user-set
            // attribute is preserved — a still-mapped index can be made non-enumerable without
            // unmapping; only accessor / non-writable redefinitions unmap, and the map-membership
            // check already skips those.
            for (uint i = 0; i < (uint) _args.Length; i++)
            {
                var key = JsString.Create(i);
                if (map.HasOwnProperty(key) && TryGetMappedName(i, out var name))
                {
                    var existing = base.GetOwnProperty(key);
                    if (existing.IsDataDescriptor())
                    {
                        existing.Value = _env.GetBindingValue(name, strict: false);
                    }
                }
            }
        }
    }

    /// <summary>
    /// The owning call returned: an object nothing claimed goes back to the pool, and a mapped one detaches
    /// from the call's environment where that environment may be reused.
    /// </summary>
    /// <param name="environmentOutlivesCall">
    /// Whether a closure, a direct eval or a debugger may have captured the call's environment, so that it is never
    /// handed to a later call (<c>JintFunctionDefinition.State.EnvironmentIsReusable</c>).
    /// </param>
    internal void FunctionWasCalled(bool environmentOutlivesCall)
    {
        // https://tc39.es/ecma262/#sec-createmappedargumentsobject: nothing ends the mapping when the call
        // returns, and a closure over the environment can still write the parameter or the index afterwards.
        // Only an environment no closure can reach is reused by the next call, so only then must an escaped
        // object stop reading it; nothing else can see that binding any more, which is what makes the detach
        // unobservable. Freeze the final binding values into the snapshot while the map is still live, then
        // detach, so a later materialization does not rebuild the map either.
        if (!environmentOutlivesCall)
        {
            if (!_mapDetached && _func is not null)
            {
                FreezeMappedBindings();
            }

            _mapDetached = true;

            // should no longer expose arguments which is special name
            ParameterMap = null;
        }

        if (_canReturnToPool)
        {
            // prevent double-return
            _canReturnToPool = false;

            // An array of more than four arguments is not a pooled one, which its owner clears.
            _func = null!;
            _args = [];
            _env = null!;
            _engine._argumentsInstancePool.Return(this);
        }
    }
}
