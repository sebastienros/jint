using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using Jint.Collections;
using Jint.Native.Function;
using Jint.Profiling;
using Jint.Runtime.Environments;
using Jint.Runtime.Interpreter;
using Jint.Runtime.Interpreter.Expressions;
using Environment = Jint.Runtime.Environments.Environment;

namespace Jint.Runtime.CallStack;

// smaller version with only required info
internal readonly record struct CallStackExecutionContext
{
    public CallStackExecutionContext(in ExecutionContext context)
    {
        LexicalEnvironment = context.LexicalEnvironment;
        ScriptOrModule = context.ScriptOrModule;
    }

    internal readonly Environment LexicalEnvironment;

    /// <summary>
    /// The script or module whose code runs in this context, which is what tells a debugger's
    /// <c>CallFrame</c> which program its position belongs to. One reference copied per pushed frame,
    /// read by nothing else.
    /// </summary>
    internal readonly IScriptOrModule? ScriptOrModule;

    internal Environment GetThisEnvironment()
    {
        var lex = LexicalEnvironment;
        while (true)
        {
            if (lex is not null)
            {
                if (lex.HasThisBinding())
                {
                    return lex;

                }

                lex = lex._outerEnv;
            }
        }
    }
}

internal sealed class JintCallStack
{
    private readonly RefStack<CallStackElement> _stack = new();

    // Tells whether script is still running when the last call returns.
    private readonly ExecutionContextStack _contexts;

    // Null unless Options.Constraints.MaxRecursionDepth is set, so an engine without the limit pays one null test per
    // push and per pop.
    private readonly RecursionCounts? _recursionCounts;

    /// <summary>
    /// The profiling session recording this stack's activations, or <see langword="null"/> — which it is
    /// unless a host has called <see cref="Engine.DiagnosticOperations.StartProfiling"/>. Every mutation of
    /// <see cref="_stack"/> happens in this class, so hooking the four of them here is what makes a
    /// profile's enter/exit stream balanced by construction, exceptions included: an unwinding throw pops
    /// through the same <c>finally</c>s a return does.
    /// </summary>
    /// <remarks>
    /// The cost of not profiling is exactly this: one field load and one null test per push and per pop,
    /// on a field of an object the push is already writing to.
    /// </remarks>
    internal ScriptProfiler? _profiler;

    // Internal for use by DebugHandler
    internal RefStack<CallStackElement> Stack => _stack;

    public JintCallStack(ExecutionContextStack contexts, bool trackRecursionDepth)
    {
        _contexts = contexts;
        if (trackRecursionDepth)
        {
            _recursionCounts = new RecursionCounts();
        }
    }

    public int Push(Function function, JintExpression? expression, in ExecutionContext executionContext)
    {
        // A frameless built-in that reaches here has re-entered interpreted code, which means its
        // missing frame is observable in any stack trace taken below this point.
        Native.Function.LeafCallGuard.AssertNotInLeafCall("a nested call (JintCallStack.Push)");

        return Push(function, expression, executionContext.LexicalEnvironment, executionContext.ScriptOrModule);
    }

    private int Push(Function function, JintExpression? expression, Environment lexicalEnvironment, IScriptOrModule? scriptOrModule)
    {
        ref var top = ref _stack.Push();
        ReferenceField.SetReadOnly(in top.Function, function);
        ReferenceField.SetReadOnly(in top.Expression, expression);
        ReferenceField.SetReadOnly(in top.CallingExecutionContext.LexicalEnvironment, lexicalEnvironment);
        ReferenceField.SetReadOnly(in top.CallingExecutionContext.ScriptOrModule, scriptOrModule);

        _profiler?.RecordEnter(function);
        return _recursionCounts is not null ? _recursionCounts.Enter(function) : -1;
    }

    internal void RestoreTop(in CallStackElement item)
    {
        Push(item.Function, item.Expression, item.CallingExecutionContext.LexicalEnvironment, item.CallingExecutionContext.ScriptOrModule);
    }

    /// <summary>
    /// Takes the top frame off. When it was the last one and no script is running, this lets go of what the frames
    /// referred to; otherwise <c>Engine.LeaveExecutionContext</c> does, when the outermost script ends.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void DropTop()
    {
        _stack.Pop();
        if (_stack._size == 0 && _contexts.Count <= 1)
        {
            _stack.ClearUnused();
        }
    }

    /// <summary>
    /// Lets go of what the frames that were popped refer to.
    /// </summary>
    internal void ClearUnused() => _stack.ClearUnused();

    public CallStackElement Pop()
    {
        var item = _stack.Peek();
        DropTop();
        _profiler?.RecordExit();
        _recursionCounts?.Leave(item.Function, count: 1);
        return item;
    }

    /// <summary>
    /// Pops the top frame without producing it, and does nothing when the stack is empty — which is the
    /// tolerance every <c>finally</c> block balancing a <c>Push</c> needs, because a host callback
    /// can reset the stack out from under a running call. It replaced the <c>TryPop(out _)</c> those
    /// blocks all used to spell, which discarded both the flag and the frame.
    /// </summary>
    /// <remarks>
    /// <see cref="Pop"/> copies a 32-byte <see cref="CallStackElement"/> out of the array, which nobody reads
    /// here. Only the recursion counts need its function, and those are kept only when
    /// <c>Options.Constraints.MaxRecursionDepth</c> is set. Both arms record the profiler's exit in the same
    /// place, so a profile's enter/exit stream stays balanced by construction.
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void TryPopAndDiscard()
    {
        if (_stack._size == 0)
        {
            return;
        }

        if (_recursionCounts is not null)
        {
            PopCounted();
            return;
        }

        DropTop();
        _profiler?.RecordExit();
    }

    /// <summary>
    /// The counting arm of <see cref="TryPopAndDiscard"/>, kept out of line so that the hot method stays small
    /// enough to inline into its <c>finally</c> blocks.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private void PopCounted()
    {
        var function = _stack._array[_stack._size - 1].Function;
        DropTop();
        _profiler?.RecordExit();
        _recursionCounts!.Leave(function, count: 1);
    }

    /// <summary>
    /// Replaces the top frame with a proper tail call's target, and returns the target's new recursion
    /// depth exactly as <c>Push</c> would have (-1 when depth is not tracked).
    /// </summary>
    /// <remarks>
    /// <para>
    /// The displaced function is deliberately <em>not</em> discounted. Its frame is gone — that is what
    /// PrepareForTailCall asks for, and what stack traces and <see cref="Count"/> report — but the
    /// activation itself is not over: the trampoline that displaced it (<c>ScriptFunction.ContinueTailCalls</c>)
    /// is still running, and so are all the native frames beneath it. Discounting it made
    /// <c>Options.LimitRecursion</c> unable to see a recursion that leaves and re-enters a trampoline
    /// through a non-tail route — a getter, <c>new</c>, a coercion, a Proxy trap, a host callback — because
    /// each re-entry pushed the displaced function again at depth zero while the native stack kept growing.
    /// Retaining it is also what the option already promises: repeated tail transfers count against the
    /// limit, so an infinite strict tail recursion terminates with
    /// <see cref="RecursionDepthOverflowException"/> rather than running forever.
    /// </para>
    /// <para>
    /// The retention is the trampoline's to undo. The frame count does not change here while
    /// <paramref name="function"/> gains an occurrence, so the count runs exactly one occurrence of
    /// the <em>displaced</em> function ahead of the stack — that is the one <c>ContinueTailCalls</c>
    /// hands back through <see cref="ReleaseTailRetention"/> when it returns. A same-definition
    /// replacement is counted like any other, so the count keeps step with the hop count instead of
    /// standing still.
    /// </para>
    /// </remarks>
    public int ReplaceTop(Function function, JintExpression? expression)
    {
        ref var top = ref _stack._array[_stack._size - 1];
        var replacement = new CallStackElement(function, expression, in top.CallingExecutionContext);
        top = replacement;
        _profiler?.RecordTailReplace(function);

        return _recursionCounts is not null ? _recursionCounts.Enter(function) : -1;
    }

    /// <summary>
    /// Hands back <paramref name="count"/> occurrences retained by <see cref="ReplaceTop"/>, once the
    /// trampoline that displaced them has returned.
    /// </summary>
    /// <remarks>
    /// A host callback can call <c>Engine.Advanced.ResetCallStack()</c> from inside a running trampoline, which
    /// forgets every count, so there can be less to hand back than was retained.
    /// </remarks>
    internal void ReleaseTailRetention(Function function, int count)
    {
        if (count > 0)
        {
            _recursionCounts?.Leave(function, count);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool TopIs(Function function)
        => _stack._size > 0 && ReferenceEquals(_stack._array[_stack._size - 1].Function, function);

    public bool TryPeek([NotNullWhen(true)] out CallStackElement item)
    {
        return _stack.TryPeek(out item);
    }

    public int Count => _stack._size;

    public void Clear()
    {
        _stack.Clear();
        _recursionCounts?.Clear();
        _profiler?.RecordAbandon();
    }

    /// <summary>
    /// The frames from the innermost one outwards. <see cref="_stack"/> has an element only for a call that a call expression,
    /// <c>new</c> or the host made. This adds a frame for each function that runs without one: because a built-in called it
    /// (a callback, or the function of <c>call</c> and <c>apply</c>), because an operation did (a getter or setter, a
    /// conversion, a trap of a proxy), or because a generator or async function runs again after a suspension.
    /// </summary>
    /// <remarks>
    /// Such a function is found by its execution context, so that calling one costs nothing here, and limits and the
    /// profiler count calls as before.
    /// </remarks>
    internal List<ActiveFrame> CollectFrames(ExecutionContextStack contexts)
    {
        var elements = new CallStackElement[CountFrames(contexts)];
        var calledFrom = new int[elements.Length];
        WalkFrames(contexts, _stack._size, elements, calledFrom);

        var frames = new List<ActiveFrame>(elements.Length);
        for (var i = elements.Length - 1; i >= 0; i--)
        {
            frames.Add(new ActiveFrame(elements[i], calledFrom[i] - 1));
        }

        return frames;
    }

    /// <summary>
    /// The frames of <see cref="CollectFrames"/> for a stack trace, from the outermost one, without the innermost
    /// <paramref name="excludeTop"/> calls. The array is the live one when every function has an element there.
    /// </summary>
    private CallStackElement[] GetTraceFrames(ExecutionContextStack contexts, int excludeTop, out int count)
    {
        // counted first, so that the only allocation is the array that the error keeps
        var calls = Math.Max(0, _stack._size - excludeTop);
        count = WalkFrames(contexts, calls, elements: null, calledFrom: null);
        if (count == calls)
        {
            return _stack._array;
        }

        var result = new CallStackElement[count];
        WalkFrames(contexts, calls, result, calledFrom: null);
        return result;
    }

    /// <summary>
    /// How many frames <see cref="CollectFrames"/> has.
    /// </summary>
    internal int CountFrames(ExecutionContextStack contexts) => WalkFrames(contexts, _stack._size, elements: null, calledFrom: null);

    /// <summary>
    /// Counts the frames, given the outermost <paramref name="calls"/> elements of the stack. When there is an array of that
    /// size, it is filled from its end, so that the outermost frame is the first. <paramref name="calledFrom"/> gets one
    /// more than the index of the execution context whose code runs the function without a call expression, and nothing for
    /// a frame whose call has a place.
    /// </summary>
    private int WalkFrames(ExecutionContextStack contexts, int calls, CallStackElement[]? elements, int[]? calledFrom)
    {
        var count = calls;
        var next = calls;
        var target = elements?.Length ?? 0;
        var last = contexts.Count - 1;
        var begin = last > 0 ? CallsBefore(in contexts[last], _stack._size) : 0;
        for (var depth = last; depth > 0; depth--)
        {
            ref readonly var context = ref contexts[depth];
            ref readonly var caller = ref contexts[depth - 1];
            var callerBegin = depth > 1 ? CallsBefore(in caller, begin) : 0;

            // the calls below this function that the code of the caller has made
            var calledByCaller = begin > callerBegin;
            if (begin <= calls
                && context.Function is { } function
                && !(calledByCaller && ReferenceEquals(_stack._array[begin - 1].Function, function))
                && (context.Suspendable is not null || function._functionDefinition?.Function is not { } node || !ClassDefinition.IsSynthesizedConstructor(node)))
            {
                count++;
                if (elements is not null)
                {
                    while (next > begin)
                    {
                        elements[--target] = _stack._array[--next];
                    }

                    // A built-in is shown where it was called. Nothing keeps the node of an operation, except for yield*.
                    var place = calledByCaller
                        ? _stack._array[begin - 1].Expression?._expression
                        : (caller.Generator?._delegatingYieldNode ?? caller.AsyncGenerator?._delegatingYieldNode) as Expression;
                    elements[--target] = new CallStackElement(function, place is null ? null : new CallSite(place), new CallStackExecutionContext(in caller));
                    if (calledFrom is not null && !calledByCaller)
                    {
                        calledFrom[target] = depth;
                    }
                }
            }

            begin = callerBegin;
        }

        if (elements is not null)
        {
            // the calls that are left are the outermost ones, and both arrays begin with those
            Array.Copy(_stack._array, 0, elements, 0, next);
        }

        return count;
    }

    /// <summary>
    /// How many calls were running when <paramref name="context"/> began, given how many were when the context above it
    /// began.
    /// </summary>
    private int CallsBefore(in ExecutionContext context, int callsBeforeNext)
    {
        if (!context.RunsInOwnEnvironment)
        {
            return Math.Min(context.Calls, callsBeforeNext);
        }

        // the calls that the code of this context has made
        var calls = callsBeforeNext;
        while (calls > 0 && ReferenceEquals(_stack._array[calls - 1].CallingExecutionContext.LexicalEnvironment, context.LexicalEnvironment))
        {
            calls--;
        }

        return calls;
    }

    /// <summary>
    /// Pops frames until only <paramref name="targetDepth"/> remain. Used when an unhandled throw
    /// unwinds a nested script evaluation (a host callback re-entering the engine mid-run): only the
    /// frames that evaluation pushed are discarded, so an OUTER still-live run keeps its frames \u2014
    /// its stack traces stay intact and its balanced pops stay balanced. Popping (rather than
    /// clearing) also keeps the recursion counts and the profiler's enter/exit stream
    /// consistent. A no-op when the stack is already at or below <paramref name="targetDepth"/>.
    /// </summary>
    internal void TrimTo(int targetDepth)
    {
        while (_stack._size > targetDepth)
        {
            Pop();
        }
    }

    public override string ToString()
    {
        return string.Join("->", _stack.Select(static cse => cse.ToString()).Reverse());
    }

    internal string BuildCallStackString(Engine engine, in SourceLocation location)
        => BuildCallStackString(engine, location, location.Start, GetTraceFrames(engine.ExecutionContexts, excludeTop: 0, out var count), count);

    internal string BuildCallStackString(Engine engine, Node node)
        => BuildCallStackString(engine, node.Location, StackPosition.Of(node), GetTraceFrames(engine.ExecutionContexts, excludeTop: 0, out var count), count);

    /// <summary>
    /// Copies the current call-stack frames (excluding the top <paramref name="excludeTop"/> ones) into a
    /// standalone array so the stack trace can be rendered later, after the live stack has unwound. Used by
    /// <see cref="ErrorStackCapture"/> to defer the (often unread) stack-trace string of a constructed error.
    /// </summary>
    internal CallStackElement[] SnapshotFrames(ExecutionContextStack contexts, int excludeTop)
    {
        var frames = GetTraceFrames(contexts, excludeTop, out var count);
        return !ReferenceEquals(frames, _stack._array) ? frames
            : count == 0 ? []
            : frames.AsSpan(0, count).ToArray();
    }

    /// <summary>
    /// Renders the implementation-defined stack-trace string from a set of frames. Shared by the live path
    /// (<see cref="BuildCallStackString(Engine, Node)"/>) and the deferred capture path
    /// (<see cref="ErrorStackCapture"/>) so both produce byte-identical output. <paramref name="frames"/> is
    /// walked from index <paramref name="frameCount"/>-1 down; only that prefix is read (the live array may
    /// hold additional, excluded top frames beyond <paramref name="frameCount"/>).
    /// </summary>
    internal static string BuildCallStackString(Engine engine, SourceLocation location, Position position, CallStackElement[] frames, int frameCount)
    {
        static void AppendLocation(
            ref ValueStringBuilder sb,
            string shortDescription,
            in SourceLocation loc,
            Position position,
            CallStackElement? element,
            Options.BuildCallStackDelegate? callStackBuilder)
        {
            if (callStackBuilder != null && TryInvokeCustomCallStackHandler(callStackBuilder, element, shortDescription, loc, ref sb))
            {
                return;
            }

            var hasShortDescription = !string.IsNullOrWhiteSpace(shortDescription);

            sb.Append("    at ");

            if (hasShortDescription)
            {
                sb.Append(shortDescription);
                sb.Append(" (");
            }

            sb.Append(loc.SourceFile);
            sb.Append(':');
            sb.Append(position.Line);
            sb.Append(':');
            sb.Append(position.Column + 1); // report column number instead of index

            if (hasShortDescription)
            {
                sb.Append(')');
            }

            sb.Append(System.Environment.NewLine);
        }

        var customCallStackBuilder = engine.Options.Interop.BuildCallStackHandler;
        var builder = new ValueStringBuilder();

        // stack is one frame behind function-wise when we start to process it from expression level
        var index = frameCount - 1;
        var element = index >= 0 ? frames[index] : (CallStackElement?) null;
        var shortDescription = element?.ToString() ?? "";

        AppendLocation(ref builder, shortDescription, in location, position, element, customCallStackBuilder);

        location = element?.Location ?? default;
        position = element?.Position ?? default;
        index--;

        while (index >= -1)
        {
            element = index >= 0 ? frames[index] : null;
            shortDescription = element?.ToString() ?? "";

            AppendLocation(ref builder, shortDescription, in location, position, element, customCallStackBuilder);

            location = element?.Location ?? default;
            position = element?.Position ?? default;
            index--;
        }

        var result = builder.AsSpan().TrimEnd().ToString();

        builder.Dispose();

        return result;
    }

    private static bool TryInvokeCustomCallStackHandler(
        Options.BuildCallStackDelegate handler,
        CallStackElement? element,
        string shortDescription,
        SourceLocation loc,
        ref ValueStringBuilder sb)
    {
        string[]? arguments = null;
        if (element?.Arguments is not null)
        {
            var args = element.Value.Arguments.Value;
            arguments = args.Count > 0 ? new string[args.Count] : [];
            for (var i = 0; i < arguments.Length; i++)
            {
                arguments[i] = GetPropertyKey(args[i]);
            }
        }

        var str = handler(shortDescription, loc, arguments);
        if (!string.IsNullOrEmpty(str))
        {
            sb.Append(str);
            return true;
        }

        return false;
    }

    /// <summary>
    /// A version of <see cref="AstExtensions.GetKey"/> that cannot get into loop as we are already building a stack.
    /// </summary>
    private static string GetPropertyKey(Node expression)
    {
        if (expression is Literal literal)
        {
            return AstExtensions.LiteralKeyToString(literal);
        }

        if (expression is Identifier identifier)
        {
            return identifier.Name ?? "";
        }

        if (expression is MemberExpression { Computed: false } staticMemberExpression)
        {
            return $"{GetPropertyKey(staticMemberExpression.Object)}.{GetPropertyKey(staticMemberExpression.Property)}";
        }

        return "?";
    }

}

/// <summary>
/// A frame of <see cref="JintCallStack.CollectFrames"/>.
/// </summary>
/// <param name="Element">The call, or what stands for it when the function runs without one.</param>
/// <param name="CalledFrom">
/// The index of the execution context whose code runs the function without a call expression, or -1 when there is one.
/// </param>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct ActiveFrame(CallStackElement Element, int CalledFrom);

/// <summary>
/// The place that is shown for the caller of a function that runs without a call expression. It is never evaluated.
/// </summary>
internal sealed class CallSite : JintExpression
{
    internal CallSite(Expression place) : base(place)
    {
    }

    protected override object EvaluateInternal(EvaluationContext context) => throw new NotSupportedException();
}

/// <summary>
/// How many activations of each function are on the call stack of one engine, for
/// <c>Options.Constraints.MaxRecursionDepth</c>.
/// </summary>
/// <remarks>
/// Two functions count as one when they share a <see cref="JintFunctionDefinition"/>, as the closures do that one
/// expression creates again and again. Their count is on the definition, which belongs to one engine, so a script function
/// is counted without a lookup. It must not be on the definition's <c>State</c>, which every engine shares that runs the
/// prepared script. A function without a definition (a built-in, a host callback, a bound function) counts for itself, in a
/// dictionary: a field for it would make every function object larger, with or without a limit.
/// </remarks>
internal sealed class RecursionCounts
{
    // A count on a definition holds only for the epoch it was written in, so Clear forgets all of them at once, also
    // those of functions that have no frame any more and that a tail call retains.
    private int _epoch = 1;

    private readonly Dictionary<Function, int> _functionsWithoutDefinition = new(ProfileFrames.FunctionIdentity);

    /// <summary>Counts one more activation, and returns how many there were before it.</summary>
    internal int Enter(Function function)
    {
        var definition = function._functionDefinition;
        if (definition is null)
        {
            return EnterWithoutDefinition(function);
        }

        if (definition._recursionEpoch != _epoch)
        {
            definition._recursionEpoch = _epoch;
            definition._activationCount = 0;
        }

        return definition._activationCount++;
    }

    /// <summary>Takes back <paramref name="count"/> activations, or as many as there are.</summary>
    internal void Leave(Function function, int count)
    {
        var definition = function._functionDefinition;
        if (definition is null)
        {
            LeaveWithoutDefinition(function, count);
        }
        else if (definition._recursionEpoch == _epoch)
        {
            definition._activationCount = Math.Max(0, definition._activationCount - count);
        }
    }

    internal void Clear()
    {
        _epoch++;
        _functionsWithoutDefinition.Clear();
    }

    // Both take one lookup unless the function is on the stack more than once. A function that is not on it has no entry,
    // so the dictionary keeps nothing alive.
    private int EnterWithoutDefinition(Function function)
    {
        if (_functionsWithoutDefinition.TryAdd(function, 1))
        {
            return 0;
        }

        var activations = _functionsWithoutDefinition[function];
        _functionsWithoutDefinition[function] = activations + 1;
        return activations;
    }

    private void LeaveWithoutDefinition(Function function, int count)
    {
        if (_functionsWithoutDefinition.Remove(function, out var activations) && activations > count)
        {
            _functionsWithoutDefinition[function] = activations - count;
        }
    }
}

/// <summary>
/// A deferred snapshot of the call stack captured when an error is constructed. The stack-trace string is
/// implementation-defined and, in the common throw/catch case, never read, so building it eagerly per error
/// is wasted work. Instead the frames (which unwind after construction) are copied here and rendered on the
/// first <c>error.stack</c> read, producing a string byte-identical to the eager one.
/// </summary>
/// <remarks>
/// The snapshot holds the frames' <see cref="Native.Function.Function"/> / expression references from the
/// construction site, so those (and the environments they transitively reference) stay alive until the error
/// is collected or the stack is first rendered (whichever comes first). This matches how the frames were
/// already reachable while the error was on the stack; for the dominant thrown-and-discarded case the error
/// and its capture die together.
/// </remarks>
internal sealed class ErrorStackCapture
{
    private readonly Engine _engine;
    private readonly Node _node;
    private readonly CallStackElement[] _frames;

    internal ErrorStackCapture(Engine engine, Node node, CallStackElement[] frames)
    {
        _engine = engine;
        _node = node;
        _frames = frames;
    }

    internal string Render() => JintCallStack.BuildCallStackString(_engine, _node.Location, StackPosition.Of(_node), _frames, _frames.Length);

    /// <summary>
    /// The same walk <see cref="Render"/> makes, reported as data instead of as text, for a caller that has
    /// to hand the frames to a protocol rather than to a log.
    /// </summary>
    /// <remarks>
    /// It reads the frames <see cref="Render"/> reads, in the same order and pairing each description with
    /// the same location, so the two can never disagree about where a call came from. What it does not carry
    /// is <see cref="Options.InteropOptions.BuildCallStackHandler"/>'s output: a host that rewrites the
    /// rendered line is rewriting text, and there is no structured equivalent to ask it for.
    /// </remarks>
    internal List<CallStackFrameInfo> CollectFrames()
    {
        var collected = new List<CallStackFrameInfo>(_frames.Length + 1);
        var source = _node.LocationRef.SourceFile;
        var position = StackPosition.Of(_node);

        // The stack is one frame behind function-wise when it is processed from expression level, exactly as
        // in BuildCallStackString: each element names the callee whose call the PREVIOUS location sits in.
        for (var index = _frames.Length - 1; index >= -1; index--)
        {
            var element = index >= 0 ? _frames[index] : (CallStackElement?) null;
            collected.Add(new CallStackFrameInfo(
                element?.ToString() ?? string.Empty,
                source ?? string.Empty,
                position.Line,
                position.Column + 1));

            source = element?.Location.SourceFile;
            position = element?.Position ?? default;
        }

        return collected;
    }
}

/// <summary>
/// One frame of a captured call stack, as the pieces the rendered line is assembled from.
/// </summary>
/// <param name="FunctionName">What the frame is called, or empty for the top-level program.</param>
/// <param name="Source">The source file the location belongs to.</param>
/// <param name="Line">The one-based line number, matching the rendered line.</param>
/// <param name="Column">The one-based column number, matching the rendered line.</param>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct CallStackFrameInfo(string FunctionName, string Source, int Line, int Column);
