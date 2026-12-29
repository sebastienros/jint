using System.Runtime.CompilerServices;
using Jint.Native;
using Jint.Native.Object;
using Jint.Runtime.Environments;

namespace Jint.Runtime.Interpreter.Expressions;

/// <summary>
/// A member access by private name, <c>MemberExpression . PrivateIdentifier</c>
/// (https://tc39.es/ecma262/#sec-makeprivatereference). It is a handler apart from
/// <see cref="JintMemberExpression"/>, because the two share nothing but the base: a private name is no property key, and
/// the element it names is found by identity in a list, on no prototype.
/// </summary>
/// <remarks>
/// A read, <see cref="PrivateAssignmentExpression"/>, <see cref="PrivateCompoundAssignmentExpression"/>,
/// <see cref="PrivateUpdateExpression"/> and <see cref="PrivateCallExpression"/> evaluate the base and then access the
/// element, without a <see cref="Reference"/>. Whoever evaluates the node gets one, as from any member
/// access: a <c>for</c> head, a destructuring target, <c>typeof</c>, a tag, an optional chain, and an assignment or a
/// call whose operands may suspend, which parks it.
/// </remarks>
internal sealed class JintPrivateMemberExpression : JintExpression
{
    private readonly JintExpression _objectExpression;
    private readonly JintPrivateIdentifierExpression _identifierExpression;
    private readonly bool _optional;
    private readonly bool _objectIsThisOrIdentifier;

    // As in JintMemberExpression.
    private bool _propagatesShortCircuit;

    // What the identifier resolved to in the environment that the site last ran with. Evaluating the class again makes a
    // new environment with names of its own. Other activations share this handler, and an operand can run it again with
    // another class, so a name is resolved where it is used and not kept over an operand.
    private PrivateEnvironment? _environment;
    private PrivateName? _name;

    // Where the element was in the list of the last object. Only a hint, which PrivateElementFind checks.
    private int _elementIndex;

    public JintPrivateMemberExpression(MemberExpression expression) : base(expression)
    {
        _objectExpression = Build(expression.Object);
        _objectIsThisOrIdentifier = _objectExpression is JintThisExpression or JintIdentifierExpression;
        _identifierExpression = new JintPrivateIdentifierExpression((PrivateIdentifier) expression.Property);
        _optional = expression.Optional;

        var objectCanShortCircuit = CanShortCircuit(expression.Object);
        MayShortCircuit = _optional || objectCanShortCircuit;
        if (objectCanShortCircuit && expression.Object.Type != NodeType.ChainExpression)
        {
            _objectExpression.EnableShortCircuitPropagation();
        }
    }

    internal static bool IsPrivateMember(Node node)
        => node is MemberExpression { Computed: false, Property.Type: NodeType.PrivateIdentifier };

    /// <summary>
    /// Whether this link or one below may end the optional chain. Then only <see cref="EvaluateInternal"/> may be used,
    /// which passes the signal on.
    /// </summary>
    internal bool MayShortCircuit { get; }

    internal override void EnableShortCircuitPropagation() => _propagatesShortCircuit = true;

    private JsValue ShortCircuit() => _propagatesShortCircuit ? ShortCircuited : JsValue.Undefined;

    protected override object EvaluateInternal(EvaluationContext context)
    {
        var baseValue = EvaluateBase(context);
        if (baseValue is null)
        {
            // The placeholder of a suspended member access; see JintMemberExpression.EvaluateInternal.
            return context.Engine._referencePool.Rent(JsValue.Undefined, JsValue.Undefined, strict: true, thisValue: null);
        }

        if (ReferenceEquals(ShortCircuited, baseValue) || (_optional && baseValue.IsNullOrUndefined()))
        {
            return ShortCircuit();
        }

        return RentReference(context, baseValue);
    }

    public override JsValue GetValue(EvaluationContext context)
    {
        var engine = context.Engine;
        if (MayShortCircuit || engine._resolverWatchesValueBase)
        {
            return GetValueThroughReference(context);
        }

        var baseValue = EvaluateBase(context);
        if (baseValue is null)
        {
            return JsValue.Undefined;
        }

        return baseValue.IsObject()
            ? ReadElement(context, baseValue.AsObjectNoTypeCheck())
            : CompleteReadFromReference(engine, RentReference(context, baseValue));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private JsValue GetValueThroughReference(EvaluationContext context)
    {
        var engine = context.Engine;
        var result = Evaluate(context);
        if (context.IsSuspended())
        {
            engine._referencePool.Return(result as Reference);
            return JsValue.Undefined;
        }

        return result is Reference reference
            ? CompleteReadFromReference(engine, reference)
            : Unsafe.As<JsValue>(result);
    }

    /// <summary>
    /// A read from a base that is no object, which throws unless the host's resolver has an answer. A null or undefined
    /// base is reported at the name.
    /// </summary>
    private JsValue CompleteReadFromReference(Engine engine, Reference reference)
    {
        if (reference.Base.IsNullOrUndefined() && !engine._nullishPropagatesInline)
        {
            TypeConverter.CheckObjectCoercible(engine, reference.Base, _identifierExpression._expression, referenceName: null);
        }

        return engine.GetValue(reference, returnReferenceToPool: true);
    }

    /// <summary>
    /// Evaluates the object of the access. <see langword="null"/> when it suspended the frame, and the signal of a short
    /// circuit when a link below ended the chain. An access is reported where the expression that makes it stands, so
    /// the current node is the caller's again afterwards.
    /// </summary>
    internal JsValue? EvaluateBase(EvaluationContext context)
    {
        var node = context.LastSyntaxElement;
        var baseValue = _objectIsThisOrIdentifier
            ? _objectExpression.GetValue(context)
            : EvaluateOtherBase(context);
        context.LastSyntaxElement = node;
        return baseValue;
    }

    private JsValue? EvaluateOtherBase(EvaluationContext context)
    {
        var engine = context.Engine;
        context.LastSyntaxElement = _expression;

        // `this.#next.#value`
        if (_objectExpression is JintPrivateMemberExpression { MayShortCircuit: false } inner && !engine._resolverWatchesValueBase)
        {
            var innerBase = inner.EvaluateBase(context);
            return innerBase is null ? null : inner.GetElement(context, innerBase);
        }

        var result = _objectExpression.Evaluate(context);
        if (context.IsSuspended())
        {
            // The object resumes through its own handler.
            engine._referencePool.Return(result as Reference);
            return null;
        }

        return ReferenceEquals(ShortCircuited, result)
            ? ShortCircuited
            : engine.GetValue(result, returnReferenceToPool: true);
    }

    /// <summary>
    /// GetValue of the private reference to <paramref name="baseValue"/> (https://tc39.es/ecma262/#sec-getvalue).
    /// </summary>
    internal JsValue GetElement(EvaluationContext context, JsValue baseValue)
        => baseValue.IsObject()
            ? ReadElement(context, baseValue.AsObjectNoTypeCheck())
            : context.Engine.GetValue(RentReference(context, baseValue), returnReferenceToPool: true);

    /// <summary>
    /// PutValue to the private reference to <paramref name="baseValue"/> (https://tc39.es/ecma262/#sec-putvalue).
    /// </summary>
    internal void SetElement(EvaluationContext context, JsValue baseValue, JsValue value)
    {
        if (!baseValue.IsObject())
        {
            var engine = context.Engine;
            var reference = RentReference(context, baseValue);
            engine.PutValue(reference, value);
            engine._referencePool.Return(reference);
            return;
        }

        var target = baseValue.AsObjectNoTypeCheck();
        var name = ResolveName(context);
        var element = target.PrivateElementFind(name, ref _elementIndex);
        if (element is { Kind: PrivateElementKind.Field })
        {
            element.Value = value;
            return;
        }

        target.PrivateSet(name, element, value);
    }

    private JsValue ReadElement(EvaluationContext context, ObjectInstance target)
    {
        var name = ResolveName(context);
        var element = target.PrivateElementFind(name, ref _elementIndex);
        return element is { Kind: PrivateElementKind.Field, Value: { } value }
            ? value
            : target.PrivateGet(name, element);
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-makeprivatereference
    /// </summary>
    internal Reference RentReference(EvaluationContext context, JsValue baseValue)
        => context.Engine._referencePool.Rent(baseValue, ResolveName(context), strict: true, thisValue: null);

    private PrivateName ResolveName(EvaluationContext context)
    {
        var name = _name;
        return name is not null && ReferenceEquals(context.Engine.ExecutionContext.PrivateEnvironment, _environment)
            ? name
            : ResolveNameUncached(context);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private PrivateName ResolveNameUncached(EvaluationContext context)
    {
        var name = (PrivateName) _identifierExpression.GetValue(context);
        _name = name;
        _environment = context.Engine.ExecutionContext.PrivateEnvironment;
        return name;
    }
}

/// <summary>
/// <c>o.#x = v</c>, when neither operand may suspend the frame
/// (https://tc39.es/ecma262/#sec-assignment-operators-runtime-semantics-evaluation).
/// </summary>
internal sealed class PrivateAssignmentExpression : JintExpression
{
    private readonly JintPrivateMemberExpression _left;
    private readonly JintExpression _right;
    private readonly JintBinaryExpression.SumOfProductsLane? _rightSumOfProducts;

    private PrivateAssignmentExpression(AssignmentExpression expression, JintPrivateMemberExpression left) : base(expression)
    {
        _left = left;
        _right = Build(expression.Right);
        _rightSumOfProducts = JintBinaryExpression.SumOfProductsLane.TryBuild(_right);
    }

    /// <summary>
    /// The handler of an assignment to a private member, plain or compound, or <see langword="null"/> when the general one
    /// has to do it: for another target, and when an operand may suspend, since that one parks what it has evaluated.
    /// </summary>
    internal static JintExpression? TryBuild(AssignmentExpression expression)
    {
        if (!JintPrivateMemberExpression.IsPrivateMember(expression.Left) || MaySuspendVisitor.MaySuspend(expression))
        {
            return null;
        }

        if (expression.Operator != Operator.Assignment)
        {
            return new PrivateCompoundAssignmentExpression(expression);
        }

        var left = new JintPrivateMemberExpression((MemberExpression) expression.Left);
        return left.MayShortCircuit ? null : new PrivateAssignmentExpression(expression, left);
    }

    protected override object EvaluateInternal(EvaluationContext context)
    {
        // not null: the operands do not suspend
        var target = _left.EvaluateBase(context)!;
        var value = _rightSumOfProducts is not null && _rightSumOfProducts.TryEvaluate(context, out var unboxedProductSum)
            ? JsNumber.Create(unboxedProductSum)
            : _right.GetValue(context);

        context.LastSyntaxElement = _left._expression;
        _left.SetElement(context, target, value);
        return value;
    }
}

/// <summary>
/// <c>o.#x op= v</c>, the logical operators included, when neither operand may suspend the frame
/// (https://tc39.es/ecma262/#sec-assignment-operators-runtime-semantics-evaluation). It computes with the general
/// handler, which also takes over where a host has a say: operator overloading, and a resolver that watches bases.
/// </summary>
internal sealed class PrivateCompoundAssignmentExpression : JintExpression
{
    private readonly JintAssignmentExpression _general;
    private readonly JintPrivateMemberExpression _left;
    private readonly JintExpression _right;
    private readonly bool _isLogical;

    public PrivateCompoundAssignmentExpression(AssignmentExpression expression) : base(expression)
    {
        _general = new JintAssignmentExpression(expression);
        _left = (JintPrivateMemberExpression) _general.LeftExpression;
        _right = _general.RightExpression;
        _isLogical = expression.Operator is Operator.NullishCoalescingAssignment or Operator.LogicalAndAssignment or Operator.LogicalOrAssignment;
    }

    protected override object EvaluateInternal(EvaluationContext context)
    {
        if (context.OperatorOverloadingAllowed || context.Engine._resolverWatchesValueBase || _left.MayShortCircuit)
        {
            return _general.GetValue(context);
        }

        // not null: the operands do not suspend
        var target = _left.EvaluateBase(context)!;
        var oldValue = _left.GetElement(context, target);
        if (_isLogical && _general.KeepsLeftValue(oldValue))
        {
            return oldValue;
        }

        var value = _right.GetValue(context);
        if (!_isLogical)
        {
            value = _general.ComputeCompoundValue(context, oldValue, value);
        }

        _left.SetElement(context, target, value);
        return value;
    }
}

/// <summary>
/// <c>o.#x++</c> and its three siblings, when the object may not suspend the frame
/// (https://tc39.es/ecma262/#sec-postfix-increment-operator-runtime-semantics-evaluation). The general handler takes over in the cases that
/// <see cref="PrivateCompoundAssignmentExpression"/> names.
/// </summary>
internal sealed class PrivateUpdateExpression : JintExpression
{
    private readonly JintUpdateExpression _general;
    private readonly JintPrivateMemberExpression _argument;
    private readonly bool _prefix;

    public PrivateUpdateExpression(UpdateExpression expression) : base(expression)
    {
        _general = new JintUpdateExpression(expression);
        _argument = (JintPrivateMemberExpression) _general.Argument;
        _prefix = expression.Prefix;
    }

    protected override object EvaluateInternal(EvaluationContext context)
    {
        if (context.OperatorOverloadingAllowed || context.Engine._resolverWatchesValueBase || _argument.MayShortCircuit)
        {
            return _general.GetValue(context);
        }

        // not null: the object does not suspend
        var target = _argument.EvaluateBase(context)!;
        var value = _argument.GetElement(context, target);
        var newValue = _general.ComputeUpdate(ref value);
        _argument.SetElement(context, target, newValue);
        return _prefix ? newValue : value;
    }
}

/// <summary>
/// <c>o.#m(…)</c>, when the arguments may not suspend the frame. The general handler holds the arguments and what the
/// site knows of its callee, and does the call: <see cref="JintCallExpression.PrivateMemberCall"/>.
/// </summary>
internal sealed class PrivateCallExpression : JintExpression
{
    private readonly JintCallExpression _general;

    public PrivateCallExpression(JintCallExpression general) : base(general._expression)
    {
        _general = general;
    }

    private object EvaluateOnEmptyStack(EvaluationContext context)
    {
        context.Engine._stackGuard.StayOnEmptyStack();
        return EvaluateInternal(context);
    }

    protected override object EvaluateInternal(EvaluationContext context)
    {
        if (!context.Engine._stackGuard.TryEnterOnCurrentStack())
        {
            return context.Engine._stackGuard.RunOnEmptyStack(EvaluateOnEmptyStack, context);
        }

        return _general.PrivateMemberCall(context);
    }
}
