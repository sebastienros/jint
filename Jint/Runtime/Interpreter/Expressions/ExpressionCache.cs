using System.Runtime.CompilerServices;
using Jint.Native;
using Jint.Native.Array;
using Jint.Native.Iterator;

namespace Jint.Runtime.Interpreter.Expressions;

/// <summary>
/// Optimizes constants values from expression array and only returns the actual JsValue in consecutive calls.
/// </summary>
internal sealed class ExpressionCache
{
    private object?[] _expressions = [];
    private bool _fullyCached;

    internal bool HasSpreads { get; private set; }

    internal void Initialize(ReadOnlySpan<Expression> arguments)
    {
        if (arguments.Length == 0)
        {
            _fullyCached = true;
            _expressions = Arguments.Empty;
            return;
        }

        _expressions = new object?[arguments.Length];
        _fullyCached = true;
        for (var i = 0; i < (uint) arguments.Length; i++)
        {
            var argument = arguments[i];
            if (argument is null)
            {
                _fullyCached = false;
                continue;
            }

            if (argument.Type == NodeType.Literal)
            {
                var literalValue = JintLiteralExpression.ConvertToJsValue((Literal) argument);
                if (literalValue is not null)
                {
                    _expressions[i] = literalValue;
                    continue;
                }
            }

            var expression = JintExpression.Build(argument);
            _expressions[i] = expression;
            _fullyCached = false;
            HasSpreads |= CanSpread(argument);

            if (argument.Type == NodeType.ArrayExpression)
            {
                ref readonly var elements = ref ((ArrayExpression) argument).Elements;
                foreach (var e in elements.AsSpan())
                {
                    HasSpreads |= CanSpread(e);
                }
            }
        }

        if (_fullyCached)
        {
            // The callee gets this array itself, so it has to be a JsValue[]: a span over an object[] throws,
            // and Native AOT fails fast when a host enumerates one as IEnumerable<JsValue>.
            var values = new JsValue[_expressions.Length];
            for (var i = 0; i < values.Length; i++)
            {
                values[i] = (JsValue) _expressions[i]!;
            }

            _expressions = values;
        }
    }

    public JsValue[] ArgumentListEvaluation(EvaluationContext context, object key, out bool rented)
    {
        rented = false;
        if (_fullyCached)
        {
            return Unsafe.As<JsValue[]>(_expressions);
        }

        if (HasSpreads)
        {
            var args = ArgumentListEvaluationWithSpreadsResumable(context, key);
            return args.ToArray();
        }

        var suspendable = context.Engine.ExecutionContext.Suspendable;

        JsValue[] arguments;
        int startIndex;
        if (suspendable is { IsResuming: true }
            && suspendable.Data.TryTake(key, out ExpressionBufferSuspendData? suspendData))
        {
            // Resume: reuse the partially-filled buffer so already-evaluated
            // arguments (which may have observable side effects) are not re-evaluated.
            arguments = suspendData.Buffer;
            startIndex = suspendData.NextIndex;
        }
        else
        {
            arguments = context.Engine._jsValueArrayPool.RentArray(_expressions.Length);
            startIndex = 0;
        }

        var nextIndex = BuildArguments(context, arguments, startIndex);

        if (context.IsSuspended())
        {
            // Buffer is kept alive in suspend data; caller must NOT return it to the pool.
            if (suspendable is not null)
            {
                var data = suspendable.Data.GetOrCreate<ExpressionBufferSuspendData>(key);
                data.Buffer = arguments;
                data.NextIndex = nextIndex;
            }

            return arguments;
        }

        // Completed normally — caller now owns the array and should return it to the pool.
        rented = true;
        return arguments;
    }

    /// <summary>
    /// Evaluates argument expressions into <paramref name="targetArray"/>, which callers must have
    /// allocated via <c>new JsValue[n]</c> or rented from the engine's <see cref="Pooling.JsValueArrayPool"/>
    /// so that it is exactly <see cref="JsValue"/>[] (see <see cref="Arguments.WriteNoTypeCheck"/>).
    /// </summary>
    internal int BuildArguments(EvaluationContext context, JsValue[] targetArray, int startIndex = 0)
    {
        var expressions = _expressions;
        int i = startIndex;
        for (; (uint) i < (uint) expressions.Length; i++)
        {
            Arguments.WriteNoTypeCheck(targetArray, i, GetValue(context, expressions[i])!);

            // Check for generator suspension after each expression evaluation
            // This is needed because yield expressions return normally instead of throwing
            if (context.IsSuspended())
            {
                return i;
            }
        }

        return i;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public JsValue GetValue(EvaluationContext context, int index)
    {
        return GetValue(context, _expressions[index]);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static JsValue GetValue(EvaluationContext context, object? value)
    {
        return value switch
        {
            JintExpression expression => expression.GetValue(context),
            _ => (JsValue) value!,
        };
    }

    public bool IsAnonymousFunctionDefinition(int index)
    {
        var expressions = _expressions;
        return index < expressions.Length && (expressions[index] as JintExpression)?._expression.IsAnonymousFunctionDefinition() == true;
    }

    private static bool CanSpread(Node? e)
    {
        if (e is null)
        {
            return false;
        }

        return e.Type == NodeType.SpreadElement || e is AssignmentExpression { Right.Type: NodeType.SpreadElement };
    }

    internal JsValue[] DefaultSuperCallArgumentListEvaluation(EvaluationContext context)
    {
        // This branch behaves similarly to constructor(...args) { super(...args); }.
        // The most notable distinction is that while the aforementioned ECMAScript source text observably calls
        // the @@iterator method on %Array.prototype%, this function does not.

        var spreadExpression = (JintSpreadExpression) _expressions[0]!;
        var array = (JsArray) spreadExpression._argument.GetValue(context);
        var length = array.GetLength();
        var args = new List<JsValue>((int) length);
        for (uint j = 0; j < length; ++j)
        {
            array.TryGetValue(j, out var value);
            args.Add(value);
        }

        return args.ToArray();
    }

    /// <summary>
    /// Iterates argument expressions, expanding spreads into <paramref name="target"/>.
    /// Returns the next expression index to resume at if suspension occurs; otherwise
    /// <c>_expressions.Length</c>. Suspension inside iterator <c>.next()</c> calls is
    /// not possible (spread protocol is synchronous); suspension can only happen at:
    /// - The <c>_argument</c> of a spread (e.g. <c>...(await fn())</c>) — captured before iteration starts.
    /// - A non-spread element's <c>GetValue</c> — captured before <c>target.Add</c>.
    /// <para>
    /// A spread makes the list as long as a run-time count, so the whole list, the arguments written beside the
    /// spreads included, is held to <c>Options.Constraints.MaxArraySize</c> like an array built from a count
    /// (sebastienros/jint#4505): an array's spread before any of it is copied, an iterator's at the element that would
    /// take the list past the limit (only on an engine that has one), and the finished list once. The rest parameter
    /// and the <c>arguments</c> object are made from this list, so bounding it bounds them. A call with no spread of its
    /// own comes here only when an argument is an array literal with one (<c>f([...a])</c>, which <see cref="HasSpreads"/>
    /// counts): that list is as long as its source, so only the finished-list compare runs, and the literal bounds itself.
    /// </para>
    /// </summary>
    internal int BuildArgumentsWithSpreads(EvaluationContext context, List<JsValue> target, int startIndex = 0)
    {
        var engine = context.Engine;
        var limited = engine._hasMaxArraySize;
        var expressions = _expressions;
        int i = startIndex;
        for (; (uint) i < (uint) expressions.Length; i++)
        {
            var expression = expressions[i];
            if (expression is JintSpreadExpression jse)
            {
                var argument = jse._argument.GetValue(context);

                // If generator suspended during spread expression evaluation, stop processing before
                // GetIterator. Resume re-evaluates the spread (the await inside is cached).
                if (context.IsSuspended())
                {
                    return i;
                }

                // Walk an array by index while its @@iterator and the `next` of the iterator that answers are both the
                // built-ins (sebastienros/jint#4418). The check makes GetIterator's one @@iterator read, and when it
                // cannot walk, GetIterator takes what that read found instead of reading again (sebastienros/jint#4426).
                JsValue? iteratorMethod = null;
                if (argument is JsArray ai && ai.HasOriginalIterator(out iteratorMethod))
                {
                    var baseCount = (uint) target.Count;
                    var length = ai.GetLength();
                    if (limited)
                    {
                        ArrayInstance.ValidateListLength(engine, (ulong) baseCount + length);
                    }

                    // Up to the first hole the spread copies values the array holds already, and owes no check.
                    uint j = 0;
                    while (j < length && ai.TryGetValueFast(j, out var present))
                    {
                        target.Add(present);
                        ++j;
                    }

                    for (uint steps = 1; j < length; ++j, ++steps)
                    {
                        // A hole costs a script nothing to make, and no step crosses a statement boundary.
                        if (steps % Engine.ConstraintCheckInterval == 0)
                        {
                            engine.Constraints.Check();
                        }

                        // A present dense element is a plain value, and reading it runs no code. Anything else (a
                        // hole read through the prototype chain, an accessor in sparse storage) may run a getter
                        // that changes the length, which %ArrayIteratorPrototype%.next reads again on every step
                        // (https://tc39.es/ecma262/#sec-%arrayiteratorprototype%.next, sebastienros/jint#4761).
                        if (ai.TryGetValueFast(j, out var value))
                        {
                            target.Add(value);
                        }
                        else
                        {
                            target.Add(ai.GetElement(j));
                            length = LengthAfterElementRead(engine, ai, baseCount, length, limited);
                        }
                    }
                }
                else
                {
                    var iterator = jse.GetIterator(engine.Realm, argument, iteratorMethod);
                    IteratorProtocol protocol = limited
                        ? new BoundedArraySpreadProtocol(engine, target, iterator)
                        : new ArraySpreadProtocol(engine, target, iterator);
                    protocol.Execute();
                }
            }
            else
            {
                var value = GetValue(context, expression)!;

                // Check for generator suspension BEFORE appending — so resume doesn't see
                // a leftover sentinel value at this index.
                if (context.IsSuspended())
                {
                    return i;
                }

                target.Add(value);
            }
        }

        // The spreads were checked as they went; this counts the arguments written beside them.
        if (limited)
        {
            ArrayInstance.ValidateListLength(engine, (uint) target.Count);
        }

        return i;
    }

    /// <summary>
    /// The length an array spread walks to after a read that may have run a getter: the array's length now, as the
    /// next step of its iterator would read it. A spread that grows past <c>MaxArraySize</c> is refused as the list
    /// that would hold it is (sebastienros/jint#4505).
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static uint LengthAfterElementRead(Engine engine, JsArray array, uint baseCount, uint length, bool limited)
    {
        var current = array.GetLength();
        if (limited && current > length)
        {
            ArrayInstance.ValidateListLength(engine, (ulong) baseCount + current);
        }

        return current;
    }

    /// <summary>
    /// Resume-aware variant of <see cref="BuildArgumentsWithSpreads"/> for use by callers
    /// that build an argument list with possible spread elements. The buffer list and
    /// next-expression index are preserved across suspension in
    /// <see cref="SpreadArgumentsSuspendData"/> keyed by <paramref name="key"/>.
    /// </summary>
    internal List<JsValue> ArgumentListEvaluationWithSpreadsResumable(EvaluationContext context, object key)
    {
        var suspendable = context.Engine.ExecutionContext.Suspendable;
        List<JsValue> target;
        int startIndex;
        if (suspendable is { IsResuming: true }
            && suspendable.Data.TryTake(key, out SpreadArgumentsSuspendData? suspendData))
        {
            target = suspendData.Target;
            startIndex = suspendData.NextExpressionIndex;
        }
        else
        {
            target = new List<JsValue>(_expressions.Length);
            startIndex = 0;
        }

        var nextIndex = BuildArgumentsWithSpreads(context, target, startIndex);

        if (context.IsSuspended())
        {
            if (suspendable is not null)
            {
                var data = suspendable.Data.GetOrCreate<SpreadArgumentsSuspendData>(key);
                data.Target = target;
                data.NextExpressionIndex = nextIndex;
            }
        }

        return target;
    }

    private sealed class ArraySpreadProtocol : IteratorProtocol
    {
        private readonly List<JsValue> _instance;

        public ArraySpreadProtocol(
            Engine engine,
            List<JsValue> instance,
            IteratorRecord iterator) : base(engine, iterator, 0)
        {
            _instance = instance;
        }

        protected override void ProcessItem(JsValue[] arguments, JsValue currentValue)
        {
            _instance.Add(currentValue);
        }
    }

    /// <summary>
    /// <see cref="ArraySpreadProtocol"/> for an engine with a <c>MaxArraySize</c>: an iterator says how long it is only
    /// by ending, so the list is refused at the element that would take it past the limit, and the iterator is closed
    /// there rather than stepped to its end. An engine without a limit takes the other class and pays no compare per
    /// element.
    /// </summary>
    private sealed class BoundedArraySpreadProtocol : IteratorProtocol
    {
        private readonly Engine _engine;
        private readonly List<JsValue> _instance;
        private readonly uint _maxArraySize;

        public BoundedArraySpreadProtocol(
            Engine engine,
            List<JsValue> instance,
            IteratorRecord iterator) : base(engine, iterator, 0)
        {
            _engine = engine;
            _instance = instance;
            _maxArraySize = engine.Options.Constraints.MaxArraySize;
        }

        protected override void ProcessItem(JsValue[] arguments, JsValue currentValue)
        {
            var count = (ulong) _instance.Count;
            if (count >= _maxArraySize)
            {
                ArrayInstance.ThrowMaximumArraySizeReachedException(_engine, count + 1);
            }

            _instance.Add(currentValue);
        }
    }
}
