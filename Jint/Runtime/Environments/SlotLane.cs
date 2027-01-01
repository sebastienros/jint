using System.Runtime.CompilerServices;

namespace Jint.Runtime.Environments;

/// <summary>
/// Monomorphic cache mapping a slotted environment's layout (by <see cref="Key"/>-array
/// identity, stable across engines for shared prepared scripts) to the slot index of a name that is
/// declared in it, so repeated lexical initialization skips the Reference rent/return and name scan.
/// Index -1 records "no slot in this layout" so misses don't rescan.
/// </summary>
internal sealed class SlotLane
{
    private readonly Key[] _slotNames;
    private readonly int _index;

    private SlotLane(Key[] slotNames, int index)
    {
        _slotNames = slotNames;
        _index = index;
    }

    /// <summary>
    /// The slot of <paramref name="name"/> in <paramref name="environment"/>, which has slots, or -1.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int Find(ref SlotLane? lane, DeclarativeEnvironment environment, Key name)
    {
        var slotNames = environment._slotNames!;
        var current = lane;
        if (current is null || !ReferenceEquals(current._slotNames, slotNames))
        {
            lane = current = new SlotLane(slotNames, environment.FindSlotIndex(name));
        }

        return current._index;
    }
}
