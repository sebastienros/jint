using Jint.Native.Iterator;
using Jint.Runtime;
using Jint.Runtime.Descriptors;

namespace Jint.Native.Object;

[JsObject(UseShape = true)]
public sealed partial class ObjectConstructor : Constructor
{
    private static readonly JsString _name = new JsString("Object");

    // Cached empty root shape for the last-seen Object.prototype, revalidated by identity so that each
    // prototype gets its own transition tree (mirrors ScriptFunction's hot-constructor caching). Used by
    // the shape-building copy-idiom targets below.
    private Shape? _emptyShapeRoot;
    private ObjectInstance? _emptyShapeRootProto;

    internal ObjectConstructor(
        Engine engine,
        Realm realm)
        : base(engine, realm, _name)
    {
        PrototypeObject = new ObjectPrototype(engine, realm, this);
        _length = new PropertyDescriptor(JsNumber.PositiveOne, PropertyFlag.Configurable);
        _prototypeDescriptor = new PropertyDescriptor(PrototypeObject, PropertyFlag.AllForbidden);
    }

    public ObjectPrototype PrototypeObject { get; }

    protected override void Initialize()
    {
        _prototype = _realm.Intrinsics.Function.PrototypeObject;
        CreateProperties_Generated();
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-object.assign
    /// </summary>
    [JsFunction(Length = 2)]
    private ObjectInstance Assign(JsValue thisObject, JsValue target, [Rest] ReadOnlySpan<JsValue> sources)
    {
        var to = TypeConverter.ToObject(_realm, target);

        // A fresh, untouched plain target (`Object.assign({}, ...)`) starts in incremental
        // shape-building mode so the copied properties transition a shared interned hidden class
        // instead of filling a per-object dictionary. Only the representation changes: for a key
        // absent from the target, Set walks the prototype chain first — inherited setters, including
        // Object.prototype's `__proto__` accessor, still fire per spec — and the final own-property
        // create lands in CreateDataProperty, whose shape arm handles interned adds, the
        // integer-like-key fallback and megamorphic deopt. Non-virgin targets are untouched.
        if (to is JsObject { IsVirginPlainObject: true } virginTarget && virginTarget.Prototype is { } targetProto)
        {
            StartShapeBuilding(virginTarget, targetProto);
        }

        for (var i = 0; i < sources.Length; i++)
        {
            var nextSource = sources[i];
            if (nextSource.IsNullOrUndefined())
            {
                continue;
            }

            var from = TypeConverter.ToObject(_realm, nextSource);
            var keys = from.GetOwnPropertyKeys();
            var processed = 0;
            foreach (var nextKey in keys)
            {
                // Pure native key copy over a JS-controlled key count; check constraints periodically.
                if (processed > 0 && processed % Engine.ConstraintCheckInterval == 0)
                {
                    _engine.Constraints.Check();
                }
                processed++;

                if (from.ProbeOwnPropertyChecked(nextKey) == OwnPropertyProbe.Enumerable)
                {
                    var propValue = from.Get(nextKey);
                    to.Set(nextKey, propValue, throwOnError: true);
                }
            }
        }
        return to;
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-object.entries
    /// </summary>
    [JsFunction]
    private JsArray Entries(JsValue thisObject, JsValue value)
    {
        var obj = TypeConverter.ToObject(_realm, value);
        return obj.EnumerableOwnProperties(_realm, EnumerableOwnPropertyNamesKind.KeyValue);
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-object.fromentries
    /// </summary>
    [JsFunction]
    private JsObject FromEntries(JsValue thisObject, JsValue iterable)
    {
        TypeConverter.RequireObjectCoercible(_engine, iterable);

        // Shape-building target: every entry lands through the adder's CreateDataPropertyOrThrow,
        // whose shape arm interns the layout (or deopts on integer-like keys / megamorphic growth).
        var obj = ConstructShapeBuilding();

        var adder = CreateDataPropertyOnObject.Instance;
        var iterator = iterable.GetIterator(_realm);

        IteratorProtocol.AddEntriesFromIterable(_realm, obj, iterator, adder);

        return obj;
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-object.is
    /// </summary>
    [JsFunction]
    private static JsValue Is(JsValue thisObject, JsValue value1, JsValue value2)
    {
        return SameValue(value1, value2);
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-object-value
    /// </summary>
    protected internal override JsValue Call(JsValue thisObject, JsCallArguments arguments)
    {
        if (arguments.Length == 0)
        {
            return Construct(arguments);
        }

        if (arguments[0].IsNullOrUndefined())
        {
            return Construct(arguments);
        }

        return TypeConverter.ToObject(_realm, arguments[0]);
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-object-value
    /// </summary>
    public ObjectInstance Construct(JsCallArguments arguments)
    {
        return Construct(arguments, this);
    }

    public override ObjectInstance Construct(JsCallArguments arguments, JsValue newTarget)
    {
        using var scope = new RealmScope(_engine, _realm);
        if (!ReferenceEquals(this, newTarget) && !newTarget.IsUndefined())
        {
            return OrdinaryCreateFromConstructor(
                newTarget,
                static intrinsics => intrinsics.Object.PrototypeObject,
                static (Engine engine, Realm _, object? _) => new JsObject(engine));
        }

        if (arguments.Length > 0)
        {
            var value = arguments[0];
            if (value is ObjectInstance oi)
            {
                return oi;
            }

            var type = value.Type;
            if (type is Types.String or Types.Number or Types.Boolean)
            {
                return TypeConverter.ToObject(_realm, value);
            }
        }


        return new JsObject(_engine);
    }

    internal ObjectInstance Construct(int propertyCount)
    {
        var obj = new JsObject(_engine) { _prototype = PrototypeObject };
        obj.SetProperties(propertyCount > 0 ? new PropertyDictionary(propertyCount, checkExistingKeys: true) : null);
        return obj;
    }

    /// <summary>
    /// Creates a fresh empty plain object (prototype = this realm's Object.prototype) already in incremental
    /// shape-building mode. Intended for plain-object copy-idiom targets — object spread, object rest,
    /// Object.fromEntries — whose every subsequent addition flows through CreateDataProperty, so each add transitions
    /// a shared interned hidden class instead of filling a per-object dictionary; objects built from the same source
    /// layout end up referencing the very same <see cref="Shape"/>. Callers that populate the result through raw
    /// descriptor stores (DefineOwnPropertyUnchecked / DefineOwnDataPropertyUnchecked, descriptor bags) must keep
    /// using <see cref="Construct(int)"/> — those stores would immediately deopt a shaped target.
    /// </summary>
    internal JsObject ConstructShapeBuilding()
    {
        var obj = new JsObject(_engine) { _prototype = PrototypeObject };
        StartShapeBuilding(obj, PrototypeObject);
        return obj;
    }

    /// <summary>The shape of an object without properties whose prototype is this realm's <c>Object.prototype</c>.</summary>
    internal Shape EmptyShape => GetEmptyShape(PrototypeObject);

    private void StartShapeBuilding(JsObject obj, ObjectInstance proto) => obj.StartShapeBuilding(GetEmptyShape(proto));

    private Shape GetEmptyShape(ObjectInstance proto)
    {
        if (!ReferenceEquals(_emptyShapeRootProto, proto))
        {
            _emptyShapeRoot = _engine.GetEmptyShape(proto);
            _emptyShapeRootProto = proto;
        }

        return _emptyShapeRoot!;
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-object.getprototypeof
    /// </summary>
    [JsFunction]
    public JsValue GetPrototypeOf(JsValue thisObject, JsValue value)
    {
        var obj = TypeConverter.ToObject(_realm, value);
        return obj.Prototype ?? Null;
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-object.setprototypeof
    /// </summary>
    [JsFunction]
    private JsValue SetPrototypeOf(JsValue thisObject, JsValue oArg, JsValue prototype)
    {
        TypeConverter.RequireObjectCoercible(_engine, oArg);

        if (!prototype.IsObject() && !prototype.IsNull())
        {
            Throw.TypeError(_realm, $"Object prototype may only be an Object or null: {prototype}");
        }

        if (oArg is not ObjectInstance o)
        {
            return oArg;
        }

        if (!o.SetPrototypeOf(prototype))
        {
            Throw.TypeError(_realm, "#<Object> is not extensible");
        }
        return o;
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-object.hasown
    /// </summary>
    [JsFunction]
    private JsBoolean HasOwn(JsValue thisObject, JsValue value, JsValue propertyKey)
    {
        var o = TypeConverter.ToObject(_realm, value);
        var property = TypeConverter.ToPropertyKey(propertyKey);
        return o.HasOwnProperty(property) ? JsBoolean.True : JsBoolean.False;
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-object.getownpropertydescriptor
    /// </summary>
    [JsFunction]
    internal JsValue GetOwnPropertyDescriptor(JsValue thisObject, JsValue value, JsValue propertyKey)
    {
        var o = TypeConverter.ToObject(_realm, value);
        var name = TypeConverter.ToPropertyKey(propertyKey);

        var desc = o.GetOwnProperty(name);
        return PropertyDescriptor.FromPropertyDescriptor(_realm, desc);
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-object.getownpropertydescriptors
    /// </summary>
    [JsFunction]
    private ObjectInstance GetOwnPropertyDescriptors(JsValue thisObject, JsValue value)
    {
        var o = TypeConverter.ToObject(_realm, value);
        var ownKeys = o.GetOwnPropertyKeys();
        var descriptors = _realm.Intrinsics.Object.Construct(0);
        foreach (var key in ownKeys)
        {
            var desc = o.GetOwnProperty(key);
            var descriptor = PropertyDescriptor.FromPropertyDescriptor(_realm, desc);
            if (!ReferenceEquals(descriptor, Undefined))
            {
                descriptors.CreateDataProperty(key, descriptor);
            }
        }
        return descriptors;
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-object.getownpropertynames
    /// </summary>
    [JsFunction]
    private JsArray GetOwnPropertyNames(JsValue thisObject, JsValue value)
    {
        var o = TypeConverter.ToObject(_realm, value);
        var names = o.GetOwnPropertyKeys(Types.String);
        return _realm.Intrinsics.Array.ConstructFast(names);
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-object.getownpropertysymbols
    /// </summary>
    [JsFunction]
    private JsArray GetOwnPropertySymbols(JsValue thisObject, JsValue value)
    {
        var o = TypeConverter.ToObject(_realm, value);
        var keys = o.GetOwnPropertyKeys(Types.Symbol);
        return _realm.Intrinsics.Array.ConstructFast(keys);
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-object.create
    /// </summary>
    [JsFunction]
    private ObjectInstance Create(JsValue thisObject, JsValue prototype, JsValue properties)
    {
        using var scope = new RealmScope(_engine, _realm);
        if (!prototype.IsObject() && !prototype.IsNull())
        {
            Throw.TypeError(_realm, "Object prototype may only be an Object or null: " + prototype);
        }

        var obj = Engine.Realm.Intrinsics.Object.Construct(Arguments.Empty);
        obj._prototype = prototype.IsNull() ? null : prototype.AsObject();

        if (!properties.IsUndefined())
        {
            ObjectDefineProperties(obj, properties);
        }

        return obj;
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-object.defineproperty
    /// </summary>
    [JsFunction]
    private JsValue DefineProperty(JsValue thisObject, JsValue value, JsValue propertyKey, JsValue attributes)
    {
        if (value is not ObjectInstance o)
        {
            Throw.TypeError(_realm, "Object.defineProperty called on non-object");
            return null;
        }

        var name = TypeConverter.ToPropertyKey(propertyKey);

        var desc = PropertyDescriptor.ToPropertyDescriptor(_realm, attributes);

        o.DefinePropertyOrThrow(name, desc);

        return value;
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-object.defineproperties
    /// </summary>
    [JsFunction]
    private ObjectInstance DefineProperties(JsValue thisObject, JsValue value, JsValue properties)
    {
        var o = value as ObjectInstance;
        if (o is null)
        {
            Throw.TypeError(_realm, "Object.defineProperties called on non-object");
        }

        return ObjectDefineProperties(o, properties);
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-objectdefineproperties
    /// </summary>
    private ObjectInstance ObjectDefineProperties(ObjectInstance o, JsValue properties)
    {
        var props = TypeConverter.ToObject(_realm, properties);
        var keys = props.GetOwnPropertyKeys();
        var descriptors = new List<KeyValuePair<JsValue, PropertyDescriptor>>();
        for (var i = 0; i < keys.Count; i++)
        {
            var nextKey = keys[i];
            if (props.ProbeOwnPropertyChecked(nextKey) != OwnPropertyProbe.Enumerable)
            {
                continue;
            }

            var descObj = props.Get(nextKey);
            var desc = PropertyDescriptor.ToPropertyDescriptor(_realm, descObj);
            descriptors.Add(new KeyValuePair<JsValue, PropertyDescriptor>(nextKey, desc));
        }

        foreach (var pair in descriptors)
        {
            o.DefinePropertyOrThrow(pair.Key, pair.Value);
        }

        return o;
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-object.seal
    /// </summary>
    [JsFunction]
    private JsValue Seal(JsValue thisObject, JsValue value)
    {
        if (value is not ObjectInstance o)
        {
            return value;
        }

        var status = o.SetIntegrityLevel(IntegrityLevel.Sealed);

        if (!status)
        {
            Throw.TypeError(_realm, "Cannot seal");
        }

        return o;
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-object.freeze
    /// </summary>
    [JsFunction]
    private JsValue Freeze(JsValue thisObject, JsValue value)
    {
        if (value is not ObjectInstance o)
        {
            return value;
        }

        var status = o.SetIntegrityLevel(IntegrityLevel.Frozen);

        if (!status)
        {
            Throw.TypeError(_realm, "Cannot freeze");
        }

        return o;
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-object.preventextensions
    /// </summary>
    [JsFunction]
    private JsValue PreventExtensions(JsValue thisObject, JsValue value)
    {
        if (value is not ObjectInstance o)
        {
            return value;
        }

        if (!o.PreventExtensionsChecked())
        {
            Throw.TypeError(_realm, "Cannot prevent extensions");
        }

        return o;
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-object.issealed
    /// </summary>
    [JsFunction]
    private static JsBoolean IsSealed(JsValue thisObject, JsValue value)
    {
        if (value is not ObjectInstance o)
        {
            return JsBoolean.True;
        }

        return TestIntegrityLevel(o, IntegrityLevel.Sealed);
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-object.isfrozen
    /// </summary>
    [JsFunction]
    private static JsBoolean IsFrozen(JsValue thisObject, JsValue value)
    {
        if (value is not ObjectInstance o)
        {
            return JsBoolean.True;
        }

        return TestIntegrityLevel(o, IntegrityLevel.Frozen);
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-testintegritylevel
    /// </summary>
    private static JsBoolean TestIntegrityLevel(ObjectInstance o, IntegrityLevel level)
    {
        if (o.Extensible)
        {
            return JsBoolean.False;
        }

        foreach (var k in o.GetOwnPropertyKeys())
        {
            var currentDesc = o.GetOwnProperty(k);
            if (currentDesc != PropertyDescriptor.Undefined)
            {
                if (currentDesc.Configurable)
                {
                    return JsBoolean.False;
                }

                if (level == IntegrityLevel.Frozen && currentDesc.IsDataDescriptor())
                {
                    if (currentDesc.Writable)
                    {
                        return JsBoolean.False;
                    }
                }
            }
        }

        return JsBoolean.True;
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-object.isextensible
    /// </summary>
    [JsFunction]
    private static JsValue IsExtensible(JsValue thisObject, JsValue value)
    {
        if (value is not ObjectInstance o)
        {
            return JsBoolean.False;
        }

        return o.Extensible;
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-object.keys
    /// </summary>
    [JsFunction]
    private JsArray Keys(JsValue thisObject, JsValue value)
    {
        var o = TypeConverter.ToObject(_realm, value);
        return o.EnumerableOwnProperties(_realm, EnumerableOwnPropertyNamesKind.Key);
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-object.values
    /// </summary>
    [JsFunction]
    private JsArray Values(JsValue thisObject, JsValue value)
    {
        var o = TypeConverter.ToObject(_realm, value);
        return o.EnumerableOwnProperties(_realm, EnumerableOwnPropertyNamesKind.Value);
    }

    /// <summary>
    /// https://tc39.es/proposal-array-grouping/#sec-object.groupby
    /// </summary>
    [JsFunction]
    private JsObject GroupBy(JsValue thisObject, JsValue items, JsValue callbackfn)
    {
        var grouping = GroupByHelper.GroupBy(_engine, _realm, items, callbackfn, mapMode: false);

        var obj = OrdinaryObjectCreate(_engine, null);
        foreach (var pair in grouping)
        {
            obj.DefineOwnPropertyUnchecked(pair.Key, new PropertyDescriptor(pair.Value, PropertyFlag.ConfigurableEnumerableWritable));
        }

        return obj;
    }

    private sealed class CreateDataPropertyOnObject : ICallable
    {
        internal static readonly CreateDataPropertyOnObject Instance = new();

        private CreateDataPropertyOnObject()
        {
        }

        public JsValue Call(JsValue thisObject, params JsCallArguments arguments)
        {
            var o = (ObjectInstance) thisObject;
            var key = arguments.At(0);
            var value = arguments.At(1);
            var propertyKey = TypeConverter.ToPropertyKey(key);

            o.CreateDataPropertyOrThrow(propertyKey, value);

            return Undefined;
        }
    }
}
