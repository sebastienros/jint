using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Jint.Collections;
using Jint.Native;
using Jint.Native.Disposable;
using Jint.Native.Global;
using Jint.Native.Object;
using Jint.Runtime.Descriptors;
using Jint.Runtime.Interpreter;

namespace Jint.Runtime.Environments;

/// <summary>
/// https://tc39.es/ecma262/#sec-global-environment-records
/// </summary>
internal sealed class GlobalEnvironment : Environment
{
    internal readonly ObjectInstance _global;

    // we expect it to be GlobalObject, but need to allow to something host-defined, like Window
    internal readonly GlobalObject? _globalObject;

    // Environment records are needed by debugger
    internal readonly GlobalDeclarativeEnvironment _declarativeRecord;

    // Bumped whenever the SET of lexical (let/const) declarations changes; lets identifier
    // nodes cache resolved global-object bindings and detect later shadowing declarations.
    internal int _lexicalMutations;

    public GlobalEnvironment(Engine engine, ObjectInstance global) : base(engine)
    {
        _global = global;
        _globalObject = global as GlobalObject;
        _declarativeRecord = new GlobalDeclarativeEnvironment(engine);
    }

    public ObjectInstance GlobalThisValue => _global;

    /// <summary>
    /// https://tc39.es/ecma262/#sec-global-environment-records-hasbinding-n — routes through
    /// [[HasProperty]] on the global, so names inherited from its prototype chain bind too.
    /// </summary>
    internal override bool HasBinding(Key name) => HasBinding(name, nameValue: null);

    /// <summary>
    /// <see cref="HasBinding(Key)"/> for a caller that already holds the name as a
    /// <see cref="JsString"/>. Only the paths that leave the global's own properties need one —
    /// [[HasProperty]] takes a <see cref="JsValue"/> key — so handing the caller's over is what keeps
    /// a repeated miss from building the same string object again on every probe. A caller without
    /// one passes <see langword="null"/> and pays exactly what it did before.
    /// </summary>
    internal bool HasBinding(Key name, JsString? nameValue)
    {
        if (_declarativeRecord.HasBinding(name))
        {
            return true;
        }

        if (_globalObject is not null)
        {
            return _globalObject.HasOwnProperty(name) || HasBindingOnGlobalPrototype(nameValue ?? JsString.Create(name.Name));
        }

        return _global.HasProperty(nameValue ?? JsString.Create(name.Name));
    }

    /// <inheritdoc cref="HasBinding(Key)" />
    internal override bool HasBinding(BindingName name)
    {
        if (_declarativeRecord.HasBinding(name))
        {
            return true;
        }

        if (_globalObject is not null)
        {
            return _globalObject.HasOwnProperty(name.Key) || HasBindingOnGlobalPrototype(name.Value);
        }

        return _global.HasProperty(name.Value);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private bool HasBindingOnGlobalPrototype(JsValue name)
    {
        return _global._prototype?.HasProperty(name) == true;
    }

    /// <summary>
    /// The AnnexB block-function copy check re-derives "GlobalDeclarationInstantiation created a
    /// global var binding for F" (https://tc39.es/ecma262/#sec-web-compat-globaldeclarationinstantiation),
    /// which is an own-property fact; <see cref="HasBinding(Key)"/> is spec-shaped and also sees
    /// names inherited from the global's prototype, which must not trigger the copy.
    /// </summary>
    internal bool HasOwnBinding(Key name)
    {
        if (_declarativeRecord.HasBinding(name))
        {
            return true;
        }

        if (_globalObject is not null)
        {
            return _globalObject.HasOwnProperty(name);
        }

        return _global.HasOwnProperty(JsString.Create(name.Name));
    }

    internal override bool TryGetBinding(BindingName name, bool strict, [NotNullWhen(true)] out JsValue? value)
    {
        if (_declarativeRecord.HasBindings() && _declarativeRecord.TryGetBinding(name, strict, out value))
        {
            return true;
        }

        // we unwrap by name
        value = default;

        // normal case is to find: script-created globals live in the (hybrid) dictionary,
        // shape slots serve the built-ins until something deopts the global, and a host's global can be in shape mode
        if (_global._properties is not null
            && _global._properties.TryGetValue(name.Key, out var property)
            && property is not null
            && property != PropertyDescriptor.Undefined)
        {
            value = ObjectInstance.UnwrapJsValue(property, _global);
            return true;
        }

        if ((_global._type & (InternalTypes.BuiltinShapeMode | InternalTypes.ShapeMode)) != InternalTypes.Empty)
        {
            var shaped = _global.GetOwnProperty(name.Value);
            if (shaped != PropertyDescriptor.Undefined)
            {
                value = ObjectInstance.UnwrapJsValue(shaped, _global);
                return true;
            }
        }

        if (_global._prototype is not null)
        {
            return TryGetFromGlobalPrototype(name.Value, out value);
        }

        return false;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private bool TryGetFromGlobalPrototype(
        JsValue name,
        [NotNullWhen(true)] out JsValue? value)
    {
        var prototype = _global._prototype!;

        // An own-property question is not a read for an object whose [[Get]] deviates from the ordinary
        // one — PropertyAccessSemantics.Exotic, which the engine derives per type and the exotic built-ins
        // state outright. A Proxy answers [[GetOwnProperty]] from its getOwnPropertyDescriptor trap and
        // never its get trap, and a host object that synthesises a value in Get owns no descriptor for it
        // at all, so either would resolve to nothing here while HasBinding — a real [[HasProperty]] chain
        // walk — has already said the binding exists. Hand those the same spec-shaped pair the deeper
        // levels get, one level higher up.
        if ((prototype._type & InternalTypes.ExoticGet) != InternalTypes.Empty)
        {
            return TryGetFromPrototypeChain(prototype, name, out value);
        }

        // TryGetOwnPropertyValue's base body is exactly what this used to spell out — GetOwnProperty,
        // Undefined means no, otherwise UnwrapJsValue against the global as receiver — so for every
        // in-box prototype the two are the same call. Asking through the hook additionally lets a host
        // object installed as the global's prototype answer from its own state without building a
        // descriptor it would only throw away.
        if (prototype.TryGetOwnPropertyValue(name, _global, out var found))
        {
            value = found;
            return true;
        }

        // deeper levels are colder: spec-shaped [[HasProperty]] + [[Get]] with the global as
        // receiver, so a Proxy or exotic object below the direct prototype sees its real traps
        return TryGetFromPrototypeChain(prototype.GetPrototypeOf(), name, out value);
    }

    /// <summary>
    /// [[HasProperty]] to decide whether the name resolves at all, then [[Get]] with the global as the
    /// receiver — the spec's GlobalEnvironmentRecord.GetBindingValue shape, which the shortcut above can
    /// only stand in for when the object it asks has ordinary read semantics.
    /// </summary>
    private bool TryGetFromPrototypeChain(
        ObjectInstance? start,
        JsValue name,
        [NotNullWhen(true)] out JsValue? value)
    {
        if (start is not null && start.HasProperty(name))
        {
            value = start.Get(name, _global);
            return true;
        }

        value = null;
        return false;
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-global-environment-records-createmutablebinding-n-d
    /// </summary>
    internal override void CreateMutableBinding(Key name, bool canBeDeleted = false)
    {
        if (_declarativeRecord.HasBinding(name))
        {
            ThrowAlreadyDeclaredException(name);
        }

        _lexicalMutations++;
        _declarativeRecord.CreateMutableBinding(name, canBeDeleted);
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-global-environment-records-createimmutablebinding-n-s
    /// </summary>
    internal override void CreateImmutableBinding(Key name, bool strict = true)
    {
        if (_declarativeRecord.HasBinding(name))
        {
            ThrowAlreadyDeclaredException(name);
        }

        _lexicalMutations++;
        _declarativeRecord.CreateImmutableBinding(name, strict);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void ThrowAlreadyDeclaredException(Key name)
    {
        Throw.TypeError(_engine.Realm, $"Identifier '{name}' has already been declared");
    }

    /// <summary>
    /// Creates the uninitialized bindings of all lexical declarations of one script, as
    /// https://tc39.es/ecma262/#sec-globaldeclarationinstantiation does once nothing can fail any more. The caller has
    /// checked that none of the names is declared yet.
    /// </summary>
    internal void CreateLexicalBindings(GlobalLexicalLayout layout)
    {
        _lexicalMutations++;
        _declarativeRecord.Add(layout);
    }

    internal override void InitializeBinding(Key name, JsValue value, DisposeHint hint)
    {
        if (_declarativeRecord.TryFind(name, out var segment, out var slot))
        {
            _declarativeRecord.InitializeBinding(segment, slot, value, hint);
        }
        else if (_global._properties?.TryGetValue(name, out var descriptor) == true)
        {
            descriptor.Value = value;
        }
        else
        {
            // builtin-shape mode; the binding's property exists as a shape slot (e.g. var Array)
            _global.GetOwnProperty(name.Name).Value = value;
        }
    }

    internal override void SetMutableBinding(Key name, JsValue value, bool strict)
    {
        if (_declarativeRecord.TryFind(name, out var segment, out var slot))
        {
            segment.SetSlot(slot, name, value, strict);
        }
        else
        {
            if (_globalObject is not null)
            {
                // fast inlined path as we know we target global
                if (!_globalObject.SetFromMutableBinding(name, value, strict) && strict)
                {
                    Throw.TypeError(_engine.Realm);
                }
            }
            else
            {
                SetMutableBindingUnlikely(name, value, strict);
            }
        }
    }

    internal override void SetMutableBinding(BindingName name, JsValue value, bool strict)
    {
        if (_declarativeRecord.TryFind(name.Key, out var segment, out var slot))
        {
            segment.SetSlot(slot, name.Key, value, strict);
        }
        else
        {
            if (_globalObject is not null)
            {
                // fast inlined path as we know we target global
                if (!_globalObject.SetFromMutableBinding(name.Key, value, strict) && strict)
                {
                    Throw.TypeError(_engine.Realm);
                }
            }
            else
            {
                SetMutableBindingUnlikely(name.Key, value, strict);
            }
        }
    }

    private void SetMutableBindingUnlikely(Key name, JsValue value, bool strict)
    {
        // see ObjectEnvironmentRecord.SetMutableBinding
        var jsString = new JsString(name.Name);
        if (strict && !_global.HasProperty(jsString))
        {
            Throw.ReferenceNameError(_engine.Realm, name);
        }

        _global.Set(jsString, value);
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-object-environment-records-getbindingvalue-n-s — resolves
    /// through the global's whole prototype chain; only a name absent everywhere is a
    /// ReferenceError in strict mode.
    /// </summary>
    internal override JsValue GetBindingValue(Key name, bool strict) => GetBindingValue(name, nameValue: null, strict);

    /// <summary>
    /// <see cref="GetBindingValue(Key, bool)"/> for a caller that already holds the name as a
    /// <see cref="JsString"/> — every reference the interpreter builds for an identifier carries one.
    /// A name that resolves on the global's prototype rather than on the global itself reaches
    /// [[Get]], which needs a <see cref="JsValue"/> key, on every single read.
    /// </summary>
    internal JsValue GetBindingValue(JsString name, bool strict) => GetBindingValue(name.ToString(), name, strict);

    private JsValue GetBindingValue(Key name, JsString? nameValue, bool strict)
    {
        if (_declarativeRecord.TryFind(name, out var segment, out var slot))
        {
            return segment.GetSlot(slot, name);
        }

        PropertyDescriptor desc;
        if (_globalObject is not null)
        {
            // hybrid-aware: dictionary first, then shape slots
            desc = _globalObject.GetOwnProperty(name);
        }
        else
        {
            desc = _global.GetOwnProperty(name.Name);
        }

        if (desc == PropertyDescriptor.Undefined)
        {
            return GetBindingValueUnlikely(name, nameValue, strict);
        }

        return ObjectInstance.UnwrapJsValue(desc, _global);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private JsValue GetBindingValueUnlikely(Key name, JsString? nameValue, bool strict)
    {
        if (_global._prototype is not null && TryGetFromGlobalPrototype(nameValue ?? JsString.Create(name.Name), out var value))
        {
            return value;
        }

        if (strict)
        {
            Throw.ReferenceNameError(_engine.Realm, name);
        }

        return Undefined;
    }

    internal override bool DeleteBinding(Key name)
    {
        if (_declarativeRecord.HasBinding(name))
        {
            _lexicalMutations++;
            return _declarativeRecord.DeleteBinding(name);
        }

        var n = JsString.Create(name.Name);
        if (_global.HasOwnProperty(n))
        {
            return _global.Delete(n);
        }

        return true;
    }

    internal override bool HasThisBinding() => true;

    internal override bool HasSuperBinding() => false;

    internal override JsValue WithBaseObject() => Undefined;

    internal override JsValue GetThisBinding() => _global;

    internal bool HasLexicalDeclaration(Key name) => _declarativeRecord.HasBinding(name);

    internal bool HasRestrictedGlobalProperty(Key name)
    {
        var existingProp = _globalObject is not null
            ? _globalObject.GetOwnProperty(name) // hybrid-aware: dictionary first, then shape slots
            : _global.GetOwnProperty(name.Name);

        if (existingProp == PropertyDescriptor.Undefined)
        {
            return false;
        }

        return !existingProp.Configurable;
    }

    public bool CanDeclareGlobalVar(Key name)
    {
        if (_global._properties?.ContainsKey(name) == true)
        {
            return true;
        }

        if ((_global._type & InternalTypes.BuiltinShapeMode) != InternalTypes.Empty
            && HasShapedGlobalOwnProperty(name))
        {
            return true;
        }

        return _global.Extensible;
    }

    private bool HasShapedGlobalOwnProperty(Key name)
    {
        return _globalObject is not null
            ? _globalObject.HasOwnProperty(name)
            : _global.HasOwnProperty(name.Name);
    }

    public bool CanDeclareGlobalFunction(Key name)
    {
        PropertyDescriptor? existingProp = null;
        _global._properties?.TryGetValue(name, out existingProp);

        if ((existingProp is null || existingProp == PropertyDescriptor.Undefined)
            && (_global._type & InternalTypes.BuiltinShapeMode) != InternalTypes.Empty)
        {
            existingProp = _global.GetOwnProperty(name.Name);
        }

        if (existingProp is null || existingProp == PropertyDescriptor.Undefined)
        {
            return _global.Extensible;
        }

        if (existingProp.Configurable)
        {
            return true;
        }

        if (existingProp.IsDataDescriptor() && existingProp.Writable && existingProp.Enumerable)
        {
            return true;
        }

        return false;
    }

    public void CreateGlobalVarBinding(Key name, bool canBeDeleted)
    {
        if (!_global.Extensible)
        {
            return;
        }

        CreateGlobalVarBindingCore(name, canBeDeleted);
    }

    internal void CreateGlobalVarBindings(List<Key> names, bool canBeDeleted)
    {
        if (!_global.Extensible)
        {
            return;
        }

        for (var i = 0; i < names.Count; i++)
        {
            CreateGlobalVarBindingCore(names[i], canBeDeleted);
        }
    }

    private void CreateGlobalVarBindingCore(Key name, bool canBeDeleted)
    {
        // add-if-absent: a shape slot (e.g. `var Array`) already satisfies the binding, and a
        // fresh script-created global joins the hybrid side dictionary without deopting the
        // shape (var names are identifiers, never integer-like)
        if ((_global._type & InternalTypes.BuiltinShapeMode) != InternalTypes.Empty)
        {
            if (_global._properties?.ContainsKey(name) == true || HasShapedGlobalOwnProperty(name))
            {
                return;
            }

            if (_global.TryHybridAddToShapedHost(name, new PropertyDescriptor(Undefined, canBeDeleted
                    ? PropertyFlag.ConfigurableEnumerableWritable | PropertyFlag.MutableBinding
                    : PropertyFlag.NonConfigurable | PropertyFlag.MutableBinding)))
            {
                return;
            }

            _global.EnsureDictionaryProperties();
        }

        if (_global._properties?.ContainsKey(name) == true
            || ((_global._type & InternalTypes.ShapeMode) != InternalTypes.Empty && HasShapedGlobalOwnProperty(name)))
        {
            return;
        }

        // Not a store into the property bag: SetProperty moves the version, by which a cached read through the
        // global learns that the name is there now. A host's global can also be in shape mode, which it leaves.
        _global.SetProperty(name, new PropertyDescriptor(Undefined, canBeDeleted
            ? PropertyFlag.ConfigurableEnumerableWritable | PropertyFlag.MutableBinding
            : PropertyFlag.NonConfigurable | PropertyFlag.MutableBinding));
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-createglobalfunctionbinding
    /// </summary>
    public void CreateGlobalFunctionBinding(Key name, JsValue value, bool canBeDeleted)
    {
        var jsString = new JsString(name);
        var existingProp = _global.GetOwnProperty(jsString);

        PropertyDescriptor desc;
        if (existingProp == PropertyDescriptor.Undefined || existingProp.Configurable)
        {
            desc = new PropertyDescriptor(value, true, true, canBeDeleted);
        }
        else
        {
            desc = new PropertyDescriptor(value, PropertyFlag.None);
        }

        _global.DefinePropertyOrThrow(jsString, desc);
        _global.Set(jsString, value, false);
    }

    internal override bool HasBindings()
    {
        return _declarativeRecord.HasBindings()
               || _globalObject?._properties?.Count > 0
               || _global._properties?.Count > 0
               || (_global._type & InternalTypes.BuiltinShapeMode) != InternalTypes.Empty;
    }

    internal override string[] GetAllBindingNames()
    {
        // JT: Rather than introduce a new method for the debugger, I'm reusing this one,
        // which - in spite of the very general name - is actually only used by the debugger
        // at this point.
        var names = new List<string>((_global._properties?.Count ?? 0) + _declarativeRecord.Count);
        foreach (var name in _global.GetOwnPropertyKeys(Types.String))
        {
            names.Add(name.ToString());
        }

        foreach (var name in _declarativeRecord.GetAllBindingNames())
        {
            names.Add(name);
        }

        return names.ToArray();
    }

    public override bool Equals(JsValue? other)
    {
        return ReferenceEquals(this, other);
    }
}

/// <summary>
/// The declarative record of the global environment
/// (https://tc39.es/ecma262/#sec-global-environment-records, [[DeclarativeRecord]]): what scripts have declared with
/// <c>let</c>, <c>const</c> and <c>class</c>. Every script has its bindings in a <see cref="GlobalLexicalSegment"/> of
/// its own, and this record finds the segment of a name.
/// </summary>
/// <remarks>
/// No environment has this record as its outer one: a chain ends at the <see cref="GlobalEnvironment"/>, which asks it.
/// The debugger shows it as a scope of its own.
/// </remarks>
internal sealed class GlobalDeclarativeEnvironment : Environment
{
    /// <summary>
    /// Up to this many names, a lookup compares them one after the other; with more there is a dictionary.
    /// </summary>
    private const int MaxComparedNames = 8;

    private GlobalLexicalSegment? _lastSegment;
    private StringDictionarySlim<Location>? _locations;
    private DisposeCapability? _disposeCapability;

    [StructLayout(LayoutKind.Auto)]
    private readonly record struct Location(GlobalLexicalSegment Segment, int Slot);

    public GlobalDeclarativeEnvironment(Engine engine) : base(engine)
    {
    }

    /// <summary>
    /// The number of bindings.
    /// </summary>
    internal int Count { get; private set; }

    /// <summary>
    /// The segment of the script that was run last of those that declare something. It leads to the ones before it.
    /// </summary>
    internal GlobalLexicalSegment? LastSegment => _lastSegment;

    /// <summary>
    /// Finds the slot of a name.
    /// </summary>
    internal bool TryFind(Key name, [NotNullWhen(true)] out GlobalLexicalSegment? segment, out int slot)
    {
        if (_locations is not null)
        {
            if (_locations.TryGetValue(name, out var location))
            {
                segment = location.Segment;
                slot = location.Slot;
                return true;
            }
        }
        else
        {
            for (var current = _lastSegment; current is not null; current = current.Previous)
            {
                var index = current.FindSlotIndex(name);
                if (index >= 0)
                {
                    segment = current;
                    slot = index;
                    return true;
                }
            }
        }

        segment = null;
        slot = -1;
        return false;
    }

    internal void Add(GlobalLexicalLayout layout)
    {
        var segment = new GlobalLexicalSegment(_engine, layout, _lastSegment);
        _lastSegment = segment;
        Count += layout.Names.Length;

        if (_locations is not null)
        {
            AddLocations(_locations, segment);
        }
        else if (Count > MaxComparedNames)
        {
            BuildLocations();
        }
    }

    private void BuildLocations()
    {
        var locations = new StringDictionarySlim<Location>(Count);
        for (var segment = _lastSegment; segment is not null; segment = segment.Previous)
        {
            AddLocations(locations, segment);
        }

        _locations = locations;
    }

    private static void AddLocations(StringDictionarySlim<Location> locations, GlobalLexicalSegment segment)
    {
        var names = segment._slotNames!;
        for (var i = 0; i < names.Length; i++)
        {
            locations[names[i]] = new Location(segment, i);
        }
    }

    /// <summary>
    /// Goes back to the bindings of <paramref name="lastSegment"/> and of the segments before it. All other ones go away,
    /// and so do all values: the caller puts back those it wants to keep.
    /// </summary>
    /// <remarks>
    /// The segments that go away are emptied too, because a warmed site keeps the one it has read until it runs again.
    /// </remarks>
    internal void Reset(GlobalLexicalSegment? lastSegment)
    {
        // A path relies on the segment it ends in being one of this record.
        unchecked { _engine._envBindingInjectionEpoch++; }

        for (var segment = _lastSegment; segment is not null; segment = segment.Previous)
        {
            System.Array.Clear(segment._slots!, 0, segment._slots!.Length);
        }

        // Top-level `using` / `await using` at global scope registers its resources here; they belong to
        // the evaluation being discarded, not to the captured surface.
        _disposeCapability = null;

        if (ReferenceEquals(lastSegment, _lastSegment))
        {
            return;
        }

        _lastSegment = lastSegment;
        _locations = null;
        Count = 0;
        for (var segment = lastSegment; segment is not null; segment = segment.Previous)
        {
            Count += segment._slotNames!.Length;
        }

        if (Count > MaxComparedNames)
        {
            BuildLocations();
        }
    }

    internal void InitializeBinding(GlobalLexicalSegment segment, int slot, JsValue value, DisposeHint hint)
    {
        segment.InitializeSlotBinding(slot, value);
        if (hint != DisposeHint.Normal)
        {
            _disposeCapability ??= new DisposeCapability(_engine);
            _disposeCapability.AddDisposableResource(value, hint);
        }
    }

    internal override void InitializeBinding(Key name, JsValue value, DisposeHint hint)
    {
        if (!TryFind(name, out var segment, out var slot))
        {
            Throw.InvalidOperationException("Only a declared binding can be initialized.");
        }

        InitializeBinding(segment, slot, value, hint);
    }

    internal override bool HasBinding(Key name) => TryFind(name, out _, out _);

    internal override bool HasBinding(BindingName name) => TryFind(name.Key, out _, out _);

    internal override bool TryGetBinding(BindingName name, bool strict, [NotNullWhen(true)] out JsValue? value)
    {
        if (TryFind(name.Key, out var segment, out var slot))
        {
            // null for a binding in its temporal dead zone
            value = DeclarativeEnvironment.ReadSlot(ref segment._slots![slot])!;
            return true;
        }

        value = null;
        return false;
    }

    internal override JsValue GetBindingValue(Key name, bool strict)
    {
        if (!TryFind(name, out var segment, out var slot))
        {
            Throw.ReferenceNameError(_engine.Realm, name);
        }

        return segment.GetSlot(slot, name);
    }

    internal override void SetMutableBinding(BindingName name, JsValue value, bool strict) => SetMutableBinding(name.Key, value, strict);

    internal override void SetMutableBinding(Key name, JsValue value, bool strict)
    {
        if (!TryFind(name, out var segment, out var slot))
        {
            Throw.ReferenceNameError(_engine.Realm, name);
        }

        segment.SetSlot(slot, name, value, strict);
    }

    internal override void CreateMutableBinding(Key name, bool canBeDeleted = false)
        => Add(GlobalLexicalLayout.ForName(name, isConstant: false));

    internal override void CreateImmutableBinding(Key name, bool strict = true)
        => Add(GlobalLexicalLayout.ForName(name, isConstant: true));

    /// <summary>
    /// A lexical declaration of a script cannot be deleted.
    /// </summary>
    internal override bool DeleteBinding(Key name) => !HasBinding(name);

    internal override bool HasThisBinding() => false;

    internal override bool HasSuperBinding() => false;

    internal override JsValue WithBaseObject() => Undefined;

    internal override JsValue GetThisBinding() => Undefined;

    internal override bool HasBindings() => _lastSegment is not null;

    /// <summary>
    /// The names in the order in which they were declared.
    /// </summary>
    internal override string[] GetAllBindingNames()
    {
        if (_lastSegment is null)
        {
            return [];
        }

        var result = new string[Count];
        var end = result.Length;
        for (var segment = _lastSegment; segment is not null; segment = segment.Previous)
        {
            var names = segment._slotNames!;
            end -= names.Length;
            for (var i = 0; i < names.Length; i++)
            {
                result[end + i] = names[i];
            }
        }

        return result;
    }
}

/// <summary>
/// The bindings that one script has declared at its top level with <c>let</c>, <c>const</c> and <c>class</c>, in fixed
/// slots, so that the lanes for the locals of a function serve them too.
/// </summary>
/// <remarks>
/// The slot array is made with the segment and stays the same one: a lane holds a reference into it while the right-hand
/// side of an assignment runs, and that may run another script, which gets a segment of its own. A binding never owns the
/// string it holds (<see cref="BindingFlags.NeverOwnsString"/>), because a host, every later script and a snapshot read it.
/// </remarks>
internal sealed class GlobalLexicalSegment : DeclarativeEnvironment
{
    private ScopePath? _pathInGlobalCode;

    internal GlobalLexicalSegment(Engine engine, GlobalLexicalLayout layout, GlobalLexicalSegment? previous) : base(engine)
    {
        _slotNames = layout.Names;
        _slots = layout.CreateSlots();
        Previous = previous;
    }

    /// <summary>
    /// The segment of the script before this one, or null for the first.
    /// </summary>
    internal GlobalLexicalSegment? Previous { get; }

    /// <summary>
    /// The path of every site that runs in <paramref name="global"/> itself and finds its name in this segment, which the
    /// caller has just done.
    /// </summary>
    internal ScopePath PathInGlobalCode(GlobalEnvironment global)
    {
        Debug.Assert(ReferenceEquals(global._engine, _engine));

        if (_pathInGlobalCode is null)
        {
            _pathInGlobalCode = ScopePath.ForGlobalCode(global, this);
        }
        else
        {
            _pathInGlobalCode.RenewForGlobalCode(_engine);
        }

        return _pathInGlobalCode;
    }
}

/// <summary>
/// The names of a <see cref="GlobalLexicalSegment"/> and what its bindings are before they are initialized. Belongs to the
/// script and no engine, so that all engines that run a prepared script share it.
/// </summary>
internal sealed class GlobalLexicalLayout
{
    private readonly Binding[] _templates;

    private GlobalLexicalLayout(Key[] names, Binding[] templates)
    {
        Names = names;
        _templates = templates;
    }

    /// <summary>
    /// The layout of a script's lexical declarations, or null for a script that has none.
    /// </summary>
    internal static GlobalLexicalLayout? Build(List<ScopedDeclaration> declarations)
    {
        var count = 0;
        foreach (var declaration in declarations)
        {
            count += declaration.BoundNames.Length;
        }

        if (count == 0)
        {
            return null;
        }

        DeclarationCacheBuilder.BuildSlots(declarations, count, isGlobal: true, out var names, out var templates);
        return new GlobalLexicalLayout(names, templates);
    }

    internal static GlobalLexicalLayout ForName(Key name, bool isConstant)
        => new([name], [Binding.ForLexicalDeclaration(isConstant, isGlobal: true)]);

    internal Key[] Names { get; }

    internal Binding[] CreateSlots() => (Binding[]) _templates.Clone();
}
