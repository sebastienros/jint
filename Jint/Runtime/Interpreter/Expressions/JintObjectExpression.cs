using Jint.Collections;
using Jint.Native;
using Jint.Native.Function;
using Jint.Native.Object;
using Jint.Runtime.Descriptors;

namespace Jint.Runtime.Interpreter.Expressions;

/// <summary>
/// https://tc39.es/ecma262/#sec-object-initializer
/// </summary>
internal sealed class JintObjectExpression : JintExpression
{
    private readonly ExpressionCache _valueExpressions = new();
    private readonly ObjectProperty?[] _properties;

    // Pre-hashed property keys for the fast build path, computed once at construction so every
    // execution skips re-deriving (and re-hashing) a Key from each property-name string. Non-null
    // only when _canBuildFast, or once a literal with functions is evaluated again (_functionLiteral).
    private Key[]? _fastKeys;

    // True when the static keys are all distinct, so a build can append each property directly
    // with no duplicate-key probing. False for the rare literal with a repeated key (e.g.
    // { a: 1, a: 2 }), which must fall back to the checked build so the later value wins.
    private bool _fastKeysDistinct;

    // True when no static key is digit-leading, so a hidden-class shape built from these keys is not
    // guaranteed to be torn down. An integer-like own key reorders ahead of the string keys on first
    // enumeration and forces the object to deopt to a dictionary, so such literals skip the
    // shape-backed build and take the dictionary path directly — matching the spread / JSON.parse /
    // constructor shape paths, which pre-exclude digit-leading keys for the same reason. Also false once the
    // engine has refused this literal a shape (TryGetShape).
    private bool _fastKeysShapeable;

    // The hidden-class shape this literal builds, cached so every execution after the first reuses it
    // (an O(1) build: validate the prototype, allocate a slot array, fill it). Re-derived when the
    // active realm's Object.prototype differs from the one the cached shape is anchored to (a prepared
    // script that this engine also runs in a ShadowRealm); only the last-seen prototype is retained.
    private Shape? _cachedShape;
    private ObjectInstance? _cachedShapeProto;

    // check if we can do a shortcut when all are object properties
    // and don't require duplicate checking
    private readonly bool _canBuildFast;

    // Where a literal stands whose static keys name plain data, functions and methods, with at least one function
    // or method among them. See TryBuildObjectWithFunctions.
    private FunctionLiteral _functionLiteral;

    private enum FunctionLiteral : byte
    {
        /// <summary>Not such a literal, or one that keeps the dictionary.</summary>
        None,

        /// <summary>Not evaluated yet by this handler.</summary>
        NotEvaluated,

        /// <summary>Evaluated once, as a dictionary.</summary>
        EvaluatedOnce,

        /// <summary>Builds its objects on a shape.</summary>
        Shaped
    }

    // Whether a property value can suspend the frame. While it is false the shape-backed build is safe, also
    // inside a generator or an async function.
    private readonly bool _maySuspend;

    // True when the general build path (BuildObjectNormal) should seed its target in incremental
    // shape-building mode: every property is a spread or a plain init data property (whose stores flow
    // through CreateDataProperty / SetPrototypeOf, both shape-compatible) and no static string key is
    // digit-leading. Getters/setters/methods route through DefinePropertyOrThrow, which deopts a shaped
    // object — don't start a shape that is guaranteed to be torn down. Computed keys stay allowed: the
    // runtime integer-like pre-check catches index-like values and symbol keys land in _symbols
    // without deopt. Only consulted when !_canBuildFast.
    private readonly bool _shapedNormalTarget;

    private sealed class ObjectProperty
    {
        internal readonly string? _key;
        private JsString? _keyJsString;
        internal readonly Acornima.Ast.ObjectProperty _value;
        private JintFunctionDefinition? _functionDefinition;

        public ObjectProperty(string? key, Acornima.Ast.ObjectProperty property)
        {
            _key = key;
            _value = property;
        }

        public JsString? KeyJsString => _keyJsString ??= _key != null ? JsString.Create(_key) : null;

        public JintFunctionDefinition GetFunctionDefinition(Engine engine, Acornima.Ast.ObjectProperty property)
        {
            if (_functionDefinition is not null)
            {
                return _functionDefinition;
            }

            var function = _value.Value as IFunction;
            if (function is null)
            {
                Throw.SyntaxError(engine.Realm);
            }

            _functionDefinition = new JintFunctionDefinition(function, sourceTextNode: property);
            return _functionDefinition;
        }
    }

    private JintObjectExpression(ObjectExpression expression) : base(expression)
    {
        _maySuspend = SuspensionPoints.MaySuspend(expression);
        _canBuildFast = true;
        _shapedNormalTarget = true;
        ref readonly var properties = ref expression.Properties;

        // A shape-building target only pays off for the copy idiom (`{ ...src }`): the spread's
        // CopyDataProperties streams keys through CreateDataProperty, interning a shared layout. A
        // non-fast literal WITHOUT a spread reaches BuildObjectNormal for other reasons (an accessor, a
        // computed property, a duplicate key, `__proto__:`, the first evaluation of a literal with
        // functions); those keep the plain dictionary target.
        var hasSpread = false;
        var hasFunction = false;

        var valueExpressions = new Expression[properties.Count];
        _properties = new ObjectProperty[properties.Count];

        for (var i = 0; i < _properties.Length; i++)
        {
            string? propName = null;
            var property = properties[i];
            if (property is Acornima.Ast.ObjectProperty p)
            {
                if (!p.Computed && p.Key is Literal literal)
                {
                    propName = AstExtensions.LiteralKeyToString(literal);
                }
                else if (!p.Computed && p.Key is Identifier identifier)
                {
                    propName = identifier.Name;
                }

                // `__proto__: v` and `"__proto__": v` both set [[Prototype]] rather than define a property
                // (https://tc39.es/ecma262/#sec-runtime-semantics-propertydefinitionevaluation, the
                // isProtoSetter step), and only BuildObjectNormal does that.
                _canBuildFast &= !string.Equals(propName, "__proto__", StringComparison.Ordinal);

                _properties[i] = new ObjectProperty(propName, p);

                if (p.Kind is PropertyKind.Init)
                {
                    if (p.Value is Expression propertyExpression)
                    {
                        valueExpressions[i] = propertyExpression;
                    }
                    else
                    {
                        _canBuildFast = false;
                    }
                    hasFunction |= p.Value.IsFunctionDefinition();
                }
                else
                {
                    _canBuildFast = false;
                }

                // Accessors and methods deopt a shaped target (DefinePropertyOrThrow); a digit-leading
                // static key would deopt at the runtime integer-like pre-check. Static `__proto__:`
                // stays allowed — it routes to SetPrototypeOf, which leaves the shape untouched.
                if (p.Kind != PropertyKind.Init
                    || p.Method
                    || (propName is not null && propName.Length > 0 && char.IsDigit(propName[0])))
                {
                    _shapedNormalTarget = false;
                }
            }
            else if (property is SpreadElement spreadElement)
            {
                // Spread copies via CreateDataProperty — shape-compatible.
                _canBuildFast = false;
                hasSpread = true;
                _properties[i] = null;
                valueExpressions[i] = spreadElement.Argument;
            }
            else
            {
                Throw.ArgumentOutOfRangeException("property", "cannot handle property " + property);
            }

            _canBuildFast &= propName != null;
        }

        if (!hasSpread)
        {
            _shapedNormalTarget = false;
        }

        _valueExpressions.Initialize(valueExpressions.AsSpan());

        if (_canBuildFast && hasFunction)
        {
            _canBuildFast = false;
            if (!_maySuspend && _properties.Length <= Shape.MaxShapeProperties)
            {
                _functionLiteral = FunctionLiteral.NotEvaluated;
            }
        }

        if (_canBuildFast)
        {
            InitializeFastKeys();
        }
    }

    /// <summary>
    /// Hashes the keys, once. The caller knows that all of them are static names.
    /// </summary>
    private void InitializeFastKeys()
    {
        var keys = new Key[_properties.Length];
        _fastKeysShapeable = true;
        for (var i = 0; i < keys.Length; i++)
        {
            var name = _properties[i]!._key!;
            keys[i] = name;

            // A digit-leading key (an array index or an index-like string) would deopt the shape
            // on first enumeration; keep such literals on the dictionary build instead.
            if (Shape.IsIntegerIndexLikeKey(name))
            {
                _fastKeysShapeable = false;
            }
        }
        _fastKeys = keys;
        _fastKeysDistinct = AreKeysDistinct(keys);
    }

    // O(n^2) but runs once at construction; n is the literal's static property count.
    private static bool AreKeysDistinct(Key[] keys)
    {
        for (var i = 1; i < keys.Length; i++)
        {
            for (var j = 0; j < i; j++)
            {
                if (keys[i] == keys[j])
                {
                    return false;
                }
            }
        }

        return true;
    }

    public static JintExpression Build(ObjectExpression expression)
    {
        return expression.Properties.Count == 0
            ? JintEmptyObjectExpression.Instance
            : new JintObjectExpression(expression);
    }

    protected override object EvaluateInternal(EvaluationContext context)
    {
        if (_canBuildFast)
        {
            return BuildObjectFast(context);
        }

        if (_functionLiteral != FunctionLiteral.None && TryBuildObjectWithFunctions(context) is { } obj)
        {
            return obj;
        }

        return BuildObjectNormal(context);
    }

    /// <summary>
    /// Version that can safely build plain object with only normal init/data fields fast.
    /// </summary>
    private JsValue BuildObjectFast(EvaluationContext context)
    {
        var engine = context.Engine;
        var suspendable = engine.ExecutionContext.Suspendable;

        // Common case: all keys distinct and no property value can suspend. Build (or reuse) a shared hidden-class
        // shape and a flat slot array — no per-property PropertyDescriptor, no dictionary. Duplicate-keyed
        // literals (e.g. { a:1, a:2 }) and literals whose values may suspend mid-build fall through to the
        // general dictionary path below.
        if (_fastKeysDistinct && _fastKeysShapeable && !_maySuspend
            && TryBuildObjectFastShapeBacked(context, engine) is { } shaped)
        {
            return shaped;
        }

        ObjectInstance obj;
        PropertyDictionary properties;
        int startIndex;
        if (suspendable is { IsResuming: true }
            && suspendable.Data.TryTake(this, out ObjectExpressionSuspendData? suspendData))
        {
            obj = suspendData.Target!;
            properties = suspendData.FastProperties!;
            startIndex = suspendData.NextIndex;
        }
        else
        {
            obj = new JsObject(engine);
            properties = new PropertyDictionary(_properties.Length, checkExistingKeys: true);
            startIndex = 0;
        }

        for (var i = startIndex; i < _properties.Length; i++)
        {
            var propValue = _valueExpressions.GetValue(context, i);

            // Check for generator suspension after each property evaluation
            if (context.IsSuspended())
            {
                if (suspendable is not null)
                {
                    var data = suspendable.Data.GetOrCreate<ObjectExpressionSuspendData>(this);
                    data.Target = obj;
                    data.FastProperties = properties;
                    data.NextIndex = i;
                }
                return JsValue.Undefined;
            }

            properties[_fastKeys![i]] = new PropertyDescriptor(propValue, PropertyFlag.ConfigurableEnumerableWritable);
        }

        obj.SetProperties(properties);
        return obj;
    }

    /// <summary>
    /// Builds an object literal whose keys are all distinct and whose values cannot suspend, as a
    /// hidden-class shape plus a flat slot array. The shape (property names -> slot indices, shared
    /// across all objects of this layout under the same prototype) is derived once and cached on the
    /// node, so every later execution just allocates a single right-sized store array and fills it — no
    /// PropertyDescriptor and no dictionary are allocated per object. Returns <c>null</c>, before any value is
    /// evaluated, when the engine refuses the literal a shape.
    /// </summary>
    private JsObject? TryBuildObjectFastShapeBacked(EvaluationContext context, Engine engine)
    {
        var keys = _fastKeys!;
        var proto = engine.Realm.Intrinsics.Object.PrototypeObject;

        var shape = _cachedShape;
        if (shape is null || !ReferenceEquals(_cachedShapeProto, proto))
        {
            shape = TryGetShape(engine, proto, hasFunctions: false);
            if (shape is null)
            {
                return null;
            }
        }

        // In-object properties: install the shape, then fill slots directly. A layout within the in-object
        // capacity allocates no slot array — the object itself is the only allocation.
        var obj = new JsObject(engine);
        obj.InitShape(shape);
        for (var i = 0; i < keys.Length; i++)
        {
            obj.SetSlot(i, _valueExpressions.GetValue(context, i));
        }

        return obj;
    }

    /// <summary>
    /// The shape of this literal under <paramref name="proto"/>, which the node keeps, or <c>null</c> once
    /// <see cref="Engine.LiteralShapeBudget"/> is spent. The literal then builds dictionaries and does not ask again.
    /// </summary>
    private Shape? TryGetShape(Engine engine, ObjectInstance proto, bool hasFunctions)
    {
        var shape = engine.TryGetLiteralShape(proto, _fastKeys!, hasFunctions);
        if (shape is null)
        {
            _fastKeysShapeable = false;
            return null;
        }

        _cachedShape = shape;
        _cachedShapeProto = proto;
        return shape;
    }

    /// <summary>
    /// The shape-backed build for a literal that also has functions or methods, or <c>null</c> when this evaluation
    /// takes <see cref="BuildObjectNormal"/>.
    /// </summary>
    /// <remarks>
    /// Most of these literals are evaluated once: a module object, a prototype, a table of handlers. Their shape
    /// would never be used again, and it stays with <c>Object.prototype</c> as long as the engine lives. So the first
    /// evaluation builds a dictionary and only a second one, which shows a factory, derives the shape. A new
    /// layout keeps the dictionary once <see cref="Engine.LiteralShapeBudget"/> is spent.
    /// </remarks>
    private JsObject? TryBuildObjectWithFunctions(EvaluationContext context)
    {
        var engine = context.Engine;
        if (_functionLiteral != FunctionLiteral.Shaped)
        {
            if (_functionLiteral == FunctionLiteral.NotEvaluated)
            {
                _functionLiteral = FunctionLiteral.EvaluatedOnce;
                return null;
            }

            InitializeFastKeys();
            _functionLiteral = _fastKeysDistinct && _fastKeysShapeable ? FunctionLiteral.Shaped : FunctionLiteral.None;
            if (_functionLiteral == FunctionLiteral.None)
            {
                return null;
            }
        }

        var proto = engine.Realm.Intrinsics.Object.PrototypeObject;
        var shape = _cachedShape;
        if (shape is null || !ReferenceEquals(_cachedShapeProto, proto))
        {
            shape = TryGetShape(engine, proto, hasFunctions: true);
            if (shape is null)
            {
                _functionLiteral = FunctionLiteral.None;
                return null;
            }
        }

        // The slots are empty until the loop has filled them. No script sees that: the only reference to the object
        // is the home object of its methods, and nothing can call one of them before the literal is complete.
        var obj = new JsObject(engine);
        obj.InitShape(shape);
        var properties = _properties;
        for (var i = 0; i < properties.Length; i++)
        {
            var property = properties[i]!;
            JsValue value;
            if (property._value.Method)
            {
                value = ClassDefinition.CreateMethod(engine, obj, property._value, out _)!;
            }
            else
            {
                value = _valueExpressions.GetValue(context, i);
                NameAnonymousFunction(i, value, property.KeyJsString!);
            }

            obj.SetSlot(i, value);
        }

        return obj;
    }

    /// <summary>
    /// The NamedEvaluation step of https://tc39.es/ecma262/#sec-runtime-semantics-propertydefinitionevaluation.
    /// </summary>
    private void NameAnonymousFunction(int index, JsValue value, JsValue name)
    {
        if (_valueExpressions.IsAnonymousFunctionDefinition(index))
        {
            ((Function) value).SetFunctionName(name);
        }
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-object-initializer-runtime-semantics-propertydefinitionevaluation
    /// </summary>
    private object BuildObjectNormal(EvaluationContext context)
    {
        var engine = context.Engine;
        var suspendable = engine.ExecutionContext.Suspendable;

        ObjectInstance obj;
        int startIndex;

        // The computed key of the property we are resuming into, if that property's value is what
        // suspended. Consumed by exactly that property (the resume index names it) and never seen by
        // any other, since only a computed key is ever parked.
        JsValue? pendingKey = null;
        if (suspendable is { IsResuming: true }
            && suspendable.Data.TryTake(this, out ObjectExpressionSuspendData? suspendData))
        {
            obj = suspendData.Target!;
            startIndex = suspendData.NextIndex;
            pendingKey = suspendData.PendingKey;
        }
        else
        {
            // Shape-building target: spreads and plain init keys flow through CreateDataProperty, so
            // each add transitions a shared interned hidden class instead of filling a dictionary.
            // Unlike BuildObjectFast's pre-installed-shape approach this incremental path is
            // suspension-safe — a key becomes visible only once TryShapeAdd has stored its value and
            // installed the transitioned shape, so a generator suspended between property definitions
            // observes exactly the properties defined so far; the ShapeBuilding flag rides on the
            // object carried in the suspend data, and resumes keep extending the same shape.
            obj = _shapedNormalTarget
                ? engine.Realm.Intrinsics.Object.ConstructShapeBuilding()
                : engine.Realm.Intrinsics.Object.Construct(_properties.Length);
            startIndex = 0;
        }

        for (var i = startIndex; i < _properties.Length; i++)
        {
            var objectProperty = _properties[i];

            if (objectProperty is null)
            {
                // spread
                var spreadValue = _valueExpressions.GetValue(context, i);

                // Check for generator suspension
                if (context.IsSuspended())
                {
                    SaveObjectExpressionSuspendState(suspendable, obj, i, pendingKey: null);
                    return JsValue.Undefined;
                }

                // PropertyDefinitionEvaluation for `...AssignmentExpression` performs
                // CopyDataProperties(object, fromValue, « ») — https://tc39.es/ecma262/#sec-copydataproperties
                // step 1 returns early for undefined/null sources and step 2 ToObject's any other
                // primitive, so e.g. spreading a string copies its index properties.
                if (spreadValue is ObjectInstance source)
                {
                    source.CopyDataProperties(obj, excludedItems: null);
                }
                else if (!spreadValue.IsNullOrUndefined())
                {
                    TypeConverter.ToObject(engine.Realm, spreadValue).CopyDataProperties(obj, excludedItems: null);
                }

                continue;
            }

            var property = objectProperty._value;

            if (property.Method)
            {
                ClassDefinition.MethodDefinitionEvaluation(engine, obj, property, enumerable: true);

                // Check for generator suspension after evaluating a computed method key (mirrors the
                // non-method path below) — without this the build loop would keep executing subsequent
                // properties while the generator is suspended.
                if (context.IsSuspended())
                {
                    SaveObjectExpressionSuspendState(suspendable, obj, i, pendingKey: null);
                    return JsValue.Undefined;
                }

                continue;
            }

            // Non-null only for a computed key, which is the one a suspension inside the property's
            // value has to park — a static key costs nothing to re-derive from the node.
            JsValue? computedKey = null;

            JsValue? propName = objectProperty.KeyJsString;
            if (propName is null)
            {
                if (pendingKey is not null)
                {
                    // Resuming into the property whose value suspended: its key expression already
                    // ran, and running it again would double its side effects (`{ [f()]: await x }`)
                    // and rerun the ToPropertyKey conversion, which reaches user code too.
                    propName = pendingKey;
                    pendingKey = null;
                }
                else
                {
                    var value = property.TryGetKey(engine);

                    // Check for generator suspension after evaluating computed property key
                    if (context.IsSuspended())
                    {
                        SaveObjectExpressionSuspendState(suspendable, obj, i, pendingKey: null);
                        return value;
                    }

                    propName = TypeConverter.ToPropertyKey(value);
                }

                computedKey = propName;
            }

            if (property.Kind == PropertyKind.Init)
            {
                if (property.Value is not Expression)
                {
                    Throw.SyntaxError(engine.Realm, $"Invalid property value: expected Expression but found {property.Value.GetType().Name}.");
                }
                var propValue = _valueExpressions.GetValue(context, i)!;

                // Check for generator suspension
                if (context.IsSuspended())
                {
                    SaveObjectExpressionSuspendState(suspendable, obj, i, computedKey);
                    return JsValue.Undefined;
                }

                if (string.Equals(objectProperty._key, "__proto__", StringComparison.Ordinal) && !objectProperty._value.Computed && !objectProperty._value.Shorthand)
                {
                    if (propValue.IsObject() || propValue.IsNull())
                    {
                        obj.SetPrototypeOf(propValue);
                    }
                    continue;
                }

                NameAnonymousFunction(i, propValue, propName);
                obj.CreateDataPropertyOrThrow(propName, propValue);
            }
            else if (property.Kind is PropertyKind.Get or PropertyKind.Set)
            {
                var function = objectProperty.GetFunctionDefinition(engine, property);
                var closure = engine.Realm.Intrinsics.Function.OrdinaryFunctionCreate(
                    engine.Realm.Intrinsics.Function.PrototypeObject,
                    function,
                    function.ThisMode,
                    engine.ExecutionContext.LexicalEnvironment,
                    engine.ExecutionContext.PrivateEnvironment);

                closure.SetFunctionName(propName, property.Kind == PropertyKind.Get ? "get" : "set");
                closure.MakeMethod(obj);

                var propDesc = new GetSetPropertyDescriptor(
                    get: property.Kind == PropertyKind.Get ? closure : null,
                    set: property.Kind == PropertyKind.Set ? closure : null,
                    PropertyFlag.Enumerable | PropertyFlag.Configurable);

                obj.DefinePropertyOrThrow(propName, propDesc);
            }
        }

        return obj;
    }

    private void SaveObjectExpressionSuspendState(ISuspendable? suspendable, ObjectInstance obj, int nextIndex, JsValue? pendingKey)
    {
        if (suspendable is not null)
        {
            var data = suspendable.Data.GetOrCreate<ObjectExpressionSuspendData>(this);
            data.Target = obj;
            data.NextIndex = nextIndex;
            // Written on every save, never left over from an earlier one: a suspension at a
            // different index, or before this index's key was resolved, must not inherit it.
            data.PendingKey = pendingKey;
        }
    }

    internal sealed class JintEmptyObjectExpression : JintExpression
    {
        public static JintEmptyObjectExpression Instance = new(new ObjectExpression(NodeList.From(Array.Empty<Node>())));

        private JintEmptyObjectExpression(Expression expression) : base(expression)
        {
        }

        protected override object EvaluateInternal(EvaluationContext context)
        {
            return new JsObject(context.Engine);
        }

        public override JsValue GetValue(EvaluationContext context)
        {
            return new JsObject(context.Engine);
        }
    }
}
