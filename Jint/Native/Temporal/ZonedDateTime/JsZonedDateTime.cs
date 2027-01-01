using System.Numerics;
using Jint.Native.Object;

namespace Jint.Native.Temporal;

/// <summary>
/// https://tc39.es/proposal-temporal/#sec-temporal-zoneddatetime-objects
/// </summary>
internal sealed class JsZonedDateTime : ObjectInstance
{
    private readonly ITimeZoneProvider _timeZoneProvider;
    private IsoDateTime? _cachedIsoDateTime;

    internal JsZonedDateTime(
        Engine engine,
        ObjectInstance prototype,
        BigInteger epochNanoseconds,
        string timeZone,
        string calendar) : base(engine)
    {
        _prototype = prototype;
        _timeZoneProvider = engine.Options.Temporal.TimeZoneProvider;
        EpochNanoseconds = epochNanoseconds;
        TimeZone = timeZone;
        Calendar = calendar;
    }

    internal BigInteger EpochNanoseconds { get; }
    internal string TimeZone { get; }
    internal string Calendar { get; }

    internal long OffsetNanoseconds => _timeZoneProvider.GetOffsetNanosecondsFor(TimeZone, EpochNanoseconds);

    internal IsoDateTime GetIsoDateTime()
    {
        if (_cachedIsoDateTime.HasValue)
            return _cachedIsoDateTime.Value;

        _cachedIsoDateTime = TemporalHelpers.EpochNanosecondsToIsoDateTime(EpochNanoseconds + OffsetNanoseconds);
        return _cachedIsoDateTime.Value;
    }

    internal override bool IsTemporalZonedDateTime => true;
}
