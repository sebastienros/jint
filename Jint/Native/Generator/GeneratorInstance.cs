using System.Runtime.InteropServices;
using Jint.Native.Iterator;
using Jint.Native.Object;
using Jint.Runtime;
using Jint.Runtime.Environments;
using Jint.Runtime.Interpreter;

namespace Jint.Native.Generator;

/// <summary>
/// What one resumption of a generator answered: <paramref name="Value"/> and <paramref name="Done"/>, of which
/// <c>next</c> makes a result object and a consumer that steps the generator itself does not.
/// </summary>
/// <param name="Value">The value yielded or returned.</param>
/// <param name="Done">Whether the generator has completed.</param>
/// <param name="DelegateResult">
/// The result object of the iterator that a <c>yield*</c> delegates to. It takes the place of the other two, and nothing
/// has read its <c>done</c> or its <c>value</c> for the consumer yet.
/// </param>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct GeneratorStep(JsValue Value, bool Done, ObjectInstance? DelegateResult = null)
{
    /// <summary>
    /// The object that <c>next</c>, <c>return</c> and <c>throw</c> answer.
    /// </summary>
    internal ObjectInstance ToResult(Engine engine) => DelegateResult ?? new IteratorResult(engine, Value, JsBoolean.Create(Done));
}

/// <summary>
/// https://tc39.es/ecma262/#sec-properties-of-generator-instances
/// </summary>
internal sealed class GeneratorInstance : ObjectInstance, ISuspendable
{
    internal GeneratorState _generatorState;
    private ExecutionContext _generatorContext;
#pragma warning disable CS0649 // Field is never assigned to, and will always have its default value
    private readonly JsValue? _generatorBrand;
#pragma warning restore CS0649 // Field is never assigned to, and will always have its default value
    private JintStatementList _generatorBody = null!;

    public JsValue? _nextValue;
    public JsValue? _error;

    /// <summary>
    /// Tracks whether we are resuming from a suspended yield (vs first call from SuspendedStart).
    /// When true, the first yield expression encountered should return _nextValue instead of yielding.
    /// </summary>
    internal bool _isResuming;

    /// <summary>
    /// Stores the value that was yielded when the generator suspended.
    /// This is needed because the statement containing the yield might have a different completion value
    /// (e.g., variable declarations return Empty, not the yielded value).
    /// </summary>
    internal JsValue? _suspendedValue;

    /// <summary>
    /// The yield expression node we suspended at. Used for node-based yield tracking
    /// which works correctly for both loops (same node) and multi-yield expressions (different nodes).
    /// </summary>
    internal object? _lastYieldNode;

    /// <summary>
    /// The iterator we're delegating to during yield* evaluation.
    /// When this is non-null, we're in the middle of yield* delegation.
    /// </summary>
    internal IteratorInstance? _delegatingIterator;

    /// <summary>
    /// The [[NextMethod]] of <see cref="_delegatingIterator"/>, the record yield* delegates to, which every step of the
    /// delegation calls and nothing reads again. <see langword="null"/> when the record holds no callable: one Jint steps
    /// natively, whose step is <see cref="IteratorInstance.CallNextMethod"/>, or one whose <c>next</c> could not be
    /// called, which that method rejects with a <c>TypeError</c> (sebastienros/jint#4424).
    /// </summary>
    internal ICallable? _delegatingNextMethod;

    /// <summary>
    /// The yield* expression we're delegating from.
    /// </summary>
    internal object? _delegatingYieldNode;

    /// <summary>
    /// The type of completion we received when resuming during yield* delegation.
    /// </summary>
    internal CompletionType _delegationResumeType;

    /// <summary>
    /// When yield* suspends, stores the inner iterator's result object directly.
    /// This allows us to pass through the exact result (including its 'done' property state)
    /// instead of creating a new result with done: false.
    /// </summary>
    internal ObjectInstance? _delegationInnerResult;

    /// <summary>
    /// Signals that generator.return() was called and execution should complete
    /// after running finally blocks. Aligns with spec's Return completion handling
    /// in GeneratorResumeAbrupt.
    /// </summary>
    internal bool _returnRequested;

    /// <summary>
    /// The completion type used when resuming via GeneratorResumeAbrupt.
    /// Used by yield expressions to know if they should trigger an early return.
    /// </summary>
    internal CompletionType _resumeCompletionType;

    /// <summary>
    /// Tracks which try statement's finally block we're currently inside.
    /// Used to properly restore pending completion after finally completes.
    /// </summary>
    internal object? _currentFinallyStatement;

    public SuspendDataDictionary Data { get; } = new();

    // ISuspendable implementation
    bool ISuspendable.IsSuspended => _generatorState == GeneratorState.SuspendedYield;

    bool ISuspendable.IsResuming
    {
        get => _isResuming;
        set => _isResuming = value;
    }

    JsValue? ISuspendable.SuspendedValue => _suspendedValue;

    // A yield* delegation suspends AT the yield* expression, and its node is kept in
    // _delegatingYieldNode rather than in _lastYieldNode: JintYieldExpression selects its delegation
    // branch on the first field and its plain-yield branch on the second, so the two cannot share a
    // slot. Only _lastYieldNode used to be published here, which made a resume taken in the middle
    // of a delegation look to every resume-aware statement -- JintWhileStatement, JintForStatement,
    // JintDoWhileStatement, JintIfStatement, JintSwitchStatement, JintTryStatement -- like a resume
    // that had suspended nowhere. Each of them then re-ran its own test, and a test the delegated
    // iteration had already falsified sent the generator down the other branch, abandoning the rest
    // of the iteration it was actually in the middle of. The fallback cannot answer with a stale
    // node: _lastYieldNode is cleared the moment the yield it names is resumed, so it is null for
    // the whole time a delegation is in flight, and _delegatingYieldNode is cleared when the
    // delegation ends.
    object? ISuspendable.LastSuspensionNode => _lastYieldNode ?? _delegatingYieldNode;

    bool ISuspendable.ReturnRequested => _returnRequested;

    object? ISuspendable.CurrentFinallyStatement
    {
        get => _currentFinallyStatement;
        set => _currentFinallyStatement = value;
    }

    public GeneratorInstance(Engine engine) : base(engine)
    {
    }

    /// <summary>
    /// Forgets the yield* delegation the generator was running, which has ended: the delegate is done, or the delegation
    /// ended abruptly. Nothing may resume into it, and a later evaluation of the same yield* calls GetIterator afresh
    /// (https://tc39.es/ecma262/#sec-generator-function-definitions-runtime-semantics-evaluation, sebastienros/jint#4440).
    /// </summary>
    internal void EndDelegation()
    {
        _delegatingIterator = null;
        _delegatingNextMethod = null;
        _delegatingYieldNode = null;
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-generatorstart
    /// </summary>
    public JsValue GeneratorStart(JintStatementList generatorBody)
    {
        var genContext = _engine.UpdateGenerator(this);
        _generatorBody = generatorBody;

        _generatorContext = genContext;
        _generatorState = GeneratorState.SuspendedStart;

        return Undefined;
    }

    /// <summary>
    /// Whether <paramref name="next"/> is the built-in <c>next</c> of the realm this generator was made in, so that a
    /// call to it does nothing but <see cref="GeneratorResume"/>.
    /// </summary>
    internal bool IsOriginalNext(ICallable? next)
        => next is not null
           && ReferenceEquals(next, _generatorContext.Realm.Intrinsics.GeneratorFunction.PrototypeObject.PrototypeObject._originalNextFunction);

    /// <summary>
    /// https://tc39.es/ecma262/#sec-generatorresume
    /// </summary>
    /// <remarks>
    /// The body may resume another generator, and script can chain them to any depth without a call of a script function,
    /// so each resumption asks for stack. It does so before anything of the generator changes.
    /// </remarks>
    public GeneratorStep GeneratorResume(JsValue value, JsValue? generatorBrand)
    {
        _engine._stackGuard.EnsureNativeStackHeadroom();

        var state = GeneratorValidate(generatorBrand);
        if (state == GeneratorState.Completed)
        {
            return new GeneratorStep(Undefined, Done: true);
        }

        var genContext = _generatorContext;

        _nextValue = value;

        // A next() is a normal completion. Every resumption states its own type: one left over from a return() or
        // throw() that a yield* delegation or a destructuring pattern consumed without reaching a yield would
        // otherwise make the next yield resumed this way take the value as a return or a throw.
        _resumeCompletionType = CompletionType.Normal;

        // Track if we're resuming from a yield (vs first call from SuspendedStart)
        // When resuming from SuspendedYield, the first yield encountered should return _nextValue
        _isResuming = (state == GeneratorState.SuspendedYield);

        // Clear the suspended value from previous suspension
        _suspendedValue = null;

        return ResumeExecution(in genContext, _engine._evaluationContext);
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-generatorresumeabrupt
    /// </summary>
    /// <remarks>Asks for stack as <see cref="GeneratorResume"/> does.</remarks>
    public GeneratorStep GeneratorResumeAbrupt(in Completion abruptCompletion, JsValue? generatorBrand)
    {
        _engine._stackGuard.EnsureNativeStackHeadroom();

        var state = GeneratorValidate(generatorBrand);
        if (state == GeneratorState.SuspendedStart)
        {
            _generatorState = GeneratorState.Completed;
            state = GeneratorState.Completed;
        }

        if (state == GeneratorState.Completed)
        {
            if (abruptCompletion.Type == CompletionType.Return)
            {
                return new GeneratorStep(abruptCompletion.Value, Done: true);
            }

            Throw.JavaScriptException(_engine, abruptCompletion.Value, in AstExtensions.DefaultLocation);
        }

        var genContext = _generatorContext;

        // Store the value for resumption
        _nextValue = abruptCompletion.Value;
        _isResuming = true;

        // Track the completion type for the yield expression to handle
        _resumeCompletionType = abruptCompletion.Type;

        // If we're in a delegation, set the resume type so the delegation loop handles it
        if (_delegatingIterator is not null)
        {
            _delegationResumeType = abruptCompletion.Type;
        }
        // For Throw/Return completion: resume execution so try-catch/try-finally can handle properly
        // The exception will be thrown at the yield point by JintYieldExpression

        // Clear the suspended value from previous suspension
        _suspendedValue = null;

        return ResumeExecution(in genContext, _engine._evaluationContext);
    }

    private GeneratorStep ResumeExecution(in ExecutionContext genContext, EvaluationContext context)
    {
        _generatorState = GeneratorState.Executing;
        _engine.EnterExecutionContext(in genContext);

        Completion result;
        try
        {
            result = _generatorBody.Execute(context);
        }
        finally
        {
            // a raw constraint exception (TimeoutException, ExecutionCanceledException) thrown inside
            // the body must not skip the pop: the execution-context depth gates the host-boundary
            // constraint checks, and a leaked frame would satisfy the gate forever
            _engine.LeaveExecutionContext();
        }

        // https://tc39.es/ecma262/#sec-generatorstart step 4.i-j
        // Dispose resources when generator body completes (not when yielding)
        if (_generatorState != GeneratorState.SuspendedYield)
        {
            // The generator's context has been left, so the running realm is its caller's: name the generator's.
            result = genContext.LexicalEnvironment.DisposeResources(result, genContext.Realm);
        }

        if (result.Type == CompletionType.Throw)
        {
            _generatorState = GeneratorState.Completed;
            Throw.JavaScriptException(_engine, result.Value, in result);
        }

        if (result.Type == CompletionType.Return)
        {
            if (_generatorState == GeneratorState.SuspendedYield)
            {
                // For yield* delegation, return the inner iterator's result directly
                // to preserve its exact 'done' property state (including undefined)
                var delegateResult = _delegationInnerResult;
                _delegationInnerResult = null;
                return new GeneratorStep(result.Value ?? Undefined, Done: false, delegateResult);
            }

            _generatorState = GeneratorState.Completed;
            return new GeneratorStep(result.Value ?? Undefined, Done: true);
        }

        // Per spec 25.4.3.4 step 13.a: normal completion becomes return undefined
        _generatorState = GeneratorState.Completed;
        return new GeneratorStep(Undefined, Done: true);
    }

    private GeneratorState GeneratorValidate(JsValue? generatorBrand)
    {
        if (!ReferenceEquals(generatorBrand, _generatorBrand))
        {
            Throw.TypeError(_engine.Realm, "Generator brand differs from attached brand");
        }

        if (_generatorState == GeneratorState.Executing)
        {
            Throw.TypeError(_engine.Realm, "Generator state was unexpectedly executing");
        }

        return _generatorState;
    }
}
