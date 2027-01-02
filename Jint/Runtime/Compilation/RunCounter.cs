using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;

namespace Jint.Runtime.Compilation;

/// <summary>
/// The calls of a function in one engine. They go to <see cref="SharedRunCount"/> after 1, 2, 4 and so on, so that a prepared
/// script is also found to run often when each of many engines runs it a few times.
/// </summary>
[StructLayout(LayoutKind.Auto)]
internal struct RunCounter
{
    private const int LargestBatch = 64;

    private int _countdown;
    private int _batch;

    /// <summary>Counts a call. True when <see cref="TakeRuns"/> has to follow.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool IsDue() => --_countdown <= 0;

    /// <summary>The calls since the last time.</summary>
    internal int TakeRuns()
    {
        // The fields start at zero, so the first call is due at once.
        var runs = System.Math.Max(_batch, 1);
        _batch = System.Math.Min(_batch == 0 ? 1 : _batch * 2, LargestBatch);
        _countdown = _batch;
        return runs;
    }

    /// <summary>For a function that is not compiled.</summary>
    internal void Stop() => _countdown = int.MaxValue;
}

/// <summary>
/// The calls of a function in all engines that run the same syntax tree, and the code it was compiled to. It is kept with
/// the tree, so it holds nothing of an engine. Engines write it at the same time: a count that gets lost only delays the
/// compiler, and of two results either will do.
/// </summary>
internal sealed class SharedRunCount
{
    private int _runs;
    private CompiledCode? _code;

    internal CompiledCode? Code
    {
        get => Volatile.Read(ref _code);
        set => Volatile.Write(ref _code, value);
    }

    /// <summary>True when that makes enough of them.</summary>
    internal bool Add(int runs, int threshold) => (_runs += runs) >= threshold;
}
