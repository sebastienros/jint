using System.Numerics;
using Jint.Native.Object;
using Jint.Runtime;
using Jint.Runtime.Descriptors;

namespace Jint.Native.Temporal;

/// <summary>
/// The Temporal.Now object.
/// https://tc39.es/proposal-temporal/#sec-temporal-now-object
/// </summary>
[JsObject]
internal sealed partial class TemporalNow : BuiltinShapeObject
{
    private readonly Realm _realm;

    [JsSymbol("ToStringTag", Flags = PropertyFlag.Configurable)]
    private static readonly JsString ToStringTagValue = new("Temporal.Now");

    internal TemporalNow(
        Engine engine,
        Realm realm,
        ObjectPrototype objectPrototype) : base(engine)
    {
        _realm = realm;
        _prototype = objectPrototype;
    }

    protected override void Initialize()
    {
        CreateProperties_Generated();
        CreateSymbols_Generated();
    }

    /// <summary>
    /// https://tc39.es/proposal-temporal/#sec-temporal.now.timezoneid
    /// </summary>
    [JsFunction]
    private JsString TimeZoneId(JsValue thisObject) => new(SystemTimeZoneIdentifier());

    /// <summary>
    /// https://tc39.es/proposal-temporal/#sec-temporal.now.instant
    /// </summary>
    [JsFunction]
    private JsInstant Instant(JsValue thisObject)
    {
        var epochNs = SystemUTCEpochNanoseconds();
        return new JsInstant(_engine, _realm.Intrinsics.TemporalInstant.PrototypeObject, epochNs);
    }

    /// <summary>
    /// https://tc39.es/proposal-temporal/#sec-temporal.now.plaindatetimeiso
    /// </summary>
    [JsFunction(Length = 0)]
    private JsPlainDateTime PlainDateTimeISO(JsValue thisObject, JsValue temporalTimeZoneLike)
    {
        var timeZoneId = ToTemporalTimeZoneIdentifier(temporalTimeZoneLike);

        var epochNs = SystemUTCEpochNanoseconds();
        var isoDateTime = GetIsoDateTimeFor(timeZoneId, epochNs);

        return new JsPlainDateTime(_engine, _realm.Intrinsics.TemporalPlainDateTime.PrototypeObject, isoDateTime, "iso8601");
    }

    /// <summary>
    /// https://tc39.es/proposal-temporal/#sec-temporal.now.zoneddatetimeiso
    /// </summary>
    [JsFunction(Length = 0)]
    private JsZonedDateTime ZonedDateTimeISO(JsValue thisObject, JsValue temporalTimeZoneLike)
    {
        var timeZoneId = ToTemporalTimeZoneIdentifier(temporalTimeZoneLike);

        var epochNs = SystemUTCEpochNanoseconds();

        return new JsZonedDateTime(_engine, _realm.Intrinsics.TemporalZonedDateTime.PrototypeObject, epochNs, timeZoneId, "iso8601");
    }

    /// <summary>
    /// https://tc39.es/proposal-temporal/#sec-temporal.now.plaindateiso
    /// </summary>
    [JsFunction(Length = 0)]
    private JsPlainDate PlainDateISO(JsValue thisObject, JsValue temporalTimeZoneLike)
    {
        var timeZoneId = ToTemporalTimeZoneIdentifier(temporalTimeZoneLike);

        var epochNs = SystemUTCEpochNanoseconds();
        var isoDateTime = GetIsoDateTimeFor(timeZoneId, epochNs);

        return new JsPlainDate(_engine, _realm.Intrinsics.TemporalPlainDate.PrototypeObject, isoDateTime.Date, "iso8601");
    }

    /// <summary>
    /// https://tc39.es/proposal-temporal/#sec-temporal.now.plaintimeiso
    /// </summary>
    [JsFunction(Length = 0)]
    private JsPlainTime PlainTimeISO(JsValue thisObject, JsValue temporalTimeZoneLike)
    {
        var timeZoneId = ToTemporalTimeZoneIdentifier(temporalTimeZoneLike);

        var epochNs = SystemUTCEpochNanoseconds();
        var isoDateTime = GetIsoDateTimeFor(timeZoneId, epochNs);

        return new JsPlainTime(_engine, _realm.Intrinsics.TemporalPlainTime.PrototypeObject, isoDateTime.Time);
    }

    /// <summary>
    /// Gets the current system time as nanoseconds since Unix epoch.
    /// </summary>
    private BigInteger SystemUTCEpochNanoseconds()
    {
        var now = _engine.Options.TimeSystem.GetUtcNow();
        var milliseconds = now.ToUnixTimeMilliseconds();
        return (BigInteger) milliseconds * 1_000_000;
    }

    /// <summary>
    /// Converts an instant to an ISO date-time in the given time zone.
    /// </summary>
    private IsoDateTime GetIsoDateTimeFor(string timeZoneId, BigInteger epochNs)
    {
        var provider = _engine.Options.Temporal.TimeZoneProvider;
        var offsetNs = provider.GetOffsetNanosecondsFor(timeZoneId, epochNs);
        var localNs = epochNs + offsetNs;

        return TemporalHelpers.EpochNanosecondsToIsoDateTime(localNs);
    }

    /// <summary>
    /// Extracts and validates a time zone identifier.
    /// For Temporal.Now, undefined means the system default time zone.
    /// </summary>
    private string ToTemporalTimeZoneIdentifier(JsValue timeZoneLike)
    {
        if (timeZoneLike.IsUndefined())
        {
            return SystemTimeZoneIdentifier();
        }

        return TemporalHelpers.ToTemporalTimeZoneIdentifier(_engine, _realm, timeZoneLike);
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-systemtimezoneidentifier — the zone <c>Temporal.Now</c> answers in whenever a
    /// script names none. It is the zone <c>Date</c> runs on, so that the two agree about the local time.
    /// </summary>
    private string SystemTimeZoneIdentifier()
    {
        var provider = _engine.Options.Temporal.TimeZoneProvider;
        var zone = _engine.Options.TimeSystem.DefaultTimeZone;

        // An engine whose host named no zone is on the machine's, and asks the provider, which a host may override
        // to name another. Options' own default rather than TimeZoneInfo.Local: a ClearCachedData replaces the
        // latter, and must not move an engine that was never given a zone onto the path below.
        if (ReferenceEquals(zone, Options.DefaultTimeZone))
        {
            return provider.GetDefaultTimeZone();
        }

        // A zone the host gave the engine, through Options.TimeZone or a time system of its own, is named as the
        // provider spells its Id, or the IANA name of a Windows Id. A zone with neither, such as one
        // TimeZoneInfo.CreateCustomTimeZone made, is named by its standard offset, so in its daylight saving time
        // Date and Temporal.Now part.
        var identifier = provider.CanonicalizeTimeZone(zone.Id);
        if (identifier is null && DefaultTimeZoneProvider.TryGetIanaIdForWindowsId(zone.Id, out var ianaId))
        {
            identifier = provider.CanonicalizeTimeZone(ianaId);
        }

        if (identifier is null)
        {
            return TemporalHelpers.FormatOffsetRounded((long) zone.BaseUtcOffset.TotalMinutes * TemporalHelpers.NanosecondsPerMinute);
        }

        // The specification asks for a primary identifier, and every alias of UTC has "UTC" as its primary. Other
        // Link names keep their spelling: the tz database's links join zones across countries (Europe/Amsterdam to
        // Europe/Brussels), which a primary identifier must not, and Jint holds no table that tells them apart.
        var zoneOfIdentifier = Intl.Data.TimeZoneData.TryGetLinkTarget(identifier, out var target) ? target : identifier;
        return zoneOfIdentifier.Equals("Etc/UTC", StringComparison.OrdinalIgnoreCase)
               || zoneOfIdentifier.Equals("Etc/GMT", StringComparison.OrdinalIgnoreCase)
            ? "UTC"
            : identifier;
    }
}
