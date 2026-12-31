#nullable enable

using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;

namespace Jint.Tests;

/// <summary>
/// Runs a test body on a dedicated thread, rather than on the runner's worker thread.
/// <para>
/// Three unrelated reasons to want one, all served here so there is a single implementation. Deep
/// recursion needs a larger stack than the default thread provides
/// (<see cref="LargeStackSize"/>). A test whose failure mode is a <em>non-terminating</em>
/// engine — an uninterruptible walk over a corrupt lexical environment chain, say — needs
/// <paramref name="joinTimeout"/>: an execution constraint cannot stop one of those, because Jint
/// does not evaluate constraints for event-loop jobs and so cannot interrupt a continuation.
/// Without a timeout a single regression wedges the whole class (the runner runs a fixture's
/// tests sequentially) and CI hangs instead of reporting. And a body that <em>blocks</em> on wall-clock
/// asynchronous work must not do so on a thread-pool thread — that is <see cref="RunAsync"/>, whose
/// doc explains why it is the asynchronous one that solves it.
/// </para>
/// <para>
/// The exception is re-thrown through <see cref="ExceptionDispatchInfo"/>, which preserves its
/// type, its original stack trace and its <see cref="Exception.Data"/> — a regression surfaces in
/// CI as a navigable failure rather than as a flattened string.
/// </para>
/// </summary>
internal static class DedicatedThread
{
    /// <summary>
    /// Enough stack for the deep-recursion tests; the platform default is far smaller.
    /// </summary>
    public const int LargeStackSize = 16 * 1024 * 1024;

    /// <summary>
    /// The platform default stack, which is what a body wanting the thread rather than the stack should
    /// ask for. <see cref="LargeStackSize"/> reserves 16 MB of address space per concurrent test, and the
    /// tests that need it are a small, deliberate set.
    /// </summary>
    public const int DefaultStackSize = 0;

    /// <summary>
    /// Runs <paramref name="action"/> on a dedicated thread and hands back a task that completes with it,
    /// so a <c>Task</c>-returning test releases its thread-pool worker for the whole time the body blocks.
    /// <para>
    /// That release is the entire point, and it is why the synchronous <see cref="Run"/> cannot be used
    /// for this. A test that blocks on wall-clock asynchronous work is waiting on a continuation that
    /// itself needs a thread-pool worker (a <see cref="Task.Delay(int)"/> resumption, a
    /// <c>CancelAfter</c> callback, an asynchronous module load settling), so blocking a worker to wait
    /// for one is a resource inversion: under enough parallelism the pool's injection rate — order one
    /// thread per 500 ms once saturated — decides whether the test's promise budget is met, and on a small
    /// CI runner it is not. Returning the task instead costs the pool nothing while the body waits. NUnit
    /// runs test bodies on its own worker threads rather than on pool workers, which narrows the exposure
    /// but does not close it: everything the body itself schedules is still pool work.
    /// </para>
    /// </summary>
    public static Task RunAsync(Action action, int maxStackSize = DefaultStackSize)
    {
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        var thread = new Thread(
            () =>
            {
                try
                {
                    action();
                    completion.SetResult(true);
                }
                catch (Exception e)
                {
                    completion.SetException(e);
                }
            },
            maxStackSize)
        {
            IsBackground = true,
        };

        thread.Start();

        return completion.Task;
    }

    public static void Run(Action action, TimeSpan? joinTimeout = null, string? timeoutMessage = null, int maxStackSize = LargeStackSize)
    {
        ExceptionDispatchInfo? exception = null;

        var thread = new Thread(
            () =>
            {
                try
                {
                    action();
                }
                catch (Exception e)
                {
                    exception = ExceptionDispatchInfo.Capture(e);
                }
            },
            maxStackSize)
        {
            // A thread that outlives its join must not keep the process alive.
            IsBackground = true,
        };

        thread.Start();

        if (joinTimeout is { } timeout)
        {
            if (!thread.Join(timeout))
            {
                // Only now is the body known to be a runaway, and only a runaway must be kept off the
                // cores the rest of the run needs. Background governs process exit and nothing else; a
                // spinning thread goes on burning CPU until then, which is exactly the condition the
                // suite's known wall-clock flakes fail under.
                Demote(thread);

                throw new AssertionException(timeoutMessage ?? $"the test body did not complete within {timeout}");
            }
        }
        else
        {
            thread.Join();
        }

        exception?.Throw();
    }

    /// <summary>
    /// Runs <paramref name="func"/> with <paramref name="bytes"/> more of the current thread's stack in use, for a test
    /// that walks a position of the stack instead of repeating a recursion that meets it by chance.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static T WithStackInUse<T>(int bytes, Func<T> func)
    {
        Span<byte> used = stackalloc byte[bytes + 1];
        used[bytes] = 1;
        var result = func();

        // Read after the call, so that the bytes are still in use while it runs.
        return used[bytes] == 1 ? result : default!;
    }

    /// <summary>
    /// Runs <paramref name="action"/> on a dedicated thread with <paramref name="bytes"/> of stack left above the reserve of
    /// the runtime (<see cref="HasStackReserve"/>), for a test whose time or result depends on how deep a recursion gets. The
    /// size that a thread asks for does not decide that: it is a minimum, and on Linux a thread can get the larger stack of
    /// one that has ended.
    /// </summary>
    public static void RunWithStackLeft(int bytes, Action action, TimeSpan? joinTimeout = null, string? timeoutMessage = null)
        => Run(
            () =>
            {
                var used = PositionOf(stackalloc byte[1]) - EndOfUsableStack() - bytes;
                if (used < 0)
                {
                    throw new InvalidOperationException($"The stack of the thread is {-used} bytes too small.");
                }

                WithStackInUse(
                    (int) used,
                    () =>
                    {
                        action();
                        return true;
                    });
            },
            joinTimeout,
            timeoutMessage,
            // Twice, because the .NET Framework reserves half of the stack.
            maxStackSize: 2 * bytes + 512 * 1024);

    /// <summary>Whether the runtime's reserve is left, without which the engine must not go deeper.</summary>
    public static bool HasStackReserve()
    {
        // The form that does not throw is missing on the .NET Framework.
        try
        {
            RuntimeHelpers.EnsureSufficientExecutionStack();
            return true;
        }
        catch (InsufficientExecutionStackException)
        {
            return false;
        }
    }

    /// <summary>Goes down in small steps until only the reserve is left, and returns that position.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static long EndOfUsableStack()
    {
        Span<byte> step = stackalloc byte[1024];
        return HasStackReserve() ? EndOfUsableStack() : PositionOf(step);
    }

    private static long PositionOf(Span<byte> area)
        => (long) Unsafe.ByteOffset(ref Unsafe.NullRef<byte>(), ref System.Runtime.InteropServices.MemoryMarshal.GetReference(area));

    /// <summary>
    /// Drops a runaway body to the lowest priority, once its join has timed out and not before.
    /// </summary>
    /// <remarks>
    /// The priority a runaway deserves is not the priority a body that is going to finish deserves, and
    /// this used to be set at construction so that every body got the runaway's. A thread at
    /// <see cref="ThreadPriority.Lowest"/> is the last thing a saturated runner schedules, behind every
    /// normal-priority NUnit worker beside it — measured on a two-core affinity mask with two busy
    /// threads, a 0.1 ms body took 2.5 s at <c>Lowest</c> against 0.14 s at <c>Normal</c>. On a
    /// four-core CI runner the first body in a fixture, which pays that fixture's cold JIT on top,
    /// missed a 15-second budget doing ten microseconds of work.
    /// <para>
    /// The thread may have finished between the join timing out and this call, which the setter reports
    /// as a <see cref="ThreadStateException"/>. Nothing is owed for a thread that is no longer running.
    /// </para>
    /// </remarks>
    private static void Demote(Thread thread)
    {
        try
        {
            thread.Priority = ThreadPriority.Lowest;
        }
        catch (ThreadStateException)
        {
        }
    }
}
