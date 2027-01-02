using System.Runtime.CompilerServices;
using Jint.Collections;
using Jint.Native;
using Jint.Native.Function;
using Jint.Native.Object;
using Jint.Runtime.Interpreter;

namespace Jint.Runtime.Environments;

/// <summary>
/// https://tc39.es/ecma262/#sec-function-environment-records
/// </summary>
internal sealed class FunctionEnvironment : DeclarativeEnvironment
{
    // a byte, so that _inUse needs no more memory
    private enum ThisBindingStatus : byte
    {
        Lexical,
        Initialized,
        Uninitialized
    }

    private JsValue? _thisValue;
    private ThisBindingStatus _thisBindingStatus;
    // Mutable so a cached env can be re-initialized for the next call via Reset (the reuse cache lives
    // on the ScriptFunction instance, so it is always re-bound to the same function).
    internal Function _functionObject;

    public FunctionEnvironment(
        Engine engine,
        Function functionObject,
        JsValue newTarget) : base(engine)
    {
        _functionObject = functionObject;
        NewTarget = newTarget;
        if (functionObject._functionDefinition?.Function.Type is NodeType.ArrowFunctionExpression)
        {
            _thisBindingStatus = ThisBindingStatus.Lexical;
        }
        else
        {
            _thisBindingStatus = ThisBindingStatus.Uninitialized;
        }
    }

    /// <summary>
    /// Whether an activation has this environment while its function keeps it for the next call. Only
    /// <c>ScriptFunction._envReuse</c> is asked; the pools count instead.
    /// </summary>
    internal bool _inUse;

    /// <summary>
    /// Re-initialize a pooled FunctionEnvironment for a new call. Leaves slot/dictionary handling
    /// to the caller — they may either clear in place or replace with fresh storage.
    /// </summary>
    internal void Reset(Function functionObject, JsValue newTarget, Environment? outerEnv)
    {
        ReferenceField.Set(ref _functionObject, functionObject);
        if (!ReferenceEquals(NewTarget, newTarget))
        {
            NewTarget = newTarget;
        }

        // The last `this` stays until the next one is bound: most calls of a function have the same, and nothing reads
        // it while the status says that there is none.
        ReferenceField.Set(ref _outerEnv, outerEnv);
        if (_thisBindingStatus != ThisBindingStatus.Lexical)
        {
            // An environment serves one definition, so that of an arrow function stays one.
            _thisBindingStatus = ThisBindingStatus.Uninitialized;
        }

        // Keep the dictionary's grown capacity: a pooled env is reused for the same State (same binding
        // names), so the next call refills it with an identical key count. Dropping back to the dummy
        // arrays would force the dictionary to re-grow on every call (see 3d-cube's DrawLine: 2 params
        // + 17 vars rebuilt 100k+ times per run).
        _dictionary?.ClearPreservingCapacity();
        ClearDisposeCapability();
    }

    /// <summary>
    /// Lets go of what a construction bound, before the environment is parked. The function would otherwise keep its last
    /// instance alive until it runs again. The slots are the caller's, as in <see cref="Reset"/>.
    /// </summary>
    internal void ReleaseBindings()
    {
        _thisValue = null;
        _thisBindingStatus = ThisBindingStatus.Uninitialized;
        NewTarget = null;
        _dictionary?.ClearPreservingCapacity();
        ClearDisposeCapability();
    }

    internal override bool HasThisBinding() => _thisBindingStatus != ThisBindingStatus.Lexical;

    internal override bool HasSuperBinding() =>
        _thisBindingStatus != ThisBindingStatus.Lexical && !_functionObject._homeObject.IsUndefined();

    public JsValue BindThisValue(JsValue value)
    {
        if (_thisBindingStatus != ThisBindingStatus.Initialized)
        {
            ReferenceField.Set(ref _thisValue, value);
            _thisBindingStatus = ThisBindingStatus.Initialized;
            return value;
        }

        Throw.ReferenceError(_functionObject._realm, "'this' has already been bound");
        return null!;
    }

    internal override JsValue GetThisBinding()
    {
        if (_thisBindingStatus != ThisBindingStatus.Uninitialized)
        {
            return _thisValue!;
        }

        ThrowUninitializedThis();
        return null!;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void ThrowUninitializedThis()
    {
        var message = "Cannot access uninitialized 'this'";
        if (NewTarget is ScriptFunction { _isClassConstructor: true, _constructorKind: ConstructorKind.Derived })
        {
            // help with better error message
            message = "Must call super constructor in derived class before accessing 'this' or returning from derived constructor";
        }

        Throw.ReferenceError(_engine.ExecutionContext.Realm, message);
    }

    public JsValue GetSuperBase()
    {
        var home = _functionObject._homeObject;
        return home.IsUndefined()
            ? Undefined
            : ((ObjectInstance) home).GetPrototypeOf() ?? Null;
    }

    // optimization to have logic near record internal structures.

    /// <summary>
    /// Binds the parameters to <paramref name="arguments"/>. Without these the names stay in their temporal dead zone, until
    /// the parameter list initializes them (<see cref="Jint.Runtime.Interpreter.ParameterListHandler"/>), or are
    /// <c>undefined</c> where a name comes twice: steps 21 and 24 to 26 of
    /// https://tc39.es/ecma262/#sec-functiondeclarationinstantiation.
    /// </summary>
    internal void InitializeParameters(
        Key[] parameterNames,
        bool hasDuplicates,
        JsCallArguments? arguments)
    {
        if (parameterNames.Length == 0)
        {
            return;
        }

        if (_slots is not null)
        {
            for (uint i = 0; i < (uint) parameterNames.Length; i++)
            {
                var parameterValue = arguments is null ? null : arguments.At((int) i, Undefined) ?? Undefined;
                _slots[i] = new Binding(parameterValue!, canBeDeleted: false, mutable: true, strict: false);
            }
            return;
        }

        var value = hasDuplicates ? Undefined : null;
        var directSet = !hasDuplicates && (_dictionary is null || _dictionary.Count == 0);
        _dictionary ??= new HybridDictionary<Binding>(parameterNames.Length, checkExistingKeys: !directSet);
        for (uint i = 0; i < (uint) parameterNames.Length; i++)
        {
            var paramName = parameterNames[i];
            ref var binding = ref _dictionary.GetValueRefOrAddDefault(paramName, out var exists);
            if (directSet || !exists)
            {
                var parameterValue = arguments?.At((int) i, Undefined) ?? value;
                binding = new Binding(parameterValue!, canBeDeleted: false, mutable: true, strict: false);
            }
        }

        _dictionary.CheckExistingKeys = true;
    }

    /// <summary>
    /// Binds the arguments object, step 22 of FunctionDeclarationInstantiation
    /// (https://tc39.es/ecma262/#sec-functiondeclarationinstantiation). Like the parameters it is written directly: a
    /// function that has the binding has it in every call, also in one that runs in a pooled environment, so it is not a
    /// name that the environment gains (<see cref="DeclarativeEnvironment.AddBinding"/>).
    /// </summary>
    internal void InitializeArgumentsBinding(JsArguments arguments, bool mutable)
    {
        var binding = new Binding(arguments, canBeDeleted: false, mutable, strict: false);
        var slotIndex = FindSlotIndex(KnownKeys.Arguments);
        if (slotIndex >= 0)
        {
            _slots![slotIndex] = binding;
            return;
        }

        _dictionary ??= new HybridDictionary<Binding>();
        _dictionary[KnownKeys.Arguments] = binding;
    }

    /// <summary>
    /// The fixed-slot arm of <see cref="InitializeParameters"/>, generic over where the argument
    /// values live. Reachable only from <see cref="Engine.FunctionDeclarationInstantiationFast{TArgs}"/>,
    /// whose <see cref="JintFunctionDefinition.State.CanUseFastFDI"/> gate guarantees fixed slots
    /// (so <see cref="DeclarativeEnvironment._slots"/> is non-null) and no duplicate parameter names.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void InitializeParametersFast<TArgs>(Key[] parameterNames, in TArgs arguments)
        where TArgs : struct, IArgumentSource
    {
        var slots = _slots!;
        for (var i = 0; i < parameterNames.Length; i++)
        {
            slots[i] = new Binding(arguments.At(i), canBeDeleted: false, mutable: true, strict: false);
        }
    }

    /// <summary>
    /// Gives each parameter whose argument is missing or <c>undefined</c> the value of its initializer, which is a constant.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal void ApplyConstantDefaults(JsValue?[] defaults)
    {
        var slots = _slots!;
        for (var i = 0; i < defaults.Length; i++)
        {
            if (defaults[i] is { } value && ReferenceEquals(slots[i].PeekValue, Undefined))
            {
                slots[i] = new Binding(value, canBeDeleted: false, mutable: true, strict: false);
            }
        }
    }
}
