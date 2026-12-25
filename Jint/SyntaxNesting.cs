using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using Jint.Native;
using Jint.Runtime;

namespace Jint;

/// <summary>
/// How deep a script's syntax tree may nest, and the stack probe for every recursion that walks it: the hoisting
/// walk, the analyses a function definition runs over its body, and building the interpreter's nodes.
/// </summary>
/// <remarks>
/// <para>
/// Two bounds, for two kinds of nesting. Most nesting is evaluated by a recursion nothing probes, so the hoisting
/// walk keeps the fixed limit of <see cref="MaxUnprobedDepth"/> levels sebastienros/jint#2340 introduced. An
/// operator chain (<c>a || b || …</c>, <c>x + y + …</c>) and an <c>else if</c> chain are exempt: they are what
/// generated code is long in (sebastienros/jint#4356), and both carry an evaluation probe every
/// <see cref="EvaluationProbeInterval"/> levels, so they are bounded by the stack instead. A flattened <c>+</c> chain
/// evaluates every operand from its first node, so one whose nested form would have carried a probe carries one of its
/// own around it (<see cref="SpansEvaluationProbeDepth"/>).
/// </para>
/// <para>
/// Before these two chains were exempt, a tree of at most <see cref="MaxUnprobedDepth"/> levels ran without any probe,
/// on whatever stack was left, and a deeper one was refused. So only a deeper one carries evaluation probes and fails
/// a walk (<see cref="IsBeyondFixedLimit(Node, int)"/>), and those probes do not ask for
/// <see cref="Options.ConstraintOptions.StackOverflowGuard"/>, which is off by default. For the same reason every
/// statement of a script, module or function body that holds such a tree is behind a probe of its own: the levels above
/// a chain's first probe would otherwise start on whatever stack is left.
/// </para>
/// <para>
/// A walk of such a tree probes once it is <see cref="UncheckedDepth"/> levels deep. A node is built lazily, where it
/// first runs, so a walk can start low: a <c>catch</c> block is built at the bottom of the recursion that threw into it.
/// So a walk may go on past the runtime's reserve, but only if its first probe found the reserve untouched and only
/// while it has spent less than <see cref="Allowance"/>, a quarter of the reserve, since. Why that cannot overflow: such
/// a walk is no further into the reserve than it has spent, so it stops within a quarter of the way in and one level,
/// leaving the rest for the exception that ends it. A walk that starts high has spent the allowance before it reaches
/// the reserve, and stops at its edge, as everything else the runtime probes does; only one that starts within the
/// allowance of the edge, a lazy build at the bottom of a recursion, spends any of the reserve. A walk whose first
/// probe is inside the reserve gets no allowance, and fails there. The rule holds for each path down by itself, so a
/// walk that comes back up to <see cref="UncheckedDepth"/> measures anew when it goes down again. The hoisting walk,
/// which has a budget of its own, measures once.
/// </para>
/// <para>
/// A walk that runs out fails with a <see cref="ScriptPreparationException"/> carrying a mark in its
/// <see cref="Exception.Data"/>. A statement list turns the marked exception into a <c>RangeError</c> the script can
/// catch, so a tree built while script runs fails the way V8's lazy compilation does, and building a function when it
/// is called or its <c>length</c> read does the same (rejecting an async function's promise). The engine's entry
/// point and <c>Engine.PrepareScript</c>/<c>PrepareModule</c> remove the mark on the way out, so the host, and a
/// script whose host callback ran another script, see a <see cref="ScriptPreparationException"/> as they do for any
/// tree too deep to walk: no inner exception, and the stack trace of the walk that ran out.
/// </para>
/// <para>
/// This runs once per interpreter node built and per node an analysis visits. Most nodes are built once, but the default
/// of a parameter or of a destructuring pattern, and a decorator, are built each time they are evaluated, so a level
/// costs a count and a comparison until it is deep enough to probe. A builder enters a level and leaves it again
/// (<see cref="Enter"/>). An analysis carries its depth as a parameter instead, which leaves only the comparison: it
/// takes the first level from <see cref="StartWalk"/> and hands each to <see cref="CheckLevel"/>, so it counts and probes
/// as a builder does. It must not call anything that enters a level itself, and passes its depth on to an analysis it
/// goes on in.
/// </para>
/// </remarks>
internal static class SyntaxNesting
{
    /// <summary>
    /// The levels a path through the tree may nest without an evaluation probe on it.
    /// </summary>
    internal const int MaxUnprobedDepth = 256;

    /// <summary>
    /// How many levels of an operator chain, or arms of an <c>else if</c> chain, run between two evaluation probes
    /// (<c>JintStackProbeExpression</c>, <c>JintStackProbeStatement</c>). Small enough that the frames in between
    /// fit the runtime's reserve with room to spare.
    /// </summary>
    internal const int EvaluationProbeInterval = 64;

    /// <summary>
    /// The levels a walk takes before it asks the runtime for stack at all.
    /// </summary>
    internal const int UncheckedDepth = 32;

    /// <summary>
    /// How much stack a walk whose first probe was above the runtime's reserve may spend from there, once the reserve is
    /// gone: a quarter of the reserve <c>RuntimeHelpers.TryEnsureSufficientExecutionStack</c> keeps, which is 128 KiB in a
    /// 64-bit process and 64 KiB in a 32-bit one. Not half: a build that threw halfway into the reserve has ended the
    /// process while its exception was dispatched.
    /// </summary>
    internal static readonly int Allowance = IntPtr.Size == 8 ? 32 * 1024 : 16 * 1024;

    // The mark MarkBeyondFixedLimit leaves on a node or a program: immutable and of no engine, since a prepared tree is shared.
    private static readonly object BeyondFixedLimit = new();

    internal const string RangeErrorMessage = "Maximum call stack size exceeded";

    // Thread-static rather than threaded through: the node builders are static and reached from dozens of
    // constructors, and a build never yields its thread midway. An analysis counts on from here in a parameter.
    [ThreadStatic]
    private static int _depth;

    [ThreadStatic]
    private static StackBudget _budget;

    // What a build that stands in for part of a deeper tree adds to _depth where probes are placed; see BuildAsIfAt.
    [ThreadStatic]
    private static int _probeDepthOffset;

    // The key of the mark ThrowTooDeep puts in the exception's Data: a string and a bool, which .NET Framework's
    // Data, serializable entries only, accepts.
    private const string TooDeepKey = "Jint.SyntaxNesting.TooDeep";

    /// <summary>
    /// The depth probes are placed by: the node being built's depth, as the tree it belongs to counts it.
    /// </summary>
    internal static int ProbeDepth => _depth + _probeDepthOffset;

    /// <summary>
    /// Whether the node being built sits at a depth <see cref="EvaluationProbeInterval"/> divides, in a tree beyond the
    /// fixed limit, which is where a chain gets an evaluation probe: on <paramref name="operand"/>, the operand just
    /// built for it.
    /// </summary>
    internal static bool IsEvaluationProbeDepth(Node operand)
    {
        var depth = ProbeDepth;
        return depth > 0 && depth % EvaluationProbeInterval == 0 && IsBeyondFixedLimit(operand, depth);
    }

    /// <summary>
    /// Whether <paramref name="node"/>, the node being built, or one of the <paramref name="levels"/> levels below it,
    /// sits where <see cref="IsEvaluationProbeDepth"/> holds: whether the nested chain a flattened node stands in for
    /// would have put an evaluation probe under one of its nodes.
    /// </summary>
    internal static bool SpansEvaluationProbeDepth(Node node, int levels)
    {
        var depth = ProbeDepth;
        var offset = depth % EvaluationProbeInterval;
        return ((depth > 0 && offset == 0) || offset + levels >= EvaluationProbeInterval) && IsBeyondFixedLimit(node, depth);
    }

    /// <summary>
    /// Whether <paramref name="node"/>, <paramref name="depth"/> levels into a walk, belongs to a tree with a path of
    /// more than <see cref="MaxUnprobedDepth"/> levels.
    /// </summary>
    internal static bool IsBeyondFixedLimit(Node node, int depth)
        => depth > MaxUnprobedDepth || ReferenceEquals(node.UserData, BeyondFixedLimit);

    /// <summary>
    /// Whether the hoisting walk of <paramref name="program"/> found a path of more than <see cref="MaxUnprobedDepth"/>
    /// levels. A function's answer is in its <c>State</c>.
    /// </summary>
    internal static bool IsBeyondFixedLimit(Program program)
        => program.UserData is CachedHoistingScope cached ? cached.Scope._beyondFixedLimit : ReferenceEquals(program.UserData, BeyondFixedLimit);

    /// <summary>
    /// Marks the links of every chain in a tree the hoisting walk found deeper than <see cref="MaxUnprobedDepth"/>
    /// levels, for <see cref="IsBeyondFixedLimit(Node, int)"/>: whoever builds a part of it later starts to count there.
    /// Nothing else keeps anything in these nodes but the constant a pair of literals folds to, which ends a chain. A
    /// program is marked too, unless its scope is cached there and says so itself.
    /// </summary>
    internal static void MarkBeyondFixedLimit(Node root)
    {
        if (root is Program)
        {
            root.UserData ??= BeyondFixedLimit;
        }

        var pending = new Stack<Node>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            var node = pending.Pop();
            if (node is BinaryExpression or IfStatement)
            {
                node.UserData ??= BeyondFixedLimit;
            }

            foreach (var child in node.ChildNodes)
            {
                if (!child.ChildNodes.IsEmpty())
                {
                    pending.Push(child);
                }
            }
        }
    }

    /// <summary>
    /// Enters one more level of a recursion over the syntax tree, at <paramref name="node"/>; dispose the result on the
    /// way out.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static Level Enter(Node node)
    {
        if (++_depth > UncheckedDepth)
        {
            CheckEntered(node);
        }

        return default;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void CheckEntered(Node node)
    {
        if (IsOutOfStack(node, _depth))
        {
            // The caller gets no level to dispose.
            _depth--;
            ThrowTooDeep();
        }
    }

    /// <summary>
    /// Where a walk that carries its depth as a parameter starts: one level below the build it runs in, if any.
    /// </summary>
    internal static int StartWalk() => _depth + 1;

    /// <summary>
    /// Fails the walk that has come to <paramref name="node"/>, <paramref name="depth"/> levels deep, if it is out of stack.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void CheckLevel(Node node, int depth)
    {
        if (depth > UncheckedDepth)
        {
            CheckStack(node, depth);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void CheckStack(Node node, int depth)
    {
        if (IsOutOfStack(node, depth))
        {
            ThrowTooDeep();
        }
    }

    /// <summary>
    /// Whether a walk that has come to <paramref name="node"/>, more than <see cref="UncheckedDepth"/> levels deep, may not
    /// go on.
    /// </summary>
    private static bool IsOutOfStack(Node node, int depth)
    {
        if (depth == UncheckedDepth + 1)
        {
            // Every path to a probe passes this level, so the budget it finds is of its own way down. A walk started by a
            // build that is deeper already goes on with the budget of that build.
            _budget = default;
        }

        return IsBeyondFixedLimit(node, depth) && !_budget.HasHeadroom();
    }

    /// <summary>
    /// Builds what comes next as though it were <paramref name="depth"/> deep where probes are placed, until the
    /// result is disposed. For a build that stands in for part of a deeper tree, so that it carries its probes where
    /// that tree did and the hoisting walk counted them: the operands a flattened <c>+</c> chain builds lazily, which
    /// would otherwise start again from the top.
    /// </summary>
    internal static ProbeDepthScope BuildAsIfAt(int depth)
    {
        var previous = _probeDepthOffset;
        _probeDepthOffset = depth - 1 - _depth;
        return new ProbeDepthScope(previous);
    }

    /// <summary>
    /// Whether <paramref name="exception"/> is a walk that ran out of stack, as <see cref="ThrowTooDeep"/> raises it
    /// and nothing has unmarked it since.
    /// </summary>
    internal static bool IsTooDeep(Exception exception)
    {
        if (exception is not ScriptPreparationException)
        {
            return false;
        }

        try
        {
            return exception.Data is { } data && data.Contains(TooDeepKey);
        }
        catch
        {
            // Read from exception filters, which must not throw.
            return false;
        }
    }

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static void ThrowTooDeep()
    {
        var exception = new ScriptPreparationException("Script nesting is too deep: preparing it would exhaust the stack.", null);
        exception.Data[TooDeepKey] = true;
        throw exception;
    }

    /// <summary>
    /// Removes the mark, if it has one, from an exception that is leaving the engine, so that nothing outside it, and
    /// no statement list of a script that called the host, treats it as its own.
    /// </summary>
    internal static TException Unmark<TException>(TException exception) where TException : Exception
    {
        if (IsTooDeep(exception))
        {
            exception.Data.Remove(TooDeepKey);
        }

        return exception;
    }

    /// <summary>
    /// Throws a walk's exception on to the host: the same exception, unmarked, with the stack trace of the walk that
    /// ran out. Typed to be thrown, so that the compiler sees the call site does not return.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static Exception RethrowForHost(ScriptPreparationException exception)
    {
        ExceptionDispatchInfo.Capture(Unmark(exception)).Throw();
        return exception;
    }

    /// <summary>
    /// The <c>RangeError</c> a script sees for a walk that ran out of stack.
    /// </summary>
    internal static JsValue CreateRangeError(Realm realm) => realm.Intrinsics.RangeError.Construct(RangeErrorMessage);

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static void ThrowExceedsMaximumDepth()
    {
        throw new ScriptPreparationException($"Script nesting exceeds maximum depth of {MaxUnprobedDepth} levels.", null);
    }

    /// <summary>
    /// An address in the caller's stack frame, close enough to its stack pointer to measure what a walk has spent.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static unsafe nuint StackPosition()
    {
        byte marker = 0;
        return (nuint) (&marker);
    }

    /// <summary>
    /// One level entered by <see cref="Enter"/>; a <see langword="using"/> declaration leaves it on every way out.
    /// </summary>
    internal readonly ref struct Level
    {
        // CA1822: an instance member is what the using pattern binds to; the state it releases is the
        // thread's, not the struct's.
#pragma warning disable CA1822
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Dispose() => _depth--;
#pragma warning restore CA1822
    }

    /// <summary>
    /// Restores the probe depth <see cref="BuildAsIfAt"/> changed.
    /// </summary>
    internal readonly ref struct ProbeDepthScope
    {
        private readonly int _previous;

        internal ProbeDepthScope(int previous) => _previous = previous;

        public void Dispose() => _probeDepthOffset = _previous;
    }

    /// <summary>
    /// The stack one walk may still spend; see the class remarks for the rule and why it holds.
    /// </summary>
    [StructLayout(LayoutKind.Auto)]
    internal struct StackBudget
    {
        // Where the first probe was: 0 until then, so that a walk that never probes never measures either.
        private nuint _base;
        private bool _startedAboveReserve;

        /// <summary>
        /// Whether the walk may go one level deeper.
        /// </summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        public bool HasHeadroom()
        {
            var aboveReserve = RuntimeHelpers.TryEnsureSufficientExecutionStack();
            var position = StackPosition();
            if (_base == 0)
            {
                _base = position;
                _startedAboveReserve = aboveReserve;
            }

            // The stack grows down on every platform .NET runs on.
            return aboveReserve || (_startedAboveReserve && (long) _base - (long) position < Allowance);
        }
    }

    /// <summary>
    /// What the hoisting walk knows about a path through the tree: how many levels it has gone since the last
    /// evaluation probe on it, conservatively, and how many in all (<c>Level</c>).
    /// </summary>
    /// <remarks>
    /// A chain's probes are placed where the build depth (or an <c>else if</c>'s position) is a multiple of
    /// <see cref="EvaluationProbeInterval"/>, which the walk cannot see. It knows only that any run of that many
    /// consecutive chain levels contains such a position, and that the position carries no probe when it is the
    /// chain's last level. So the first interval of a run, its last level included, counts as unprobed on top of
    /// whatever lies above the run, and any level after it as at most one interval and one level past a probe. A
    /// flattened <c>+</c> chain has no levels below its first node, so the walk counts levels it does not have; it
    /// carries a probe of its own wherever its nested form would have carried one, and builds each operand as though
    /// at that operand's depth in the nested form, so the count still holds for the operands' own chains.
    /// </remarks>
    [StructLayout(LayoutKind.Auto)]
    internal readonly record struct Unprobed(int Depth, int RunEntry, int RunDepth, int Level)
    {
        internal static Unprobed Root => new(1, 0, -1, 1);

        /// <summary>A level of nesting that carries no probe.</summary>
        internal Unprobed Enter() => new(Depth + 1, 0, -1, Level + 1);

        /// <summary>
        /// The next level of a chain: an operator's operand that is itself an operator, or an <c>if</c>'s
        /// <c>else if</c>. A node that was not already in a chain is the chain's first level.
        /// </summary>
        internal Unprobed ContinueChain()
        {
            var runEntry = RunDepth < 0 ? Depth : RunEntry;
            var runDepth = RunDepth < 0 ? 1 : RunDepth + 1;
            var depth = runDepth <= EvaluationProbeInterval ? runEntry + runDepth : EvaluationProbeInterval + 1;
            return new Unprobed(depth, runEntry, runDepth, Level + 1);
        }
    }
}

