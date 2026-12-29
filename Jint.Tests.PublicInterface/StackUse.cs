#nullable enable

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Jint.Tests.PublicInterface;

/// <summary>
/// Measures how much stack something needs. Run it on a thread with <see cref="DedicatedThread.LargeStackSize"/>.
/// </summary>
internal static class StackUse
{
    /// <summary>Less than <see cref="DedicatedThread.LargeStackSize"/>, and far more than any test that uses it needs.</summary>
    private const int Size = 12 * 1024 * 1024;

    /// <summary>The bytes of stack below this call that <paramref name="action"/> has written to.</summary>
    internal static long Of(Action action)
    {
        var area = Clear();
        action();

        var untouched = 0;
        while (untouched < Size && Marshal.ReadInt64(area, untouched) == 0)
        {
            untouched += sizeof(long);
        }

        return Size - untouched;
    }

    /// <summary>Fills the stack below the caller with zeros, and returns the lowest address.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static IntPtr Clear()
    {
        Span<byte> area = stackalloc byte[Size];
        area.Clear();
        return Unsafe.ByteOffset(ref Unsafe.NullRef<byte>(), ref MemoryMarshal.GetReference(area));
    }
}
