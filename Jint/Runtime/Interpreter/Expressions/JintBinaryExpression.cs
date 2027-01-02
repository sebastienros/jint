using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using Jint.Extensions;
using Jint.Native;
using Jint.Native.Object;
using Jint.Runtime.Environments;
using Jint.Runtime.Interop;

namespace Jint.Runtime.Interpreter.Expressions;

internal abstract class JintBinaryExpression : JintExpression
{
    /// <summary>
    /// Identifies the set of operator methods a pair of CLR operand types offers under one operator name.
    /// </summary>
    [StructLayout(LayoutKind.Auto)]
    internal readonly record struct OperatorKey(string? OperatorName, Type Left, Type Right);

    /// <summary>
    /// The candidates each key offers, which is what a reflection scan of the two types answers and nothing
    /// more — no engine, no configuration and no argument value takes part in building one, so it is the same
    /// answer for every engine in the process. Choosing between them is <see cref="TryOperatorOverloading"/>'s
    /// job, per evaluation.
    /// </summary>
    internal static readonly ConcurrentDictionary<OperatorKey, MethodDescriptor[]> _operatorCandidates = new();

    private protected readonly JintExpression _left;
    private protected readonly JintExpression _right;

    internal JintExpression RightOperand => _right;

    /// <summary>
    /// Whether an operand can suspend the frame; see <see cref="SuspensionPoints"/>. While it is false, the operands may
    /// be evaluated in any lane and nothing has to be kept for a resume.
    /// </summary>
    private protected readonly bool _maySuspend;

    private JintBinaryExpression(NonLogicalBinaryExpression expression)
        : this(expression, JintStackProbeExpression.BuildOperand(expression.Left), JintStackProbeExpression.BuildOperand(expression.Right))
    {
        // TODO check https://tc39.es/ecma262/#sec-applystringornumericbinaryoperator
    }

    private JintBinaryExpression(NonLogicalBinaryExpression expression, JintExpression left, JintExpression right) : base(expression)
    {
        _left = left;
        _right = right;
        _maySuspend = SuspensionPoints.MaySuspend(expression);
    }

    /// <summary>
    /// Per-node fast lane for the canonical loop-test shapes `identifier &lt;op&gt; numericConstant`
    /// and `identifier &lt;op&gt; identifier` (a variable bound): when the operands resolve to
    /// slot-stored numbers (or a constant), the comparison runs on raw doubles without
    /// materializing anything — which also keeps an unboxed counter unboxed instead of
    /// ping-ponging between its update (stores raw) and its loop test (would materialize).
    /// Slot reads are pure, so declining after a partial read has no observable effect.
    /// IEEE double comparisons reproduce the abstract relational operator for all four forms,
    /// including NaN operands (spec result undefined, coerced to false). For the equality
    /// operators the operands are runtime-proven Numbers, so ==/===/!=/!== degenerate to the
    /// numeric compare (IsLooselyEqual step 1 defers to IsStrictlyEqual for same-type operands):
    /// IEEE == gives NaN == NaN false and +0 == -0 true, both spec-exact.
    /// </summary>
    private protected struct NumericConstantComparisonLane
    {
        private JintIdentifierExpression? _identifier;
        private JintIdentifierExpression? _rightIdentifier;   // null => use _constant; the member base when _rightIsLengthBound
        private bool _rightIsLengthBound;                     // `identifier < base.length` bound
        private double _constant;
        private SlotLocationCache _slotCache;
        private SlotLocationCache _rightSlotCache;

        public void Initialize(JintExpression left, JintExpression right)
        {
            if (left is not JintIdentifierExpression identifier)
            {
                return;
            }

            switch (right)
            {
                case JintConstantExpression { Value: JsNumber number }:
                    _identifier = identifier;
                    _constant = number._value;
                    break;
                case JintIdentifierExpression rightIdentifier:
                    _identifier = identifier;
                    _rightIdentifier = rightIdentifier;
                    break;
                case JintMemberExpression member when member.TryGetIdentifierLengthShape(out var lengthBase):
                    _identifier = identifier;
                    _rightIdentifier = lengthBase;
                    _rightIsLengthBound = true;
                    break;
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool TryGetOperands(EvaluationContext context, out double left, out double right)
        {
            left = 0;
            right = _constant;

            var identifier = _identifier;
            if (identifier is null || context.OperatorOverloadingAllowed)
            {
                return false;
            }

            var engine = context.Engine;
            var env = engine.ExecutionContext.LexicalEnvironment;
            if (!_slotCache.TryResolve(engine, env, identifier.Identifier, out var environment, out var slotIndex)
                || !environment.TryGetNumberSlotForRead(slotIndex, out left))
            {
                // top-level vars are global-object properties, never slots: fall back to the
                // validated global-descriptor cache (the stopwatch-shape loop test). The null
                // pre-check keeps the cost for plain slot misses to a single field test.
                if (identifier._cachedGlobalEnv is null || !TryReadGlobalNumber(identifier, engine, env, out left))
                {
                    return false;
                }
            }

            var rightIdentifier = _rightIdentifier;
            if (rightIdentifier is null)
            {
                return true;
            }

            if (_rightIsLengthBound)
            {
                return TryReadLengthBound(rightIdentifier, ref _rightSlotCache, engine, env, out right);
            }

            if (_rightSlotCache.TryResolve(engine, env, rightIdentifier.Identifier, out var rightEnvironment, out var rightSlotIndex)
                && rightEnvironment.TryGetNumberSlotForRead(rightSlotIndex, out right))
            {
                return true;
            }

            return rightIdentifier._cachedGlobalEnv is not null && TryReadGlobalNumber(rightIdentifier, engine, env, out right);
        }

        /// <summary>
        /// The `identifier &lt; base.length` bound: resolves the base purely via its slot and reads
        /// the length without materializing a JsNumber. Array length is always an own data property
        /// (the length machinery forbids accessors) and JsString.Length is the virtual that custom
        /// string types override, so neither read can run user code or materialize a lazy string.
        /// A host <see cref="ArrayLikeObject"/> answers from its own O(1) count, but only while
        /// <c>ArrayLikeObject.TryReadLength</c>'s guard proves that read is the one <c>[[Get]]</c> would
        /// make — a tampered accessor, an own `length`, or a re-pointed prototype declines here and the
        /// generic path invokes the accessor. Everything else — typed arrays, proxies, arguments, plain
        /// objects — declines.
        /// </summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool TryReadLengthBound(JintIdentifierExpression baseIdentifier, ref SlotLocationCache cache, Engine engine, Environments.Environment env, out double value)
        {
            value = 0;
            if (!cache.TryResolve(engine, env, baseIdentifier.Identifier, out var baseEnv, out var slot)
                || !baseEnv.TryGetSlotValueForRead(slot, out var baseValue))
            {
                return false;
            }

            if (baseValue is JsArray array)
            {
                value = array.GetLength();
                return true;
            }

            if (baseValue is JsString jsString)
            {
                value = jsString.Length;
                return true;
            }

            if (baseValue is ArrayLikeObject arrayLike && arrayLike.TryReadLength(out var arrayLikeLength))
            {
                value = arrayLikeLength;
                return true;
            }

            return false;
        }
    }

    /// <summary>
    /// Global-binding arm of the lane operand reads: validated-cache probe plus a field read,
    /// both pure — so a decline (or a left read followed by a right-side decline) has no
    /// observable effect. The value type is re-checked on every read because in-place value
    /// mutations bump no version. Out of line so lane misses don't grow the inlined probes.
    /// Callers pre-check <see cref="JintIdentifierExpression._cachedGlobalEnv"/> for null.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private protected static bool TryReadGlobalNumber(JintIdentifierExpression identifier, Engine engine, Environments.Environment env, out double value)
    {
        if (identifier.TryGetValidatedGlobalDescriptor(engine, env) is { _value: JsNumber number })
        {
            value = number._value;
            return true;
        }

        value = 0;
        return false;
    }

    /// <summary>
    /// How a fused numeric lane reads its identifier operands: the gate it passes once per evaluation, and the reads
    /// that take an operand from its environment slot, or from its cached global binding, without boxing it. Every
    /// read is pure, so a lane may decline after a partial read and let the generic path start over.
    /// </summary>
    /// <remarks>
    /// The <see cref="SlotLocationCache"/> of an operand stays a field of the lane and is passed by reference, so the
    /// helper has no say in the layout of a handler. All of it inlines into the lane except the global arm.
    /// <para>
    /// <see cref="NumericConstantComparisonLane"/> and <see cref="ModuloEqualityLane"/> spell the same sequence out, so
    /// a change to it goes there too. The <c>for</c> and <c>if</c> handlers absorb those two lanes, and a loop that
    /// tests <c>i % 2 == 0</c> measured 2% slower with the helper in them
    /// (<see href="https://github.com/sebastienros/jint/pull/5157">#5157</see>).
    /// </para>
    /// </remarks>
    private static class SlotOperand
    {
        /// <summary>
        /// Where a resolved slot is. One struct rather than two locals: the JIT clears the object-typed locals of
        /// an inlined method where its body ends, and that would add a store and a second test to every read.
        /// </summary>
        [StructLayout(LayoutKind.Auto)]
        private struct SlotLocation
        {
            public DeclarativeEnvironment Environment;
            public int Index;
        }

        /// <summary>
        /// Whether a lane may read its operands, and the environment to read them from. Ask only once the lane knows
        /// that it is armed, because the context that folds constants has no engine.
        /// </summary>
        /// <remarks>
        /// A generator or async function may enter too, because no lane covers an operand that can suspend. A resume
        /// takes a saved left operand from <see cref="LeftOperandSuspendData"/>, and <see cref="TryEvaluateOperands"/>
        /// saves one only when the right operand suspended. So nothing is ever saved for the nodes of a lane, and the
        /// generic path reads their bindings live as well. A suspension beside them, as in <c>f(x &lt; 10, yield y)</c>,
        /// is the business of the handler that has both as operands: it saves the finished value. A lane over operands of
        /// any kind asks <see cref="_maySuspend"/> first.
        /// </remarks>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool TryEnter(EvaluationContext context, out Engine engine, out Environments.Environment env)
        {
            engine = context.Engine;
            env = engine.ExecutionContext.LexicalEnvironment;
            return !engine._operatorOverloadingAllowed;
        }

        /// <summary>
        /// Reads a number from the identifier's slot, or else from its cached global binding: top-level vars are
        /// properties of the global object and never have a slot. The null test in front of the global arm keeps
        /// the cost of a plain slot miss to one field test.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool TryReadNumber(JintIdentifierExpression identifier, ref SlotLocationCache cache, Engine engine, Environments.Environment env, out double value)
        {
            if (TryReadSlotNumber(identifier, ref cache, engine, env, out value))
            {
                return true;
            }

            return identifier._cachedGlobalEnv is not null && TryReadGlobalNumber(identifier, engine, env, out value);
        }

        /// <summary>
        /// The slot arm of <see cref="TryReadNumber"/> alone, for an operand that has no global arm.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool TryReadSlotNumber(JintIdentifierExpression identifier, ref SlotLocationCache cache, Engine engine, Environments.Environment env, out double value)
        {
            SlotLocation slot;
            if (cache.TryResolve(engine, env, identifier.Identifier, out slot.Environment, out slot.Index))
            {
                return slot.Environment.TryGetNumberSlotForRead(slot.Index, out value);
            }

            value = 0;
            return false;
        }

        /// <summary>
        /// Reads the value of any type in the identifier's slot, for the base of a member read. The slot may still
        /// own a string it returns (<see cref="DeclarativeEnvironment.TryGetSlotValueForRead"/>), so the caller
        /// must not hand the value on.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool TryReadSlotValue(JintIdentifierExpression identifier, ref SlotLocationCache cache, Engine engine, Environments.Environment env, [NotNullWhen(true)] out JsValue? value)
        {
            SlotLocation slot;
            if (cache.TryResolve(engine, env, identifier.Identifier, out slot.Environment, out slot.Index))
            {
                return slot.Environment.TryGetSlotValueForRead(slot.Index, out value);
            }

            value = null;
            return false;
        }
    }

    /// <summary>
    /// Unboxed operand lane for bitwise/shift operators over `identifier OP identifier` and
    /// `identifier OP numericConstant` shapes (`x ^ y`, `z &amp; 3` — the stopwatch/masking loop
    /// shapes). Both operands are read as raw doubles through the slot/global caches (pure reads,
    /// so a decline re-evaluates generically with no observable double effect) and must be
    /// int32-representable — exactly the values for which ToInt32(ToNumeric(v)) equals the plain
    /// cast, so the integer op matches the generic path bit for bit. Fractional, NaN, infinite,
    /// BigInt and non-number operands all decline to the generic path (which owns the valueOf
    /// coercion, BigInt arms and error cases). The result is boxed once by the consumer.
    /// </summary>
    private protected struct BitwiseIdentifierLane
    {
        private JintIdentifierExpression? _identifier;
        private JintIdentifierExpression? _rightIdentifier;   // null => use _constant
        private double _constant;
        private SlotLocationCache _slotCache;
        private SlotLocationCache _rightSlotCache;

        public void Initialize(JintExpression left, JintExpression right)
        {
            if (left is not JintIdentifierExpression identifier)
            {
                return;
            }

            switch (right)
            {
                case JintConstantExpression { Value: JsNumber number }:
                    _identifier = identifier;
                    _constant = number._value;
                    break;
                case JintIdentifierExpression rightIdentifier:
                    _identifier = identifier;
                    _rightIdentifier = rightIdentifier;
                    break;
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool TryGetInt32Operands(EvaluationContext context, out int left, out int right)
        {
            left = 0;
            right = 0;

            var identifier = _identifier;
            if (identifier is null
                || !SlotOperand.TryEnter(context, out var engine, out var env)
                || !SlotOperand.TryReadNumber(identifier, ref _slotCache, engine, env, out var leftValue))
            {
                return false;
            }

            double rightValue;
            var rightIdentifier = _rightIdentifier;
            if (rightIdentifier is null)
            {
                rightValue = _constant;
            }
            else if (!SlotOperand.TryReadNumber(rightIdentifier, ref _rightSlotCache, engine, env, out rightValue))
            {
                return false;
            }

            // int32-representable check: NaN/±Infinity/fractional values fail the round-trip
            // equality and decline; -0 passes and converts to +0 exactly like ToInt32
            left = (int) leftValue;
            right = (int) rightValue;
            return left == leftValue && right == rightValue;
        }
    }

    /// <summary>
    /// Unboxed operand lane for the arithmetic operators (+ - * /) over identifier and
    /// numeric-constant leaf shapes (`a * b`, `x - 1`, `2 * x`). Both operands are read as raw
    /// doubles through the slot/global caches — pure reads, so a decline (non-number binding,
    /// TDZ, slot miss) falls into the generic path which replays left-then-right evaluation with
    /// no observable double effect. For two runtime-proven Numbers the spec operator degenerates
    /// to the Number:: op, which IEEE double arithmetic implements exactly (including the
    /// sign-of-zero rules), and JsNumber.Create normalizes integral results to the same
    /// Integer-typed instances the boxed arms produce, so downstream integer fast paths stay
    /// armed. Embedded directly as a struct in Minus/Times/Divide (almost always numeric —
    /// same precedent as the comparison classes' embedded lane); Plus wraps it in
    /// <see cref="BoxedNumericOperandLane"/> because string-concat Plus nodes are numerous and
    /// should pay one reference field, not an embedded slot-cache pair, for a lane they never
    /// arm. The embedded form matters on hit-heavy loops: a separate lane object costs an extra
    /// dereference (cache line) per evaluation.
    /// </summary>
    private protected struct NumericOperandLane
    {
        private JintIdentifierExpression? _leftIdentifier;   // null => _leftConstant
        private JintIdentifierExpression? _rightIdentifier;  // null => _rightConstant
        private double _leftConstant;
        private double _rightConstant;
        private bool _armed;
        private SlotLocationCache _leftSlotCache;
        private SlotLocationCache _rightSlotCache;

        public readonly bool IsArmed => _armed;

        public void Initialize(JintExpression left, JintExpression right)
        {
            var leftIdentifier = left as JintIdentifierExpression;
            var rightIdentifier = right as JintIdentifierExpression;

            // constant-op-constant is folded before these nodes are built; requiring at least one
            // identifier keeps the lane off shapes other machinery owns
            if (leftIdentifier is null && rightIdentifier is null)
            {
                return;
            }

            double leftConstant = 0;
            if (leftIdentifier is null)
            {
                if (left is not JintConstantExpression { Value: JsNumber leftNumber })
                {
                    return;
                }
                leftConstant = leftNumber._value;
            }

            double rightConstant = 0;
            if (rightIdentifier is null)
            {
                if (right is not JintConstantExpression { Value: JsNumber rightNumber })
                {
                    return;
                }
                rightConstant = rightNumber._value;
            }

            _leftIdentifier = leftIdentifier;
            _leftConstant = leftConstant;
            _rightIdentifier = rightIdentifier;
            _rightConstant = rightConstant;
            _armed = true;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool TryGetOperands(EvaluationContext context, out double left, out double right)
        {
            left = _leftConstant;
            right = _rightConstant;

            if (!_armed || !SlotOperand.TryEnter(context, out var engine, out var env))
            {
                return false;
            }

            var leftIdentifier = _leftIdentifier;
            if (leftIdentifier is not null && !SlotOperand.TryReadNumber(leftIdentifier, ref _leftSlotCache, engine, env, out left))
            {
                return false;
            }

            var rightIdentifier = _rightIdentifier;
            return rightIdentifier is null || SlotOperand.TryReadNumber(rightIdentifier, ref _rightSlotCache, engine, env, out right);
        }
    }

    /// <summary>
    /// Heap-allocated <see cref="NumericOperandLane"/> for PlusBinaryExpression: allocated only
    /// when the operand shape matches at build time, so the many string-concat Plus nodes carry
    /// a single null reference field instead of the embedded lane struct.
    /// </summary>
    private protected sealed class BoxedNumericOperandLane
    {
        public NumericOperandLane Lane;

        public static BoxedNumericOperandLane? TryBuild(JintExpression left, JintExpression right)
        {
            var lane = new NumericOperandLane();
            lane.Initialize(left, right);
            return lane.IsArmed ? new BoxedNumericOperandLane { Lane = lane } : null;
        }
    }

    /// <summary>
    /// Whole-tree lane for sum-of-products arithmetic over pure-readable numeric leaves —
    /// `M1[i][0]*M2[0][j] + M1[i][1]*M2[1][j] + …`, the dromaeo-3d-cube MMulti/VMulti kernel shape,
    /// which otherwise boxes a transient JsNumber per binary node. The whole tree is computed on
    /// raw doubles (the spec arithmetic — integer-valued leaves produce identical results) and
    /// boxed once by the consumer.
    ///
    /// Armed only for trees of two or more ± terms that are ALL products — a shape integer-heavy
    /// workloads don't produce, so their dedicated per-op integer paths never see this probe.
    /// Leaves are numeric constants, slot/global identifiers and dense computed reads with
    /// identifier bases: every runtime read is pure, so a decline (any leaf missing the dense
    /// fast path or not holding a Number) falls back to generic tree evaluation with no
    /// observable double effects.
    /// </summary>
    internal sealed class SumOfProductsLane
    {
        private struct Leaf
        {
            public byte Kind;                                    // 0 constant, 1 identifier, 2 a[i], 3 a[i][j]
            public double Constant;
            public JintIdentifierExpression? Identifier;          // identifier leaf, or member base
            public JintIdentifierExpression? Index1Identifier;    // first index (null => Constant1)
            public JintIdentifierExpression? Index2Identifier;    // second index (null => Constant2)
            public uint ConstantIndex1;
            public uint ConstantIndex2;
            public SlotLocationCache Cache;
            public SlotLocationCache Index1Cache;
            public SlotLocationCache Index2Cache;
        }

        private readonly Leaf[] _leaves;      // term k = leaves[2k] * leaves[2k+1]
        private readonly bool[] _negated;     // sign per term (a right operand of Minus flips)

        private SumOfProductsLane(Leaf[] leaves, bool[] negated)
        {
            _leaves = leaves;
            _negated = negated;
        }

        internal static SumOfProductsLane? TryBuild(JintExpression expression)
        {
            var leaves = new List<Leaf>();
            var negated = new List<bool>();
            if (!CollectTerms(expression, leaves, negated) || negated.Count < 2)
            {
                return null;
            }

            return new SumOfProductsLane(leaves.ToArray(), negated.ToArray());
        }

        private static bool CollectTerms(JintExpression expression, List<Leaf> leaves, List<bool> negated)
        {
            // Only left-deep chains arm (the natural parse of `p1 + p2 - p3 …`), so the linear
            // left-to-right fold reproduces the tree's association — and therefore its floating
            // point rounding — exactly. A parenthesized right-nested sum stays on the generic path.
            switch (expression)
            {
                case PlusBinaryExpression plus:
                    return CollectTerms(plus._left, leaves, negated)
                           && CollectProduct(plus._right, negate: false, leaves, negated);
                case MinusBinaryExpression minus:
                    return CollectTerms(minus._left, leaves, negated)
                           && CollectProduct(minus._right, negate: true, leaves, negated);
                case TimesBinaryExpression times:
                    return CollectProduct(times, negate: false, leaves, negated);
                default:
                    return false;
            }
        }

        private static bool CollectProduct(JintExpression expression, bool negate, List<Leaf> leaves, List<bool> negated)
        {
            if (expression is not TimesBinaryExpression times
                || !TryClassifyLeaf(times._left, out var left)
                || !TryClassifyLeaf(times._right, out var right))
            {
                return false;
            }

            leaves.Add(left);
            leaves.Add(right);
            negated.Add(negate);
            return negated.Count <= 8;
        }

        private static bool TryClassifyLeaf(JintExpression expression, out Leaf leaf)
        {
            leaf = default;
            switch (expression)
            {
                case JintConstantExpression { Value: JsNumber number }:
                    leaf.Kind = 0;
                    leaf.Constant = number._value;
                    return true;

                case JintIdentifierExpression identifier:
                    leaf.Kind = 1;
                    leaf.Identifier = identifier;
                    return true;

                case JintMemberExpression member when member.TryGetComputedIndexShape(out var objectExpression, out var indexIdentifier, out var constantIndex):
                    if (objectExpression is JintIdentifierExpression identifierBase)
                    {
                        // a[i] / a[0]
                        leaf.Kind = 2;
                        leaf.Identifier = identifierBase;
                        leaf.Index1Identifier = indexIdentifier;
                        leaf.ConstantIndex1 = constantIndex;
                        return true;
                    }

                    if (objectExpression is JintMemberExpression innerMember
                        && innerMember.TryGetComputedIndexShape(out var innerObject, out var innerIndexIdentifier, out var innerConstantIndex)
                        && innerObject is JintIdentifierExpression chainBase)
                    {
                        // m[i][j] / m[i][0] — the matrix-kernel leaf
                        leaf.Kind = 3;
                        leaf.Identifier = chainBase;
                        leaf.Index1Identifier = innerIndexIdentifier;
                        leaf.ConstantIndex1 = innerConstantIndex;
                        leaf.Index2Identifier = indexIdentifier;
                        leaf.ConstantIndex2 = constantIndex;
                        return true;
                    }

                    return false;

                default:
                    return false;
            }
        }

        public bool TryEvaluate(EvaluationContext context, out double result)
        {
            result = 0;

            if (!SlotOperand.TryEnter(context, out var engine, out var env))
            {
                return false;
            }

            var leaves = _leaves;
            var negated = _negated;

            // the first term seeds the accumulator (never negated in a left-deep chain) — seeding
            // with +0 would inject a phantom term and lose a -0 sum's sign.
            // The lane always carries at least the two seed leaves, so take a bounds-check-free
            // reference to element 0 (MA0212) and reach element 1 through Unsafe.Add.
            ref var seedLeaf = ref MemoryMarshal.GetReference(leaves.AsSpan());
            if (!TryReadLeaf(ref seedLeaf, engine, env, out var seedLeft)
                || !TryReadLeaf(ref Unsafe.Add(ref seedLeaf, 1), engine, env, out var seedRight))
            {
                return false;
            }

            result = seedLeft * seedRight;
            for (var term = 1; term < negated.Length; term++)
            {
                if (!TryReadLeaf(ref leaves[2 * term], engine, env, out var left)
                    || !TryReadLeaf(ref leaves[2 * term + 1], engine, env, out var right))
                {
                    result = 0;
                    return false;
                }

                var product = left * right;
                result = negated[term] ? result - product : result + product;
            }

            return true;
        }

        private static bool TryReadLeaf(ref Leaf leaf, Engine engine, Environments.Environment env, out double value)
        {
            switch (leaf.Kind)
            {
                case 0:
                    value = leaf.Constant;
                    return true;

                case 1:
                    return SlotOperand.TryReadNumber(leaf.Identifier!, ref leaf.Cache, engine, env, out value);

                default:
                    value = 0;
                    if (!SlotOperand.TryReadSlotValue(leaf.Identifier!, ref leaf.Cache, engine, env, out var baseValue)
                        || baseValue is not JsArray array
                        || !array.CanUseFastAccess)
                    {
                        return false;
                    }

                    if (!TryReadIndex(leaf.Index1Identifier, ref leaf.Index1Cache, leaf.ConstantIndex1, engine, env, out var index)
                        || !array.TryGetValueFast(index, out var element))
                    {
                        return false;
                    }

                    if (leaf.Kind == 3)
                    {
                        if (element is not JsArray innerArray
                            || !innerArray.CanUseFastAccess
                            || !TryReadIndex(leaf.Index2Identifier, ref leaf.Index2Cache, leaf.ConstantIndex2, engine, env, out var innerIndex)
                            || !innerArray.TryGetValueFast(innerIndex, out element))
                        {
                            return false;
                        }
                    }

                    if (element is JsNumber number)
                    {
                        value = number._value;
                        return true;
                    }

                    return false;
            }
        }

        private static bool TryReadIndex(JintIdentifierExpression? indexIdentifier, ref SlotLocationCache cache, uint constantIndex, Engine engine, Environments.Environment env, out uint index)
        {
            if (indexIdentifier is null)
            {
                index = constantIndex;
                return true;
            }

            index = 0;
            if (!SlotOperand.TryReadSlotNumber(indexIdentifier, ref cache, engine, env, out var indexNumber))
            {
                return false;
            }

            index = (uint) indexNumber;
            return index == indexNumber;
        }
    }

    /// <summary>
    /// Fused lane for the `identifier % numericConstant == numericConstant` test — the
    /// stopwatch.js if-chain shape. Reads the identifier through the same slot/global arms as
    /// <see cref="NumericConstantComparisonLane"/> and computes the whole test on raw doubles
    /// via <see cref="JintExpression.RemainderUnboxed"/>, which implements Number::remainder
    /// exactly (int32 lane for integral operands, IEEE 754 fmod otherwise), so the fused
    /// result is spec-exact for any proven-Number operand: NaN dividends/divisors (and % 0)
    /// compare false, v % ±Infinity == v, and ±0 results compare equal under IEEE ==.
    /// </summary>
    private protected struct ModuloEqualityLane
    {
        private JintIdentifierExpression? _identifier;
        private double _divisor;
        private double _expected;
        private SlotLocationCache _slotCache;

        public void Initialize(JintExpression left, JintExpression right)
        {
            if (left is ModuloBinaryExpression { _left: JintIdentifierExpression identifier, _right: JintConstantExpression { Value: JsNumber divisor } }
                && right is JintConstantExpression { Value: JsNumber expected })
            {
                _identifier = identifier;
                _divisor = divisor._value;
                _expected = expected._value;
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool TryEvaluate(EvaluationContext context, out bool equal)
        {
            equal = false;

            var identifier = _identifier;
            if (identifier is null || context.OperatorOverloadingAllowed)
            {
                return false;
            }

            var engine = context.Engine;
            var env = engine.ExecutionContext.LexicalEnvironment;
            if (!_slotCache.TryResolve(engine, env, identifier.Identifier, out var environment, out var slotIndex)
                || !environment.TryGetNumberSlotForRead(slotIndex, out var value))
            {
                if (identifier._cachedGlobalEnv is null || !TryReadGlobalNumber(identifier, engine, env, out value))
                {
                    return false;
                }
            }

            equal = RemainderUnboxed(value, _divisor) == _expected;
            return true;
        }
    }

    /// <summary>
    /// Evaluates both operands with proper suspension checks for async/generator functions.
    /// Returns false if evaluation was suspended (caller should return early).
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    protected bool TryEvaluateOperands(EvaluationContext context, out JsValue left, out JsValue right)
    {
        if (_maySuspend)
        {
            return TryEvaluateSuspendableOperands(context, out left, out right);
        }

        left = _left.GetValue(context);
        right = _right.GetValue(context);
        return true;
    }

    private bool TryEvaluateSuspendableOperands(EvaluationContext context, out JsValue left, out JsValue right)
    {
        var suspendable = context.Engine?.ExecutionContext.Suspendable;
        if (suspendable is { IsResuming: true }
            && suspendable.Data.TryTake(this, out LeftOperandSuspendData? suspendData))
        {
            left = suspendData.LeftValue;
        }
        else
        {
            left = _left.GetValue(context);
            if (context.IsSuspended())
            {
                right = JsValue.Undefined;
                return false;
            }
        }

        right = _right.GetValue(context);
        if (context.IsSuspended())
        {
            if (suspendable is not null)
            {
                suspendable.Data.GetOrCreate<LeftOperandSuspendData>(this).LeftValue = left;
            }

            return false;
        }

        return true;
    }

    private readonly record struct MethodResolverState(JsCallArguments Arguments);

    /// <summary>
    /// Calls the CLR operator this pair of operands selects, if there is one. A reflection-free publication
    /// answers <see langword="false"/> through <see cref="HostInterop"/>; the selection rules are on
    /// <see cref="TryOperatorOverloadingWithReflection"/>.
    /// </summary>
    /// <remarks>
    /// Only a pair with at least one <see cref="IsHostOperand">host operand</see> is offered to the lookup. The
    /// other operand may be anything, so <c>v + 1</c> and <c>'s' + v</c> still find a host's <c>(T, double)</c> and
    /// <c>(string, T)</c> operators.
    /// </remarks>
    internal static bool TryOperatorOverloading(
        EvaluationContext context,
        JsValue leftValue,
        JsValue rightValue,
        string? clrName,
        [NotNullWhen(true)] out object? result)
    {
        if (!IsHostOperand(leftValue) && !IsHostOperand(rightValue))
        {
            result = null;
            return false;
        }

        return HostInterop.Instance.TryBinaryOperator(context, leftValue, rightValue, clrName, out result);
    }

    /// <summary>
    /// Whether <paramref name="value"/> is a CLR object projected into script, which is what makes an operator
    /// expression eligible for a CLR operator at all.
    /// </summary>
    /// <remarks>
    /// The lookup reads an operand's CLR form, <see cref="JsValue.ToObject"/>, and a value the engine created has
    /// one too: a BigInt is a <see cref="BigInteger"/>, a string a <see cref="string"/>, a Date a
    /// <see cref="DateTime"/>, and each of those declares operators of its own. Offering them let <c>5n + 1n</c>
    /// answer a wrapped <see cref="BigInteger"/>, <c>5n + 1</c> skip its <c>TypeError</c>, the difference of two
    /// Dates be a <see cref="TimeSpan"/> and two String objects with the same contents be loosely equal. Their
    /// meaning is the specification's, whatever the option says; the option is for host types.
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool IsHostOperand(JsValue value) => value.IsObject() && value is IObjectWrapper;

    /// <summary>
    /// The reflection lane behind <see cref="TryOperatorOverloading"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// What is remembered is the <em>candidate set</em> — the operator methods the two types declare under
    /// this name — and choosing between them runs on every evaluation. Selection is
    /// <see cref="InteropHelper.FindBestMatch"/>, which scores each candidate against the actual arguments,
    /// and several of its rules read the argument's <em>value</em>: a number is a perfect fit for a
    /// <c>byte</c> parameter when it lands inside that range and no match at all when it does not. Every
    /// JavaScript number reaches a cache key as <see cref="double"/>, so a resolution keyed on the two CLR
    /// types answered <c>m + 300</c> with whatever <c>m + 5</c> had selected — an
    /// <see cref="OverflowException"/> out of <c>Execute</c> in one order and the wrong overload, silently,
    /// in the other (#3567).
    /// </para>
    /// <para>
    /// Scoring also reads two things the embedder configures — <c>Options.Interop.ValueCoercion</c>, which
    /// the gray-zone rule consults, and the installed <see cref="ClrTypeConverter"/>, whose answer is the
    /// last rule outright — so neither belongs to a shared cache either (#3424). Running selection per
    /// evaluation is what keeps all three out of it: the candidate set is a pure function of the operator
    /// name and the two types, so one process-wide table serves every engine, and nothing an engine or an
    /// argument decides is stored anywhere.
    /// </para>
    /// <para>
    /// The scan the table saves is the expensive half; scoring one or two candidates is not. A pair with no
    /// operator at all — the common case for a binary expression over host objects — leaves through the
    /// empty candidate set without allocating the argument array, and a single candidate is scored without
    /// allocating a candidate list.
    /// </para>
    /// </remarks>
    internal static bool TryOperatorOverloadingWithReflection(
        EvaluationContext context,
        JsValue leftValue,
        JsValue rightValue,
        string? clrName,
        [NotNullWhen(true)] out object? result)
    {
        var left = leftValue.ToObject();
        var right = rightValue.ToObject();

        if (left != null && right != null)
        {
            var candidates = GetOperatorCandidates(clrName, left.GetType(), right.GetType());
            if (candidates.Length > 0)
            {
                var engine = context.Engine;
                var arguments = new[] { leftValue, rightValue };
                foreach (var (method, _, _) in InteropHelper.FindBestMatch(engine, candidates, static (_, state) => state.Arguments, new MethodResolverState(arguments)))
                {
                    Exception? thrown = null;
                    try
                    {
                        if (!method.TryCall(engine, null, arguments, out var answer))
                        {
                            continue;
                        }

                        result = answer;
                    }
                    catch (Exception e) when (HostException.MayReachScript(engine, e) && ExceptionFilter.Keep(e, ref thrown))
                    {
                        // MethodDescriptor.TryCall has already unwrapped the invoke, so `thrown` is the host's own
                        // exception and its InnerException is that exception's cause.
                        HostException.EndCall(engine, thrown);
                        result = null;
                        return false;
                    }

                    // outside the catch-all above so a constraint exception is not laundered into
                    // a TargetInvocationException
                    engine.CheckAmortizedConstraintsAtHostBoundary();
                    return true;
                }
            }
        }

        result = null;
        return false;
    }

    /// <summary>
    /// The two-parameter operator methods named <paramref name="clrName"/> that either operand type declares,
    /// scanned once per triple and shared by every engine in the process.
    /// </summary>
    private static MethodDescriptor[] GetOperatorCandidates(
        string? clrName,
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicMethods)] Type leftType,
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicMethods)] Type rightType)
    {
        var key = new OperatorKey(clrName, leftType, rightType);
        if (_operatorCandidates.TryGetValue(key, out var candidates))
        {
            return candidates;
        }

        // Written out rather than passed to GetOrAdd's factory because a lambda parameter cannot carry
        // [DynamicallyAccessedMembers]: the annotation the caller already promised would be dropped on the
        // way into the closure and every trimming build would report the scan as unannotated.
        List<MethodInfo>? matching = null;
        CollectOperatorMethods(leftType, clrName, ref matching);
        CollectOperatorMethods(rightType, clrName, ref matching);

        candidates = matching is null ? [] : MethodDescriptor.Build(matching);

        // racy, we don't care: both racers scanned the same two types for the same name
        _operatorCandidates.TryAdd(key, candidates);
        return candidates;
    }

    private static void CollectOperatorMethods(
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicMethods)] Type type,
        string? clrName,
        ref List<MethodInfo>? matching)
    {
        foreach (var method in type.GetOperatorOverloadMethods())
        {
            if (string.Equals(method.Name, clrName, StringComparison.Ordinal) && method.GetParameters().Length == 2)
            {
                matching ??= [];

                // The two operand types are scanned separately and the same operator can be on both lists —
                // `T + T`, or a derived operand whose FlattenHierarchy scan reports the base's operator
                // alongside the base itself. A duplicate candidate is scored a second time on every
                // evaluation and, being a second survivor, costs the single-candidate lane its list-free
                // path. The lists are two or three entries long, so the linear scan is the cheap way to say
                // it, and it is paid once per key.
                if (!matching.Contains(method))
                {
                    matching.Add(method);
                }
            }
        }
    }

    internal static JintExpression Build(NonLogicalBinaryExpression expression)
    {
        JintBinaryExpression? result = null;
        switch (expression.Operator)
        {
            case Operator.StrictEquality:
                result = TryBuildFusedStrictEquality(expression, invert: false) ?? new StrictlyEqualBinaryExpression(expression);
                break;
            case Operator.StrictInequality:
                result = TryBuildFusedStrictEquality(expression, invert: true) ?? new StrictlyNotEqualBinaryExpression(expression);
                break;
            case Operator.LessThan:
                result = new LessBinaryExpression(expression);
                break;
            case Operator.GreaterThan:
                result = new GreaterBinaryExpression(expression);
                break;
            case Operator.Addition:
                if (TryBuildAdditionChain(expression, out var concatExpr))
                {
                    return concatExpr;
                }
                result = new PlusBinaryExpression(expression);
                break;
            case Operator.Subtraction:
                result = new MinusBinaryExpression(expression);
                break;
            case Operator.Multiplication:
                result = new TimesBinaryExpression(expression);
                break;
            case Operator.Division:
                result = new DivideBinaryExpression(expression);
                break;
            case Operator.Equality:
                result = TryBuildFusedLooseEquality(expression, invert: false);
                result ??= new EqualBinaryExpression(expression);
                break;
            case Operator.Inequality:
                result = TryBuildFusedLooseEquality(expression, invert: true);
                result ??= new EqualBinaryExpression(expression, invert: true);
                break;
            case Operator.GreaterThanOrEqual:
                result = new CompareBinaryExpression(expression, leftFirst: true);
                break;
            case Operator.LessThanOrEqual:
                result = new CompareBinaryExpression(expression, leftFirst: false);
                break;
            case Operator.BitwiseAnd:
            case Operator.BitwiseOr:
            case Operator.BitwiseXor:
            case Operator.LeftShift:
            case Operator.RightShift:
            case Operator.UnsignedRightShift:
                result = new BitwiseBinaryExpression(expression);
                break;
            case Operator.InstanceOf:
                result = new InstanceOfBinaryExpression(expression);
                break;
            case Operator.Exponentiation:
                result = new ExponentiationBinaryExpression(expression);
                break;
            case Operator.Remainder:
                result = new ModuloBinaryExpression(expression);
                break;
            case Operator.In:
                result = new InBinaryExpression(expression);
                break;
            default:
                Throw.ArgumentOutOfRangeException(nameof(expression.Operator), "cannot handle operator");
                break;
        }

        if (expression.Operator != Operator.InstanceOf
            && expression.Operator != Operator.In
            && expression.Left is Literal leftLiteral
            && expression.Right is Literal rightLiteral)
        {
            var lval = JintLiteralExpression.ConvertToJsValue(leftLiteral);
            var rval = JintLiteralExpression.ConvertToJsValue(rightLiteral);

            if (lval is not null && rval is not null)
            {
                // we have fixed result
                try
                {
                    var context = new EvaluationContext();
                    return new JintConstantExpression(expression, (JsValue) result.EvaluateWithoutNodeTracking(context));
                }
                catch
                {
                    // probably caused an error and error reporting doesn't work without engine
                }
            }
        }

        return result;
    }

    /// <summary>
    /// Build-time fusion for the guard idioms `x === undefined`, `x === null`,
    /// `typeof x === "literal"`, `x === true` and `x === "literal"` (plus the !== forms): the
    /// constant side is known statically, so the fused node evaluates only the interesting operand
    /// and answers with one type test, one reference compare or one Equals call — no evaluation
    /// of the constant side and no generic strict-equality dispatch. Returns null when the
    /// expression is not one of these shapes (including when both sides are constants, which keeps
    /// the existing literal-vs-literal constant fold).
    /// </summary>
    private static JintBinaryExpression? TryBuildFusedStrictEquality(NonLogicalBinaryExpression expression, bool invert)
    {
        // typeof x === "literal" (either orientation)
        if (expression.Left is NonUpdateUnaryExpression { Operator: Operator.TypeOf } && expression.Right is Literal { Value: string rightString })
        {
            return new TypeofStrictEqualityExpression(expression, typeofIsLeft: true, MapTypeofResultSingleton(rightString), invert);
        }

        if (expression.Right is NonUpdateUnaryExpression { Operator: Operator.TypeOf } && expression.Left is Literal { Value: string leftString })
        {
            return new TypeofStrictEqualityExpression(expression, typeofIsLeft: false, MapTypeofResultSingleton(leftString), invert);
        }

        // x === undefined / x === null (either orientation)
        var leftSingleton = GetKnownSingletonType(expression.Left);
        var rightSingleton = GetKnownSingletonType(expression.Right);
        if (rightSingleton is not null && leftSingleton is null)
        {
            return new SingletonStrictEqualityExpression(expression, operandIsLeft: true, rightSingleton.Value, invert);
        }

        if (leftSingleton is not null && rightSingleton is null)
        {
            return new SingletonStrictEqualityExpression(expression, operandIsLeft: false, leftSingleton.Value, invert);
        }

        // x === undefined where the analysis did not fold `undefined`; only with `undefined` on the right, where the
        // operand is read first and nothing has to be parked across its suspension
        if (leftSingleton is null && IsRuntimeUndefinedCandidate(expression.Right) && !IsRuntimeUndefinedCandidate(expression.Left))
        {
            return new RuntimeUndefinedStrictEqualityExpression(expression, invert);
        }

        // x === true / x === "literal" (either orientation)
        if (expression.Right is Literal rightLiteral && expression.Left is not Literal && GetFusibleLiteralValue(rightLiteral) is { } rightValue)
        {
            return new LiteralStrictEqualityExpression(expression, operandIsLeft: true, rightValue, invert);
        }

        if (expression.Left is Literal leftLiteral && expression.Right is not Literal && GetFusibleLiteralValue(leftLiteral) is { } leftValue)
        {
            return new LiteralStrictEqualityExpression(expression, operandIsLeft: false, leftValue, invert);
        }

        return null;
    }

    // The same conversion the literal operand evaluates through, so the fused node compares against
    // exactly the value the generic path would.
    private static JsValue? GetFusibleLiteralValue(Literal literal)
        => JintLiteralExpression.ConvertToJsValue(literal) is { } value && value is JsBoolean or JsString ? value : null;

    /// <summary>
    /// Build-time fusion for the guard idioms `x == null` and `x == undefined` (plus the != forms):
    /// the constant side is known statically, so the fused node evaluates only the interesting
    /// operand and answers with one internal-type test — no evaluation of the constant side and no
    /// generic loose-equality dispatch. Loose equality against null/undefined is true exactly when
    /// the value is null, undefined, or has the [[IsHTMLDDA]] internal slot (Annex B), so the single
    /// mask covers all three. Returns null when the expression is not one of these shapes, including
    /// when BOTH sides are singletons (e.g. `null == undefined`) — that is left to the generic path,
    /// mirroring <see cref="TryBuildFusedStrictEquality"/>, so cross-singleton semantics are preserved.
    /// </summary>
    private static JintBinaryExpression? TryBuildFusedLooseEquality(NonLogicalBinaryExpression expression, bool invert)
    {
        var leftSingleton = GetKnownSingletonType(expression.Left);
        var rightSingleton = GetKnownSingletonType(expression.Right);

        if (leftSingleton is null && IsRuntimeUndefinedCandidate(expression.Right) && !IsRuntimeUndefinedCandidate(expression.Left))
        {
            return new RuntimeUndefinedLooseEqualityExpression(expression, invert);
        }

        if (rightSingleton is not null && leftSingleton is null)
        {
            return new SingletonLooseEqualityExpression(expression, operandIsLeft: true, invert);
        }

        if (leftSingleton is not null && rightSingleton is null)
        {
            return new SingletonLooseEqualityExpression(expression, operandIsLeft: false, invert);
        }

        return null;
    }

    // The identifier `undefined` is a singleton exactly when the static analysis folded it
    // (Environment.BindingName.CalculatedValue), which is what the identifier itself evaluates
    // through, so the fused semantics are exactly the unfused ones; an unanalyzed or shadowable
    // `undefined` is an ordinary operand. `null` is a literal; ConvertToJsValue screens out the literals
    // that don't convert statically (regex).
    private static InternalTypes? GetKnownSingletonType(Expression expression) => expression switch
    {
        Identifier { UserData: Jint.Runtime.Environments.Environment.BindingName { CalculatedValue: JsUndefined } } => InternalTypes.Undefined,
        Literal literal when JintLiteralExpression.ConvertToJsValue(literal) is JsNull => InternalTypes.Null,
        _ => null,
    };

    // The identifier `undefined` the analysis did not fold, which JintIdentifierExpression may fold at run time: the
    // same test its constructor makes.
    private static bool IsRuntimeUndefinedCandidate(Expression expression)
        => expression is Identifier { Name: "undefined" } identifier
           && identifier.UserData is not Jint.Runtime.Environments.Environment.BindingName { CalculatedValue: not null };

    // typeof only ever returns these interned singletons (JintTypeOfExpression.GetTypeOfString and
    // the unresolvable-reference shortcut), so a mapped literal compares by reference and an
    // unmapped literal can never match — the operand still evaluates for its side effects.
    private static JsString? MapTypeofResultSingleton(string literal) => literal switch
    {
        "undefined" => JsString.UndefinedString,
        "object" => JsString.ObjectString,
        "boolean" => JsString.BooleanString,
        "number" => JsString.NumberString,
        "bigint" => JsString.BigIntString,
        "string" => JsString.StringString,
        "symbol" => JsString.SymbolString,
        "function" => JsString.FunctionString,
        _ => null,
    };

    /// <summary>
    /// Detects left-recursive chains of '+' operations and flattens them into a single
    /// <see cref="AdditionChainExpression"/>, so a string-producing chain allocates its result once
    /// instead of materializing one intermediate string per '+'.
    /// </summary>
    private static bool TryBuildAdditionChain(
        NonLogicalBinaryExpression expression,
        [NotNullWhen(true)] out JintExpression? result)
    {
        result = null;

        // Only optimize chains of 3+ operands (at least 2 nested additions)
        if (expression.Left is not NonLogicalBinaryExpression { Operator: Operator.Addition })
        {
            return false;
        }

        // At least two, for the three operands or more that the test above guarantees.
        var additions = CollectAdditions(expression);

        // A chain whose opening pair is statically numeric can never become a string concatenation,
        // so leave it on PlusBinaryExpression and keep that node's unboxed numeric lanes
        // (BoxedNumericOperandLane / AreIntegerOperands) which the flattened form does not have.
        if (IsStaticallyNumeric(additions[0].Left) && IsStaticallyNumeric(additions[0].Right))
        {
            return false;
        }

        result = new AdditionChainExpression(expression, additions);

        // The flattened lane evaluates every operand from this node, past where the nested tree would have carried
        // probes on its spine, and the hoisting walk counts an operand below such a place as just past one, even in
        // a short chain that ends a longer one (`a + b + … || x || …`). So a chain whose nested form would have
        // carried one carries a probe of its own, ahead of all its operands: one level per nested addition, and one
        // for the deepest operand. Every chain over the interval does; a short one only at a depth near a multiple.
        if (SyntaxNesting.SpansEvaluationProbeDepth(additions.Length))
        {
            result = JintStackProbeExpression.Around(result);
        }

        return true;
    }

    /// <summary>
    /// True when an operand is a literal that is certainly a number, so no ToPrimitive call and no
    /// string outcome is possible from it.
    /// </summary>
    private static bool IsStaticallyNumeric(Expression expression)
        => expression is NumericLiteral;

    /// <summary>
    /// The additions of a chain, the first one to run first. Its operands are the left one of the first addition and the
    /// right one of each.
    /// </summary>
    private static NonLogicalBinaryExpression[] CollectAdditions(NonLogicalBinaryExpression expression)
    {
        // A loop down the left spine rather than a recursion: the chain is as deep as it has operands, and
        // the parser builds one of any length.
        var additions = new List<NonLogicalBinaryExpression>();
        Expression current = expression;
        while (current is NonLogicalBinaryExpression { Operator: Operator.Addition } addition)
        {
            additions.Add(addition);
            current = addition.Left;
        }

        additions.Reverse();
        return additions.ToArray();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool AreNonBigIntOperands(JsValue left, JsValue right)
    {
        return left._type != InternalTypes.BigInt && right._type != InternalTypes.BigInt;
    }

    private static void AssertValidBigIntArithmeticOperands(JsValue left, JsValue right, Node? location = null)
    {
        if (left.Type != right.Type)
        {
            Throw.TypeErrorNoEngine("Cannot mix BigInt and other types, use explicit conversions", location);
        }
    }

    /// <summary>
    /// Converts both operands with ToNumeric, the left one first. True when they are Numbers, false when they are
    /// BigInts; a mixed pair throws, with <paramref name="location"/> as the node of its
    /// <see cref="JavaScriptException.Location"/>, if given (see <see cref="EvaluationContext.ReportErrorsAt(Node)"/>).
    /// </summary>
    private static bool ToNumericOperands(EvaluationContext context, Node node, ref JsValue left, ref JsValue right, Node? location = null)
    {
        context.ReportErrorsAt(node, left, right);
        left = TypeConverter.ToNumeric(left);
        right = TypeConverter.ToNumeric(right);
        if (AreNonBigIntOperands(left, right))
        {
            return true;
        }

        AssertValidBigIntArithmeticOperands(left, right, location);
        return false;
    }

    /// <summary>
    /// Validates that BigInteger.Pow(base, exponent) won't produce an excessively large result.
    /// Limits result to <see cref="JsBigInt.MaxBitLength"/> bits (~125 KB) to prevent memory exhaustion.
    /// </summary>
    internal static void ValidateBigIntPowSize(Realm realm, BigInteger baseValue, int exponent)
    {
        if (exponent > 0)
        {
            var absBase = BigInteger.Abs(baseValue);
            if (absBase > BigInteger.One
                && (double) exponent * BigInteger.Log(absBase, 2.0) > JsBigInt.MaxBitLength)
            {
                Throw.RangeError(realm, "Maximum BigInt size exceeded");
            }
        }
    }

    /// <summary>
    /// Fused `x === undefined` / `x === null` (and the !== forms): only the interesting operand
    /// evaluates, and the answer is a single internal-type test. Strict equality against these
    /// singletons is exactly a type-identity check (IsHTMLDDA is only LOOSELY equal to them, so
    /// no carve-out is needed on the strict path).
    /// </summary>
    private sealed class SingletonStrictEqualityExpression : JintBinaryExpression
    {
        private readonly JintExpression _operand;
        private readonly InternalTypes _expectedType;
        private readonly bool _invert;

        public SingletonStrictEqualityExpression(NonLogicalBinaryExpression expression, bool operandIsLeft, InternalTypes expectedType, bool invert) : base(expression)
        {
            _operand = operandIsLeft ? _left : _right;
            _expectedType = expectedType;
            _invert = invert;
        }

        protected override object EvaluateInternal(EvaluationContext context)
        {
            var value = _operand.GetValue(context);
            if (_maySuspend && context.IsSuspended())
            {
                return JsValue.Undefined;
            }

            return (value._type == _expectedType) != _invert ? JsBoolean.True : JsBoolean.False;
        }

        public override bool GetBooleanValue(EvaluationContext context)
        {
            var value = _operand.GetValue(context);
            if (_maySuspend && context.IsSuspended())
            {
                return false;
            }

            return (value._type == _expectedType) != _invert;
        }
    }

    /// <summary>
    /// Fused `x === true` / `x === "literal"` (and the !== forms): only the interesting operand
    /// evaluates, and the literal is converted once, when the node is built. The comparison calls
    /// Equals from the same side as the generic strict-equality path, so the result is identical
    /// for every operand type.
    /// </summary>
    private sealed class LiteralStrictEqualityExpression : JintBinaryExpression
    {
        private readonly JintExpression _operand;
        private readonly bool _operandIsLeft;
        private readonly JsValue _literal;
        private readonly bool _invert;

        public LiteralStrictEqualityExpression(NonLogicalBinaryExpression expression, bool operandIsLeft, JsValue literal, bool invert) : base(expression)
        {
            _operand = operandIsLeft ? _left : _right;
            _operandIsLeft = operandIsLeft;
            _literal = literal;
            _invert = invert;
        }

        protected override object EvaluateInternal(EvaluationContext context)
        {
            var value = _operand.GetValue(context);
            if (_maySuspend && context.IsSuspended())
            {
                return JsValue.Undefined;
            }

            return IsEqual(value) != _invert ? JsBoolean.True : JsBoolean.False;
        }

        public override bool GetBooleanValue(EvaluationContext context)
        {
            var value = _operand.GetValue(context);
            if (_maySuspend && context.IsSuspended())
            {
                return false;
            }

            return IsEqual(value) != _invert;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private bool IsEqual(JsValue value) => _operandIsLeft ? value.Equals(_literal) : _literal.Equals(value);
    }

    /// <summary>
    /// Fused `x == null` / `x == undefined` (and the != forms): only the interesting operand
    /// evaluates, and the answer is a single internal-type test. Loose equality against null or
    /// undefined is true exactly when the value is null, undefined, or carries the [[IsHTMLDDA]]
    /// internal slot — Annex B makes `document.all == null` true — which is precisely the union of
    /// those three type bits (see JsNull.IsLooselyEqual / JsUndefined.IsLooselyEqual).
    /// The constant side is a `null` literal or the folded `undefined` identifier, both of which
    /// have <c>ToObject()</c> == null, so operator overloading can never apply here; the fusion is
    /// declined at build time when BOTH sides are singletons, preserving `null == undefined`.
    /// </summary>
    private sealed class SingletonLooseEqualityExpression : JintBinaryExpression
    {
        private const InternalTypes NullOrUndefinedOrHtmlDda = InternalTypes.Null | InternalTypes.Undefined | InternalTypes.IsHTMLDDA;

        private readonly JintExpression _operand;
        private readonly bool _invert;

        public SingletonLooseEqualityExpression(NonLogicalBinaryExpression expression, bool operandIsLeft, bool invert) : base(expression)
        {
            _operand = operandIsLeft ? _left : _right;
            _invert = invert;
        }

        protected override object EvaluateInternal(EvaluationContext context)
        {
            var value = _operand.GetValue(context);
            if (_maySuspend && context.IsSuspended())
            {
                return JsValue.Undefined;
            }

            var nullish = (value._type & NullOrUndefinedOrHtmlDda) != InternalTypes.Empty;
            return nullish != _invert ? JsBoolean.True : JsBoolean.False;
        }

        public override bool GetBooleanValue(EvaluationContext context)
        {
            var value = _operand.GetValue(context);
            if (_maySuspend && context.IsSuspended())
            {
                return false;
            }

            var nullish = (value._type & NullOrUndefinedOrHtmlDda) != InternalTypes.Empty;
            return nullish != _invert;
        }
    }

    /// <summary>
    /// `x === undefined` (and !==) for an <c>undefined</c> the static analysis did not fold. Once the read has been
    /// folded at run time (JintIdentifierExpression.TryFoldUndefinedAtRunTime) its name carries the value, so this
    /// answers with <see cref="SingletonStrictEqualityExpression"/>'s one type test, the fold's own test standing in
    /// for the read it replaces; until then, or for a read that is shadowed and never folds, it reads the identifier
    /// and compares as the generic strict equality does. The operand is evaluated first either way, as the left
    /// operand is, and the identifier can neither suspend nor run code, so nothing has to be parked for a resume.
    /// </summary>
    private sealed class RuntimeUndefinedStrictEqualityExpression : JintBinaryExpression
    {
        private readonly JintIdentifierExpression _undefined;
        private readonly bool _invert;

        public RuntimeUndefinedStrictEqualityExpression(NonLogicalBinaryExpression expression, bool invert) : base(expression)
        {
            _undefined = (JintIdentifierExpression) _right;
            _invert = invert;
        }

        protected override object EvaluateInternal(EvaluationContext context)
        {
            var value = _left.GetValue(context);
            if (_maySuspend && context.IsSuspended())
            {
                return JsValue.Undefined;
            }

            return Matches(context, value) ? JsBoolean.True : JsBoolean.False;
        }

        public override bool GetBooleanValue(EvaluationContext context)
        {
            var value = _left.GetValue(context);
            if (_maySuspend && context.IsSuspended())
            {
                return false;
            }

            return Matches(context, value);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private bool Matches(EvaluationContext context, JsValue value)
        {
            var equal = _undefined.Identifier.CalculatedValue is not null
                ? value._type == InternalTypes.Undefined
                : value == _undefined.GetValue(context);
            return equal != _invert;
        }
    }

    /// <summary>
    /// `x == undefined` (and !=) for an <c>undefined</c> the static analysis did not fold; see
    /// <see cref="RuntimeUndefinedStrictEqualityExpression"/>. Folded, it answers with
    /// <see cref="SingletonLooseEqualityExpression"/>'s mask, except where operator overloading is on: the generic
    /// path then asks the operand's CLR type first, and so does this.
    /// </summary>
    private sealed class RuntimeUndefinedLooseEqualityExpression : JintBinaryExpression
    {
        private const InternalTypes NullOrUndefinedOrHtmlDda = InternalTypes.Null | InternalTypes.Undefined | InternalTypes.IsHTMLDDA;

        private readonly JintIdentifierExpression _undefined;
        private readonly bool _invert;

        public RuntimeUndefinedLooseEqualityExpression(NonLogicalBinaryExpression expression, bool invert) : base(expression)
        {
            _undefined = (JintIdentifierExpression) _right;
            _invert = invert;
        }

        protected override object EvaluateInternal(EvaluationContext context)
        {
            var value = _left.GetValue(context);
            if (_maySuspend && context.IsSuspended())
            {
                return JsValue.Undefined;
            }

            if (_undefined.Identifier.CalculatedValue is not null && !context.OperatorOverloadingAllowed)
            {
                var nullish = (value._type & NullOrUndefinedOrHtmlDda) != InternalTypes.Empty;
                return nullish != _invert ? JsBoolean.True : JsBoolean.False;
            }

            return CompareGeneric(context, value);
        }

        public override bool GetBooleanValue(EvaluationContext context)
        {
            var value = _left.GetValue(context);
            if (_maySuspend && context.IsSuspended())
            {
                return false;
            }

            if (_undefined.Identifier.CalculatedValue is not null && !context.OperatorOverloadingAllowed)
            {
                return ((value._type & NullOrUndefinedOrHtmlDda) != InternalTypes.Empty) != _invert;
            }

            return TypeConverter.ToBoolean(CompareGeneric(context, value));
        }

        // EqualBinaryExpression's path from its operator-overloading probe on
        [MethodImpl(MethodImplOptions.NoInlining)]
        private JsValue CompareGeneric(EvaluationContext context, JsValue left)
        {
            var right = _undefined.GetValue(context);
            if (context.OperatorOverloadingAllowed
                && TryOperatorOverloading(context, left, right, _invert ? "op_Inequality" : "op_Equality", out var opResult))
            {
                return JsValue.FromObject(context.Engine, opResult);
            }

            return AreLooselyEqual(context, _expression, left, right) != _invert ? JsBoolean.True : JsBoolean.False;
        }
    }

    /// <summary>
    /// Fused `typeof x === "literal"` (and !==): the typeof side evaluates through the normal
    /// JintTypeOfExpression — keeping the unresolvable-identifier shortcut and host-object
    /// classification untouched — and since typeof only ever produces the interned JsString
    /// singletons, the comparison is a reference test against the singleton the literal mapped
    /// to at build time (null for a literal typeof can never produce).
    /// </summary>
    private sealed class TypeofStrictEqualityExpression : JintBinaryExpression
    {
        private readonly JintExpression _typeofExpression;
        private readonly JsString? _expectedSingleton;
        private readonly bool _invert;

        public TypeofStrictEqualityExpression(NonLogicalBinaryExpression expression, bool typeofIsLeft, JsString? expectedSingleton, bool invert) : base(expression)
        {
            _typeofExpression = typeofIsLeft ? _left : _right;
            _expectedSingleton = expectedSingleton;
            _invert = invert;
        }

        protected override object EvaluateInternal(EvaluationContext context)
        {
            var actual = _typeofExpression.GetValue(context);
            if (_maySuspend && context.IsSuspended())
            {
                return JsValue.Undefined;
            }

            return ReferenceEquals(actual, _expectedSingleton) != _invert ? JsBoolean.True : JsBoolean.False;
        }

        public override bool GetBooleanValue(EvaluationContext context)
        {
            var actual = _typeofExpression.GetValue(context);
            if (_maySuspend && context.IsSuspended())
            {
                return false;
            }

            return ReferenceEquals(actual, _expectedSingleton) != _invert;
        }
    }

    private sealed class StrictlyEqualBinaryExpression : JintBinaryExpression
    {
        private NumericConstantComparisonLane _numericLane;
        private ModuloEqualityLane _moduloLane;

        public StrictlyEqualBinaryExpression(NonLogicalBinaryExpression expression) : base(expression)
        {
            _numericLane.Initialize(_left, _right);
            _moduloLane.Initialize(_left, _right);
        }

        protected override object EvaluateInternal(EvaluationContext context)
        {
            if (_numericLane.TryGetOperands(context, out var unboxedLeft, out var unboxedRight))
            {
                return unboxedLeft == unboxedRight ? JsBoolean.True : JsBoolean.False;
            }

            if (_moduloLane.TryEvaluate(context, out var moduloEqual))
            {
                return moduloEqual ? JsBoolean.True : JsBoolean.False;
            }

            if (!TryEvaluateOperands(context, out var left, out var right))
            {
                return JsValue.Undefined;
            }

            var equal = left == right;
            return equal ? JsBoolean.True : JsBoolean.False;
        }

        public override bool GetBooleanValue(EvaluationContext context)
        {
            if (_numericLane.TryGetOperands(context, out var unboxedLeft, out var unboxedRight))
            {
                return unboxedLeft == unboxedRight;
            }

            if (_moduloLane.TryEvaluate(context, out var moduloEqual))
            {
                return moduloEqual;
            }

            if (!TryEvaluateOperands(context, out var left, out var right))
            {
                return false;
            }

            return left == right;
        }
    }

    private sealed class StrictlyNotEqualBinaryExpression : JintBinaryExpression
    {
        private NumericConstantComparisonLane _numericLane;
        private ModuloEqualityLane _moduloLane;

        public StrictlyNotEqualBinaryExpression(NonLogicalBinaryExpression expression) : base(expression)
        {
            _numericLane.Initialize(_left, _right);
            _moduloLane.Initialize(_left, _right);
        }

        protected override object EvaluateInternal(EvaluationContext context)
        {
            if (_numericLane.TryGetOperands(context, out var unboxedLeft, out var unboxedRight))
            {
                return unboxedLeft == unboxedRight ? JsBoolean.False : JsBoolean.True;
            }

            if (_moduloLane.TryEvaluate(context, out var moduloEqual))
            {
                return moduloEqual ? JsBoolean.False : JsBoolean.True;
            }

            if (!TryEvaluateOperands(context, out var left, out var right))
            {
                return JsValue.Undefined;
            }

            return left == right ? JsBoolean.False : JsBoolean.True;
        }

        public override bool GetBooleanValue(EvaluationContext context)
        {
            if (_numericLane.TryGetOperands(context, out var unboxedLeft, out var unboxedRight))
            {
                return unboxedLeft != unboxedRight;
            }

            if (_moduloLane.TryEvaluate(context, out var moduloEqual))
            {
                return !moduloEqual;
            }

            if (!TryEvaluateOperands(context, out var left, out var right))
            {
                return false;
            }

            return left != right;
        }
    }

    private sealed class LessBinaryExpression : JintBinaryExpression
    {
        private NumericConstantComparisonLane _numericLane;

        public LessBinaryExpression(NonLogicalBinaryExpression expression) : base(expression)
        {
            _numericLane.Initialize(_left, _right);
        }

        protected override object EvaluateInternal(EvaluationContext context)
        {
            if (_numericLane.TryGetOperands(context, out var unboxedLeft, out var unboxedRight))
            {
                return unboxedLeft < unboxedRight ? JsBoolean.True : JsBoolean.False;
            }

            if (!TryEvaluateOperands(context, out var left, out var right))
            {
                return JsValue.Undefined;
            }

            if (context.OperatorOverloadingAllowed
                && TryOperatorOverloading(context, left, right, "op_LessThan", out var opResult))
            {
                return JsValue.FromObject(context.Engine, opResult);
            }

            return IsLess(context, _expression, left, right) ? JsBoolean.True : JsBoolean.False;
        }

        // Almost every loop ends with this test, and the loop is faster with the whole of it inside. The JIT took the
        // method in by itself only as long as it was larger, so this asks for it.
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public override bool GetBooleanValue(EvaluationContext context)
        {
            if (_numericLane.TryGetOperands(context, out var unboxedLeft, out var unboxedRight))
            {
                return unboxedLeft < unboxedRight;
            }

            if (!_maySuspend && context.CanEvaluateUnboxed)
            {
                var leftVal = _left.EvaluateNumberOrValue(context, out var leftNum);
                var rightVal = _right.EvaluateNumberOrValue(context, out var rightNum);
                if (leftVal is null && rightVal is null)
                {
                    return leftNum < rightNum;
                }

                return IsLess(context, _expression, leftVal ?? JsNumber.Create(leftNum), rightVal ?? JsNumber.Create(rightNum));
            }

            if (!TryEvaluateOperands(context, out var left, out var right))
            {
                return false;
            }

            if (context.OperatorOverloadingAllowed
                && TryOperatorOverloading(context, left, right, "op_LessThan", out var opResult))
            {
                return TypeConverter.ToBoolean(JsValue.FromObject(context.Engine, opResult));
            }

            return IsLess(context, _expression, left, right);
        }
    }

    private sealed class GreaterBinaryExpression : JintBinaryExpression
    {
        private NumericConstantComparisonLane _numericLane;

        public GreaterBinaryExpression(NonLogicalBinaryExpression expression) : base(expression)
        {
            _numericLane.Initialize(_left, _right);
        }

        protected override object EvaluateInternal(EvaluationContext context)
        {
            if (_numericLane.TryGetOperands(context, out var unboxedLeft, out var unboxedRight))
            {
                return unboxedLeft > unboxedRight ? JsBoolean.True : JsBoolean.False;
            }

            if (!TryEvaluateOperands(context, out var left, out var right))
            {
                return JsValue.Undefined;
            }

            if (context.OperatorOverloadingAllowed
                && TryOperatorOverloading(context, left, right, "op_GreaterThan", out var opResult))
            {
                return JsValue.FromObject(context.Engine, opResult);
            }

            return IsGreater(context, _expression, left, right) ? JsBoolean.True : JsBoolean.False;
        }

        // As in LessBinaryExpression.
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public override bool GetBooleanValue(EvaluationContext context)
        {
            if (_numericLane.TryGetOperands(context, out var unboxedLeft, out var unboxedRight))
            {
                return unboxedLeft > unboxedRight;
            }

            if (!_maySuspend && context.CanEvaluateUnboxed)
            {
                var leftVal = _left.EvaluateNumberOrValue(context, out var leftNum);
                var rightVal = _right.EvaluateNumberOrValue(context, out var rightNum);
                if (leftVal is null && rightVal is null)
                {
                    return leftNum > rightNum;
                }

                return IsGreater(context, _expression, leftVal ?? JsNumber.Create(leftNum), rightVal ?? JsNumber.Create(rightNum));
            }

            if (!TryEvaluateOperands(context, out var left, out var right))
            {
                return false;
            }

            if (context.OperatorOverloadingAllowed
                && TryOperatorOverloading(context, left, right, "op_GreaterThan", out var opResult))
            {
                return TypeConverter.ToBoolean(JsValue.FromObject(context.Engine, opResult));
            }

            return IsGreater(context, _expression, left, right);
        }
    }

    /// <summary>
    /// A single <c>+</c>. Not sealed so <see cref="AdditionChainExpression"/> can derive from it and
    /// reach the pairwise behaviour — including the unboxed numeric lanes, which are built per operand
    /// pair and so have no flattened equivalent — through a non-virtual <c>base</c> call.
    /// </summary>
    private class PlusBinaryExpression : JintBinaryExpression
    {
        private readonly BoxedNumericOperandLane? _numericLane;

        public PlusBinaryExpression(NonLogicalBinaryExpression expression)
            : base(expression, BuildLeftOperand(expression.Left), JintStackProbeExpression.BuildOperand(expression.Right))
        {
            _numericLane = BoxedNumericOperandLane.TryBuild(_left, _right);
        }

        /// <summary>
        /// Builds the left operand of a <c>+</c> that is itself a chain of <c>+</c> as the nested node directly,
        /// without asking <see cref="TryBuildAdditionChain"/> again. The chain was decided at its outermost
        /// <c>+</c>: a sub-chain shares its opening pair, so a numeric chain declines at every level, and a
        /// flattened chain only ever reaches its nested tree through the outermost node's pairwise lane. Asking
        /// anyway re-walked the rest of the chain at every level, and gave each level a copy of its operands:
        /// time and memory quadratic in a chain's length. The chain's opening pair still goes through
        /// <c>JintExpression.Build</c>, which folds a pair of literals into a constant.
        /// </summary>
        private static JintExpression BuildLeftOperand(Expression left)
        {
            if (left is NonLogicalBinaryExpression { Operator: Operator.Addition, Left: NonLogicalBinaryExpression { Operator: Operator.Addition } } addition
                && addition.UserData is not JintExpression)
            {
                // The recursion JintExpression.Build would have taken, so it probes as Build does.
                JintExpression nested;
                using (SyntaxNesting.Enter())
                {
                    nested = new PlusBinaryExpression(addition);
                }

                return JintStackProbeExpression.AtProbeDepth(addition, nested);
            }

            return JintStackProbeExpression.BuildOperand(left);
        }

        internal override JsValue? EvaluateNumberOrValue(EvaluationContext context, out double number)
        {
            if (_numericLane is not null && _numericLane.Lane.TryGetOperands(context, out var unboxedLeft, out var unboxedRight))
            {
                number = unboxedLeft + unboxedRight;
                return null;
            }

            if (!_maySuspend && context.CanEvaluateUnboxed)
            {
                return EvaluatePlusNumberOrValue(context, out number);
            }

            return base.EvaluateNumberOrValue(context, out number);
        }

        // Not a part of EvaluateInternal, which would clear a stack frame of twice the size on every call.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private JsValue? EvaluatePlusNumberOrValue(EvaluationContext context, out double number)
        {
            var leftVal = _left.EvaluateNumberOrValue(context, out var leftNum);
            var rightVal = _right.EvaluateNumberOrValue(context, out var rightNum);
            if (leftVal is null && rightVal is null)
            {
                number = leftNum + rightNum;
                return null;
            }

            return Add(context, _expression, leftVal ?? JsNumber.Create(leftNum), rightVal ?? JsNumber.Create(rightNum), out number);
        }

        protected override object EvaluateInternal(EvaluationContext context)
        {
            if (_numericLane is not null && _numericLane.Lane.TryGetOperands(context, out var unboxedLeft, out var unboxedRight))
            {
                return JsNumber.Create(unboxedLeft + unboxedRight);
            }

            if (!_maySuspend && context.CanEvaluateUnboxed)
            {
                return BoxNumber(EvaluatePlusNumberOrValue(context, out var num), num);
            }

            if (!TryEvaluateOperands(context, out var left, out var right))
            {
                return JsValue.Undefined;
            }

            if (context.OperatorOverloadingAllowed
                && TryOperatorOverloading(context, left, right, "op_Addition", out var opResult))
            {
                return JsValue.FromObject(context.Engine, opResult);
            }

            return BoxNumber(Add(context, _expression, left, right, out var number), number);
        }
    }

    /// <summary>
    /// <c>left + right</c> on evaluated operands: a Number in <paramref name="number"/> with null returned, or a string or
    /// BigInt (https://tc39.es/ecma262/#sec-applystringornumericbinaryoperator). An error is reported at
    /// <paramref name="node"/>.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static JsValue? Add(EvaluationContext context, Node node, JsValue left, JsValue right, out double number)
    {
        if (left.IsNumber() && right.IsNumber())
        {
            number = Unsafe.As<JsNumber>(left)._value + Unsafe.As<JsNumber>(right)._value;
            return null;
        }

        return AddConverted(context, node, left, right, out number);
    }

    private static JsValue? AddConverted(EvaluationContext context, Node node, JsValue left, JsValue right, out double number)
    {
        context.ReportErrorsAt(node);
        var lprim = TypeConverter.ToPrimitive(left);
        var rprim = TypeConverter.ToPrimitive(right);
        return NumberOrValue(ApplyAdditionToPrimitives(context, lprim, rprim), out number);
    }

    /// <summary>
    /// The primitive half of ApplyStringOrNumericBinaryOperator for '+': both operands have already
    /// been through ToPrimitive. Shared by <see cref="PlusBinaryExpression"/> and the pairwise fold
    /// in <see cref="AdditionChainExpression"/> so the two stay in lockstep.
    /// </summary>
    /// <remarks>
    /// The BigInt test reads the primitives rather than the pre-ToPrimitive operands, matching the
    /// spec (ApplyStringOrNumericBinaryOperator classifies after ToPrimitive). The only difference
    /// this makes is which TypeError message a BigInt-wrapper-plus-non-BigInt raises; both spellings
    /// throw TypeError, as required.
    /// </remarks>
    internal static JsValue ApplyAdditionToPrimitives(EvaluationContext context, JsValue lprim, JsValue rprim)
    {
        if (lprim.IsString() || rprim.IsString())
        {
            // Two operands that are already strings — a '+' between two string-valued expressions — need
            // no coercion at all: each keeps its own representation, so a large one is never materialized
            // just to be copied, and JsString.Concat decides whether the result is worth deferring, which
            // is what keeps `s = s + x` in a loop linear.
            if (lprim is JsString left && rprim is JsString right)
            {
                // Checked before the result is built, deferred or not. The realm is resolved only inside
                // the cold branch, so the warm path pays one widened add and one compare.
                if ((long) left.Length + right.Length > JsString.MaxLength)
                {
                    Throw.RangeError(context.Engine.Realm, "Invalid string length");
                }

                return JsString.Concat(left, right, context);
            }

            return ConcatWithCoercedOperand(context, lprim, rprim);
        }

        if (AreNonBigIntOperands(lprim, rprim))
        {
            return JsNumber.Create(TypeConverter.ToNumber(lprim) + TypeConverter.ToNumber(rprim));
        }

        AssertValidBigIntArithmeticOperands(lprim, rprim);
        return JsBigInt.Create(TypeConverter.ToBigInt(lprim) + TypeConverter.ToBigInt(rprim));
    }

    /// <summary>
    /// The concatenating pair where one side is not a string yet — <c>n + "x"</c>, the shape a formatted
    /// value takes. That side coerces to text, and the <see cref="JsString"/> wrapper a uniform coercion
    /// would put around that text is allocated only on the branch that actually defers: below the cutoff
    /// the result is copied out of the characters themselves, so the wrapper would be allocated and
    /// unwrapped in the same breath.
    /// </summary>
    /// <remarks>
    /// The left operand is coerced before the right one — <c>ToString</c> of a symbol throws, and which
    /// side throws first is observable — and each side's length is read from whichever form it took,
    /// both of which answer it without materializing anything.
    /// </remarks>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static JsString ConcatWithCoercedOperand(EvaluationContext context, JsValue lprim, JsValue rprim)
    {
        var left = lprim as JsString;
        var leftText = left is null ? TypeConverter.ToStringNonString(lprim) : null;
        var right = rprim as JsString;
        var rightText = right is null ? TypeConverter.ToStringNonString(rprim) : null;

        var leftLength = leftText?.Length ?? left!.Length;
        var rightLength = rightText?.Length ?? right!.Length;
        if ((long) leftLength + rightLength > JsString.MaxLength)
        {
            Throw.RangeError(context.Engine.Realm, "Invalid string length");
        }

        if (leftLength + rightLength < JsString.MinDeferredConcatenationLength)
        {
            return JsString.Create(string.Concat(leftText ?? left!.ToString(), rightText ?? right!.ToString()));
        }

        return JsString.Concat(left ?? JsString.Create(leftText!), right ?? JsString.Create(rightText!), context);
    }

    /// <summary>
    /// A left-recursive chain of '+' operations (<c>a + b + c [+ d ...]</c>) flattened into one node.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Left-associativity means that once the first operation yields a string, every later '+' in the
    /// chain is also a string concatenation. So the chain's kind can be decided once, from the first
    /// two primitives: if either is a string, the whole chain is coerced in a single pass. A short
    /// result is then allocated exactly once, where the nested <see cref="PlusBinaryExpression"/> form
    /// materializes one intermediate string per '+' — for a 3-operand chain that is one extra copy of
    /// the first two operands.
    /// </para>
    /// <para>
    /// A long result is instead folded through <see cref="JsString.Concat"/>, which defers the copy into
    /// an immutable node, so a chain that accumulates (<c>s = s + a + b</c>) never copies its
    /// accumulator. This is the same decision the two-operand form makes; deciding it here as well is
    /// what keeps the flattened chain from being the one shape that stayed quadratic.
    /// </para>
    /// <para>
    /// Which side of that line a chain lands on is read off the operand lengths, and until it has been
    /// read each operand is held in whichever form its coercion already produced — see
    /// <c>AdditionChainExpression.Coerce</c>. A chain that lands on the short side then allocates its
    /// result and the one array its operands live in, and nothing per operand beyond the characters the
    /// coercion had to produce anyway; the deferred representation is not something a chain pays for
    /// before it uses it.
    /// </para>
    /// <para>
    /// Evaluation order matches ApplyStringOrNumericBinaryOperator exactly: evaluate operand 0,
    /// evaluate operand 1, ToPrimitive 0, ToPrimitive 1, then evaluate-and-ToPrimitive each remaining
    /// operand in turn. Interleaving matters because ToPrimitive on an object runs user code
    /// (<c>valueOf</c>/<c>toString</c>/<c>@@toPrimitive</c>), so the relative order of those calls and
    /// the operand evaluations is observable.
    /// </para>
    /// </remarks>
    private sealed class AdditionChainExpression : PlusBinaryExpression
    {
        private enum ChainKind : byte
        {
            Unknown = 0,
            String,
            NotString,
        }

        // See CollectAdditions. An error is reported at the addition it belongs to, as in the nested tree: operand i, but
        // for the first, is the right one of addition i - 1.
        private readonly NonLogicalBinaryExpression[] _additions;
        private JintExpression[]? _operands;

        // The depth, as probes are placed, this node was built at: its operands are built lazily, from the top of a
        // fresh build, and are placed as the nested tree's copies of them were (see EnsureInitialized).
        private readonly int _probeDepth;

        /// <summary>
        /// What the opening pair of this chain produced last time it ran. A performance hint, but
        /// only where no operand can suspend: it selects between two lanes whose suspend/resume
        /// protocols are incompatible — this node stores <see cref="AdditionChainSuspendData"/>
        /// under itself as the key, the nested tree stores <c>LeftOperandSuspendData</c> under the
        /// same key — and one handler node serves every live generator/async invocation of the
        /// declaration. Honouring a latch where an operand suspends therefore let one invocation
        /// completing numerically divert another invocation's resume into the other lane, which
        /// re-evaluated already-evaluated operands and cast the stored suspend data to the wrong
        /// type. The gate below reads it only when no operand can suspend, which is what makes a
        /// stale value (or a benign race on it) cost at most a mispredicted path.
        /// </summary>
        private ChainKind _kind;

        public AdditionChainExpression(NonLogicalBinaryExpression expression, NonLogicalBinaryExpression[] additions)
            : base(expression)
        {
            _additions = additions;
            _probeDepth = SyntaxNesting.ProbeDepth;
        }

        private void EnsureInitialized()
        {
            if (_operands is not null)
            {
                return;
            }

            _operands = BuildOperands();
        }

        /// <summary>
        /// Builds the flattened lane's own copy of every operand, each as though at the depth the nested tree built
        /// its copy: the last operand one level below this node, the first two one level below the deepest
        /// <c>+</c>. The hoisting walk counted an operand that is itself an operator chain as more levels of the
        /// chain it ends, and an operand built from the top of a fresh build would carry its probes elsewhere.
        /// </summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        private JintExpression[] BuildOperands()
        {
            var count = _additions.Length + 1;
            var operands = new JintExpression[count];
            for (var i = 0; i < count; i++)
            {
                using (SyntaxNesting.BuildAsIfAt(_probeDepth + count - Math.Max(i, 1)))
                {
                    operands[i] = Build(i == 0 ? _additions[0].Left : _additions[i - 1].Right);
                }
            }

            return operands;
        }

        internal override JsValue? EvaluateNumberOrValue(EvaluationContext context, out double number)
        {
            if (_kind == ChainKind.NotString && !_maySuspend && context.CanEvaluateUnboxed)
            {
                return base.EvaluateNumberOrValue(context, out number);
            }

            var val = (JsValue) EvaluateInternal(context);
            if (val.IsNumber())
            {
                number = Unsafe.As<JsNumber>(val)._value;
                return null;
            }

            number = 0;
            return val;
        }

        protected override object EvaluateInternal(EvaluationContext context)
        {
            EnsureInitialized();

            // A chain that did not produce a string last time gains nothing from flattening, and
            // CLR operator overloading hooks the pre-ToPrimitive operand pair of each individual '+',
            // which the flattened form never forms. Both defer to the nested tree. The overloading
            // test has to happen at runtime: a Prepared script can be shared between engines that
            // differ on the option. Nothing has been evaluated yet here, so handing the whole chain
            // over is side-effect free.
            //
            // The _kind hint is honoured only where no operand can suspend (see the field's remarks):
            // both lanes keep their suspend data under this node, so a lane change between a suspension
            // and its resume hands one lane's state to the other. OperatorOverloadingAllowed is per-engine
            // constant and _maySuspend per node, so the lane an invocation starts in is the lane it
            // resumes in.
            if (context.OperatorOverloadingAllowed || (_kind == ChainKind.NotString && !_maySuspend))
            {
                return base.EvaluateInternal(context);
            }

            var operands = _operands!;
            var count = operands.Length;

            // With no operand that can suspend, none of the resume bookkeeping below is reachable. That
            // is the overwhelmingly common case, and it gets to keep its operands in locals instead of
            // a buffer. (Only a syntax tree a host put together itself runs an await outside a frame
            // that can suspend.)
            var engine = context.Engine;
            if (!_maySuspend || engine.ExecutionContext.Suspendable is not { } suspendable)
            {
                return EvaluateWithoutSuspension(context, operands, count);
            }

            var suspendDataDictionary = suspendable.Data;

            JsValue[] buffer;
            int nextEvaluate;
            int nextPrimitive;
            int nextFold;
            JsValue? accumulator;
            if (suspendable.IsResuming
                && suspendDataDictionary.TryTake(this, out AdditionChainSuspendData? suspendData))
            {
                buffer = suspendData.Buffer;
                nextEvaluate = suspendData.NextEvaluate;
                nextPrimitive = suspendData.NextPrimitive;
                nextFold = suspendData.NextFold;
                accumulator = suspendData.Accumulator;
            }
            else
            {
                buffer = engine._jsValueArrayPool.RentArray(count);
                nextEvaluate = 0;
                nextPrimitive = 0;
                nextFold = 0;
                accumulator = null;
            }

            var suspended = false;
            try
            {
                // The opening pair is evaluated before either is coerced; from then on each operand is
                // coerced and folded into the result before the next one is evaluated. Folding as we
                // go is what keeps a fold's TypeError (ToString of a Symbol, a BigInt/Number mix)
                // ahead of the later operands' side effects, exactly as the pairwise spec algorithm
                // and EvaluateWithoutSuspension order them.
                while (nextFold < count)
                {
                    var target = nextFold == 0 ? 2 : nextFold + 1;

                    while (nextEvaluate < target)
                    {
                        buffer[nextEvaluate] = operands[nextEvaluate].GetValue(context);
                        if (context.IsSuspended())
                        {
                            suspended = true;
                            Suspend(buffer, nextEvaluate, nextPrimitive, nextFold, accumulator);
                            return JsValue.Undefined;
                        }

                        nextEvaluate++;
                    }

                    // nothing is evaluated from here to the end of this round
                    context.ReportErrorsAt(_additions[Math.Max(nextFold - 1, 0)]);
                    while (nextPrimitive < target)
                    {
                        buffer[nextPrimitive] = TypeConverter.ToPrimitive(buffer[nextPrimitive]);
                        if (context.IsSuspended())
                        {
                            suspended = true;
                            Suspend(buffer, nextEvaluate, nextPrimitive, nextFold, accumulator);
                            return JsValue.Undefined;
                        }

                        nextPrimitive++;
                    }

                    if (nextFold == 0)
                    {
                        // Left-associativity decides the whole chain from the opening pair.
                        if (buffer[0].IsString() || buffer[1].IsString())
                        {
                            _kind = ChainKind.String;
                            buffer[0] = TypeConverter.ToJsString(buffer[0]);
                            buffer[1] = TypeConverter.ToJsString(buffer[1]);
                        }
                        else
                        {
                            // Later evaluations of a numeric chain skip straight to the nested tree.
                            _kind = ChainKind.NotString;
                            accumulator = ApplyAdditionToPrimitives(context, buffer[0], buffer[1]);
                        }

                        nextFold = 2;
                        continue;
                    }

                    if (accumulator is null)
                    {
                        // String chain: each operand's text replaces its primitive in the buffer, so
                        // the coercion happens now and the result is still concatenated in a single
                        // allocation once the last operand has arrived.
                        buffer[nextFold] = TypeConverter.ToJsString(buffer[nextFold]);
                    }
                    else
                    {
                        // Numeric chain: fold pairwise, exactly as the nested tree would. Each step's
                        // accumulator is already a primitive, so it needs no further ToPrimitive.
                        accumulator = ApplyAdditionToPrimitives(context, accumulator, buffer[nextFold]);
                    }

                    nextFold++;
                }

                return accumulator ?? ConcatAll(context, buffer, count);
            }
            finally
            {
                if (!suspended)
                {
                    // Kept alive in suspend data when suspended; released on both normal completion
                    // and an exception thrown out of an operand.
                    engine._jsValueArrayPool.ReturnArray(buffer);
                }
            }

            void Suspend(JsValue[] pending, int evaluateCursor, int primitiveCursor, int foldCursor, JsValue? pendingAccumulator)
            {
                var data = suspendDataDictionary.GetOrCreate<AdditionChainSuspendData>(this);
                data.Buffer = pending;
                data.NextEvaluate = evaluateCursor;
                data.NextPrimitive = primitiveCursor;
                data.NextFold = foldCursor;
                data.Accumulator = pendingAccumulator;
            }
        }

        /// <summary>
        /// The no-suspension path: operands live in locals, so a 3- or 4-operand chain — nearly all of
        /// them — touches no buffer at all, and a chain that folds numerically allocates nothing
        /// beyond its result.
        /// </summary>
        private object EvaluateWithoutSuspension(EvaluationContext context, JintExpression[] operands, int count)
        {
            // Opening pair: both evaluated before either is coerced.
            var raw0 = operands[0].GetValue(context);
            var raw1 = operands[1].GetValue(context);
            context.ReportErrorsAt(_additions[0], raw0, raw1);
            var p0 = TypeConverter.ToPrimitive(raw0);
            var p1 = TypeConverter.ToPrimitive(raw1);

            if (!p0.IsString() && !p1.IsString())
            {
                _kind = ChainKind.NotString;
                var accumulator = ApplyAdditionToPrimitives(context, p0, p1);
                for (var i = 2; i < count; i++)
                {
                    var raw = operands[i].GetValue(context);
                    context.ReportErrorsAt(_additions[i - 1], accumulator, raw);
                    accumulator = ApplyAdditionToPrimitives(context, accumulator, TypeConverter.ToPrimitive(raw));
                }

                return accumulator;
            }

            _kind = ChainKind.String;
            var s0 = Coerce(p0);
            var s1 = Coerce(p1);

            if (count == 3)
            {
                var s2 = NextOperandCoerced(context, operands, 2);
                return ConcatThree(context, s0, s1, s2);
            }

            if (count == 4)
            {
                var s2 = NextOperandCoerced(context, operands, 2);
                var s3 = NextOperandCoerced(context, operands, 3);
                return ConcatFour(context, s0, s1, s2, s3);
            }

            var parts = new object[count];
            parts[0] = s0;
            parts[1] = s1;
            long total = LengthOf(s0) + (long) LengthOf(s1);
            for (var i = 2; i < count; i++)
            {
                var next = NextOperandCoerced(context, operands, i);
                parts[i] = next;
                total += LengthOf(next);
            }

            CheckConcatenationLength(context, total);
            return ConcatMany(context, parts, total);
        }

        /// <summary>
        /// Evaluates one trailing operand and coerces it, in that order — past the opening pair each
        /// operand is coerced before the next one is evaluated.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private object NextOperandCoerced(EvaluationContext context, JintExpression[] operands, int index)
        {
            var value = operands[index].GetValue(context);
            context.ReportErrorsAt(_additions[index - 1], value);
            return Coerce(TypeConverter.ToPrimitive(value));
        }

        /// <summary>
        /// One operand's ToString, held in whichever of two forms costs nothing to produce: the
        /// <see cref="JsString"/> it already was — whose representation has to survive, because
        /// flattening it here is exactly the copy the deferred lane exists to avoid — or the plain text
        /// a non-string primitive coerces to, which is what the eager concatenation below the cutoff
        /// wants and needs no <see cref="JsString"/> wrapper around it.
        /// </summary>
        /// <remarks>
        /// <see cref="TypeConverter.ToJsString"/> produces the same characters, but wraps that text in a
        /// <see cref="JsString"/> the eager path unwraps again immediately — one dead object per
        /// non-string operand, on every evaluation of a chain like <c>y + '-' + m + '-' + d</c>. Both
        /// forms answer <see cref="LengthOf"/> without materializing anything, which is all the cutoff
        /// is decided on, so nothing is given up by deciding after the coercion rather than before it.
        /// </remarks>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static object Coerce(JsValue primitive)
            => primitive is JsString value ? (object) value : TypeConverter.ToStringNonString(primitive);

        /// <inheritdoc cref="Coerce"/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static int LengthOf(object operand)
            => operand is string text ? text.Length : Unsafe.As<JsString>(operand).Length;

        /// <inheritdoc cref="Coerce"/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static string TextOf(object operand)
            => operand as string ?? Unsafe.As<JsString>(operand).ToString();

        /// <inheritdoc cref="Coerce"/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static JsString JsStringOf(object operand)
            => operand as JsString ?? JsString.Create(Unsafe.As<string>(operand));

        /// <summary>
        /// The chain's whole result, in the two shapes it can take: a short one is concatenated in the
        /// single allocation the flattened chain exists to produce, and a long one is folded
        /// left-to-right through <see cref="JsString.Concat"/>, which defers the copy — so a chain that
        /// accumulates (<c>s = s + a + b</c>) never copies its accumulator, exactly as the two-operand
        /// form does not. Both callers — the direct path and the resumed one — share these, so the
        /// decision cannot drift between them.
        /// </summary>
        private static JsString ConcatThree(EvaluationContext context, object s0, object s1, object s2)
        {
            var total = (long) LengthOf(s0) + LengthOf(s1) + LengthOf(s2);
            CheckConcatenationLength(context, total);

            if (total >= JsString.MinDeferredConcatenationLength)
            {
                return JsString.Concat(JsString.Concat(JsStringOf(s0), JsStringOf(s1), context), JsStringOf(s2), context);
            }

            return JsString.Create(string.Concat(TextOf(s0), TextOf(s1), TextOf(s2)));
        }

        /// <inheritdoc cref="ConcatThree"/>
        private static JsString ConcatFour(EvaluationContext context, object s0, object s1, object s2, object s3)
        {
            var total = (long) LengthOf(s0) + LengthOf(s1) + LengthOf(s2) + LengthOf(s3);
            CheckConcatenationLength(context, total);

            if (total >= JsString.MinDeferredConcatenationLength)
            {
                return JsString.Concat(JsString.Concat(JsString.Concat(JsStringOf(s0), JsStringOf(s1), context), JsStringOf(s2), context), JsStringOf(s3), context);
            }

            return JsString.Create(string.Concat(TextOf(s0), TextOf(s1), TextOf(s2), TextOf(s3)));
        }

        /// <inheritdoc cref="ConcatThree"/>
        /// <remarks>
        /// The five-or-more form, whose caller has already summed and checked the total — the 3- and
        /// 4-operand ones exist to keep the <see cref="string"/>[]-free <c>string.Concat</c> overloads.
        /// </remarks>
        private static JsString ConcatMany(EvaluationContext context, object[] parts, long total)
        {
            if (total >= JsString.MinDeferredConcatenationLength)
            {
                var accumulator = JsString.Concat(JsStringOf(parts[0]), JsStringOf(parts[1]), context);
                for (var i = 2; i < parts.Length; i++)
                {
                    accumulator = JsString.Concat(accumulator, JsStringOf(parts[i]), context);
                }

                return accumulator;
            }

            return JsString.Create(ConcatEagerly(parts));
        }

        /// <summary>
        /// Joins a chain whose whole result is below the cutoff, in the one allocation that result is.
        /// </summary>
        /// <remarks>
        /// The <see cref="string"/>[] that <see cref="string.Concat(string[])"/> takes would be a second
        /// array on every such chain, on top of the array the operands already live in — and on a chain
        /// this short those two arrays cost more than the copy the cutoff has already declined to defer.
        /// The stack buffer is sized by the cutoff, so it is never grown and, the assembly being built
        /// with <c>SkipLocalsInit</c>, never zeroed either; the method stays out of its caller's frame
        /// because that frame is live while the operands — and any user code they reach — are evaluated.
        /// </remarks>
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static string ConcatEagerly(object[] parts)
        {
            var builder = new ValueStringBuilder(stackalloc char[JsString.MinDeferredConcatenationLength]);
            foreach (var part in parts)
            {
                builder.Append(TextOf(part));
            }

            Debug.Assert(builder.Length < JsString.MinDeferredConcatenationLength, "the cutoff is what keeps the stack buffer from growing");
            return builder.ToString();
        }

        /// <summary>
        /// Refuses a concatenation whose result would exceed <see cref="JsString.MaxLength"/>, before
        /// the single allocation that would produce it. The caller has already summed the operand
        /// lengths into a <see cref="long"/> — one widened add per operand — so the check itself is a
        /// compare against a constant, and the realm is resolved only inside the cold branch.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void CheckConcatenationLength(EvaluationContext context, long length)
        {
            if (length > JsString.MaxLength)
            {
                Throw.RangeError(context.Engine.Realm, "Invalid string length");
            }
        }

        /// <summary>
        /// Joins every operand of a chain that suspended at least once. The buffer already holds each
        /// operand's coerced <see cref="JsString"/>, so this only has to make the same call the direct
        /// path makes, through the same three helpers.
        /// </summary>
        private static JsString ConcatAll(EvaluationContext context, JsValue[] buffer, int count)
        {
            if (count == 3)
            {
                return ConcatThree(context, Coerce(buffer[0]), Coerce(buffer[1]), Coerce(buffer[2]));
            }

            if (count == 4)
            {
                return ConcatFour(context, Coerce(buffer[0]), Coerce(buffer[1]), Coerce(buffer[2]), Coerce(buffer[3]));
            }

            var parts = new object[count];
            long total = 0;
            for (var i = 0; i < count; i++)
            {
                var next = Coerce(buffer[i]);
                parts[i] = next;
                total += LengthOf(next);
            }

            CheckConcatenationLength(context, total);
            return ConcatMany(context, parts, total);
        }
    }

    private sealed class MinusBinaryExpression : JintBinaryExpression
    {
        private NumericOperandLane _numericLane;

        public MinusBinaryExpression(NonLogicalBinaryExpression expression) : base(expression)
        {
            _numericLane.Initialize(_left, _right);
        }

        internal override JsValue? EvaluateNumberOrValue(EvaluationContext context, out double number)
        {
            if (_numericLane.TryGetOperands(context, out var unboxedLeft, out var unboxedRight))
            {
                number = unboxedLeft - unboxedRight;
                return null;
            }

            if (!_maySuspend && context.CanEvaluateUnboxed)
            {
                return EvaluateMinusNumberOrValue(context, out number);
            }

            return base.EvaluateNumberOrValue(context, out number);
        }

        private JsBigInt? EvaluateMinusNumberOrValue(EvaluationContext context, out double number)
        {
            var leftVal = _left.EvaluateNumberOrValue(context, out var leftNum);
            var rightVal = _right.EvaluateNumberOrValue(context, out var rightNum);
            if (leftVal is null && rightVal is null)
            {
                number = leftNum - rightNum;
                return null;
            }

            return Subtract(context, _expression, leftVal ?? JsNumber.Create(leftNum), rightVal ?? JsNumber.Create(rightNum), out number);
        }

        protected override object EvaluateInternal(EvaluationContext context)
        {
            if (_numericLane.TryGetOperands(context, out var unboxedLeft, out var unboxedRight))
            {
                return JsNumber.Create(unboxedLeft - unboxedRight);
            }

            if (!_maySuspend && context.CanEvaluateUnboxed)
            {
                return BoxNumber(EvaluateMinusNumberOrValue(context, out var num), num);
            }

            if (!TryEvaluateOperands(context, out var left, out var right))
            {
                return JsValue.Undefined;
            }

            if (context.OperatorOverloadingAllowed
                && TryOperatorOverloading(context, left, right, "op_Subtraction", out var opResult))
            {
                return JsValue.FromObject(context.Engine, opResult);
            }

            return BoxNumber(Subtract(context, _expression, left, right, out var number), number);
        }
    }

    /// <summary>
    /// <c>left - right</c> on evaluated operands: a Number in <paramref name="number"/> with null returned, or a BigInt
    /// (https://tc39.es/ecma262/#sec-applystringornumericbinaryoperator). An error is reported at <paramref name="node"/>.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static JsBigInt? Subtract(EvaluationContext context, Node node, JsValue left, JsValue right, out double number)
    {
        if (left.IsNumber() && right.IsNumber())
        {
            number = Unsafe.As<JsNumber>(left)._value - Unsafe.As<JsNumber>(right)._value;
            return null;
        }

        return SubtractConverted(context, node, left, right, out number);
    }

    private static JsBigInt? SubtractConverted(EvaluationContext context, Node node, JsValue left, JsValue right, out double number)
    {
        if (ToNumericOperands(context, node, ref left, ref right))
        {
            number = Unsafe.As<JsNumber>(left)._value - Unsafe.As<JsNumber>(right)._value;
            return null;
        }

        number = 0;
        return JsBigInt.Create(left.AsBigInt() - right.AsBigInt());
    }

    private sealed class TimesBinaryExpression : JintBinaryExpression
    {
        private NumericOperandLane _numericLane;

        public TimesBinaryExpression(NonLogicalBinaryExpression expression) : base(expression)
        {
            _numericLane.Initialize(_left, _right);
        }

        internal override JsValue? EvaluateNumberOrValue(EvaluationContext context, out double number)
        {
            if (_numericLane.TryGetOperands(context, out var unboxedLeft, out var unboxedRight))
            {
                number = unboxedLeft * unboxedRight;
                return null;
            }

            if (!_maySuspend && context.CanEvaluateUnboxed)
            {
                return EvaluateTimesNumberOrValue(context, out number);
            }

            return base.EvaluateNumberOrValue(context, out number);
        }

        private JsBigInt? EvaluateTimesNumberOrValue(EvaluationContext context, out double number)
        {
            var leftVal = _left.EvaluateNumberOrValue(context, out var leftNum);
            var rightVal = _right.EvaluateNumberOrValue(context, out var rightNum);
            if (leftVal is null && rightVal is null)
            {
                number = leftNum * rightNum;
                return null;
            }

            return Multiply(context, _expression, leftVal ?? JsNumber.Create(leftNum), rightVal ?? JsNumber.Create(rightNum), out number);
        }

        protected override object EvaluateInternal(EvaluationContext context)
        {
            if (_numericLane.TryGetOperands(context, out var unboxedLeft, out var unboxedRight))
            {
                // raw-double multiply is Number::multiply bit for bit, including -0 for zero
                // products of opposite signs
                return JsNumber.Create(unboxedLeft * unboxedRight);
            }

            if (!_maySuspend && context.CanEvaluateUnboxed)
            {
                return BoxNumber(EvaluateTimesNumberOrValue(context, out var num), num);
            }

            if (!TryEvaluateOperands(context, out var left, out var right))
            {
                return JsValue.Undefined;
            }

            if (context.OperatorOverloadingAllowed
                && TryOperatorOverloading(context, left, right, "op_Multiply", out var opResult))
            {
                return JsValue.FromObject(context.Engine, opResult);
            }

            return BoxNumber(Multiply(context, _expression, left, right, out var number), number);
        }
    }

    /// <summary>
    /// <c>left * right</c> on evaluated operands: a Number in <paramref name="number"/> with null returned, or a BigInt
    /// (https://tc39.es/ecma262/#sec-applystringornumericbinaryoperator). An error is reported at <paramref name="node"/>.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static JsBigInt? Multiply(EvaluationContext context, Node node, JsValue left, JsValue right, out double number)
    {
        if (left.IsNumber() && right.IsNumber())
        {
            number = Unsafe.As<JsNumber>(left)._value * Unsafe.As<JsNumber>(right)._value;
            return null;
        }

        return MultiplyConverted(context, node, left, right, out number);
    }

    private static JsBigInt? MultiplyConverted(EvaluationContext context, Node node, JsValue left, JsValue right, out double number)
    {
        if (ToNumericOperands(context, node, ref left, ref right))
        {
            number = Unsafe.As<JsNumber>(left)._value * Unsafe.As<JsNumber>(right)._value;
            return null;
        }

        number = 0;
        return JsBigInt.Create(left.AsBigInt() * right.AsBigInt());
    }

    private sealed class DivideBinaryExpression : JintBinaryExpression
    {
        private NumericOperandLane _numericLane;

        public DivideBinaryExpression(NonLogicalBinaryExpression expression) : base(expression)
        {
            _numericLane.Initialize(_left, _right);
        }

        internal override JsValue? EvaluateNumberOrValue(EvaluationContext context, out double number)
        {
            if (_numericLane.TryGetOperands(context, out var unboxedLeft, out var unboxedRight))
            {
                number = unboxedLeft / unboxedRight;
                return null;
            }

            if (!_maySuspend && context.CanEvaluateUnboxed)
            {
                return EvaluateDivideNumberOrValue(context, out number);
            }

            return base.EvaluateNumberOrValue(context, out number);
        }

        private JsBigInt? EvaluateDivideNumberOrValue(EvaluationContext context, out double number)
        {
            var leftVal = _left.EvaluateNumberOrValue(context, out var leftNum);
            var rightVal = _right.EvaluateNumberOrValue(context, out var rightNum);
            if (leftVal is null && rightVal is null)
            {
                number = leftNum / rightNum;
                return null;
            }

            return Divide(context, _expression, leftVal ?? JsNumber.Create(leftNum), rightVal ?? JsNumber.Create(rightNum), out number);
        }

        protected override object EvaluateInternal(EvaluationContext context)
        {
            if (_numericLane.TryGetOperands(context, out var unboxedLeft, out var unboxedRight))
            {
                return JsNumber.Create(unboxedLeft / unboxedRight);
            }

            if (!_maySuspend && context.CanEvaluateUnboxed)
            {
                return BoxNumber(EvaluateDivideNumberOrValue(context, out var num), num);
            }

            if (!TryEvaluateOperands(context, out var left, out var right))
            {
                return JsValue.Undefined;
            }

            if (context.OperatorOverloadingAllowed
                && TryOperatorOverloading(context, left, right, "op_Division", out var opResult))
            {
                return JsValue.FromObject(context.Engine, opResult);
            }

            return BoxNumber(Divide(context, _expression, left, right, out var number), number);
        }
    }

    /// <summary>
    /// <c>left / right</c> on evaluated operands: a Number in <paramref name="number"/> with null returned, or a BigInt
    /// (https://tc39.es/ecma262/#sec-applystringornumericbinaryoperator). An error is reported at <paramref name="node"/>.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static JsBigInt? Divide(EvaluationContext context, Node node, JsValue left, JsValue right, out double number)
    {
        if (left.IsNumber() && right.IsNumber())
        {
            number = Unsafe.As<JsNumber>(left)._value / Unsafe.As<JsNumber>(right)._value;
            return null;
        }

        return DivideConverted(context, node, left, right, out number);
    }

    private static JsBigInt? DivideConverted(EvaluationContext context, Node node, JsValue left, JsValue right, out double number)
    {
        if (ToNumericOperands(context, node, ref left, ref right))
        {
            number = Unsafe.As<JsNumber>(left)._value / Unsafe.As<JsNumber>(right)._value;
            return null;
        }

        number = 0;
        return JsBigInt.Create(left.AsBigInt() / GetDivisor(context, right));
    }

    private static BigInteger GetDivisor(EvaluationContext context, JsValue right)
    {
        var divisor = right.AsBigInt();
        if (divisor.IsZero)
        {
            Throw.RangeError(context.Engine.Realm, "Division by zero");
        }

        return divisor;
    }

    private sealed class EqualBinaryExpression : JintBinaryExpression
    {
        private readonly bool _invert;
        private NumericConstantComparisonLane _numericLane;
        private ModuloEqualityLane _moduloLane;

        public EqualBinaryExpression(NonLogicalBinaryExpression expression, bool invert = false) : base(expression)
        {
            _invert = invert;
            _numericLane.Initialize(_left, _right);
            _moduloLane.Initialize(_left, _right);
        }

        protected override object EvaluateInternal(EvaluationContext context)
        {
            if (_numericLane.TryGetOperands(context, out var unboxedLeft, out var unboxedRight))
            {
                return (unboxedLeft == unboxedRight) == !_invert ? JsBoolean.True : JsBoolean.False;
            }

            if (_moduloLane.TryEvaluate(context, out var moduloEqual))
            {
                return moduloEqual == !_invert ? JsBoolean.True : JsBoolean.False;
            }

            if (!TryEvaluateOperands(context, out var left, out var right))
            {
                return JsValue.Undefined;
            }

            if (context.OperatorOverloadingAllowed
                && TryOperatorOverloading(context, left, right, _invert ? "op_Inequality" : "op_Equality", out var opResult))
            {
                return JsValue.FromObject(context.Engine, opResult);
            }

            return AreLooselyEqual(context, _expression, left, right) != _invert ? JsBoolean.True : JsBoolean.False;
        }

        public override bool GetBooleanValue(EvaluationContext context)
        {
            if (_numericLane.TryGetOperands(context, out var unboxedLeft, out var unboxedRight))
            {
                var equal = unboxedLeft == unboxedRight;
                return _invert ? !equal : equal;
            }

            if (_moduloLane.TryEvaluate(context, out var moduloEqual))
            {
                return _invert ? !moduloEqual : moduloEqual;
            }

            if (!TryEvaluateOperands(context, out var left, out var right))
            {
                return false;
            }

            if (context.OperatorOverloadingAllowed
                && TryOperatorOverloading(context, left, right, _invert ? "op_Inequality" : "op_Equality", out var opResult))
            {
                return TypeConverter.ToBoolean(JsValue.FromObject(context.Engine, opResult));
            }

            return AreLooselyEqual(context, _expression, left, right) != _invert;
        }
    }

    /// <summary>
    /// <c>left == right</c> on evaluated operands (https://tc39.es/ecma262/#sec-islooselyequal). An error is reported at
    /// <paramref name="node"/>.
    /// </summary>
    internal static bool AreLooselyEqual(EvaluationContext context, Node node, JsValue left, JsValue right)
    {
        // if types match, we can take faster strict equality
        if (left.Type == right.Type)
        {
            return left.Equals(right);
        }

        context.ReportErrorsAt(node, left, right);
        return left.IsLooselyEqual(right);
    }

    private sealed class CompareBinaryExpression : JintBinaryExpression
    {
        private readonly bool _leftFirst;
        private NumericConstantComparisonLane _numericLane;

        public CompareBinaryExpression(NonLogicalBinaryExpression expression, bool leftFirst) : base(expression)
        {
            _leftFirst = leftFirst;
            _numericLane.Initialize(_left, _right);
        }

        protected override object EvaluateInternal(EvaluationContext context)
        {
            if (_numericLane.TryGetOperands(context, out var unboxedLeft, out var unboxedRight))
            {
                // leftFirst == true is `>=`, false is `<=`; NaN yields false either way,
                // matching the undefined completion below
                var result = _leftFirst ? unboxedLeft >= unboxedRight : unboxedLeft <= unboxedRight;
                return result ? JsBoolean.True : JsBoolean.False;
            }

            if (!TryEvaluateOperands(context, out var leftValue, out var rightValue))
            {
                return JsValue.Undefined;
            }

            if (context.OperatorOverloadingAllowed
                && TryOperatorOverloading(context, leftValue, rightValue, _leftFirst ? "op_GreaterThanOrEqual" : "op_LessThanOrEqual", out var opResult))
            {
                return JsValue.FromObject(context.Engine, opResult);
            }

            return CompareOperands(context, leftValue, rightValue) ? JsBoolean.True : JsBoolean.False;
        }

        public override bool GetBooleanValue(EvaluationContext context)
        {
            if (_numericLane.TryGetOperands(context, out var unboxedLeft, out var unboxedRight))
            {
                return _leftFirst ? unboxedLeft >= unboxedRight : unboxedLeft <= unboxedRight;
            }

            if (!_maySuspend && context.CanEvaluateUnboxed)
            {
                var leftVal = _left.EvaluateNumberOrValue(context, out var leftNum);
                var rightVal = _right.EvaluateNumberOrValue(context, out var rightNum);
                if (leftVal is null && rightVal is null)
                {
                    return _leftFirst ? leftNum >= rightNum : leftNum <= rightNum;
                }

                return CompareOperands(context, leftVal ?? JsNumber.Create(leftNum), rightVal ?? JsNumber.Create(rightNum));
            }

            if (!TryEvaluateOperands(context, out var leftValue, out var rightValue))
            {
                return false;
            }

            if (context.OperatorOverloadingAllowed
                && TryOperatorOverloading(context, leftValue, rightValue, _leftFirst ? "op_GreaterThanOrEqual" : "op_LessThanOrEqual", out var opResult))
            {
                return TypeConverter.ToBoolean(JsValue.FromObject(context.Engine, opResult));
            }

            return CompareOperands(context, leftValue, rightValue);
        }

        private bool CompareOperands(EvaluationContext context, JsValue left, JsValue right)
            => _leftFirst ? IsGreaterOrEqual(context, _expression, left, right) : IsLessOrEqual(context, _expression, left, right);
    }

    /// <summary>
    /// <c>left &lt; right</c> on evaluated operands
    /// (https://tc39.es/ecma262/#sec-relational-operators-runtime-semantics-evaluation). An error is reported at
    /// <paramref name="node"/>. The left operand is converted first here and in the three below.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool IsLess(EvaluationContext context, Node node, JsValue left, JsValue right)
    {
        if (left.IsNumber() && right.IsNumber())
        {
            return Unsafe.As<JsNumber>(left)._value < Unsafe.As<JsNumber>(right)._value;
        }

        return IsLessThan(context, node, left, right, leftFirst: true) == true;
    }

    /// <summary>
    /// <c>left &gt; right</c> on evaluated operands.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool IsGreater(EvaluationContext context, Node node, JsValue left, JsValue right)
    {
        if (left.IsNumber() && right.IsNumber())
        {
            return Unsafe.As<JsNumber>(left)._value > Unsafe.As<JsNumber>(right)._value;
        }

        return IsLessThan(context, node, right, left, leftFirst: false) == true;
    }

    /// <summary>
    /// <c>left &lt;= right</c> on evaluated operands.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool IsLessOrEqual(EvaluationContext context, Node node, JsValue left, JsValue right)
    {
        if (left.IsNumber() && right.IsNumber())
        {
            return Unsafe.As<JsNumber>(left)._value <= Unsafe.As<JsNumber>(right)._value;
        }

        return IsLessThan(context, node, right, left, leftFirst: false) == false;
    }

    /// <summary>
    /// <c>left &gt;= right</c> on evaluated operands.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool IsGreaterOrEqual(EvaluationContext context, Node node, JsValue left, JsValue right)
    {
        if (left.IsNumber() && right.IsNumber())
        {
            return Unsafe.As<JsNumber>(left)._value >= Unsafe.As<JsNumber>(right)._value;
        }

        return IsLessThan(context, node, left, right, leftFirst: true) == false;
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-islessthan: whether <paramref name="x"/> is less than <paramref name="y"/>, or null
    /// when one of them is NaN.
    /// </summary>
    private static bool? IsLessThan(EvaluationContext context, Node node, JsValue x, JsValue y, bool leftFirst)
    {
        context.ReportErrorsAt(node, x, y);

        JsValue px, py;
        if (leftFirst)
        {
            px = TypeConverter.ToPrimitive(x, Types.Number);
            py = TypeConverter.ToPrimitive(y, Types.Number);
        }
        else
        {
            py = TypeConverter.ToPrimitive(y, Types.Number);
            px = TypeConverter.ToPrimitive(x, Types.Number);
        }

        var typea = px.Type;
        var typeb = py.Type;

        if (typea != Types.String || typeb != Types.String)
        {
            if (typea == Types.BigInt || typeb == Types.BigInt)
            {
                if (typea == typeb)
                {
                    return TypeConverter.ToBigInt(px) < TypeConverter.ToBigInt(py);
                }

                if (typea == Types.BigInt)
                {
                    if (py is JsString jsStringY)
                    {
                        if (!TypeConverter.TryStringToBigInt(jsStringY.ToString(), out var temp))
                        {
                            return null;
                        }
                        return TypeConverter.ToBigInt(px) < temp;
                    }

                    var numberB = TypeConverter.ToNumber(py);
                    if (double.IsNaN(numberB))
                    {
                        return null;
                    }

                    if (double.IsPositiveInfinity(numberB))
                    {
                        return true;
                    }

                    if (double.IsNegativeInfinity(numberB))
                    {
                        return false;
                    }

                    var normalized = new BigInteger(Math.Ceiling(numberB));
                    return TypeConverter.ToBigInt(px) < normalized;
                }

                if (px is JsString jsStringX)
                {
                    if (!TypeConverter.TryStringToBigInt(jsStringX.ToString(), out var temp))
                    {
                        return null;
                    }
                    return temp < TypeConverter.ToBigInt(py);
                }

                var numberA = TypeConverter.ToNumber(px);
                if (double.IsNaN(numberA))
                {
                    return null;
                }

                if (double.IsPositiveInfinity(numberA))
                {
                    return false;
                }

                if (double.IsNegativeInfinity(numberA))
                {
                    return true;
                }

                var normalizedA = new BigInteger(Math.Floor(numberA));
                return normalizedA < TypeConverter.ToBigInt(py);
            }

            var nx = TypeConverter.ToNumber(px);
            var ny = TypeConverter.ToNumber(py);

            if (double.IsNaN(nx) || double.IsNaN(ny))
            {
                return null;
            }

            return nx < ny;
        }

        // Both primitives are strings: compare them, not the operands, which would run an object's toString again
        // (https://tc39.es/ecma262/#sec-islessthan step 3).
        return string.CompareOrdinal(px.ToString(), py.ToString()) < 0;
    }

    private sealed class InstanceOfBinaryExpression : JintBinaryExpression
    {
        public InstanceOfBinaryExpression(NonLogicalBinaryExpression expression) : base(expression)
        {
        }

        protected override object EvaluateInternal(EvaluationContext context)
        {
            if (!TryEvaluateOperands(context, out var leftValue, out var rightValue))
            {
                return JsValue.Undefined;
            }

            context.ReportErrorsAt(_expression);
            return leftValue.InstanceofOperator(rightValue) ? JsBoolean.True : JsBoolean.False;
        }
    }

    private sealed class ExponentiationBinaryExpression : JintBinaryExpression
    {
        public ExponentiationBinaryExpression(NonLogicalBinaryExpression expression) : base(expression)
        {
        }

        protected override object EvaluateInternal(EvaluationContext context)
        {
            if (!TryEvaluateOperands(context, out var left, out var right))
            {
                return JsValue.Undefined;
            }

            return Exponentiate(context, _expression, left, right);
        }
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-numeric-types-number-exponentiate (+ BigInt variant).
    /// The operands are evaluated, and converted here. An error is reported at <paramref name="node"/>. Shared by ** and **=.
    /// </summary>
    internal static JsValue Exponentiate(EvaluationContext context, Node node, JsValue left, JsValue right)
    {
        JsValue result;
        if (ToNumericOperands(context, node, ref left, ref right))
        {
            // validation
            var baseNumber = (JsNumber) left;
            var exponentNumber = (JsNumber) right;

            if (exponentNumber.IsNaN())
            {
                return JsNumber.DoubleNaN;
            }

            if (exponentNumber.IsZero())
            {
                return JsNumber.PositiveOne;
            }

            if (baseNumber.IsNaN())
            {
                return JsNumber.DoubleNaN;
            }

            var exponentValue = exponentNumber._value;
            if (baseNumber.IsPositiveInfinity())
            {
                return exponentValue > 0 ? JsNumber.DoublePositiveInfinity : JsNumber.PositiveZero;
            }

            static bool IsOddIntegral(double value) => TypeConverter.IsIntegralNumber(value) && value % 2 != 0;

            if (baseNumber.IsNegativeInfinity())
            {
                if (exponentValue > 0)
                {
                    return IsOddIntegral(exponentValue) ? JsNumber.DoubleNegativeInfinity : JsNumber.DoublePositiveInfinity;
                }

                return IsOddIntegral(exponentValue) ? JsNumber.NegativeZero : JsNumber.PositiveZero;
            }

            if (baseNumber.IsPositiveZero())
            {
                return exponentValue > 0 ? JsNumber.PositiveZero : JsNumber.DoublePositiveInfinity;
            }

            if (baseNumber.IsNegativeZero())
            {
                if (exponentValue > 0)
                {
                    return IsOddIntegral(exponentValue) ? JsNumber.NegativeZero : JsNumber.PositiveZero;
                }
                return IsOddIntegral(exponentValue) ? JsNumber.DoubleNegativeInfinity : JsNumber.DoublePositiveInfinity;
            }

            var baseValue = baseNumber._value;
            if (exponentNumber.IsPositiveInfinity())
            {
                var absBase = Math.Abs(baseValue);
                if (absBase > 1)
                {
                    return JsNumber.DoublePositiveInfinity;
                }
                if (absBase == 1)
                {
                    return JsNumber.DoubleNaN;
                }

                return JsNumber.PositiveZero;
            }

            if (exponentNumber.IsNegativeInfinity())
            {
                var absBase = Math.Abs(baseValue);
                if (absBase > 1)
                {
                    return JsNumber.PositiveZero;
                }
                if (absBase == 1)
                {
                    return JsNumber.DoubleNaN;
                }

                return JsNumber.DoublePositiveInfinity;
            }

            if (baseValue < 0 && !TypeConverter.IsIntegralNumber(exponentValue))
            {
                return JsNumber.DoubleNaN;
            }

            result = JsNumber.Create(Math.Pow(baseNumber._value, exponentValue));
        }
        else
        {
            var exponent = right.AsBigInt();
            if (exponent < 0)
            {
                Throw.RangeError(context.Engine.Realm, "Exponent must be positive");
            }

            if (exponent > int.MaxValue)
            {
                Throw.RangeError(context.Engine.Realm, "Maximum BigInt size exceeded");
            }

            var intExponent = (int) exponent;
            var baseValue = left.AsBigInt();
            ValidateBigIntPowSize(context.Engine.Realm, baseValue, intExponent);
            result = JsBigInt.Create(BigInteger.Pow(baseValue, intExponent));
        }

        return result;
    }

    private sealed class InBinaryExpression : JintBinaryExpression
    {
        public InBinaryExpression(NonLogicalBinaryExpression expression) : base(expression)
        {
        }

        protected override object EvaluateInternal(EvaluationContext context)
        {
            if (!TryEvaluateOperands(context, out var left, out var right))
            {
                return JsValue.Undefined;
            }

            return HasProperty(context, _expression, left, right) ? JsBoolean.True : JsBoolean.False;
        }
    }

    /// <summary>
    /// <c>left in right</c> on evaluated operands, a private name on the left included
    /// (https://tc39.es/ecma262/#sec-relational-operators-runtime-semantics-evaluation). An error is reported at
    /// <paramref name="node"/>.
    /// </summary>
    internal static bool HasProperty(EvaluationContext context, Node node, JsValue left, JsValue right)
    {
        context.ReportErrorsAt(node);
        var oi = right as ObjectInstance;
        if (oi is null)
        {
            // left is the property name the reader needs and is not coerced before this check, so it
            // may be an arbitrary object -- hence the safe renderer. right is interpolated directly:
            // this throw fires precisely because right is not an object, so its ToString() is its own.
            Throw.TypeError(context.Engine.Realm, $"Cannot use 'in' operator to search for '{Throw.SafeToDisplayString(left)}' in {right}");
        }

        if (left.IsPrivateName())
        {
            var privateEnv = context.Engine.ExecutionContext.PrivateEnvironment!;
            var privateName = privateEnv.ResolvePrivateIdentifier(((PrivateName) left).ToString());
            return privateName is not null && oi.PrivateElementFind(privateName) is not null;
        }

        // ? HasProperty(rval, ? ToPropertyKey(lval)): an Object key is converted exactly once, here, so an
        // exotic HasProperty (an Array's, a typed array's) cannot convert it a second time. A primitive key
        // converts without a side effect, and HasProperty keeps its own number fast lanes (an array index), so
        // only an Object pays for the conversion. A CLR wrapper is the exception: a Dictionary<TKey, _> it
        // wraps answers `model in obj` by the host key object, which the conversion would turn into its string.
        if (left.IsObject() && oi is not ObjectWrapper)
        {
            left = TypeConverter.ToPropertyKey(left);
        }

        return oi.HasProperty(left);
    }

    private sealed class ModuloBinaryExpression : JintBinaryExpression
    {
        private NumericOperandLane _numericLane;

        public ModuloBinaryExpression(NonLogicalBinaryExpression expression) : base(expression)
        {
            _numericLane.Initialize(_left, _right);
        }

        internal override JsValue? EvaluateNumberOrValue(EvaluationContext context, out double number)
        {
            if (_numericLane.TryGetOperands(context, out var unboxedLeft, out var unboxedRight))
            {
                number = RemainderUnboxed(unboxedLeft, unboxedRight);
                return null;
            }

            if (!_maySuspend && context.CanEvaluateUnboxed)
            {
                return EvaluateModuloNumberOrValue(context, out number);
            }

            return base.EvaluateNumberOrValue(context, out number);
        }

        private JsBigInt? EvaluateModuloNumberOrValue(EvaluationContext context, out double number)
        {
            var leftVal = _left.EvaluateNumberOrValue(context, out var leftNum);
            var rightVal = _right.EvaluateNumberOrValue(context, out var rightNum);
            if (leftVal is null && rightVal is null)
            {
                number = RemainderUnboxed(leftNum, rightNum);
                return null;
            }

            return Remainder(context, _expression, leftVal ?? JsNumber.Create(leftNum), rightVal ?? JsNumber.Create(rightNum), out number);
        }

        protected override object EvaluateInternal(EvaluationContext context)
        {
            if (_numericLane.TryGetOperands(context, out var unboxedLeft, out var unboxedRight))
            {
                // Number::remainder: reuse the raw-number operation, preserving -0 and
                // special values without materializing slot-stored numeric operands.
                return JsNumber.Create(RemainderUnboxed(unboxedLeft, unboxedRight));
            }

            if (!_maySuspend && context.CanEvaluateUnboxed)
            {
                return BoxNumber(EvaluateModuloNumberOrValue(context, out var num), num);
            }

            if (!TryEvaluateOperands(context, out var left, out var right))
            {
                return JsValue.Undefined;
            }

            if (context.OperatorOverloadingAllowed
                && TryOperatorOverloading(context, left, right, "op_Modulus", out var opResult))
            {
                return JsValue.FromObject(context.Engine, opResult);
            }

            return BoxNumber(Remainder(context, _expression, left, right, out var number), number);
        }
    }

    /// <summary>
    /// <c>left % right</c> on evaluated operands: a Number in <paramref name="number"/> with null returned, or a BigInt
    /// (https://tc39.es/ecma262/#sec-applystringornumericbinaryoperator). An error is reported at <paramref name="node"/>.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static JsBigInt? Remainder(EvaluationContext context, Node node, JsValue left, JsValue right, out double number)
    {
        if (left.IsNumber() && right.IsNumber())
        {
            number = RemainderUnboxed(Unsafe.As<JsNumber>(left)._value, Unsafe.As<JsNumber>(right)._value);
            return null;
        }

        return RemainderConverted(context, node, left, right, out number);
    }

    private static JsBigInt? RemainderConverted(EvaluationContext context, Node node, JsValue left, JsValue right, out double number)
    {
        if (ToNumericOperands(context, node, ref left, ref right))
        {
            number = RemainderUnboxed(Unsafe.As<JsNumber>(left)._value, Unsafe.As<JsNumber>(right)._value);
            return null;
        }

        number = 0;
        return JsBigInt.Create(left.AsBigInt() % GetDivisor(context, right));
    }

    private sealed class BitwiseBinaryExpression : JintBinaryExpression
    {
        private readonly Operator _operator;
        private BitwiseIdentifierLane _lane;

        public BitwiseBinaryExpression(NonLogicalBinaryExpression expression) : base(expression)
        {
            _operator = expression.Operator;
            _lane.Initialize(_left, _right);
        }

        internal override JsValue? EvaluateNumberOrValue(EvaluationContext context, out double number)
        {
            if (_lane.TryGetInt32Operands(context, out var leftInt, out var rightInt))
            {
                number = EvaluateIntegerBitwise(_operator, leftInt, rightInt);
                return null;
            }

            if (!_maySuspend && context.CanEvaluateUnboxed)
            {
                return EvaluateBitwiseNumberOrValue(context, out number);
            }

            return base.EvaluateNumberOrValue(context, out number);
        }

        private JsBigInt? EvaluateBitwiseNumberOrValue(EvaluationContext context, out double number)
        {
            var leftVal = _left.EvaluateNumberOrValue(context, out var leftNum);
            var rightVal = _right.EvaluateNumberOrValue(context, out var rightNum);
            if (leftVal is null && rightVal is null)
            {
                number = EvaluateBitwiseDouble(_operator, leftNum, rightNum);
                return null;
            }

            return EvaluateBitwiseOperation(context, _expression, _operator, leftVal ?? JsNumber.Create(leftNum), rightVal ?? JsNumber.Create(rightNum), out number);
        }

        protected override object EvaluateInternal(EvaluationContext context)
        {
            // `x ^ y` / `z & 3` over slot/global numbers: both operands read unboxed, the
            // integer op boxed once. Declines (non-int32 values, non-number bindings, BigInt)
            // re-evaluate generically — the lane reads are pure.
            if (_lane.TryGetInt32Operands(context, out var leftInt, out var rightInt))
            {
                return JsNumber.Create(EvaluateIntegerBitwise(_operator, leftInt, rightInt));
            }

            if (!_maySuspend && context.CanEvaluateUnboxed)
            {
                return BoxNumber(EvaluateBitwiseNumberOrValue(context, out var num), num);
            }

            if (!TryEvaluateOperands(context, out var lval, out var rval))
            {
                return JsValue.Undefined;
            }

            if (context.OperatorOverloadingAllowed
                && TryOperatorOverloading(context, lval, rval, GetClrOperatorName(_operator), out var opResult))
            {
                return JsValue.FromObject(context.Engine, opResult);
            }

            return BoxNumber(EvaluateBitwiseOperation(context, _expression, _operator, lval, rval, out var number), number);
        }
    }

    /// <summary>
    /// The integer arm of <see cref="EvaluateBitwiseOperation"/>: operands already converted to
    /// int32 (via integer-typed JsNumbers or the lane's int32-representability check, both of
    /// which agree with ToInt32 exactly).
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static long EvaluateIntegerBitwise(Operator op, int leftValue, int rightValue)
    {
        return op switch
        {
            Operator.BitwiseAnd => leftValue & rightValue,
            Operator.BitwiseOr => leftValue | rightValue,
            Operator.BitwiseXor => leftValue ^ rightValue,
            Operator.LeftShift => leftValue << (rightValue & 0x1F),
            Operator.RightShift => leftValue >> (rightValue & 0x1F),
            Operator.UnsignedRightShift => (uint) leftValue >> (rightValue & 0x1F),
            _ => ThrowUnknownBitwiseOp(op)
        };
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static double EvaluateBitwiseDouble(Operator op, double leftNum, double rightNum)
    {
        var leftInt = (int) leftNum;
        if (leftInt != leftNum)
        {
            leftInt = TypeConverter.ToInt32(leftNum);
        }

        var rightInt = (int) rightNum;
        if (rightInt != rightNum)
        {
            rightInt = TypeConverter.ToInt32(rightNum);
        }

        return EvaluateIntegerBitwise(op, leftInt, rightInt);
    }

    [DoesNotReturn]
    private static long ThrowUnknownBitwiseOp(Operator op)
    {
        Throw.ArgumentOutOfRangeException(nameof(op), "unknown shift operator");
        return 0;
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-numeric-types-bigint-leftShift: <c>x × 2^y</c>, rounded toward −∞ for a
    /// negative <paramref name="y"/>. <see href="https://tc39.es/ecma262/#sec-numeric-types-bigint-signedRightShift">BigInt::signedRightShift</see>
    /// is this with <c>-y</c>. A result wider than <see cref="JsBigInt.MaxBitLength"/> bits is a RangeError, as
    /// for <c>**</c>, and is refused before anything is allocated.
    /// </summary>
    internal static BigInteger BigIntLeftShift(Engine engine, BigInteger x, BigInteger y)
    {
        if (x.IsZero || y.IsZero)
        {
            return x;
        }

        if (y.Sign < 0)
        {
            // Shifting right never grows the value; a count past every bit it could have leaves only the sign.
            return y >= -int.MaxValue
                ? x >> (int) -y
                : x.Sign < 0 ? BigInteger.MinusOne : BigInteger.Zero;
        }

        if (y > JsBigInt.MaxBitLength || x.GetBitLength() + (long) y > JsBigInt.MaxBitLength)
        {
            Throw.RangeError(engine.Realm, "Maximum BigInt size exceeded");
        }

        return x << (int) y;
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-numberbitwiseop (+ BigInt variants and shift operators), on evaluated operands: a
    /// Number in <paramref name="number"/> with null returned, or a BigInt. An error is reported at
    /// <paramref name="node"/>. Shared by the bitwise/shift binary operators and their compound assignment forms.
    /// </summary>
    internal static JsBigInt? EvaluateBitwiseOperation(EvaluationContext context, Node node, Operator op, JsValue left, JsValue right, out double number)
    {
        if (left.IsNumber() && right.IsNumber())
        {
            number = EvaluateBitwiseDouble(op, Unsafe.As<JsNumber>(left)._value, Unsafe.As<JsNumber>(right)._value);
            return null;
        }

        if (ToNumericOperands(context, node, ref left, ref right, location: node))
        {
            number = EvaluateBitwiseDouble(op, Unsafe.As<JsNumber>(left)._value, Unsafe.As<JsNumber>(right)._value);
            return null;
        }

        number = 0;
        var x = left.AsBigInt();
        var y = right.AsBigInt();
        switch (op)
        {
            case Operator.BitwiseAnd:
                return JsBigInt.Create(x & y);
            case Operator.BitwiseOr:
                return JsBigInt.Create(x | y);
            case Operator.BitwiseXor:
                return JsBigInt.Create(x ^ y);
            case Operator.LeftShift:
                return JsBigInt.Create(BigIntLeftShift(context.Engine, x, y));
            case Operator.RightShift:
                return JsBigInt.Create(BigIntLeftShift(context.Engine, x, -y));
            case Operator.UnsignedRightShift:
                Throw.TypeErrorNoEngine("BigInts have no unsigned right shift, use >> instead", node);
                return null;
            default:
                Throw.ArgumentOutOfRangeException(nameof(op), "unknown shift operator");
                return null;
        }
    }

    /// <summary>
    /// The CLR method that overloads a binary operator, or null for one that a CLR type cannot overload here.
    /// </summary>
    internal static string? GetClrOperatorName(Operator op) => op switch
    {
        Operator.Addition => "op_Addition",
        Operator.Subtraction => "op_Subtraction",
        Operator.Multiplication => "op_Multiply",
        Operator.Division => "op_Division",
        Operator.Remainder => "op_Modulus",
        Operator.BitwiseAnd => "op_BitwiseAnd",
        Operator.BitwiseOr => "op_BitwiseOr",
        Operator.BitwiseXor => "op_ExclusiveOr",
        Operator.LeftShift => "op_LeftShift",
        Operator.RightShift => "op_RightShift",
        Operator.UnsignedRightShift => "op_UnsignedRightShift",
        _ => null
    };
}
