namespace Jint.Runtime;

internal static class ClrLimits
{
    internal const uint MaxArrayLength = 0x7FFFFFC7; // same as Array.MaxLength

    /// <summary>
    /// The size of the next store of a list that has to hold <paramref name="needed"/> values: twice the
    /// <paramref name="current"/> one, but not more than an array may have.
    /// </summary>
    internal static int GrowCapacity(int current, int needed)
        => (int) System.Math.Max((uint) needed, System.Math.Min((uint) current * 2, MaxArrayLength));
}
