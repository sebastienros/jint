namespace Jint.Native.Object;

/// <summary>
/// Keeps track of changes to object, mainly meant for prototype change detection.
/// </summary>
[Flags]
internal enum ObjectChangeFlags
{
    None = 0,
    Property = 1,
    Symbol = 2,
    ArrayIndex = 4,
    NonDefaultDataDescriptorUsage = 8,

    /// <summary>
    /// Not a change: the array has its <c>length</c> as a raw number. Kept here because a field of its own would make
    /// every array larger.
    /// </summary>
    InlineLength = 16
}
