using System.Runtime.InteropServices;
using Jint.Runtime;

namespace Jint.Constraints;

/// <summary>
/// Describes how accurately <see cref="MemoryLimitConstraint"/> can account managed allocations on the
/// current runtime.
/// </summary>
public enum MemoryLimitAccuracy
{
    /// <summary>
    /// The runtime does not expose a per-thread managed-allocation counter. Execution fails explicitly
    /// instead of silently running without the configured limit.
    /// </summary>
    Unavailable,

    /// <summary>
    /// Managed allocations are measured on every thread while that thread is actively executing work for
    /// the engine. Idle time between asynchronous continuations is excluded.
    /// </summary>
    ExecutionThread
}

/// <summary>
/// Bounds managed allocations performed while an engine executes one operation.
/// </summary>
/// <remarks>
/// <para>
/// The runtime only exposes allocation counters per managed thread. Jint therefore divides an operation
/// into synchronous execution segments, snapshots the current thread at each segment boundary, and carries
/// the accumulated total with promise reactions and module-load continuations. A continuation may resume on
/// any thread without losing the bytes allocated before the hop, and allocations performed by unrelated
/// work while the operation is suspended are not charged.
/// </para>
/// <para>
/// This is an allocation budget, not a retained-memory or process-memory limit. It includes managed
/// allocations made by synchronous host callbacks invoked by script, because those callbacks are part of
/// the engine operation. It cannot include unmanaged memory, allocations made by worker threads a host
/// callback starts, or work an asynchronous producer performs before handing its result back to Jint. One
/// such result is counted all the same: a <c>fetch</c> response with <c>integrity</c> is read whole on another
/// thread and then held, so its length is charged to the operation that fetched it.
/// </para>
/// <para>
/// By default the budget is reset for every top-level engine entry. Use <see cref="Begin"/> and
/// <see cref="End"/> to cover a host operation made from several entries with one shared budget.
/// </para>
/// <para>
/// A long string concatenation that defers its copy is charged when it is built, for the characters it
/// appends, and one whose result alone exceeds the limit fails at once. A host's <c>ToString()</c> or
/// <c>ToObject()</c> on a result is not charged and copies every string in full, shared characters included;
/// read an untrusted result through <see cref="Engine.ConvertResult"/> under <see cref="ResultLimits"/>, which
/// also checks each such copy against this limit before making it.
/// </para>
/// </remarks>
public sealed class MemoryLimitConstraint : Constraint
{
    private readonly long _memoryLimit;
    private OperationState? _reusableState;
    private OperationState? _lastState;
    private OperationState? _explicitOperation;
    private OperationState? _activeState;
    private long _segmentStart;
    private int _segmentThreadId;
    private int _segmentDepth;
    private Engine? _engine;
    private bool _aborting;

    public MemoryLimitConstraint(long memoryLimit)
    {
        if (memoryLimit <= 0 || memoryLimit == long.MaxValue)
        {
            Throw.ArgumentOutOfRangeException(nameof(memoryLimit), "Memory limit must be between 1 and Int64.MaxValue - 1.");
        }

        _memoryLimit = memoryLimit;
    }

    /// <summary>The managed-allocation budget in bytes.</summary>
    public long MemoryLimit => _memoryLimit;

    /// <summary>
    /// Managed bytes attributed to the current operation, or to the most recently entered operation when
    /// the engine is idle.
    /// </summary>
    /// <remarks>
    /// Includes what was charged and not allocated on the engine's thread: characters of a deferred string
    /// concatenation that nothing has allocated yet, and a <c>fetch</c> body read whole for its <c>integrity</c>.
    /// </remarks>
    public long AllocatedBytes
    {
        get
        {
            using var ownership = EnterHostCall();
            return GetUsage(_activeState ?? _lastState);
        }
    }

    /// <summary>The accounting accuracy available on the current runtime.</summary>
    public static MemoryLimitAccuracy Accuracy => GCPolyfills.AllocatedBytesForCurrentThreadIsSupported
        ? MemoryLimitAccuracy.ExecutionThread
        : MemoryLimitAccuracy.Unavailable;

    /// <summary>Whether a host-defined multi-entry operation is currently armed.</summary>
    public bool IsOperationActive
    {
        get
        {
            using var ownership = EnterHostCall();
            return _explicitOperation is not null;
        }
    }

    /// <summary>
    /// Starts a host-defined operation. Every engine entry and asynchronous continuation until
    /// <see cref="End"/> shares one allocation budget.
    /// </summary>
    /// <remarks>
    /// Calling <see cref="Begin"/> again re-arms the constraint with a fresh budget. Bytes allocated by host
    /// code between engine entries are not charged; only synchronous segments in which the engine is active
    /// are measurable without also charging unrelated process activity.
    /// </remarks>
    public void Begin()
    {
        using var ownership = EnterHostCall();
        if (_segmentDepth != 0)
        {
            Throw.InvalidOperationException("A memory-limit operation cannot be started while the engine is executing.");
        }

        EnsureSupported();
        if (_explicitOperation is { } previous)
        {
            previous.Enabled = false;
        }
        _explicitOperation = RentState();
        _lastState = _explicitOperation;
    }

    /// <summary>
    /// Ends the host-defined operation. A continuation that runs afterwards no longer shares this operation's
    /// accumulated total; it is treated as a fresh ordinary operation and receives a fresh budget.
    /// </summary>
    /// <remarks>Safe to call when no operation is active and safe to call more than once.</remarks>
    public void End()
    {
        using var ownership = EnterHostCall();
        if (_explicitOperation is { } state)
        {
            state.Enabled = false;
            _explicitOperation = null;
        }
    }

    /// <summary>
    /// Never amortizable: allocation between two checks is irreversible and unbounded per statement.
    /// </summary>
    public override bool IsAmortizable => false;

    public override void Check()
    {
        using var ownership = EnterHostCall();
        var state = _activeState;
        if (state is null || !state.Enabled)
        {
            return;
        }

        EnsureSupported();

        var usage = GetUsage(state);
        if (state.Exceeded || usage > _memoryLimit)
        {
            var message = DescribeExcess(usage);
            if (state.Exceeded)
            {
                // A later check on an operation already over budget: the cycle was torn down the first
                // time and there is nothing left to abort.
                Throw.MemoryLimitExceededException(message);
            }

            state.Exceeded = true;
            Throw.MemoryLimitExceededException(message, Abort(message));
        }
    }

    private string DescribeExcess(long usage) => $"Script has allocated {usage} but is limited to {_memoryLimit}";

    /// <summary>
    /// Tears down the evaluation cycle's transient asynchronous work, once. The teardown runs host code —
    /// a worker host is told its connection ended, a host stream is disposed — and host code may re-enter
    /// the engine, whose next statement check would find a fresh operation over the same budget and start a
    /// second teardown from inside the first. One is what this path promises; the flag is what makes that
    /// true whatever the host does.
    /// </summary>
    private Exception? Abort(string message)
    {
        if (_aborting || _engine is not { } engine)
        {
            return null;
        }

        _aborting = true;
        try
        {
            return engine.AbortMemoryLimitedOperation(message);
        }
        finally
        {
            _aborting = false;
        }
    }

    /// <summary>
    /// Clears the ordinary operation's accounting state. An explicitly armed
    /// <see cref="Begin"/>/<see cref="End"/> window remains host-owned and is not reset.
    /// The engine starts each ordinary entry through its internal segment lifecycle rather than calling this
    /// method on the way out, so the completed operation remains available through <see cref="AllocatedBytes"/>.
    /// </summary>
    public override void Reset()
    {
        using var ownership = EnterHostCall();
        if (_explicitOperation is null)
        {
            _lastState = null;
        }
    }

    internal OperationState BeginEntry()
    {
        EnsureSupported();
        var state = _explicitOperation ?? RentState();
        _lastState = state;
        return state;
    }

    internal OperationState ContinueOrBeginEntry(OperationState? capturedState)
        => capturedState is { Enabled: true } ? capturedState : BeginEntry();

    internal OperationState? CaptureOperationState()
    {
        var state = _activeState;
        if (state is null || !state.Enabled)
        {
            return null;
        }

        // What the teardown registers is dropped with the cycle. What a handler of EvaluationCycleEnded registers after
        // that belongs to the next one, and must not take a budget into it that is used up.
        if (_aborting)
        {
            return null;
        }

        state.Captured = true;
        state.RegisteredAfterLimit |= state.Exceeded;
        return state;
    }

    internal OperationState? CurrentOperationState => _activeState;

    /// <summary>
    /// The operation in progress, for a stream that it makes or a chunk that it puts into the queue of one: what
    /// <see cref="RestartBudget"/> needs when the host takes the chunk later. Neither is work, so it registers nothing.
    /// </summary>
    internal OperationState? CaptureProducer()
    {
        if (_activeState is not { Enabled: true, Exceeded: false } state)
        {
            return null;
        }

        // Kept from here on, so RentState must not give it to another operation.
        state.Captured = true;
        return state;
    }

    /// <summary>
    /// Whether the operation in progress has gone over the limit — set the moment <see cref="Check"/> throws for
    /// it, and cleared when the operation ends. A host bracketing turns reads it to tell this constraint's
    /// failure from another <see cref="MemoryLimitExceededException"/>, such as <c>MaxArraySize</c>'s.
    /// </summary>
    internal bool HasExceeded => _activeState is { Exceeded: true };

    /// <summary>
    /// Starts the budget of the operation in progress over, because a part of its work has left the engine: a chunk of a
    /// streamed answer that the host has taken. Such a body has no end of its own, so the limit holds from one chunk to
    /// the next. The limit is checked first, so an operation that is over it fails here. Nothing starts over while a
    /// <see cref="Begin"/> window is armed, whichever operation is in progress, nor for one that has failed already.
    /// </summary>
    /// <param name="reads">
    /// The operation of the body's reads (<see cref="JoinForRead"/>), which need not be what hands the chunk over.
    /// </param>
    /// <param name="producer">
    /// The operation that made the chunk, when it waited in a queue until the one in progress took it. That can be a third
    /// one: a loop of another host call that feeds the stream.
    /// </param>
    internal void RestartBudget(OperationState? reads, OperationState? producer)
    {
        if (_explicitOperation is not null || _activeState is not { Exceeded: false } state)
        {
            return;
        }

        // Only a check says that an operation is over its limit, and what it allocated is about to be forgotten.
        Check();
        state.AllocatedBytes = 0;
        StartSegment();

        StartOver(reads);
        StartOver(producer);
    }

    /// <summary>
    /// The operation that a read of a streamed answer runs under, one for all reads of the body: the one that made the
    /// stream, a fetch handler as a rule. The first read starts it over, because the call it was for has ended.
    /// </summary>
    /// <param name="reads">What the reads of this body share. <see langword="null"/> before the first one.</param>
    /// <param name="maker">The operation that made the stream, if there was one.</param>
    /// <remarks>
    /// While a <see cref="Begin"/> window is armed, a read runs in the window, as every entry does. A maker that has failed
    /// takes no read, and nor does an operation whose window has ended: the one in progress stands in for it.
    /// </remarks>
    internal OperationState? JoinForRead(ref OperationState? reads, OperationState? maker)
    {
        if (_explicitOperation is not null)
        {
            return _activeState;
        }

        if (reads is not { Enabled: true })
        {
            StartOver(maker);
            reads = maker is { Enabled: true, Exceeded: false } ? maker : CaptureProducer();
        }

        return reads;
    }

    private void StartOver(OperationState? other)
    {
        // Its last turn ended with a check, unless it is in the middle of one and this is a call from there. Then it can be
        // over the limit, which is left for its own check to find.
        if (other is { Exceeded: false } && other.AllocatedBytes <= _memoryLimit)
        {
            other.AllocatedBytes = 0;
        }
    }

    /// <summary>
    /// Adds <paramref name="bytes"/> to what the active operation has used, for memory that the counter of the
    /// engine's thread does not see. It only adds: the next exact check sees the sum.
    /// </summary>
    internal void Charge(long bytes)
    {
        // Without an operation there is nothing to charge: the host called in from outside a run.
        if (_activeState is { } state)
        {
            state.AllocatedBytes = SaturatingAdd(state.AllocatedBytes, bytes);
        }
    }

    /// <summary>
    /// Charges the active operation for a concatenation that defers its copy instead of making it
    /// (<see cref="Native.JsString.Concat"/>), as if the characters had been allocated where the copy would
    /// have been (sebastienros/jint#4162).
    /// </summary>
    /// <remarks>
    /// <para>
    /// The charge is what the concatenation <em>appends</em>, its shorter operand: the same thing the result
    /// costs when built with <c>+=</c>, and what keeps an accumulator linear, because charging every node its
    /// whole length charges <c>s = s + x</c> for a copy of <c>s</c> on every iteration — the quadratic cost
    /// the deferral exists to remove. It is also enough to bound every read of the value: following the
    /// longer operand down from a node reaches one real string, and each node on that path added no more
    /// than its shorter operand, so a node never stands for more than that string plus what its path was
    /// charged, whoever flattens it and whenever.
    /// </para>
    /// <para>
    /// That argument cannot bound a path charged across several operations, each within its own budget, or
    /// a real string the script never allocated — a host string with a character appended. So a result
    /// whose flat form alone exceeds the whole budget is charged in full, exactly as the copy it replaced
    /// would have been, and refused before the node exists: no operation leaves behind a value larger than
    /// its budget.
    /// </para>
    /// </remarks>
    internal void ChargeDeferredConcatenation(int leftLength, int rightLength)
    {
        var length = (long) leftLength + rightLength;
        if (length * sizeof(char) <= _memoryLimit)
        {
            // Seen by the next exact check — the statement's own, or the one closing the entry.
            Charge(Math.Min(leftLength, rightLength) * (long) sizeof(char));
            return;
        }

        Charge(length * sizeof(char));
        Check();
    }

    /// <summary>
    /// Refuses a copy of <paramref name="length"/> characters that the active operation is about to make,
    /// before it is made, when the copy would take the operation past the limit (sebastienros/jint#4175).
    /// </summary>
    /// <remarks>
    /// For a caller copying out text that many values share — a slice view, a deferred concatenation — one at a
    /// time, under a constraint cadence that counts values rather than characters, so that the cadence's next
    /// check could come thousands of copies later. A copy that fits is not charged here: the allocation counter
    /// sees it once it is made. One that does not is charged in full and refused, as an over-long deferred
    /// concatenation is.
    /// </remarks>
    internal void CheckBeforeCopying(int length)
    {
        var state = _activeState;
        if (state is null || !state.Enabled)
        {
            return;
        }

        var bytes = length * (long) sizeof(char);
        if (SaturatingAdd(GetUsage(state), bytes) <= _memoryLimit)
        {
            return;
        }

        Charge(bytes);
        Check();
    }

    internal bool TrySuspendActiveSegment(
        out OperationState? operationState,
        out SegmentToken segment)
    {
        operationState = _activeState;
        if (operationState is null)
        {
            segment = default;
            return false;
        }

        segment = BeginSegment(state: null);
        return true;
    }

    internal void Attach(Engine engine)
    {
        if (_engine is not null && !ReferenceEquals(_engine, engine))
        {
            Throw.InvalidOperationException(
                "A MemoryLimitConstraint instance can only be registered with one Engine. Register a constraint factory when Options is shared.");
        }

        _engine = engine;
    }

    private Engine.HostCallScope? EnterHostCall() => _engine?.EnterHostCallIfNeeded();

    internal SegmentToken BeginSegment(OperationState? state)
    {
        if (ReferenceEquals(state, _activeState))
        {
            if (state is not null)
            {
                _segmentDepth++;
            }

            return new SegmentToken(Switched: false, null, 0);
        }

        var previousState = _activeState;
        var previousDepth = _segmentDepth;
        AccumulateActiveSegment();

        _activeState = state is { Enabled: true } ? state : null;
        _segmentDepth = _activeState is null ? 0 : 1;
        if (_activeState is not null)
        {
            StartSegment();
        }

        return new SegmentToken(Switched: true, previousState, previousDepth);
    }

    /// <summary>
    /// <see cref="EndSegment"/> of a call that has checked itself, unless it failed before it could
    /// (<see cref="ConstraintFailure.Note"/>).
    /// </summary>
    internal void CheckAndEndSegment(in SegmentToken token, bool owesCheck)
    {
        try
        {
            if (owesCheck)
            {
                Check();
            }
        }
        finally
        {
            EndSegment(in token);
        }
    }

    /// <param name="token">What <see cref="BeginSegment"/> returned.</param>
    /// <param name="endsCall">
    /// Whether a call or a pump of the host ends here, which fails when the operation is over the limit. False for a
    /// part of one that ran on another thread: the failure of a callback goes to whoever called that.
    /// </param>
    internal void EndSegment(in SegmentToken token, bool endsCall = true)
    {
        if (!token.Switched)
        {
            if (_activeState is not null)
            {
                _segmentDepth--;
            }
            return;
        }

        if (_activeState is { RegisteredAfterLimit: true } exceeded)
        {
            EndCycleAgain(exceeded);
        }

        if (endsCall && _activeState is { Exceeded: true } failed)
        {
            failed.FailedItsCall = true;
        }

        AccumulateActiveSegment();
        _activeState = token.PreviousState;
        _segmentDepth = token.PreviousDepth;
        if (_activeState is not null && _segmentDepth > 0)
        {
            StartSegment();
        }
    }

    /// <summary>
    /// Ends the cycle a second time, for an operation that registered work after the limit had ended the first one.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The limit is an exception, and an operation runs on for a moment when a host function that called back into
    /// script keeps that exception to itself. What it registers then, such as the <c>Task</c> that this function
    /// returns, joins the new cycle with a budget that is used up already. It would fail whichever later call its
    /// completion meets.
    /// </para>
    /// <para>
    /// The failure goes to the host with the next check, so what this teardown throws has nobody to go to.
    /// </para>
    /// </remarks>
    private void EndCycleAgain(OperationState exceeded)
    {
        exceeded.RegisteredAfterLimit = false;
        Abort(DescribeExcess(GetUsage(exceeded)));
    }

    private OperationState RentState()
    {
        var state = _reusableState;
        if (state is null || state.Captured || ReferenceEquals(state, _activeState))
        {
            state = new OperationState();
            _reusableState = state;
        }
        else
        {
            state.AllocatedBytes = 0;
            state.Exceeded = false;
            state.RegisteredAfterLimit = false;
            state.FailedItsCall = false;
            state.Enabled = true;
        }

        return state;
    }

    private long GetUsage(OperationState? state)
    {
        if (state is null)
        {
            return 0;
        }

        var usage = state.AllocatedBytes;
        if (ReferenceEquals(state, _activeState)
            && _segmentDepth > 0
            && Environment.CurrentManagedThreadId == _segmentThreadId)
        {
            var current = GC.GetAllocatedBytesForCurrentThread();
            usage = SaturatingAdd(usage, current - _segmentStart);
        }

        return usage;
    }

    private void StartSegment()
    {
        EnsureSupported();
        _segmentThreadId = Environment.CurrentManagedThreadId;
        _segmentStart = GC.GetAllocatedBytesForCurrentThread();
    }

    private void AccumulateActiveSegment()
    {
        if (_activeState is null || _segmentDepth == 0)
        {
            return;
        }

        if (Environment.CurrentManagedThreadId != _segmentThreadId)
        {
            Throw.InvalidOperationException("A synchronous engine execution segment changed managed threads.");
        }

        var current = GC.GetAllocatedBytesForCurrentThread();
        _activeState.AllocatedBytes = SaturatingAdd(_activeState.AllocatedBytes, current - _segmentStart);
    }

    private static long SaturatingAdd(long left, long right)
    {
        if (right <= 0)
        {
            return left;
        }

        return left >= long.MaxValue - right ? long.MaxValue : left + right;
    }

    private static void EnsureSupported()
    {
        if (!GCPolyfills.AllocatedBytesForCurrentThreadIsSupported)
        {
            Throw.PlatformNotSupportedException(
                "The current runtime does not expose GC.GetAllocatedBytesForCurrentThread, so Jint cannot enforce a memory allocation limit without charging unrelated process allocations.");
        }
    }

    internal sealed class OperationState
    {
        internal long AllocatedBytes;
        internal bool Captured;
        internal volatile bool Enabled = true;
        internal bool Exceeded;

        /// <summary>Whether it registered work that <see cref="EndSegment"/> has to end with it.</summary>
        internal bool RegisteredAfterLimit;

        /// <summary>Whether a call of the host has failed because the operation is over the limit.</summary>
        internal bool FailedItsCall;
    }

    [StructLayout(LayoutKind.Auto)]
    internal readonly record struct SegmentToken(bool Switched, OperationState? PreviousState, int PreviousDepth);
}
