using System.Runtime.CompilerServices;
using Jint.Collections;
using Jint.Native;
using Jint.Native.Function;
using Jint.Native.Iterator;
using Jint.Native.Object;
using Jint.Native.Promise;
using Jint.Runtime.Interpreter;
using Jint.Runtime.Interpreter.Expressions;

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
        _thisBindingStatus = functionObject._functionDefinition?.Function.Type is NodeType.ArrowFunctionExpression
            ? ThisBindingStatus.Lexical
            : ThisBindingStatus.Uninitialized;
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
                var parameterValue = arguments?.At((int) i, Undefined) ?? Undefined;
                _slots[i] = new Binding(parameterValue, canBeDeleted: false, mutable: true, strict: false);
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

    internal void AddFunctionParameters(EvaluationContext context, IFunction functionDeclaration, JsCallArguments arguments)
    {
        var empty = _dictionary is null || _dictionary.Count == 0;
        ref readonly var parameters = ref functionDeclaration.Params;
        var count = parameters.Count;
        for (var i = 0; i < count; i++)
        {
            SetFunctionParameter(context, parameters[i], arguments, i, empty);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void SetFunctionParameter(
        EvaluationContext context,
        Node? parameter,
        JsCallArguments arguments,
        int index,
        bool initiallyEmpty)
    {
        if (parameter is Identifier identifier)
        {
            var argument = arguments.At(index);
            SetItemSafely(identifier.Name, argument, initiallyEmpty);
        }
        else
        {
            SetFunctionParameterUnlikely(context, parameter, arguments, index, initiallyEmpty);
        }
    }

    private void SetFunctionParameterUnlikely(
        EvaluationContext context,
        Node? parameter,
        JsCallArguments arguments,
        int index,
        bool initiallyEmpty)
    {
        var argument = arguments.At(index);

        if (parameter is RestElement restElement)
        {
            HandleRestElementArray(context, restElement, arguments, index, initiallyEmpty);
        }
        else if (parameter is ArrayPattern arrayPattern)
        {
            HandleArrayPattern(context, initiallyEmpty, argument, arrayPattern);
        }
        else if (parameter is ObjectPattern objectPattern)
        {
            HandleObjectPattern(context, initiallyEmpty, argument, objectPattern);
        }
        else if (parameter is AssignmentPattern assignmentPattern)
        {
            HandleAssignmentPatternOrExpression(context, assignmentPattern.Left, assignmentPattern.Right, argument, initiallyEmpty);
        }
        else if (parameter is AssignmentExpression assignmentExpression)
        {
            HandleAssignmentPatternOrExpression(context, assignmentExpression.Left, assignmentExpression.Right, argument, initiallyEmpty);
        }
    }

    private void HandleObjectPattern(EvaluationContext context, bool initiallyEmpty, JsValue argument, ObjectPattern objectPattern)
    {
        if (argument.IsNullOrUndefined())
        {
            Throw.TypeError(_functionObject._realm, "Destructed parameter is null or undefined");
        }

        var argumentObject = TypeConverter.ToObject(_engine.Realm, argument);

        ref readonly var properties = ref objectPattern.Properties;
        var processedProperties = properties.Count > 0 && properties[properties.Count - 1] is RestElement
            ? new HashSet<JsValue>()
            : null;

        var jsValues = _engine._jsValueArrayPool.RentArray(1);
        foreach (var property in properties)
        {
            // Evaluate property access in the current execution context.
            // The VariableEnvironment has already been set up correctly for eval in FunctionDeclarationInstantiation.
            if (property is AssignmentProperty p)
            {
                var propertyName = p.GetKey(_engine);
                processedProperties?.Add(propertyName);
                jsValues[0] = argumentObject.Get(propertyName);
                SetFunctionParameter(context, p.Value, jsValues, 0, initiallyEmpty);
            }
            else
            {
                if (((RestElement) property).Argument is Identifier restIdentifier)
                {
                    // Shape-building target: CopyDataProperties adds flow through CreateDataProperty,
                    // interning the rest object's layout (or deopting on integer-like keys).
                    var rest = _engine.Realm.Intrinsics.Object.ConstructShapeBuilding();
                    argumentObject.CopyDataProperties(rest, processedProperties);
                    SetItemSafely(restIdentifier.Name, rest, initiallyEmpty);
                }
                else
                {
                    Throw.SyntaxError(_functionObject._realm, "Object rest parameter can only be objects");
                }
            }
        }

        _engine._jsValueArrayPool.ReturnArray(jsValues);
    }

    private void HandleArrayPattern(EvaluationContext context, bool initiallyEmpty, JsValue argument, ArrayPattern arrayPattern)
    {
        if (argument.IsNull())
        {
            Throw.TypeError(_functionObject._realm, "Destructed parameter is null");
        }

        // Read by index in place of the array's iterator while that is unobservable: the iterator is the original one, and
        // it would have no `return` for the pattern's IteratorClose to call (sebastienros/jint#4406). The first check
        // makes GetIterator's one @@iterator read; the second is asked after it, since a getter can add a `return`, and
        // GetIterator then takes what the read found (sebastienros/jint#4426). Until a script touches a built-in
        // iterator chain, one load of the engine's flag answers the second question.
        JsValue? iteratorMethod = null;
        if (argument is JsArray array
            && array.HasOriginalIterator(out iteratorMethod)
            && (!_engine._builtinIteratorChainMayHaveReturn || array.OriginalIteratorInheritsNoReturnMethod))
        {
            BindArrayPatternFromArray(context, initiallyEmpty, arrayPattern, array);
            return;
        }

        if (!argument.TryGetIteratorFromRead(_functionObject._realm, iteratorMethod, out var iterator))
        {
            Throw.TypeError(context.Engine.Realm, "object is not iterable");
        }

        BindArrayPatternFromIterator(context, initiallyEmpty, arrayPattern, new IteratorRecord(iterator));
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-runtime-semantics-iteratorbindinginitialization for a parameter's array pattern over
    /// an array whose iterator would be the built-in one, read by index in its place. Each element makes the step
    /// %ArrayIteratorPrototype%.next would (https://tc39.es/ecma262/#sec-createarrayiterator): read the length, then
    /// get the element at the next index, through a hole to the prototype chain, or find the iterator done, which it
    /// then stays. An element steps only once the one before it has bound, so an initializer that pushes or pops is
    /// seen by the steps after it, and nothing past the last element is read. Jint copied the whole array before
    /// binding, which ran every getter past the pattern and bound against the length from before any initializer ran.
    /// </summary>
    private void BindArrayPatternFromArray(EvaluationContext context, bool initiallyEmpty, ArrayPattern arrayPattern, JsArray array)
    {
        ref readonly var elements = ref arrayPattern.Elements;
        uint position = 0;
        var done = false;
        for (var i = 0; i < elements.Count; i++)
        {
            var element = elements[i];
            if (element is RestElement restElement)
            {
                // The rest element is the last one, and takes every step left: none, once the iterator is done.
                var rest = DestructuringPatternAssignmentExpression.CollectRestFromArray(_engine, array, position, done);
                BindRestElement(context, restElement, rest, initiallyEmpty);
                return;
            }

            var value = Undefined;
            if (!done)
            {
                if (position < array.GetLength())
                {
                    value = array.GetElement(position);
                    position++;
                }
                else
                {
                    done = true;
                }
            }

            // An elision makes its step and binds nothing.
            if (element is Identifier identifier)
            {
                SetItemSafely(identifier.Name, value, initiallyEmpty);
            }
            else if (element is not null)
            {
                BindPatternElement(context, element, value, initiallyEmpty);
            }
        }
    }

    /// <summary>
    /// Binds an element of an array pattern that is a nested pattern or has an initializer to the value its step
    /// produced: what <see cref="SetFunctionParameterUnlikely"/> does for one, without an argument list to read it from.
    /// </summary>
    private void BindPatternElement(EvaluationContext context, Node element, JsValue value, bool initiallyEmpty)
    {
        if (element is ArrayPattern arrayPattern)
        {
            HandleArrayPattern(context, initiallyEmpty, value, arrayPattern);
        }
        else if (element is ObjectPattern objectPattern)
        {
            HandleObjectPattern(context, initiallyEmpty, value, objectPattern);
        }
        else if (element is AssignmentPattern assignmentPattern)
        {
            HandleAssignmentPatternOrExpression(context, assignmentPattern.Left, assignmentPattern.Right, value, initiallyEmpty);
        }
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-runtime-semantics-iteratorbindinginitialization for a parameter's array pattern over
    /// an iterator: each element steps the iterator, unless an earlier step found it done, and only then evaluates its
    /// initializer and binds, and a rest element takes every value left. Once the elements are bound, the pattern closes
    /// an iterator that is not done (https://tc39.es/ecma262/#sec-runtime-semantics-bindinginitialization), and an
    /// element that throws closes it with that throw. Jint used to step every element first and close before any
    /// initializer ran, and to close an iterator the elements had run out, which called a `return` it must not
    /// (sebastienros/jint#4406). A parameter list cannot suspend, so nothing here is resumed.
    /// </summary>
    private void BindArrayPatternFromIterator(EvaluationContext context, bool initiallyEmpty, ArrayPattern arrayPattern, IteratorRecord iterator)
    {
        var value = new JsValue[1];
        Exception? interruption = null;
        try
        {
            ref readonly var elements = ref arrayPattern.Elements;
            for (var i = 0; i < elements.Count; i++)
            {
                var element = elements[i];
                if (element is RestElement restElement)
                {
                    var rest = _engine.Realm.Intrinsics.Array.ArrayCreate(0);
                    uint count = 0;
                    while (!iterator.Done && iterator.TryIteratorStepValue(out var next))
                    {
                        rest.SetIndexValue(count++, next, updateLength: false);
                    }

                    rest.SetLength(count);
                    BindRestElement(context, restElement, rest, initiallyEmpty);
                    continue;
                }

                if (element is null)
                {
                    // An elision steps too, and binds nothing: IteratorStep, which never reads the result's `value`
                    // (https://tc39.es/ecma262/#sec-runtime-semantics-iteratordestructuringassignmentevaluation).
                    if (!iterator.Done)
                    {
                        iterator.TryIteratorStepWithoutValue();
                    }

                    continue;
                }

                value[0] = !iterator.Done && iterator.TryIteratorStepValue(out var stepped) ? stepped : Undefined;
                SetFunctionParameter(context, element, value, 0, initiallyEmpty);
            }

            iterator.CloseIfNotDone(CompletionType.Normal, interruption: null);
        }
        catch (Exception e) when (Interruption.Note(e, out interruption))
        {
            throw;
        }
        finally
        {
            // A step that threw left the record done, and is not closed.
            iterator.CloseIfNotDone(CompletionType.Throw, interruption);
        }
    }

    private void BindRestElement(EvaluationContext context, RestElement restElement, JsArray rest, bool initiallyEmpty)
    {
        if (restElement.Argument is Identifier restIdentifier)
        {
            SetItemSafely(restIdentifier.Name, rest, initiallyEmpty);
        }
        else if (restElement.Argument is DestructuringPattern pattern)
        {
            SetFunctionParameter(context, pattern, [rest], 0, initiallyEmpty);
        }
        else
        {
            Throw.SyntaxError(_functionObject._realm, "Rest parameters can only be identifiers or arrays");
        }
    }

    private void HandleRestElementArray(
        EvaluationContext context,
        RestElement restElement,
        JsCallArguments arguments,
        int index,
        bool initiallyEmpty)
    {
        // index + 1 == parameters.count because rest is last
        int restCount = arguments.Length - (index + 1) + 1;
        uint count = restCount > 0 ? (uint) restCount : 0;

        uint targetIndex = 0;
        var rest = new JsValue[count];
        for (var argIndex = index; argIndex < arguments.Length; ++argIndex)
        {
            rest[targetIndex++] = arguments[argIndex];
        }

        var array = new JsArray(_engine, rest);
        if (restElement.Argument is Identifier restIdentifier)
        {
            SetItemSafely(restIdentifier.Name, array, initiallyEmpty);
        }
        else if (restElement.Argument is DestructuringPattern pattern)
        {
            SetFunctionParameter(context, pattern, [array], 0, initiallyEmpty);
        }
        else
        {
            Throw.SyntaxError(_functionObject._realm, "Rest parameters can only be identifiers or arrays");
        }
    }

    private void HandleAssignmentPatternOrExpression(
        EvaluationContext context,
        Node left,
        Node right,
        JsValue argument,
        bool initiallyEmpty)
    {
        if (argument.IsUndefined())
        {
            var expression = (Expression) right;
            var jintExpression = JintExpression.Build(expression);

            // Evaluate the default expression in the current execution context.
            // The VariableEnvironment has already been set up correctly for eval in FunctionDeclarationInstantiation.
            // The LexicalEnvironment is the function environment (funcEnv) which contains parameter bindings.
            // This allows EvalDeclarationInstantiation to detect conflicts between eval'd vars and parameters.
            //
            // Note: Closures created during parameter evaluation will capture the function environment,
            // and eval'd vars go to varEnv. For closures in parameters to see eval'd vars, they need
            // to look up through the environment chain: funcEnv -> varEnv -> outer.
            // But since varEnv's outer is funcEnv, not the other way around, this doesn't work by default.
            // The spec's handling of this is complex; we prioritize the SyntaxError detection.
            argument = left is Identifier idLeft && right.IsAnonymousFunctionDefinition()
                ? jintExpression.EvaluateNamed(context, idLeft.Name)
                : jintExpression.GetValue(context);
        }

        SetFunctionParameter(context, left, [argument], 0, initiallyEmpty);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void SetItemSafely(Key name, JsValue argument, bool initiallyEmpty)
    {
        if (initiallyEmpty)
        {
            _dictionary ??= new HybridDictionary<Binding>();
            _dictionary[name] = new Binding(argument, canBeDeleted: false, mutable: true, strict: false);
        }
        else
        {
            SetItemCheckExisting(name, argument);
        }
    }

    private void SetItemCheckExisting(Key name, JsValue argument)
    {
        _dictionary ??= new HybridDictionary<Binding>();
        if (!_dictionary.TryGetValue(name, out var existing))
        {
            _dictionary[name] = new Binding(argument, canBeDeleted: false, mutable: true, strict: false);
        }
        else
        {
            if (existing.Mutable)
            {
                _dictionary[name] = existing.ChangeValue(argument);
            }
            else
            {
                Throw.TypeError(_functionObject._realm, "Can't update the value of an immutable binding.");
            }
        }
    }
}
