using Jint.Native;
using Jint.Native.Object;

namespace Jint.Runtime.Modules;

/// <summary>
/// An import in progress, handed back by <c>Engine.Modules.StartImport</c>. The engine makes progress on it
/// only when it is given turns, so a host with a thread it must not block — a game loop, a UI thread — drives
/// it by calling <c>engine.Tasks.ProcessTasks()</c> and watching <see cref="IsCompleted"/>.
/// </summary>
/// <example>
/// <code>
/// // once
/// _import = engine.Modules.StartImport("./main.js");
///
/// // every frame
/// engine.Tasks.ProcessTasks();
/// if (_import.IsCompleted)
/// {
///     var ns = _import.GetResult();   // throws PromiseRejectedException if the load or evaluation failed
///     _import = null;
/// }
/// </code>
/// </example>
public sealed class ModuleImportOperation
{
    private readonly Engine _engine;

    /// <summary>
    /// The evaluation cycle the import was started in. Once the engine has moved past it, no turn of the
    /// event loop can finish this import; see <see cref="ObserveAbandonment"/>.
    /// </summary>
    private readonly int _generation;

    private bool _completed;
    private bool _faulted;
    private ObjectInstance? _namespace;
    private JsValue? _error;

    internal ModuleImportOperation(Engine engine, JsValue promise)
    {
        _engine = engine;
        _generation = engine.EventLoopGeneration;
        Promise = promise;
    }

    /// <summary>
    /// The promise the import settles into — the same value a dynamic <c>import()</c> in script would produce.
    /// Useful for handing the import to script; a host tracking it from .NET wants <see cref="IsCompleted"/>.
    /// </summary>
    /// <remarks>
    /// An import the engine abandoned (see <see cref="IsCompleted"/>) fails the operation but leaves this promise
    /// pending: the load that would settle it was dropped.
    /// </remarks>
    public JsValue Promise { get; }

    /// <summary>
    /// Whether the import has finished, successfully or not. Becomes true during a turn of the event loop, so
    /// it is only ever worth re-reading after the engine has been given one.
    /// </summary>
    /// <remarks>
    /// An import can also end without a turn: <c>Engine.Advanced.RestoreGlobalSnapshot</c>, and script that exceeds
    /// <c>LimitMemory</c>, end the evaluation cycle the import was started in, and a load dropped that way can never
    /// settle into the engine again. Such an import is reported here as completed and <see cref="IsFaulted"/>, so a
    /// host polling this cannot poll forever. Starting the import again works: it fetches what had not loaded, and runs
    /// a module that had not finished from its beginning.
    /// </remarks>
    public bool IsCompleted
    {
        get
        {
            using var ownership = _engine.EnterHostCall();
            ObserveAbandonment();
            return _completed;
        }
    }

    /// <summary>Whether the import finished by failing.</summary>
    public bool IsFaulted
    {
        get
        {
            using var ownership = _engine.EnterHostCall();
            ObserveAbandonment();
            return _faulted;
        }
    }

    /// <summary>The imported module's namespace once the import has succeeded, otherwise null.</summary>
    public ObjectInstance? Namespace
    {
        get
        {
            using var ownership = _engine.EnterHostCall();
            ObserveAbandonment();
            return _namespace;
        }
    }

    /// <summary>
    /// The error the import failed with once it has failed, otherwise null. A loading failure reported by the
    /// module loader and a module body that threw both arrive here.
    /// </summary>
    public JsValue? Error
    {
        get
        {
            using var ownership = _engine.EnterHostCall();
            ObserveAbandonment();
            return _error;
        }
    }

    /// <summary>
    /// The imported module's namespace.
    /// </summary>
    /// <exception cref="InvalidOperationException">The import has not finished yet.</exception>
    /// <exception cref="PromiseRejectedException">The import failed.</exception>
    public ObjectInstance GetResult()
    {
        using var ownership = _engine.EnterHostCall();
        if (!IsCompleted)
        {
            Throw.InvalidOperationException("The module import has not completed. Give the engine turns with engine.Tasks.ProcessTasks() until IsCompleted is true, or await Engine.Modules.ImportAsync instead.");
        }

        if (IsFaulted)
        {
            throw new PromiseRejectedException(_error!);
        }

        return _namespace!;
    }

    /// <summary>
    /// Fails an import whose evaluation cycle has ended, see <see cref="Engine.DescribeAbandonment"/>.
    /// </summary>
    private void ObserveAbandonment()
    {
        if (!_completed && _engine.DescribeAbandonment(
                _generation,
                "The module import",
                onRetirement: "Start the import on another engine.",
                onCycleEnd: "Start the import again.") is { } message)
        {
            Fail(_engine.Realm.Intrinsics.Error.Construct(message));
        }
    }

    internal void Fulfil(JsValue value)
    {
        if (_completed)
        {
            return;
        }

        _namespace = value as ObjectInstance;
        _completed = true;
    }

    internal void Fail(JsValue error)
    {
        if (_completed)
        {
            return;
        }

        _faulted = true;
        _error = error;
        _completed = true;
    }
}
