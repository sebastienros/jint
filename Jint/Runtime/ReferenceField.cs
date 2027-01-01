using System.Runtime.CompilerServices;

namespace Jint.Runtime;

/// <summary>
/// Writes to references on the heap that mostly hold the new value already.
/// </summary>
internal static class ReferenceField
{
    /// <summary>
    /// Stores <paramref name="value"/> unless it is there. Every store of a reference is recorded for the garbage
    /// collector, and a comparison is cheaper.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void Set<T>(ref T field, T value) where T : class?
    {
        if (!ReferenceEquals(field, value))
        {
            field = value;
        }
    }

    /// <summary>
    /// The same for a readonly field of a struct whose place in an array is written again.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void SetReadOnly<T>(in T field, T value) where T : class?
        => Set(ref Unsafe.AsRef(in field), value);
}
