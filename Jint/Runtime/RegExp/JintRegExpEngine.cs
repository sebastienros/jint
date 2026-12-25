using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Threading;
using Jint.Runtime.RegExp.GregsEx;
using Jint.Runtime.RegExp.GregsEx.Contracts;
using Jint.Runtime.RegExp.GregsEx.Contracts.EcmaScript;
using Jint.Runtime.RegExp.GregsEx.Execution.Backtracking;
using Jint.Runtime.RegExp.GregsEx.Flavors.EcmaScript.Parsing;
using Jint.Runtime.RegExp.GregsEx.Flavors.EcmaScript.Unicode;

namespace Jint.Runtime.RegExp;

/// <summary>
/// Jint's ECMAScript regular expression engine: a compiled, immutable pattern over the GregsEx
/// ECMAScript backtracking executor (see <c>GregsEx/README.md</c>).
/// </summary>
/// <remarks>
/// An instance is shareable across engines and threads — <see cref="Native.RegExp.RegExpParseCache"/>
/// hands one to every engine that compiles the same source. The executor's mutable storage lives in
/// per-thread scratch buffers instead, which is safe because no script runs while a match is in progress.
/// </remarks>
internal sealed class JintRegExpEngine
{
    // An absolute deadline that never fires (see AbsoluteDeadline).
    private const long NoDeadline = long.MaxValue;

    // An interval longer than this is handed to the budget to start at its first stride read. GregsEx starts a shorter
    // one at construction and checks it at every step, which is exact and costs two clock reads a search, and which
    // would put a cold JIT or a pause inside a 1 ms budget; Jint keeps what it always did for those, an absolute
    // deadline read at the start of the search and first checked at the first stride.
    internal const long DeferredStartAbove = TimeSpan.TicksPerMillisecond;

    // JavaScript places no ceiling on a pattern's size; GregsEx's defaults are a library's bounded policy. What
    // bounds compiling a script-supplied pattern is the regex timeout, as a work budget (CompileWorkPerMillisecond),
    // since GregsEx's compiler charges work but reads no clock; matching is bounded by the timeout itself and by the
    // scratch ceiling below.
    private static RegexCompileLimits CompileLimits(long maxCompileWork) => new(
        maxPatternUnits: int.MaxValue,
        maxNestingDepth: 4096,
        maxInstructions: int.MaxValue,
        maxClassRanges: int.MaxValue,
        maxCaptureGroups: int.MaxValue,
        maxCompileWork: maxCompileWork,
        maxPlanBytes: long.MaxValue,
        maxCompileMemoryBytes: long.MaxValue);

    // Compile work units per millisecond of the regex timeout: about what the compiler gets through in a millisecond
    // on current hardware (a 100K-unit literal charges 3.4M units in 53 ms; 1,000 i-flag classes 540M in 860 ms), so a
    // compile is abandoned after roughly the time the timeout allows a match. A floor keeps tiny timeouts from refusing
    // ordinary patterns.
    private const long CompileWorkPerMillisecond = 1_000_000;
    private const long MinimumCompileWork = 50_000_000;

    // A backtracking frame is the executor's only input-sized storage. Start small and grow geometrically,
    // retrying the search from its start, so a regex that never backtracks deeply never pays for frames. A frame
    // holds a copy of the task stack and the registers, so its size depends on the pattern (from a few dozen ints to
    // thousands): the bounds below are on the storage, not on the frame count.
    private const int InitialFrames = 64;
    private const int MaxFrames = 1 << 22;
    // The ceiling on one search's storage, the QuickJS port's 16M-int stack; past it the match throws a RangeError
    // instead of exhausting memory.
    private const long MaxScratchInts = 16L * 1024 * 1024;
    // The storage a thread keeps between searches, and the largest growth published to every user of a shared
    // matcher. A search needing more allocates for itself and drops it afterwards, so one large input does not make
    // every later search of the same pattern, on any thread or engine, allocate its storage.
    private const long RetainedScratchInts = 256L * 1024;

    // The work after which FindRanges ends a batch that is not full yet: a few hundred microseconds, so that a caller
    // looks at the engine's time limit and cancellation between two slow matches, and no more often than that costs.
    private const long BatchWork = 4 * RunBudget.ClockStride;

    [ThreadStatic] private static Scratch? t_scratch;

    private readonly EcmaExecutor _executor;
    private readonly string?[] _groupNames;
    private readonly bool _sticky;
    // The frame count a search starts with and the partition sizes it needs, computed once per growth rather than on
    // every search, so a search can go straight to the executor's prevalidated entry.
    private sealed record FramePlan(int Frames, RegexWorkspaceCapacity Capacity)
    {
        public long Ints => (long) Capacity.StateSlots + Capacity.CaptureSlots + Capacity.ScratchSlots;
    }

    // The one mutable field: a sizing hint shared by every search of this matcher. Growth is published only while its
    // storage fits RetainedScratchInts; a plan above it (a single frame over the cap) is never kept in thread scratch.
    // A stale read only costs a growth retry, so it is published without ordering.
    private FramePlan _plan;
    // The most frames whose storage fits MaxScratchInts, so a capacity is never asked of the executor that its
    // checked arithmetic would overflow.
    private readonly int _maxFrames;

    private JintRegExpEngine(EcmaExecutor executor, RegExpFlags flags)
    {
        _executor = executor;
        Flags = flags;
        _sticky = (flags & RegExpFlags.Sticky) != RegExpFlags.None;
        // Storage is affine in the frame count: base + frames * perFrame.
        var one = new FramePlan(1, executor.GetRequiredCapacity(SearchOperation.Captures, 1)).Ints;
        var perFrame = new FramePlan(2, executor.GetRequiredCapacity(SearchOperation.Captures, 2)).Ints - one;
        _maxFrames = (int) Math.Max(1, Math.Min(MaxFrames, (MaxScratchInts - (one - perFrame)) / Math.Max(1, perFrame)));
        // Start where a thread may keep the storage: a pattern whose frames are large (thousands of groups, a deep task
        // stack) starts lower, and one whose single frame is over the cap searches with storage of its own every time.
        var retainedFrames = (int) Math.Max(1, (RetainedScratchInts - (one - perFrame)) / Math.Max(1, perFrame));
        var initial = Math.Min(InitialFrames, Math.Min(_maxFrames, retainedFrames));
        _plan = new FramePlan(initial, executor.GetRequiredCapacity(SearchOperation.Captures, initial));
        var program = executor.Program;
        CaptureCount = program.GroupCount;
        _groupNames = new string?[CaptureCount];
        var aliases = program.NameAliases;
        foreach (var name in program.Names)
        {
            HasGroupNames = true;
            for (var i = 0; i < name.Length; i++)
            {
                _groupNames[aliases[name.Offset + i]] = name.Name;
            }
        }
    }

    /// <summary>
    /// Compile a JavaScript regex pattern; throws <see cref="RegExpSyntaxException"/> for an early error, and
    /// <see cref="System.Text.RegularExpressions.RegexMatchTimeoutException"/> when compiling would take longer than <paramref name="timeout"/> allows
    /// (an infinite or non-positive timeout leaves compilation unbounded).
    /// </summary>
    public static JintRegExpEngine Compile(string pattern, RegExpFlags flags, TimeSpan? timeout = null)
    {
        // The executor reads only i/m/s/u/v from the profile; g, y and d are RegExp object state that
        // RegExpBuiltinExec owns, so the compiled program is the same for every combination of them.
        var profile = new EcmaScriptProfile(ToProfileFlags(flags & ~(RegExpFlags.Global | RegExpFlags.Sticky | RegExpFlags.Indices)), UnicodeVersion.Unicode17_0,
            EcmaScriptProposals.BufferBoundaries);
        var maxWork = timeout is { } t && t > TimeSpan.Zero && t != System.Threading.Timeout.InfiniteTimeSpan
            ? (long) Math.Min(long.MaxValue / 2, Math.Max(MinimumCompileWork, t.TotalMilliseconds * CompileWorkPerMillisecond))
            : long.MaxValue;
        var budget = new CompileBudget(CompileLimits(maxWork));
        if (!EcmaUnicodeData.TryCreate(UnicodeVersion.Unicode17_0, ref budget, out var unicode, out var failure))
        {
            throw Failure(failure.Code, pattern, timeout);
        }

        if (!new EcmaCompiler().TryCompile(pattern.AsSpan(), profile, unicode!, ref budget, out var program, out var diagnostic))
        {
            throw Failure(diagnostic.Diagnostic.Code, pattern, timeout);
        }

        if (!new EcmaExecutorFactory().TryCreate(program!, unicode!, ref budget, out var executor, out failure))
        {
            throw Failure(failure.Code, pattern, timeout);
        }

        return new JintRegExpEngine((EcmaExecutor) executor!, flags);
    }

    /// <summary>The frame count a search of this matcher starts with: the shared growth hint, whose storage fits
    /// <c>RetainedScratchInts</c> unless a single frame does not.</summary>
    internal int PlannedFrames => _plan.Frames;

    /// <summary>Capture group count, including group 0 for the full match.</summary>
    public int CaptureCount { get; }

    /// <summary>Compiled flags.</summary>
    public RegExpFlags Flags { get; }

    /// <summary>Get the name of a capture group by its 1-based index.</summary>
    public string? GetGroupName(int index) => (uint) index < (uint) _groupNames.Length ? _groupNames[index] : null;

    /// <summary>Whether any capture group has a name.</summary>
    public bool HasGroupNames { get; private set; }

    /// <summary>
    /// Match from <paramref name="startIndex"/> (only there when the pattern is sticky), writing group <c>i</c>'s span into <paramref name="groups"/>[i] (group 0 is the
    /// whole match) instead of materializing strings. <paramref name="groups"/> needs <see cref="CaptureCount"/> entries.
    /// </summary>
    internal bool TryMatch(string input, int startIndex, TimeSpan? timeout, Span<RegexCapture> groups)
        => Search(input, startIndex, SearchOperation.Captures, groups, timeout, out _, _sticky);

    /// <summary>
    /// <see cref="TryMatch"/> as a forward search from <paramref name="startIndex"/> even when the pattern is sticky,
    /// for a caller that would otherwise retry a sticky match at every later position (the split matcher).
    /// </summary>
    internal bool TryFind(string input, int startIndex, TimeSpan? timeout, Span<RegexCapture> groups)
        => Search(input, startIndex, SearchOperation.Captures, groups, timeout, out _, sticky: false);

    /// <summary>
    /// Match like <see cref="TryMatch"/>, reporting only the whole match's range: no capture work at all.
    /// <paramref name="timeout"/> is how long the search may take (null for no limit), after which it is abandoned with
    /// an <see cref="OperationCanceledException"/>. An interval longer than <see cref="DeferredStartAbove"/> is measured
    /// from the search's first clock read, which comes on the first charge after the first
    /// <see cref="RunBudget.ClockStride"/> units of work, so a search that ends sooner reads no clock at all; the abort is
    /// therefore late by at most the time those units take plus one bulk charge, over and above the stride the executor
    /// already allows past any deadline. A shorter interval is measured from a clock read at the start of the search and
    /// first checked at the first stride, as an absolute deadline is.
    /// </summary>
    internal bool TryMatchRange(string input, int startIndex, TimeSpan? timeout, out int index, out int length)
    {
        var found = Search(input, startIndex, SearchOperation.Range, [], timeout, out var match, _sticky);
        index = match.Index;
        length = match.Length;
        return found;
    }

    /// <summary>
    /// Consecutive forward matches from <paramref name="startIndex"/>, each search starting where the previous match
    /// ended, written to <paramref name="matches"/>: one entry into the executor and one budget for the batch, where a
    /// split or global match otherwise paid both per match. Stops after an empty match (where to resume is the
    /// caller's rule), when <paramref name="matches"/> is full, and after the match that brings the batch's work to
    /// <see cref="BatchWork"/>; returns how many it wrote, 0 for no match.
    /// </summary>
    // Never inlined: the executor inlined into this loop uses up the JIT's budget for one method, so a caller that took
    // the loop in as well would push parts of the search out of line and pay calls per match to save one per batch.
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal int FindRanges(string input, int startIndex, TimeSpan? timeout, Span<RegexMatchRange> matches)
    {
        if ((uint) startIndex > (uint) input.Length || matches.IsEmpty)
        {
            return 0;
        }

        var plan = _plan;

        // The interval starts at the budget's first stride read (see TryMatchRange); an interval of DeferredStartAbove or
        // less starts at a clock read made here instead, and started is what SearchSlow carries into its retries. Each
        // state is built in place: a helper returning it by value cost the hot path a larger frame and two struct copies.
        var buffers = Rent(plan);
        long started = 0;
        RunState state;
        if (timeout is { } interval && interval.Ticks <= DeferredStartAbove)
        {
            state = new RunState(buffers, long.MaxValue, ShortIntervalDeadline(timeout, out started));
        }
        else
        {
            state = new RunState(buffers, long.MaxValue, default, timeout, deferStart: true);
        }

        var span = input.AsSpan();
        var count = 0;
        var position = startIndex;
        while (count < matches.Length && position <= span.Length && state.Budget.WorkConsumed < BatchWork)
        {
            var status = _executor.SearchPrevalidated(span, position, sticky: false, SearchOperation.Range, plan.Frames, ref state, [], out var match, hostSized: true);
            if (status == RegexSearchStatus.Match)
            {
                matches[count++] = match;
                if (match.Length == 0)
                {
                    break;
                }

                position = match.Index + match.Length;
                continue;
            }

            if (status != RegexSearchStatus.NoMatch && count == 0)
            {
                // Growth, a timeout or a resource failure: the slow path handles each, a timeout by giving up here
                // instead of running the search again under a timeout of its own.
                if (!SearchSlow(input, position, SearchOperation.Range, [], timeout, started != 0 ? started : state.Budget.StartedAt, out match,
                        sticky: false, status, state.Failure.Code, plan))
                {
                    return 0;
                }

                matches[0] = match;
                return 1;
            }

            // No further match, or a failure the next call reaches on its own.
            break;
        }

        return count;
    }

    /// <summary>Test if the regex matches the input string. See <see cref="TryMatchRange"/> for <paramref name="timeout"/>.</summary>
    public bool IsMatch(string input, int startIndex = 0, TimeSpan? timeout = null)
        => Search(input, startIndex, SearchOperation.Boolean, [], timeout, out _, _sticky);

    private bool Search(string input, int startIndex, SearchOperation operation, Span<RegexCapture> groups, TimeSpan? timeout, out RegexMatchRange match, bool sticky)
    {
        if ((uint) startIndex > (uint) input.Length)
        {
            match = default;
            return false;
        }

        // A reference read is atomic, and a stale plan only means one more growth retry.
        var plan = _plan;

        // The admitted frame count is the planned one, the start index is checked above and every caller passes
        // CaptureCount groups: what Search would validate is already known, and the prevalidated entry reads the
        // partitions only up to the planned frame count, so they may be longer than planned.
        // The timeout starts at the search's first clock read (see TryMatchRange), so a search that ends within its first
        // stride of work reads no clock; an interval of DeferredStartAbove or less takes SearchShortInterval. The state is
        // built here, in place, at the one site: a helper returning it by value cost a larger frame and two struct copies,
        // and a second construction site made the JIT build it through stack temporaries.
        if (timeout is { } interval && interval.Ticks <= DeferredStartAbove)
        {
            return SearchShortInterval(input, startIndex, operation, groups, interval, out match, sticky, plan);
        }

        var state = new RunState(Rent(plan), long.MaxValue, default, timeout, deferStart: true);
        var status = _executor.SearchPrevalidated(input.AsSpan(), startIndex, sticky, operation, plan.Frames, ref state, groups, out match, hostSized: true);
        if (status == RegexSearchStatus.Match)
        {
            return true;
        }

        if (status == RegexSearchStatus.NoMatch)
        {
            return false;
        }

        return SearchSlow(input, startIndex, operation, groups, timeout, state.Budget.StartedAt, out match, sticky, status, state.Failure.Code, plan);
    }

    // Search for an interval too short to defer: the deadline comes from a clock read made here, and is first checked at
    // the first stride. Out of line, so none of it is part of the inlined body of every other search.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private bool SearchShortInterval(string input, int startIndex, SearchOperation operation, Span<RegexCapture> groups, TimeSpan interval,
        out RegexMatchRange match, bool sticky, FramePlan plan)
    {
        var started = Stopwatch.GetTimestamp();
        var state = new RunState(Rent(plan), long.MaxValue, AbsoluteDeadline(interval, started));
        var status = _executor.SearchPrevalidated(input.AsSpan(), startIndex, sticky, operation, plan.Frames, ref state, groups, out match, hostSized: true);
        if (status == RegexSearchStatus.Match)
        {
            return true;
        }

        if (status == RegexSearchStatus.NoMatch)
        {
            return false;
        }

        return SearchSlow(input, startIndex, operation, groups, interval, started, out match, sticky, status, state.Failure.Code, plan);
    }

    // The thread's storage when the plan fits what a thread may keep, otherwise storage of the search's own, collected
    // once it returns.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static WorkspaceBuffers Rent(FramePlan plan)
    {
        var scratch = t_scratch;
        if (scratch is not null && scratch.Fits(plan.Capacity))
        {
            return scratch.Buffers;
        }

        return RentSlow(plan);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WorkspaceBuffers RentSlow(FramePlan plan)
    {
        if (plan.Ints <= RetainedScratchInts)
        {
            return Scratch.ForThread(plan.Capacity).Buffers;
        }

        var capacity = plan.Capacity;
        return new WorkspaceBuffers(new int[capacity.StateSlots], new int[capacity.CaptureSlots], new int[capacity.ScratchSlots]);
    }

    // The absolute deadline of an interval too short to defer, from a clock read made now, which is also where its
    // retries measure from. Kept out of line: this is the cold side of every search's choice of budget.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static long ShortIntervalDeadline(TimeSpan? timeout, out long started)
    {
        started = Stopwatch.GetTimestamp();
        return AbsoluteDeadline(timeout, started);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private bool SearchSlow(string input, int startIndex, SearchOperation operation, Span<RegexCapture> groups, TimeSpan? timeout, long startedAt,
        out RegexMatchRange match, bool sticky, RegexSearchStatus status, RegexExecutionFailureCode failure, FramePlan plan)
    {
        // The attempts run under a timeout that starts at a clock read of their own, so a retry given the same interval
        // would restart it: each growth could then cost the whole timeout again. The retries share one absolute deadline
        // instead, taken from where the first attempt's timeout began.
        var deadline = 0L;
        while (true)
        {
            if (status is RegexSearchStatus.TimedOut or RegexSearchStatus.Cancelled)
            {
                throw new OperationCanceledException();
            }

            if (failure != RegexExecutionFailureCode.WorkspaceCapacityExceeded || plan.Frames >= _maxFrames)
            {
                throw new RegExpResourceException(failure == RegexExecutionFailureCode.WorkspaceCapacityExceeded
                    ? "Maximum regular expression backtracking depth exceeded"
                    : "Regular expression failed: " + failure);
            }

            var frames = (int) Math.Min(_maxFrames, (long) plan.Frames * 4);
            plan = new FramePlan(frames, _executor.GetRequiredCapacity(SearchOperation.Captures, frames));

            if (plan.Ints <= RetainedScratchInts)
            {
                // Small enough for every search of this pattern to keep: later searches start here.
                _plan = plan;
            }

            if (deadline == 0)
            {
                deadline = AbsoluteDeadline(timeout, startedAt);
            }

            var state = new RunState(Rent(plan), long.MaxValue, deadline);
            status = _executor.SearchPrevalidated(input.AsSpan(), startIndex, sticky, operation, plan.Frames, ref state, groups, out match, hostSized: true);
            if (status == RegexSearchStatus.Match)
            {
                return true;
            }

            if (status == RegexSearchStatus.NoMatch)
            {
                return false;
            }

            failure = state.Failure.Code;
        }
    }

    // The Stopwatch.GetTimestamp value at which a search whose timeout began at startedAt is abandoned (0 when the first
    // attempt never read the clock, which an attempt cut short before its first stride has not; then now is as good as
    // the attempt's start). Saturates to NoDeadline instead of overflowing for extreme timeouts.
    internal static long AbsoluteDeadline(TimeSpan? timeout, long startedAt)
    {
        if (timeout is not { } interval)
        {
            return NoDeadline;
        }

        var start = startedAt != 0 ? startedAt : Stopwatch.GetTimestamp();
        var ticks = interval.TotalSeconds * Stopwatch.Frequency;
        return ticks >= long.MaxValue - start ? NoDeadline : start + (long) ticks;
    }

    /// <summary>One thread's executor partitions, grown on demand and reused by every matcher on that thread.</summary>
    private sealed class Scratch
    {
        private int[] _states = [];
        private int[] _captures = [];
        private int[] _scratch = [];

        public WorkspaceBuffers Buffers => new(_states, _captures, _scratch);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool Fits(RegexWorkspaceCapacity capacity)
            => _states.Length >= capacity.StateSlots && _captures.Length >= capacity.CaptureSlots && _scratch.Length >= capacity.ScratchSlots;

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static Scratch ForThread(RegexWorkspaceCapacity capacity)
        {
            var scratch = t_scratch ??= new Scratch();
            Grow(ref scratch._states, capacity.StateSlots);
            Grow(ref scratch._captures, capacity.CaptureSlots);
            Grow(ref scratch._scratch, capacity.ScratchSlots);
            return scratch;
        }

        private static void Grow(ref int[] array, int length)
        {
            if (array.Length < length)
            {
                // Doubling amortizes growth, but never past what a thread may keep.
                array = new int[array.Length * 2L <= RetainedScratchInts ? Math.Max(length, array.Length * 2) : length];
            }
        }
    }

    private static EcmaScriptFlags ToProfileFlags(RegExpFlags flags)
    {
        var result = EcmaScriptFlags.None;
        if ((flags & RegExpFlags.Global) != RegExpFlags.None) result |= EcmaScriptFlags.Global;
        if ((flags & RegExpFlags.IgnoreCase) != RegExpFlags.None) result |= EcmaScriptFlags.IgnoreCase;
        if ((flags & RegExpFlags.Multiline) != RegExpFlags.None) result |= EcmaScriptFlags.Multiline;
        if ((flags & RegExpFlags.DotAll) != RegExpFlags.None) result |= EcmaScriptFlags.DotAll;
        if ((flags & RegExpFlags.Unicode) != RegExpFlags.None) result |= EcmaScriptFlags.Unicode;
        if ((flags & RegExpFlags.Sticky) != RegExpFlags.None) result |= EcmaScriptFlags.Sticky;
        if ((flags & RegExpFlags.Indices) != RegExpFlags.None) result |= EcmaScriptFlags.HasIndices;
        if ((flags & RegExpFlags.UnicodeSets) != RegExpFlags.None) result |= EcmaScriptFlags.UnicodeSets;
        return result;
    }

    private static Exception Failure(RegexDiagnosticCode code, string pattern, TimeSpan? timeout)
        => code == RegexDiagnosticCode.CompileWorkLimitExceeded
            ? new System.Text.RegularExpressions.RegexMatchTimeoutException(pattern, pattern, timeout ?? System.Threading.Timeout.InfiniteTimeSpan)
            : new RegExpSyntaxException(DescribeFailure(code, pattern));

    private static string DescribeFailure(RegexDiagnosticCode code, string pattern) => code switch
    {
        RegexDiagnosticCode.InvalidSyntax => $"Invalid regular expression: /{pattern}/: Invalid syntax",
        _ => $"Invalid regular expression: /{pattern}/: {code}",
    };
}

/// <summary>Flags of a compiled JavaScript regular expression.</summary>
[Flags]
internal enum RegExpFlags : ushort
{
    None = 0,
    Global = 1 << 0,
    IgnoreCase = 1 << 1,
    Multiline = 1 << 2,
    DotAll = 1 << 3,
    Unicode = 1 << 4,
    Sticky = 1 << 5,
    Indices = 1 << 6,
    NamedGroups = 1 << 7,
    UnicodeSets = 1 << 8,
}

/// <summary>Thrown when a match exhausts the executor's backtracking storage ceiling.</summary>
internal sealed class RegExpResourceException : Exception
{
    public RegExpResourceException(string message) : base(message)
    {
    }
}
