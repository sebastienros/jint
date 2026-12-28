using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using Jint.Native;
using Jint.Native.Disposable;

namespace Jint.Runtime.Environments;

/// <summary>
/// Base implementation of an Environment Record
/// https://tc39.es/ecma262/#sec-environment-records
/// </summary>
[DebuggerTypeProxy(typeof(EnvironmentDebugView))]
internal abstract class Environment : JsValue
{
    protected internal readonly Engine _engine;
    protected internal Environment? _outerEnv;

    /// <summary>
    /// The names of the bindings in <see cref="DeclarativeEnvironment._slots"/>, in slot order; null for an environment
    /// without slots. The array is also the environment's <em>layout</em>: who creates the environment owns the array and
    /// gives the same one to every environment it creates, and nothing writes to it after it is built, so two
    /// environments with one array have the same names in the same slots. <see cref="SlotLocationCache"/> and
    /// <see cref="ScopePath"/> rely on that. A scope that needs other names takes a new array. Declared here, although only
    /// a <see cref="DeclarativeEnvironment"/> has slots, so that a read can compare it without a type test.
    /// </summary>
    internal Key[]? _slotNames;

    protected Environment(Engine engine) : base(InternalTypes.ObjectEnvironmentRecord)
    {
        _engine = engine;
    }

    /// <summary>
    /// Determines if an environment record has a binding for an identifier.
    /// </summary>
    /// <param name="name">The identifier of the binding</param>
    /// <returns><c>true</c> if it does and <c>false</c> if it does not.</returns>
    internal abstract bool HasBinding(Key name);

    internal abstract bool HasBinding(BindingName name);

    internal abstract bool TryGetBinding(BindingName name, bool strict, [NotNullWhen(true)] out JsValue? value);

    /// <summary>
    /// The <c>+=</c> lane's own read of its left operand. By default it is <see cref="TryGetBinding"/>, and the
    /// binding can never own a string. A function, block, catch or eval environment overrides it to read an owned
    /// string without ending its ownership, and reports that its bindings can own one.
    /// </summary>
    internal virtual bool TryGetBindingForAppend(BindingName name, bool strict, out JsValue? value, out bool ownsString, out bool canOwnStrings)
    {
        ownsString = false;
        canOwnStrings = false;
        return TryGetBinding(name, strict, out value);
    }

    /// <summary>
    /// Creates a new mutable binding in an environment record.
    /// </summary>
    /// <param name="name">The identifier of the binding.</param>
    /// <param name="canBeDeleted"><c>true</c> if the binding may be subsequently deleted.</param>
    internal abstract void CreateMutableBinding(Key name, bool canBeDeleted = false);

    /// <summary>
    /// Creates a new but uninitialized immutable binding in an environment record.
    /// </summary>
    /// <param name="name">The identifier of the binding.</param>
    /// <param name="strict"><c>false</c> if the binding may used before it's been initialized.</param>
    internal abstract void CreateImmutableBinding(Key name, bool strict = true);

    /// <summary>
    /// Set the value of an already existing but uninitialized binding in an Environment Record.
    /// </summary>
    /// <param name="name">The text of the bound name</param>
    /// <param name="value">The value for the binding.</param>
    /// <param name="hint">Disposal type hint</param>
    internal abstract void InitializeBinding(Key name, JsValue value, DisposeHint hint);

    /// <summary>
    /// Sets the value of an already existing mutable binding in an environment record.
    /// </summary>
    /// <param name="name">The identifier of the binding</param>
    /// <param name="value">The value of the binding.</param>
    /// <param name="strict">The identify strict mode references.</param>
    internal abstract void SetMutableBinding(Key name, JsValue value, bool strict);

    internal abstract void SetMutableBinding(BindingName name, JsValue value, bool strict);

    /// <summary>
    /// Returns the value of an already existing binding from an environment record.
    /// </summary>
    /// <param name="name">The identifier of the binding</param>
    /// <param name="strict">The identify strict mode references.</param>
    /// <return>The value of an already existing binding from an environment record.</return>
    internal abstract JsValue GetBindingValue(Key name, bool strict);

    /// <summary>
    /// Delete a binding from an environment record. The String value N is the text of the bound name If a binding for N exists, remove the binding and return true. If the binding exists but cannot be removed return false. If the binding does not exist return true.
    /// </summary>
    /// <param name="name">The identifier of the binding</param>
    /// <returns><true>true</true> if the deletion is successfull.</returns>
    internal abstract bool DeleteBinding(Key name);

    internal abstract bool HasThisBinding();

    internal abstract bool HasSuperBinding();

    internal abstract JsValue WithBaseObject();

    internal abstract bool HasBindings();

    /// <summary>
    /// Returns an array of all the defined binding names
    /// </summary>
    /// <returns>The array of all defined bindings</returns>
    internal abstract string[] GetAllBindingNames();

    public override object ToObject()
    {
        Throw.NotSupportedException();
        return null;
    }

    public override bool Equals(JsValue? other)
    {
        Throw.NotSupportedException();
        return false;
    }

    internal abstract JsValue GetThisBinding();

    internal JsValue? NewTarget { get; set; }

    internal virtual Completion DisposeResources(Completion c) => c;

    /// <summary>
    /// <see cref="DisposeResources(Completion)"/> for a caller that has already left the execution context whose
    /// resources these are, so the running realm is not the one a <c>SuppressedError</c> belongs to.
    /// </summary>
    internal virtual Completion DisposeResources(Completion c, Realm realm) => c;

    /// <summary>
    /// Fast bool check for whether this environment has any disposable resources to
    /// process. Lets callers skip allocating a continueWith closure when there's no
    /// dispose work to do — the dispose hot path on every async function/generator exit.
    /// </summary>
    internal virtual bool HasDisposeResources => false;

    /// <summary>
    /// Begin dispose via the state machine. Default returns Done immediately for
    /// environments that don't track disposable resources.
    /// </summary>
    internal virtual DisposeStepResult BeginDisposeResources(Completion c) => DisposeStepResult.Done(c);

    /// <summary>
    /// <see cref="BeginDisposeResources(Completion)"/> for a caller whose running realm is not the one that is
    /// disposing: the realm of the function, generator or module whose body has finished.
    /// </summary>
    internal virtual DisposeStepResult BeginDisposeResources(Completion c, Realm realm) => DisposeStepResult.Done(c);

    /// <summary>
    /// Continue dispose after an awaited promise settled. Must not be called on
    /// an environment that didn't return a Suspend from BeginDisposeResources.
    /// </summary>
    internal virtual DisposeStepResult ContinueDisposeResources(JsValue awaitResult, bool awaitThrew)
    {
        Throw.InvalidOperationException("ContinueDisposeResources called without a pending Suspend.");
        return default;
    }

    /// <summary>
    /// Helper to cache JsString/Key when environments use different lookups.
    /// </summary>
    [DebuggerDisplay("\"{Key.Name}\"")]
    internal sealed class BindingName
    {
        public readonly Key Key;
        public readonly JsString Value;

        /// <summary>
        /// The value every read of this name evaluates to without resolving it, or <see langword="null"/> when a
        /// read has to resolve. Set for the identifier <c>undefined</c> only: by the static analysis, for a program
        /// that cannot shadow the global one, on the instance the program's identifiers share; or at run time, on an
        /// instance one read site owns, by that site's <c>TryFoldUndefinedAtRunTime</c>, which the engine can undo
        /// (<see cref="Engine.InvalidateRuntimeUndefinedFolds"/>). See <see cref="SetFoldsToUndefined"/>.
        /// </summary>
        public JsValue? CalculatedValue { get; private set; }

        public BindingName(string value)
        {
            Key = (Key) value;
            Value = JsString.Create(value);
        }

        public BindingName(JsString value)
        {
            Key = (Key) value.ToString();
            Value = value;
        }

        /// <summary>
        /// Says whether reads of this name may be answered by the global <c>undefined</c>, which is non-writable and
        /// non-configurable (https://tc39.es/ecma262/#sec-undefined), so only a binding between the read and the
        /// global environment can give it another value. The analysis sets it while it has seen nothing in the
        /// program that could create one and clears it on the first thing that could, which is safe because every
        /// identifier node of one program shares this instance. A run-time fold sets it on an instance its read site
        /// owns and is registered with the engine, which clears it again when a binding of the name may have been
        /// added to an environment that already exists.
        /// </summary>
        internal void SetFoldsToUndefined(bool folds) => CalculatedValue = folds ? Undefined : null;
    }

    private sealed class EnvironmentDebugView
    {
        private readonly Environment _record;

        public EnvironmentDebugView(Environment record)
        {
            _record = record;
        }

        [DebuggerBrowsable(DebuggerBrowsableState.RootHidden)]
        public KeyValuePair<JsValue, JsValue>[] Entries
        {
            get
            {
                var bindingNames = _record.GetAllBindingNames();
                var bindings = new KeyValuePair<JsValue, JsValue>[bindingNames.Length];
                var i = 0;
                foreach (var key in bindingNames)
                {
                    bindings[i++] = new KeyValuePair<JsValue, JsValue>(key, _record.GetBindingValue(key, false));
                }
                return bindings;
            }
        }
    }
}
