using System.Numerics;

namespace Jint.Native.Temporal;

/// <summary>
/// The time zones of <c>Temporal</c> and <c>Intl.DateTimeFormat</c>. Jint comes with <see cref="DefaultTimeZoneProvider"/>, which
/// has .NET's; the package <c>Jint.Localization</c> has the tz database's.
/// </summary>
/// <remarks>
/// https://tc39.es/proposal-temporal/#sec-temporal-timezone-objects
/// </remarks>
public interface ITimeZoneProvider
{
    /// <summary>
    /// Gets the UTC offset in nanoseconds for a specific instant in a time zone.
    /// </summary>
    /// <param name="timeZoneId">The IANA time zone identifier (e.g., "America/New_York").</param>
    /// <param name="epochNanoseconds">The instant as nanoseconds since Unix epoch.</param>
    /// <returns>The UTC offset in nanoseconds.</returns>
    long GetOffsetNanosecondsFor(string timeZoneId, BigInteger epochNanoseconds);

    /// <summary>
    /// Gets possible instant(s) for an ambiguous local date/time in a time zone.
    /// Returns multiple values during DST "fall back" (ambiguous time),
    /// or empty during DST "spring forward" (skipped time).
    /// </summary>
    /// <param name="timeZoneId">The IANA time zone identifier.</param>
    /// <param name="year">Local year.</param>
    /// <param name="month">Local month (1-12).</param>
    /// <param name="day">Local day.</param>
    /// <param name="hour">Local hour (0-23).</param>
    /// <param name="minute">Local minute (0-59).</param>
    /// <param name="second">Local second (0-59).</param>
    /// <param name="millisecond">Local millisecond.</param>
    /// <param name="microsecond">Local microsecond.</param>
    /// <param name="nanosecond">Local nanosecond.</param>
    /// <returns>Array of possible epoch nanosecond values.</returns>
    BigInteger[] GetPossibleInstantsFor(
        string timeZoneId,
        int year, int month, int day,
        int hour, int minute, int second,
        int millisecond, int microsecond, int nanosecond);

    /// <summary>
    /// Gets the epoch nanoseconds of the next DST transition after the given instant.
    /// </summary>
    /// <param name="timeZoneId">The IANA time zone identifier.</param>
    /// <param name="epochNanoseconds">The starting instant.</param>
    /// <returns>The epoch nanoseconds of the next transition, or null if none.</returns>
    BigInteger? GetNextTransition(string timeZoneId, BigInteger epochNanoseconds);

    /// <summary>
    /// Gets the epoch nanoseconds of the previous DST transition before the given instant.
    /// </summary>
    /// <param name="timeZoneId">The IANA time zone identifier.</param>
    /// <param name="epochNanoseconds">The starting instant.</param>
    /// <returns>The epoch nanoseconds of the previous transition, or null if none.</returns>
    BigInteger? GetPreviousTransition(string timeZoneId, BigInteger epochNanoseconds);

    /// <summary>
    /// Validates whether a time zone identifier is recognized.
    /// </summary>
    /// <param name="timeZoneId">The time zone identifier to validate.</param>
    /// <returns>True if the identifier is valid.</returns>
    bool IsValidTimeZone(string timeZoneId);

    /// <summary>
    /// Canonicalizes a time zone identifier to its IANA canonical form.
    /// </summary>
    /// <param name="timeZoneId">The time zone identifier to canonicalize.</param>
    /// <returns>The canonical IANA identifier, or null if invalid.</returns>
    string? CanonicalizeTimeZone(string timeZoneId);

    /// <summary>
    /// Gets all available time zone identifiers.
    /// </summary>
    IReadOnlyCollection<string> GetAvailableTimeZones();

    /// <summary>
    /// Gets the identifier of the machine's time zone, which <c>Temporal.Now</c> uses when a script names no zone.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Consulted only for an engine left on the default <see cref="Options.TimeZone"/>. An engine given another zone,
    /// through <see cref="Options.TimeZone"/> or its <see cref="Options.TimeSystem"/>, answers in that zone instead, as <c>Date</c> does.
    /// </para>
    /// <para>
    /// That zone is named through <see cref="CanonicalizeTimeZone"/>, which is handed its <see cref="TimeZoneInfo.Id"/> first:
    /// on Windows that can be a Windows Id, and returning <see langword="null"/> for one lets the engine map it to IANA.
    /// </para>
    /// </remarks>
    string GetDefaultTimeZone();

    /// <summary>
    /// Resolves a time zone alias to its primary IANA identifier.
    /// E.g., "Asia/Calcutta" → "Asia/Kolkata", "US/Eastern" → "America/New_York".
    /// Returns null if the time zone ID is not recognized.
    /// </summary>
    string? GetPrimaryTimeZoneIdentifier(string timeZoneId);
}
