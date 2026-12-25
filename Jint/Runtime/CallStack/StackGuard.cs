// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

// https://github.com/dotnet/runtime/blob/a0964f9e3793cb36cc01d66c14a61e89ada5e7da/src/libraries/Microsoft.Extensions.DependencyInjection/src/ServiceLookup/StackGuard.cs

using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Threading;

namespace Jint.Runtime.CallStack;

internal sealed class StackGuard
{
    public const int Disabled = -1;

    /// <summary>
    /// How much stack the <see cref="Options.ConstraintOptions.MaxExecutionStackCount"/> lane asks for on top of the
    /// runtime's reserve before it lets a call stay on the current thread.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A call that stays goes on to native code that probes for the reserve alone and cannot move to another thread
    /// (<see cref="EnsureNativeStackHeadroom"/>). Those probes sit below the lane's, so if the lane asked for no more
    /// than they do, a call just above the edge would stay and then throw a few frames later. The margin is the
    /// distance such code may have to its probe. A probe further down, in a built-in that recurses over a deeply
    /// nested value, still throws a <c>RangeError</c> when the reserve is reached.
    /// </para>
    /// <para>
    /// Measured on .NET 10 as the distance from a call expression to each probe below it: 4.5 KB or less for 99.9 % of
    /// the 15.6 million probes of a Test262 run, and never more than 22 KB; <c>JSON.stringify</c> adds about 0.85 KB per
    /// level of nesting before its code is optimised. 32 KB is a quarter of the reserve in a 64-bit process and half of
    /// it in a 32-bit one.
    /// </para>
    /// </remarks>
    private const int HopMargin = 32 * 1024;

    private readonly Engine _engine;

    // Snapshot of Options.Constraints.MaxExecutionStackCount, taken at construction like the
    // engine's other option-derived fast-check fields. Every call expression enters through
    // TryEnterOnCurrentStack, and the disabled check previously cost three dereferences
    // (Options → Constraints → property) before it could return.
    private readonly int _maxExecutionStackCount;
    private readonly bool _enabled;

    // Snapshot of Options.Constraints.StackOverflowGuard, which is on for a default engine. The two
    // lanes are exclusive, and the reason is ordering rather than taste: the
    // backstop sits inside ScriptFunction, i.e. some native frames *below* TryEnterOnCurrentStack's
    // call site, and wherever those frames take more than HopMargin the backstop would throw where the
    // older lane wanted to hop. MaxExecutionStackCount is the older and more specific request, so it wins.
    private readonly bool _backstopEnabled;

    // The same snapshot without that exclusion, for recursions that cannot take the call-path hop.
    // The exclusion above is about ordering between two probes a few native frames apart on one path;
    // MaxExecutionStackCount's lane is TryEnterOnCurrentStack, which only a call expression and a deep
    // chain's probe (JintStackProbeExpression, JintStackProbeStatement, each asking it first) reach, so
    // on the module pipeline there is nothing for it to win against — and honouring the
    // exclusion there would leave an engine that asked for a call-depth limit with no protection at all
    // for a deep import.
    private readonly bool _nativeBackstopEnabled;

    /// <summary>
    /// How many evaluations of <c>eval</c> that a call expression dispatched without pushing a call-stack
    /// frame are on the stack: every direct <c>eval(…)</c>, and <c>eval?.(…)</c>, which
    /// <c>JintCallExpression.HandleEval</c> hands straight to <c>PerformEval</c>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <see cref="TryEnterOnCurrentStack"/> adds it to the call-stack count, so the
    /// <see cref="Options.ConstraintOptions.MaxExecutionStackCount"/> lane counts such an eval as the call it
    /// is. Without it a recursion made only of direct evals (<c>var s = 'eval(s)'; eval(s)</c>) never grew the
    /// count, so every time the stack ran low the lane hopped to a fresh thread, left the one below it blocked,
    /// and never reached its limit — a host thread per hop, for as long as the process lasted.
    /// </para>
    /// <para>
    /// The other ways a call expression reaches <c>eval</c> are counted already: the call pushes the
    /// <c>EvalFunction</c> like any built-in, or pushes the built-in that calls <c>eval</c> back. It is a
    /// counter rather than a pushed frame because a frame is observable — <c>error.stack</c>, the debugger's
    /// call stack and <see cref="Options.ConstraintOptions.MaxRecursionDepth"/> all read the call stack.
    /// </para>
    /// </remarks>
    internal int _unframedEvalDepth;

    // Whether the next TryEnterOnCurrentStack comes from a call that has just moved; see StayOnEmptyStack.
    private bool _onEmptyStack;

    public StackGuard(Engine engine)
    {
        _engine = engine;
        _maxExecutionStackCount = engine.Options.Constraints.MaxExecutionStackCount;
        _enabled = _maxExecutionStackCount != Disabled;
        _backstopEnabled = !_enabled && engine.Options.Constraints.StackOverflowGuard;
        _nativeBackstopEnabled = engine.Options.Constraints.StackOverflowGuard;
    }

    /// <summary>
    /// The default backstop against unbounded script recursion
    /// (<see cref="Options.ConstraintOptions.StackOverflowGuard"/>), run once per entry into an
    /// interpreted function that adds a native frame — every route into one, not only a call
    /// expression. Throws a catchable <c>RangeError</c> while there is still stack left to unwind on,
    /// which is the whole difference between this and the native stack overflow that ends the process.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Only the branch on the cached flag is inlined into the caller; the probe and the throw are both
    /// out of line. So the four <see cref="Native.Function.ScriptFunction"/> entry points that call this
    /// — <c>Call</c>, <c>CallWithStackFrame</c>, <c>CallFromRegisters</c> and <c>Construct</c> — pay one
    /// predictable test of a <see langword="bool"/> field per call when the guard is off, which is what
    /// makes it affordable to have the sites there unconditionally: the placement is what covers the
    /// routes a call expression never sees, and it is worth keeping whether or not this engine opted out.
    /// </para>
    /// <para>
    /// Those four are exactly the entries that grow the native stack, which is why the probe is not in
    /// <c>CallOnce</c> or <c>CallCore</c> even though every call funnels through them. Both are re-entered
    /// from <c>ContinueTailCalls</c>' loop, where a proper tail call has replaced the caller's frame
    /// rather than stacked one on top: there is no stack to probe for, and probing anyway would charge a
    /// strict tail recursion once per hop.
    /// </para>
    /// <para>
    /// Two callers besides those four enter no function: <c>EvalFunction.PerformEval</c>, evaluating
    /// <c>eval</c>'s source text, and a deep chain's probe (<c>JintStackProbeExpression.MustMoveToFreshStack</c>).
    /// They take this flag rather than <see cref="EnsureNativeStackHeadroom"/>'s because both come after a probe of
    /// the count lane, which has decided already whether the evaluation stays. The lane bounds eval by counting it
    /// instead.
    /// </para>
    /// <para>
    /// The probe is <c>RuntimeHelpers.TryEnsureSufficientExecutionStack</c>: it asks the runtime
    /// whether a fixed reserve is still available below the current frame, so it adapts to the thread the
    /// engine happens to be on instead of to a frame count the host had to guess. The reserve is what pays
    /// for the unwind, and it is enough because the error thrown is a <see cref="JavaScriptException"/> —
    /// <see cref="Interpreter.JintStatementList.HandleException"/> turns one into a throw
    /// <c>Completion</c> at each interpreter level rather than re-throwing it, and a completion costs no
    /// stack to return. A CLR exception rethrown frame by frame does not have that property: each rethrow
    /// happens inside a catch handler whose frames the runtime cannot collapse until the dispatch ends, so
    /// it *consumes* stack per level. Measured on a 1.5 MB stack, a <c>JavaScriptException</c> unwinds
    /// 1153 interpreter frames where a rethrown CLR exception manages 158.
    /// </para>
    /// <para>
    /// On <c>net472</c>/<c>netstandard2.0</c> the probe is the throwing form wrapped in a try/catch (see
    /// <c>RuntimeHelpersPolyfills</c>), i.e. one exception on the failing probe only. That is once per
    /// stack exhaustion, immediately before an exception is thrown anyway.
    /// </para>
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void EnsureStackHeadroom()
    {
        if (_backstopEnabled)
        {
            ProbeStackHeadroom();
        }
    }

    /// <summary>
    /// Whether the current thread still has the runtime's reserve below it, for a caller about to add one
    /// more level to a recursion that is linear in the size of a *host-supplied* graph rather than in
    /// anything script wrote — <c>InnerModuleLinking</c> and <c>InnerModuleEvaluation</c>, which descend
    /// once per module of an import graph.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Reports rather than throws, because the two module algorithms disagree about what failing looks
    /// like: <c>InnerModuleLinking</c> throws and lets <c>Link</c>'s cleanup return the graph to unlinked,
    /// while <c>InnerModuleEvaluation</c> has to hand back a <em>throw completion</em> so
    /// <c>Evaluate</c> can mark every module still on the Tarjan stack evaluated-with-that-error instead of
    /// stranding them in <c>evaluating</c>. An engine that survives the failure is the whole point; one
    /// left holding a graph it can neither re-link nor re-evaluate would only be a slower way of losing it.
    /// </para>
    /// <para>
    /// It is gated on <see cref="Options.ConstraintOptions.StackOverflowGuard"/> alone — see
    /// <c>_nativeBackstopEnabled</c> — and costs one predictable branch plus, when armed, one comparison
    /// against the thread's stack limit, per module of the graph. A graph is linked once.
    /// </para>
    /// </remarks>
    public bool HasGraphRecursionHeadroom()
    {
        return !_nativeBackstopEnabled || RuntimeHelpers.TryEnsureSufficientExecutionStack();
    }

    /// <summary>
    /// Protects a recursive native traversal or forwarding call that cannot move to the stack-hopping lane.
    /// </summary>
    /// <remarks>
    /// Native paths may hold ref structs, pooled arrays, or state whose identity the continuation must preserve,
    /// so <see cref="Options.ConstraintOptions.MaxExecutionStackCount"/> cannot move them to another thread.
    /// The default backstop therefore remains active for these paths even when interpreted calls use that lane, which
    /// moves early enough for a call to reach the probes below it (<see cref="HopMargin"/>).
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void EnsureNativeStackHeadroom()
    {
        if (_nativeBackstopEnabled)
        {
            ProbeStackHeadroom();
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void ProbeStackHeadroom()
    {
        if (!RuntimeHelpers.TryEnsureSufficientExecutionStack())
        {
            ThrowMaximumCallStackSizeExceeded();
        }
    }

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private void ThrowMaximumCallStackSizeExceeded()
    {
        Throw.RangeError(_engine.Realm, "Maximum call stack size exceeded");
    }

    public bool TryEnterOnCurrentStack()
    {
        if (!_enabled)
        {
            return true;
        }

        if (_onEmptyStack)
        {
            _onEmptyStack = false;
            return true;
        }

        if (HasHopHeadroom())
        {
            return true;
        }

        if (_engine.CallStack.Count + _unframedEvalDepth > _maxExecutionStackCount)
        {
            Throw.RangeError(_engine.Realm, "Maximum call stack size exceeded");
        }

        return false;
    }

    /// <summary>
    /// Lets the call that <see cref="RunOnEmptyStack{T1,TR}"/> has just moved stay where it is when it asks
    /// <see cref="TryEnterOnCurrentStack"/> again.
    /// </summary>
    /// <remarks>
    /// The next thread would have no more stack than this one. In a process whose threads are too small for the reserve
    /// and the margin, the call would otherwise move from one to the next without end.
    /// </remarks>
    internal void StayOnEmptyStack() => _onEmptyStack = true;

    /// <summary>
    /// Whether the stack still holds <see cref="HopMargin"/> and the runtime's reserve below it.
    /// </summary>
    /// <remarks>
    /// The runtime answers for the reserve only, so the margin is put in use while it is asked. The reserve is asked for
    /// at the current position first: a recursion that makes no call expression reaches one with next to nothing left,
    /// and putting the margin in use there would itself overflow the stack.
    /// </remarks>
    private static bool HasHopHeadroom() => RuntimeHelpers.TryEnsureSufficientExecutionStack() && HasReserveBelowMargin();

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool HasReserveBelowMargin()
    {
        Span<byte> margin = stackalloc byte[HopMargin];
        margin[0] = 1;

        // Read after the probe, so that the margin is still in use while it runs.
        return HasReserve() && margin[0] == 1;
    }

    // Not inlined, so that the probe runs below the margin also on a runtime that inlines the probe itself.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool HasReserve() => RuntimeHelpers.TryEnsureSufficientExecutionStack();

    /// <summary>
    /// Continues the evaluation on a fresh thread of <see cref="StackHopScheduler"/>, with the calling thread
    /// blocked for the whole of it, and hands engine ownership over for the duration.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The hand-over is what makes the hop invisible to a host. Without it <c>Engine._ownerThreadId</c> goes
    /// on naming the thread parked below, so every public entry made from the continuation — a host callback
    /// calling <c>Evaluate</c>, <c>JsValue.FromObject</c>, <c>JsonParser.Parse</c>, or the memory
    /// constraint's own <c>Check</c> — took the wrong-owner path and threw
    /// <see cref="InvalidOperationException"/> on a single-threaded host running single-threaded script
    /// (sebastienros/jint#3343).
    /// </para>
    /// <para>
    /// It is a transfer and not a release: ownership is never handed back to nobody, so a genuinely
    /// unrelated thread reaching a public entry mid-hop is refused exactly as it was before the hop started.
    /// </para>
    /// </remarks>
    public TR RunOnEmptyStack<T1, TR>(Func<T1, TR> action, T1 arg1)
    {
        var engine = _engine;
        var handoff = engine.BeginStackGuardHandoff();
        try
        {
            // ValueTuple rather than Tuple, so the state box is one allocation of a struct rather than a
            // reference type. Every target framework carries it: net472 has it in mscorlib (it arrived in
            // .NET Framework 4.7), and the netstandard targets get it from the reference assemblies.
            return RunOnEmptyStackCore(static s =>
            {
                var t = ((Engine, Engine.StackGuardHandoff, Func<T1, TR>, T1)) s;
                using (t.Item1.ClaimStackGuardHandoff(in t.Item2))
                {
                    return t.Item3(t.Item4);
                }
            }, (engine, handoff, action, arg1));
        }
        finally
        {
            engine.EndStackGuardHandoff(in handoff);
        }
    }

    private static R RunOnEmptyStackCore<R>(Func<object, R> action, object state)
    {
        // The scheduler is hidden from the script's host callbacks, so a task one of them starts goes to the thread
        // pool as it would have without the hop.
        Task<R> task = Task.Factory.StartNew(
            (Func<object?, R>) action,
            state,
            CancellationToken.None,
            TaskCreationOptions.DenyChildAttach | TaskCreationOptions.HideScheduler,
            StackHopScheduler.Instance);

        // Avoid AsyncWaitHandle lazy allocation of ManualResetEvent in the rare case we finish quickly.
        if (!task.IsCompleted)
        {
            // Task.Wait has the potential of inlining the task's execution on the current thread; avoid this.
            ((IAsyncResult) task).AsyncWaitHandle.WaitOne();
        }

        // Using awaiter here to propagate original exception
        return task.GetAwaiter().GetResult();
    }
}
