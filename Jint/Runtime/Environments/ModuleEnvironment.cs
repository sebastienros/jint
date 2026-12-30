using System.Diagnostics.CodeAnalysis;
using Jint.Collections;
using Jint.Native;
using Jint.Runtime.Interpreter;
using Jint.Runtime.Modules;

namespace Jint.Runtime.Environments;

/// <summary>
/// Represents a module environment record
/// https://tc39.es/ecma262/#sec-module-environment-records
/// </summary>
internal sealed class ModuleEnvironment : DeclarativeEnvironment
{
    private readonly HybridDictionary<IndirectBinding> _importBindings = new();

    internal ModuleEnvironment(Engine engine) : base(engine, false)
    {
    }

    /// <summary>
    /// Gives the names that the module declares a slot each, so that the lanes for the locals of a function serve them.
    /// An import has none: its value is in the exporting module, and its own binding here is only a placeholder. The
    /// bindings themselves are created after this, as without slots.
    /// </summary>
    internal void AllocateSlots(HoistingScope hoistingScope, bool hasDefaultBinding)
    {
        var names = new HashSet<Key>(hoistingScope._varNames ?? []);
        names.UnionWith(hoistingScope._lexicalNames ?? []);
        foreach (var declaration in hoistingScope._functionDeclarations ?? [])
        {
            if (declaration.Id is not null)
            {
                names.Add(declaration.Id.Name);
            }
        }

        if (hasDefaultBinding)
        {
            names.Add(SourceTextModuleRecord.DefaultBindingName);
        }

        if (names.Count is > 0 and <= JintFunctionDefinition.MaxFixedSlots)
        {
            _slotNames = [.. names];
            _slots = new Binding[names.Count];
        }
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-module-environment-records-getthisbinding
    /// </summary>
    internal override JsValue GetThisBinding()
    {
        return Undefined;
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-createimportbinding
    /// </summary>
    public void CreateImportBinding(string importName, ModuleRecord module, string name)
    {
        _importBindings[importName] = new IndirectBinding(module, name);
        CreateImmutableBindingAndInitialize(importName, true, Undefined, DisposeHint.Normal);
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-module-environment-records-getbindingvalue-n-s
    /// </summary>
    internal override JsValue GetBindingValue(Key name, bool strict)
    {
        if (_importBindings.TryGetValue(name, out var indirectBinding))
        {
            return indirectBinding.GetValue();
        }

        return base.GetBindingValue(name, strict);
    }

    // For a name without a slot. Such a binding is read as usual and never owns a string, so its += allocates.
    internal override bool TryGetBindingForAppend(BindingName name, bool strict, out JsValue? value, out bool ownsString, out bool canOwnStrings)
    {
        ownsString = false;
        canOwnStrings = false;
        return TryGetBinding(name, strict, out value);
    }

    internal override bool TryGetBinding(BindingName name, bool strict, [NotNullWhen(true)] out JsValue? value)
    {
        if (_importBindings.TryGetValue(name.Key, out var indirectBinding))
        {
            value = indirectBinding.GetValue();
            return true;
        }

        return base.TryGetBinding(name, strict, out value);
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-module-environment-records-hasthisbinding
    /// </summary>
    internal override bool HasThisBinding() => true;

    /// <summary>
    /// A binding of another module, as an import or a namespace object holds it. It remembers the slot and asks the
    /// module for its environment at every read, because a module that starts over gets a new one.
    /// </summary>
    internal sealed class IndirectBinding(ModuleRecord module, Key bindingName)
    {
        // Found at a read and not when the import is created: in a cycle the other module has no layout by then.
        private int _slot = -1;

        public JsValue GetValue()
        {
            var environment = module._environment;
            if (environment is null)
            {
                Throw.ReferenceError(module._engine.Realm, "Module's environment hasn't been initialized");
            }

            if (environment._slotNames is { } names)
            {
                if ((uint) _slot >= (uint) names.Length || names[_slot] != bindingName)
                {
                    _slot = environment.FindSlotIndex(bindingName);
                }

                if (_slot >= 0)
                {
                    return environment.GetSlot(_slot, bindingName);
                }
            }

            return environment.GetBindingValue(bindingName, strict: true);
        }
    }
}
