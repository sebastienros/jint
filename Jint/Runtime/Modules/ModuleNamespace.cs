#nullable disable

using Jint.Native;
using Jint.Native.Array;
using Jint.Native.Object;
using Jint.Native.Promise;
using Jint.Native.Symbol;
using Jint.Runtime.Descriptors;
using Jint.Runtime.Environments;

namespace Jint.Runtime.Modules;

/// <summary>
/// https://tc39.es/ecma262/#sec-module-namespace-exotic-objects
/// </summary>
internal sealed class ModuleNamespace : ObjectInstance
{
    private readonly ModuleRecord _module;
    private readonly HashSet<string> _exports;
    private readonly bool _deferred;

    // what the exports read so far resolve to
    private Dictionary<string, ModuleEnvironment.IndirectBinding> _bindings;

    public ModuleNamespace(Engine engine, ModuleRecord module, List<string> exports, bool deferred = false) : base(engine)
    {
        // [[Get]] resolves module exports (and throws on symbol-like keys), not ordinary property lookup,
        // so the prototype-method inline cache must skip this receiver. See InternalTypes.ExoticGet.
        _type |= InternalTypes.ExoticGet;
        _module = module;
        _exports = new HashSet<string>(exports, StringComparer.Ordinal);
        _deferred = deferred;
    }

    protected override void Initialize()
    {
        var tag = _deferred ? "Deferred Module" : "Module";
        var symbols = new SymbolDictionary(1)
        {
            [GlobalSymbolRegistry.ToStringTag] = new(tag, false, false, false)
        };
        SetSymbols(symbols);
    }

    /// <summary>
    /// https://tc39.es/proposal-defer-import-eval/#sec-IsSymbolLikeNamespaceKey
    /// </summary>
    private bool IsSymbolLikeNamespaceKey(JsValue property)
    {
        if (property.IsSymbol())
        {
            return true;
        }

        if (_deferred && string.Equals(TypeConverter.ToString(property), "then", StringComparison.Ordinal))
        {
            return true;
        }

        return false;
    }

    /// <summary>
    /// https://tc39.es/proposal-defer-import-eval/#sec-GetModuleExportsList
    /// </summary>
    private HashSet<string> GetModuleExportsList()
    {
        if (_deferred)
        {
            if (_module is CyclicModuleRecord cyclicModule
                && cyclicModule.Status != ModuleStatus.Evaluated
                && !CyclicModuleRecord.ReadyForSyncExecution(cyclicModule))
            {
                Throw.TypeError(_engine.Realm,
                    "Cannot access deferred module namespace: module has async dependencies that have not been evaluated");
            }

            CyclicModuleRecord.EvaluateSync(_module);
        }

        return _exports;
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-module-namespace-exotic-objects-getprototypeof
    /// </summary>
    protected internal override ObjectInstance GetPrototypeOf() => null;

    /// <summary>
    /// https://tc39.es/ecma262/#sec-module-namespace-exotic-objects-setprototypeof-v
    /// </summary>
    internal override bool SetPrototypeOf(JsValue value) => SetImmutablePrototype(value);

    /// <summary>
    /// https://tc39.es/ecma262/#sec-module-namespace-exotic-objects-isextensible
    /// </summary>
    internal override bool IsExtensible() => false;

    /// <summary>
    /// https://tc39.es/ecma262/#sec-module-namespace-exotic-objects-preventextensions
    /// </summary>
    public override bool PreventExtensions() => true;

    /// <summary>
    /// https://tc39.es/ecma262/#sec-module-namespace-exotic-objects-getownproperty-p
    /// </summary>
    public override PropertyDescriptor GetOwnProperty(JsValue property)
    {
        if (IsSymbolLikeNamespaceKey(property))
        {
            return base.GetOwnProperty(property);
        }

        var exports = GetModuleExportsList();
        var p = TypeConverter.ToString(property);

        if (!exports.Contains(p))
        {
            return PropertyDescriptor.Undefined;
        }

        var value = Get(property);
        return new PropertyDescriptor(value, true, true, false);
    }

    /// <summary>
    /// Existence and enumerability of an export without the <see cref="PropertyDescriptor"/>
    /// <see cref="GetOwnProperty"/> allocates per key — a namespace descriptor is invariably
    /// <c>(value, writable, enumerable, non-configurable)</c>, so the flags never need one.
    /// </summary>
    /// <remarks>
    /// The binding resolution is <b>not</b> skippable, which is why this probe still calls
    /// <see cref="Get(JsValue, JsValue)"/> and discards the value: step 4 of
    /// https://tc39.es/ecma262/#sec-module-namespace-exotic-objects-getownproperty-p performs
    /// <c>[[Get]]</c>, and <c>[[Get]]</c> of an uninitialized (TDZ) binding throws a ReferenceError.
    /// Every probe consumer — <c>hasOwnProperty</c>, <c>propertyIsEnumerable</c>, <c>Object.keys</c>,
    /// for-in — is spec-required to propagate that throw, so answering from <c>_exports</c> alone would
    /// silently make those operations succeed. (<c>in</c> never reaches here: this type overrides
    /// <see cref="HasProperty"/>, whose spec algorithm correctly does not resolve the binding.)
    /// </remarks>
    protected internal override OwnPropertyProbe ProbeOwnProperty(JsValue property)
    {
        if (IsSymbolLikeNamespaceKey(property))
        {
            return base.ProbeOwnProperty(property);
        }

        var exports = GetModuleExportsList();
        var p = TypeConverter.ToString(property);

        if (!exports.Contains(p))
        {
            return OwnPropertyProbe.Missing;
        }

        Get(property);
        return OwnPropertyProbe.Enumerable;
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-module-namespace-exotic-objects-defineownproperty-p-desc
    /// </summary>
    public override bool DefineOwnProperty(JsValue property, PropertyDescriptor desc)
    {
        if (IsSymbolLikeNamespaceKey(property))
        {
            return base.DefineOwnProperty(property, desc);
        }

        var current = GetOwnProperty(property);

        if (current == PropertyDescriptor.Undefined)
        {
            return false;
        }

        if (desc.Configurable)
        {
            return false;
        }

        if (desc.EnumerableSet && !desc.Enumerable)
        {
            return false;
        }

        if (desc.IsAccessorDescriptor())
        {
            return false;
        }

        if (desc.WritableSet && !desc.Writable)
        {
            return false;
        }

        if (desc.Value is not null)
        {
            return SameValue(desc.Value, current.Value);
        }

        return true;
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-module-namespace-exotic-objects-hasproperty-p
    /// </summary>
    public override bool HasProperty(JsValue property)
    {
        if (IsSymbolLikeNamespaceKey(property))
        {
            return base.HasProperty(property);
        }

        var exports = GetModuleExportsList();
        var p = TypeConverter.ToString(property);
        return exports.Contains(p);
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-module-namespace-exotic-objects-get-p-receiver
    /// </summary>
    public override JsValue Get(JsValue property, JsValue receiver)
    {
        if (IsSymbolLikeNamespaceKey(property))
        {
            return base.Get(property, receiver);
        }

        var exports = GetModuleExportsList();
        var p = TypeConverter.ToString(property);

        if (_bindings is not null && _bindings.TryGetValue(p, out var known))
        {
            return known.GetValue();
        }

        if (!exports.Contains(p))
        {
            return Undefined;
        }

        var m = _module;
        var binding = m.ResolveExport(p);
        var targetModule = binding.Module;

        if (string.Equals(binding.BindingName, "*namespace*", StringComparison.Ordinal))
        {
            return ModuleRecord.GetModuleNamespace(targetModule);
        }

        if (string.Equals(binding.BindingName, "*source*", StringComparison.Ordinal))
        {
            // Namespace [[Get]] of a re-exported source-phase binding returns the [[ModuleSource]].
            var source = targetModule.ModuleSource;
            if (source is null)
            {
                Throw.ReferenceError(_engine.Realm, "Module source binding has no module source");
            }

            return source;
        }

        var target = new ModuleEnvironment.IndirectBinding(targetModule, binding.BindingName);

        // Once a module is linked, an export resolves to the same binding for good. Before, linking can still fail.
        if (m is not CyclicModuleRecord { Status: < ModuleStatus.Linked })
        {
            _bindings ??= new Dictionary<string, ModuleEnvironment.IndirectBinding>(StringComparer.Ordinal);
            _bindings[p] = target;
        }

        return target.GetValue();
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-module-namespace-exotic-objects-set-p-v-receiver
    /// </summary>
    public override bool Set(JsValue property, JsValue value, JsValue receiver)
    {
        return false;
    }

    /// <summary>
    /// Prevents side-effectful JS type conversion when the namespace is used in C# string interpolation (e.g. error messages).
    /// <c>ObjectInstance.ToString()</c> calls <c>TypeConverter.ToString(this)</c> which triggers <c>ToPrimitive</c>
    /// → <c>Get("toString")</c>, and <c>Get</c> on a module namespace accesses exports, which for deferred namespaces
    /// would eagerly evaluate the module.
    /// </summary>
    public override string ToString()
    {
        return _deferred ? "[object Deferred Module]" : "[object Module]";
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-module-namespace-exotic-objects-delete-p
    /// </summary>
    public override bool Delete(JsValue property)
    {
        if (IsSymbolLikeNamespaceKey(property))
        {
            return base.Delete(property);
        }

        var exports = GetModuleExportsList();
        var p = TypeConverter.ToString(property);
        return !exports.Contains(p);
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-module-namespace-exotic-objects-ownpropertykeys
    /// </summary>
    public override List<JsValue> GetOwnPropertyKeys(Types types = Types.String | Types.Symbol)
    {
        // Per spec, [[OwnPropertyKeys]] always calls GetModuleExportsList
        var exports = GetModuleExportsList();
        var result = new List<JsValue>();
        if ((types & Types.String) != Types.Empty)
        {
            result.Capacity = exports.Count;
            foreach (var export in exports)
            {
                result.Add(export);
            }
            result.Sort(ArrayPrototype.ArrayComparer.Default);
        }

        result.AddRange(base.GetOwnPropertyKeys(types));

        return result;
    }
}
