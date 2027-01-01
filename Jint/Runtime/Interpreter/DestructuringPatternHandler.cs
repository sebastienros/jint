using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Jint.Native;
using Jint.Native.Object;
using Jint.Runtime.Environments;
using Jint.Runtime.Interpreter.Expressions;
using Environment = Jint.Runtime.Environments.Environment;

namespace Jint.Runtime.Interpreter;

/// <summary>
/// The handler of a destructuring pattern, for every construct that has one: assignments, declarations, parameters,
/// <c>catch</c> and the heads of <c>for-in</c> and <c>for-of</c>.
/// </summary>
/// <remarks>
/// <para>
/// The steps are those of DestructuringAssignmentEvaluation
/// (https://tc39.es/ecma262/#sec-runtime-semantics-destructuringassignmentevaluation) and BindingInitialization
/// (https://tc39.es/ecma262/#sec-runtime-semantics-bindinginitialization). The two differ only in what a name is: with an
/// environment the pattern initializes its bindings there, and without one it assigns to what the name resolves to.
/// </para>
/// <para>
/// A pattern with an <c>await</c> or a <c>yield</c> of the enclosing frame in it (<see cref="SuspensionPoints"/>) parks
/// where it is when that suspends: the element, what the element had already produced, and the iterator or the source
/// object (<see cref="DestructuringSuspendData"/>). The resume goes on there, so each element steps the iterator once and
/// each property is read once (sebastienros/jint#4313). The state is parked under this handler and not kept in it, because
/// other activations run the same one.
/// </para>
/// </remarks>
internal abstract class DestructuringPatternHandler
{
    private protected DestructuringPatternHandler(DestructuringPattern pattern, bool isParameter)
    {
        MaySuspend = SuspensionPoints.MaySuspend(pattern);
        IsParameter = isParameter;
    }

    /// <summary>
    /// Whether the pattern can suspend the frame it runs in: in a default, a computed key, a member target or a nested
    /// pattern.
    /// </summary>
    internal bool MaySuspend { get; }

    /// <summary>
    /// Whether the pattern is part of a parameter list, whose errors have a wording of their own.
    /// </summary>
    private protected bool IsParameter { get; }

    internal static DestructuringPatternHandler Build(DestructuringPattern pattern, bool isParameter = false)
    {
        using var nesting = SyntaxNesting.Enter();

        return pattern is ArrayPattern arrayPattern
            ? new ArrayPatternHandler(arrayPattern, isParameter)
            : new ObjectPatternHandler((ObjectPattern) pattern, isParameter);
    }

    /// <summary>
    /// Destructures <paramref name="argument"/>: initializes the names of the pattern in <paramref name="environment"/>, or
    /// assigns to them when that is <see langword="null"/>. Goes on where it stopped when the frame resumes inside the
    /// pattern. A caller whose pattern <see cref="MaySuspend"/> asks whether the frame is suspended afterwards.
    /// </summary>
    internal abstract void Bind(EvaluationContext context, JsValue argument, Environment? environment);

    /// <summary>
    /// The value the pattern was destructuring when its frame suspended inside it, if this is the resume of that frame. The
    /// construct that evaluated the value takes it from here instead of evaluating it again, and hands it to
    /// <see cref="Bind"/>.
    /// </summary>
    internal bool TryGetResumedArgument(EvaluationContext context, [NotNullWhen(true)] out JsValue? argument)
    {
        if (MaySuspend
            && context.Engine.ExecutionContext.Suspendable is { IsResuming: true } suspendable
            && suspendable.Data.TryGet(this, out DestructuringSuspendData? data))
        {
            argument = data!.Argument;
            return true;
        }

        argument = null;
        return false;
    }

    private protected bool TryTakeParked(Engine engine, [NotNullWhen(true)] out DestructuringSuspendData? parked)
    {
        if (MaySuspend && engine.ExecutionContext.Suspendable is { IsResuming: true } suspendable)
        {
            return suspendable.Data.TryTake(this, out parked);
        }

        parked = null;
        return false;
    }

    /// <summary>
    /// The entry for the element that has suspended. <see cref="TryResolveTarget"/> and <see cref="TryBindElement"/> write
    /// what the element had finished, and <see cref="Bind"/> where the pattern was. What suspended is never parked itself: it is
    /// evaluated again on the resume, and its own handler knows how far it got.
    /// </summary>
    private protected DestructuringSuspendData Park(Engine engine)
        => engine.ExecutionContext.Suspendable!.Data.GetOrCreate<DestructuringSuspendData>(this);

    /// <summary>
    /// Resolves where the element writes to, which comes before the value is read or stepped: that and the initializer can
    /// run script that adds or deletes a binding. There is nothing to resolve for a nested pattern and for a name that is
    /// initialized. Answers <see langword="false"/> when the frame suspended.
    /// </summary>
    private protected bool TryResolveTarget(
        EvaluationContext context,
        PatternElement element,
        Environment? environment,
        DestructuringSuspendData? resumed,
        out PatternTarget target)
    {
        target = default;
        if (element.Nested is not null)
        {
            return true;
        }

        if (element.Name is not null)
        {
            if (environment is null)
            {
                target = resumed is { PendingTarget.IsResolved: true } ? resumed.PendingTarget : element.ResolveName(context.Engine);
            }

            return true;
        }

        if (resumed is { PendingTarget.IsResolved: true })
        {
            target = resumed.PendingTarget;
            return true;
        }

        var engine = context.Engine;
        var result = element.Member!.Evaluate(context);
        if (MaySuspend && context.IsSuspended())
        {
            // The suspension's placeholder, which is no reference to write through.
            engine._referencePool.Return(result as Reference);
            return false;
        }

        if (result is not Reference reference)
        {
            Throw.ReferenceError(engine.Realm, "invalid reference");
            return false;
        }

        reference.AssertValid(engine.Realm);
        target = new PatternTarget(reference);
        return true;
    }

    /// <summary>
    /// Runs the initializer for an undefined <paramref name="value"/>, and then destructures the value further or writes it.
    /// Answers <see langword="false"/> when the frame suspended.
    /// </summary>
    private protected bool TryBindElement(
        EvaluationContext context,
        PatternElement element,
        in PatternTarget target,
        JsValue value,
        DestructuringSuspendData? resumed,
        Environment? environment)
    {
        if (element.HasDefault && value.IsUndefined() && resumed is not { PendingValueIsFinal: true })
        {
            value = element.EvaluateDefault(context);
            if (MaySuspend && context.IsSuspended())
            {
                var data = Park(context.Engine);
                data.PendingValue = JsValue.Undefined;
                data.PendingTarget = target;
                return false;
            }
        }

        element.Bind(context, in target, value, environment);
        if (MaySuspend && element.Nested is not null && context.IsSuspended())
        {
            var data = Park(context.Engine);
            data.PendingValue = value;
            data.PendingValueIsFinal = true;
            return false;
        }

        return true;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private protected void ThrowNullish(Realm realm, JsValue argument)
    {
        if (!IsParameter)
        {
            TypeConverter.ToObject(realm, argument);
        }

        if (this is ObjectPatternHandler)
        {
            Throw.TypeError(realm, "Destructed parameter is null or undefined");
        }

        if (argument.IsNull())
        {
            Throw.TypeError(realm, "Destructed parameter is null");
        }

        TypeConverter.ToObject(realm, argument);
    }
}

/// <summary>
/// The handler of an object pattern: PropertyDestructuringAssignmentEvaluation
/// (https://tc39.es/ecma262/#sec-runtime-semantics-propertydestructuringassignmentevaluation) and
/// RestDestructuringAssignmentEvaluation
/// (https://tc39.es/ecma262/#sec-runtime-semantics-restdestructuringassignmentevaluation), or for a declaration
/// PropertyBindingInitialization
/// (https://tc39.es/ecma262/#sec-destructuring-binding-patterns-runtime-semantics-propertybindinginitialization).
/// </summary>
internal sealed class ObjectPatternHandler : DestructuringPatternHandler
{
    private readonly PatternElement[] _properties;
    private readonly bool _hasRest;

    internal ObjectPatternHandler(ObjectPattern pattern, bool isParameter) : base(pattern, isParameter)
    {
        ref readonly var properties = ref pattern.Properties;
        _properties = new PatternElement[properties.Count];
        for (var i = 0; i < _properties.Length; i++)
        {
            var property = properties[i] as AssignmentProperty;
            _properties[i] = new PatternElement(property?.Value ?? properties[i], property, isParameter);
        }

        _hasRest = _properties.Length > 0 && _properties[_properties.Length - 1].IsRest;
    }

    internal override void Bind(EvaluationContext context, JsValue argument, Environment? environment)
    {
        var engine = context.Engine;
        ObjectInstance source;
        HashSet<JsValue>? processedProperties = null;
        var i = 0;

        if (TryTakeParked(engine, out var resumed))
        {
            source = resumed.Source!;
            processedProperties = resumed.ProcessedProperties;
            i = resumed.Index;
        }
        else
        {
            if (argument.IsNullOrUndefined())
            {
                ThrowNullish(engine.Realm, argument);
            }

            source = TypeConverter.ToObject(engine.Realm, argument);
            if (_hasRest)
            {
                processedProperties = [];
            }
        }

        var properties = _properties;
        for (; (uint) i < (uint) properties.Length; i++)
        {
            var property = properties[i];
            if (property.IsPlain && environment is not null)
            {
                processedProperties?.Add(property.Key!);
                property.Initialize(environment, property.Read(source));
                continue;
            }

            var key = resumed?.PendingKey ?? property.Key;
            if (key is null && property.ComputedKey is { } computedKey)
            {
                var keyValue = computedKey.GetValue(context);
                if (MaySuspend && context.IsSuspended())
                {
                    Park(engine, argument, source, processedProperties, i, key: null);
                    return;
                }

                key = TypeConverter.ToPropertyKey(keyValue);
            }

            if (key is not null)
            {
                processedProperties?.Add(key);
            }

            // The target comes before the read, and the initializer after it.
            if (!TryResolveTarget(context, property, environment, resumed, out var target))
            {
                Park(engine, argument, source, processedProperties, i, key);
                return;
            }

            var value = resumed?.PendingValue;
            if (value is null)
            {
                if (property.IsRest)
                {
                    // Shape-building target: CopyDataProperties adds flow through CreateDataProperty,
                    // interning the rest object's layout (or deopting on integer-like keys).
                    var rest = engine.Realm.Intrinsics.Object.ConstructShapeBuilding();
                    source.CopyDataProperties(rest, processedProperties);
                    value = rest;
                }
                else
                {
                    value = property.Key is not null ? property.Read(source) : source.Get(key!);
                }
            }

            if (!TryBindElement(context, property, in target, value, resumed, environment))
            {
                Park(engine, argument, source, processedProperties, i, key);
                return;
            }

            // Only the property the resume started at had anything parked for it.
            resumed = null;
        }
    }

    private void Park(
        Engine engine,
        JsValue argument,
        ObjectInstance source,
        HashSet<JsValue>? processedProperties,
        int index,
        JsValue? key)
    {
        var data = Park(engine);
        data.Argument = argument;
        data.Source = source;
        data.ProcessedProperties = processedProperties;
        data.Index = index;
        data.PendingKey = key;
    }
}

/// <summary>
/// The parameters of a function whose list is not simple, or names a parameter twice: IteratorBindingInitialization
/// (https://tc39.es/ecma262/#sec-runtime-semantics-iteratorbindinginitialization) over the arguments of a call. A
/// parameter list cannot suspend.
/// </summary>
internal sealed class ParameterListHandler
{
    private readonly PatternElement[] _parameters;

    internal ParameterListHandler(IFunction function)
    {
        ref readonly var parameters = ref function.Params;
        _parameters = new PatternElement[parameters.Count];
        for (var i = 0; i < _parameters.Length; i++)
        {
            _parameters[i] = new PatternElement(parameters[i], property: null, isParameter: true);
        }
    }

    internal void Bind(EvaluationContext context, JsCallArguments arguments, FunctionEnvironment environment)
    {
        var parameters = _parameters;
        for (var i = 0; i < parameters.Length; i++)
        {
            var parameter = parameters[i];
            var value = parameter.IsRest
                ? new JsArray(context.Engine, arguments.AsSpan(System.Math.Min(i, arguments.Length)).ToArray())
                : arguments.At(i);

            // The initializer runs in the current execution context. FunctionDeclarationInstantiation has set its
            // environments up, for a direct eval as well.
            if (parameter.HasDefault && value.IsUndefined())
            {
                value = parameter.EvaluateDefault(context);
            }

            parameter.Bind(context, default, value, environment);
        }
    }
}

/// <summary>
/// An element of an array pattern, a property or the rest of an object pattern, or a parameter: what it reads, its
/// initializer and where the value goes, each with its cache.
/// </summary>
internal sealed class PatternElement
{
    private readonly Expression? _default;
    private readonly string? _defaultFunctionName;
    private JintExpression? _defaultHandler;

    // Where the layout of an object that Read has met before has the property.
    private Shape? _shape;
    private int _shapeSlot;

    // Where the name is: in the environment that it is initialized in, or wherever it resolves to for an assignment.
    private SlotLane? _lane;
    private SlotLocationCache _slotCache;

    internal PatternElement(Node node, AssignmentProperty? property, bool isParameter)
    {
        var target = node;
        if (node is RestElement rest)
        {
            IsRest = true;
            target = rest.Argument;
        }
        else if (node is AssignmentPattern withDefault)
        {
            target = withDefault.Left;
            _default = withDefault.Right;
            _defaultFunctionName = DefaultFunctionName(withDefault, property);
        }

        if (target is Identifier identifier)
        {
            Name = identifier.UserData as Environment.BindingName ?? new Environment.BindingName(identifier.Name);
        }
        else if (target is DestructuringPattern pattern)
        {
            Nested = DestructuringPatternHandler.Build(pattern, isParameter);
        }
        else
        {
            Member = JintExpression.Build((Expression) target);
        }

        if (property is not null)
        {
            if (property.Key.TryGetStaticKey(property.Computed) is { } key)
            {
                Key = TypeConverter.ToPropertyKey(key);
            }
            else
            {
                ComputedKey = JintExpression.Build(property.Key);
            }
        }

        IsPlain = Name is not null && _default is null && Key is not null;
    }

    /// <summary>The name to bind or assign to, when the target is one.</summary>
    internal Environment.BindingName? Name { get; }

    /// <summary>The pattern that destructures the value further, when the target is one.</summary>
    internal DestructuringPatternHandler? Nested { get; }

    /// <summary>The member to assign to, when the target is one.</summary>
    internal JintExpression? Member { get; }

    /// <summary>The key of a property, when the source tells it.</summary>
    internal JsValue? Key { get; }

    /// <summary>The key of a property that has to be evaluated.</summary>
    internal JintExpression? ComputedKey { get; }

    internal bool IsRest { get; }

    /// <summary>Whether this is a property with a known key and a name for its value, and nothing else.</summary>
    internal bool IsPlain { get; }

    internal bool HasDefault => _default is not null;

    /// <summary>
    /// Evaluates the initializer: as a NamedEvaluation for an anonymous function definition whose target is an identifier
    /// reference (https://tc39.es/ecma262/#sec-runtime-semantics-keyeddestructuringassignmentevaluation, and its iterator
    /// and binding twins). Its handler is built the first time a value is missing.
    /// </summary>
    internal JsValue EvaluateDefault(EvaluationContext context)
    {
        var handler = _defaultHandler ??= JintExpression.Build(_default!);
        return _defaultFunctionName is null ? handler.GetValue(context) : handler.EvaluateNamed(context, _defaultFunctionName);
    }

    /// <summary>
    /// The name that a NamedEvaluation of the initializer gives, or null when it is none.
    /// </summary>
    private static string? DefaultFunctionName(AssignmentPattern pattern, AssignmentProperty? property)
    {
        // A parenthesized target is no identifier reference, and shows only in the pattern starting before it. So does
        // the renamed property of a binding pattern (`{ a: b = 1 }`), which starts where the property does.
        if (pattern.Left is Identifier target
            && pattern.Right.IsAnonymousFunctionDefinition()
            && (pattern.Range.Start == target.Range.Start || pattern.Range.Start == property?.Range.Start))
        {
            return target.Name;
        }

        return null;
    }

    /// <summary>
    /// Reads the property called <see cref="Key"/>. The shape of an object says where its own property is, so the cache
    /// serves every object of the layout and keeps none of them alive. Everything else is an ordinary <c>[[Get]]</c>.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal JsValue Read(ObjectInstance source)
    {
        if ((source._type & InternalTypes.ShapeMode) != InternalTypes.Empty)
        {
            var shaped = Unsafe.As<JsObject>(source);
            if (ReferenceEquals(shaped.ShapeOf, _shape))
            {
                return shaped.GetSlotForRead(_shapeSlot);
            }
        }

        return ReadUncached(source);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private JsValue ReadUncached(ObjectInstance source)
    {
        var key = Key!;
        if ((source._type & InternalTypes.ShapeMode) != InternalTypes.Empty && key.IsString())
        {
            var shaped = Unsafe.As<JsObject>(source);
            var shape = shaped.ShapeOf;
            if (shape.TryGetSlot(key.ToString(), out var slot))
            {
                _shape = shape;
                _shapeSlot = slot;
                return shaped.GetSlotForRead(slot);
            }
        }

        return source.Get(key);
    }

    /// <summary>
    /// Hands the final value on: to the nested pattern, to the binding of the name in <paramref name="environment"/>, or
    /// through the resolved target.
    /// </summary>
    internal void Bind(EvaluationContext context, in PatternTarget target, JsValue value, Environment? environment)
    {
        if (Nested is not null)
        {
            Nested.Bind(context, value, environment);
        }
        else if (environment is not null && Name is not null)
        {
            Initialize(environment, value);
        }
        else
        {
            target.Write(context.Engine, Name, value);
        }
    }

    /// <summary>
    /// InitializeBoundName (https://tc39.es/ecma262/#sec-initializeboundname) for a name that
    /// <paramref name="environment"/> has: whoever instantiated that environment declared the names of the pattern in it.
    /// </summary>
    internal void Initialize(Environment environment, JsValue value)
    {
        Debug.Assert(environment.HasBinding(Name!.Key));

        if (environment._slotNames is not null)
        {
            // Only a declarative environment has slots.
            var declarative = Unsafe.As<DeclarativeEnvironment>(environment);
            var slot = SlotLane.Find(ref _lane, declarative, Name.Key);
            if (slot >= 0)
            {
                declarative.InitializeSlotBinding(slot, value);
                return;
            }
        }

        environment.InitializeBinding(Name.Key, value, DisposeHint.Normal);
    }

    /// <summary>
    /// Resolves the name for an assignment (https://tc39.es/ecma262/#sec-resolvebinding).
    /// </summary>
    internal PatternTarget ResolveName(Engine engine)
    {
        if (_slotCache.TryResolve(engine, engine.ExecutionContext.LexicalEnvironment, Name!, out var environment, out var slot)
            && environment._slots is { } slots
            && (uint) slot < (uint) slots.Length)
        {
            return new PatternTarget(environment, slot);
        }

        return new PatternTarget(engine.ResolveBinding(Name!));
    }
}

/// <summary>
/// Where an element of an assignment pattern writes to: a slot of an environment, or a <see cref="Reference"/>.
/// </summary>
[StructLayout(LayoutKind.Auto)]
internal readonly struct PatternTarget
{
    private readonly object? _place;
    private readonly int _slot;

    internal PatternTarget(DeclarativeEnvironment environment, int slot)
    {
        _place = environment;
        _slot = slot;
    }

    internal PatternTarget(Reference reference)
    {
        _place = reference;
        _slot = -1;
    }

    internal bool IsResolved => _place is not null;

    /// <summary>
    /// PutValue (https://tc39.es/ecma262/#sec-putvalue).
    /// </summary>
    internal void Write(Engine engine, Environment.BindingName? name, JsValue value)
    {
        if (_slot >= 0)
        {
            Unsafe.As<DeclarativeEnvironment>(_place!).SetSlot(_slot, name!.Key, value, engine.ExecutionContext.Strict);
            return;
        }

        var reference = Unsafe.As<Reference>(_place!);
        engine.PutValue(reference, value);
        engine._referencePool.Return(reference);
    }
}
