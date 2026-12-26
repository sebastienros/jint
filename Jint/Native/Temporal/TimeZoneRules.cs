using System.Numerics;

namespace Jint.Native.Temporal;

/// <summary>
/// The offsets of one named time zone: the part of <see cref="DefaultTimeZoneProvider"/> that depends on where they come from.
/// Jint reads them from .NET, and <c>Jint.Localization</c> from the tz database.
/// </summary>
internal abstract class TimeZoneRules
{
    /// <summary>
    /// The zone's IANA name, which counts only where <see cref="Intl.Data.TimeZoneData"/> does not list the name it was asked for by.
    /// </summary>
    internal abstract string Name { get; }

    /// <summary>https://tc39.es/ecma262/#sec-getnamedtimezoneoffsetnanoseconds</summary>
    internal abstract long GetOffsetNanoseconds(BigInteger epochNanoseconds);

    /// <summary>
    /// https://tc39.es/ecma262/#sec-getnamedtimezoneepochnanoseconds: the instants a local time names, the earlier one first, or
    /// none for one that a change of clocks skips.
    /// </summary>
    /// <param name="localNanoseconds">The local time, as the instant it would be in UTC.</param>
    internal abstract BigInteger[] GetPossibleInstants(BigInteger localNanoseconds);

    /// <summary>The nearest instant after <paramref name="epochNanoseconds"/>, or before it, at which the offset changes.</summary>
    internal abstract BigInteger? FindTransition(BigInteger epochNanoseconds, bool next);
}
