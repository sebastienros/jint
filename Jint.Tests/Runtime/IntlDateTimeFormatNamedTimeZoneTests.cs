#nullable enable

using System.Numerics;
using Jint.Native.Temporal;

namespace Jint.Tests.Runtime;

/// <summary>
/// An <c>Intl.DateTimeFormat</c> given a named <c>timeZone</c> shows the wall clock of that zone on every target, because it
/// takes the zone's offset from the engine's time zone provider, which resolves IANA names on .NET Framework too, and it
/// refuses at construction a zone the provider cannot resolve rather than formatting the UTC wall clock under its name.
/// </summary>
public class IntlDateTimeFormatNamedTimeZoneTests
{
    private const string Clock = "hour: 'numeric', minute: 'numeric', hourCycle: 'h23'";

    [TestCase("Asia/Tokyo", "0", "09:00")]
    [TestCase("Europe/Helsinki", "0", "02:00")]
    [TestCase("Europe/Helsinki", "Date.UTC(2024, 6, 15, 12)", "15:00")]   // daylight saving time
    [TestCase("America/New_York", "Date.UTC(2024, 0, 15, 12)", "07:00")]
    [TestCase("UTC", "0", "00:00")]
    [TestCase("+05:30", "0", "05:30")]
    public void FormatsTheZonesWallClock(string timeZone, string instant, string expected)
    {
        EveryLanguage.NewEngine().Evaluate($"new Intl.DateTimeFormat('en-US', {{ timeZone: '{timeZone}', {Clock} }}).format({instant})")
            .AsString().Should().Be(expected);
    }

    // Clocks change in Helsinki at 01:00 UTC on 31 March and 27 October 2024, and go back in New York at 06:00 UTC on
    // 3 November. The name is the zone's at the instant: the wall clock read as a UTC time is hours past the change, and
    // in the hour going back repeats the wall clock alone cannot tell the two times apart.
    [TestCase("Europe/Helsinki", "Date.UTC(2024, 2, 31, 0, 30)", "02:30 Eastern European Standard Time")]
    [TestCase("Europe/Helsinki", "Date.UTC(2024, 2, 31, 1, 30)", "04:30 Eastern European Summer Time")]
    [TestCase("Europe/Helsinki", "Date.UTC(2024, 9, 27, 0, 30)", "03:30 Eastern European Summer Time")]
    [TestCase("Europe/Helsinki", "Date.UTC(2024, 9, 27, 1, 30)", "03:30 Eastern European Standard Time")]
    [TestCase("America/New_York", "Date.UTC(2024, 10, 3, 5, 30)", "01:30 Eastern Daylight Time")]
    [TestCase("America/New_York", "Date.UTC(2024, 10, 3, 6, 30)", "01:30 Eastern Standard Time")]
    public void NamesTheZoneAtTheInstantItFormats(string timeZone, string instant, string expected)
    {
        EveryLanguage.NewEngine().Evaluate($"new Intl.DateTimeFormat('en-US', {{ timeZone: '{timeZone}', {Clock}, timeZoneName: 'long' }}).format({instant})")
            .AsString().Should().Be(expected);
    }

    // A host's provider that writes other offsets than the zone's .NET rules names it by its own offsets and transitions:
    // an instant is summer time when its offset exceeds the offsets on both sides of the transitions around it and those
    // are under a year apart. This one keeps every zone an hour ahead of its rules, with the rules' transitions.
    [TestCase("Europe/Helsinki", "Date.UTC(2024, 0, 15, 12)", "15:00 Eastern European Standard Time")]
    [TestCase("Europe/Helsinki", "Date.UTC(2024, 6, 15, 12)", "16:00 Eastern European Summer Time")]
    [TestCase("Europe/Helsinki", "Date.UTC(2024, 2, 31, 0, 30)", "03:30 Eastern European Standard Time")]
    [TestCase("Europe/Helsinki", "Date.UTC(2024, 9, 27, 0, 30)", "04:30 Eastern European Summer Time")]
    [TestCase("Europe/Helsinki", "Date.UTC(2024, 9, 27, 1, 30)", "04:30 Eastern European Standard Time")]
    [TestCase("America/New_York", "Date.UTC(2024, 10, 3, 5, 30)", "02:30 Eastern Daylight Time")]
    [TestCase("America/New_York", "Date.UTC(2024, 10, 3, 6, 30)", "02:30 Eastern Standard Time")]
    public void NamesTheZoneFromAHostProvidersOffsetsAndTransitions(string timeZone, string instant, string expected)
    {
        EveryLanguage.NewEngine(options => options.Temporal.TimeZoneProvider = new AnHourAheadWithExactTransitions())
            .Evaluate($"new Intl.DateTimeFormat('en-US', {{ timeZone: '{timeZone}', {Clock}, timeZoneName: 'long' }}).format({instant})")
            .AsString().Should().Be(expected);
    }

    // Volgograd moved from UTC+3 to UTC+4 on 28 October 2018 and back on 27 December 2020: a new standard offset for two
    // years, not a summer. Which metazone names it then is CLDR's history, not what this pins.
    [Test]
    public void DoesNotNameAStandardOffsetAZoneMovedToSummerTime()
    {
        EveryLanguage.NewEngine(options => options.Temporal.TimeZoneProvider = new AnHourAheadWithExactTransitions())
            .Evaluate($"new Intl.DateTimeFormat('en-US', {{ timeZone: 'Europe/Volgograd', {Clock}, timeZoneName: 'long' }}).format(Date.UTC(2018, 10, 15, 12))")
            .AsString().Should().StartWith("17:00 ").And.EndWith(" Standard Time");
    }

    // CLDR names Europe/London's and Europe/Dublin's summers themselves; their metazone, GMT, has no daylight names, so a
    // short summer name is CLDR's GMT format - as Node writes them all.
    [TestCase("Europe/London", "Date.UTC(2024, 0, 15, 12)", "long", "12:00 Greenwich Mean Time")]
    [TestCase("Europe/London", "Date.UTC(2024, 6, 15, 12)", "long", "13:00 British Summer Time")]
    [TestCase("Europe/London", "Date.UTC(2024, 0, 15, 12)", "short", "12:00 GMT")]
    [TestCase("Europe/London", "Date.UTC(2024, 6, 15, 12)", "short", "13:00 GMT+1")]
    [TestCase("Europe/Dublin", "Date.UTC(2024, 0, 15, 12)", "long", "12:00 Greenwich Mean Time")]
    [TestCase("Europe/Dublin", "Date.UTC(2024, 6, 15, 12)", "long", "13:00 Irish Standard Time")]
    [TestCase("Europe/Dublin", "Date.UTC(2024, 0, 15, 12)", "short", "12:00 GMT")]
    [TestCase("Europe/Dublin", "Date.UTC(2024, 6, 15, 12)", "short", "13:00 GMT+1")]
    public void NamesAZoneByItsOwnNameBeforeItsMetazones(string timeZone, string instant, string style, string expected)
    {
        EveryLanguage.NewEngine().Evaluate($"new Intl.DateTimeFormat('en-US', {{ timeZone: '{timeZone}', {Clock}, timeZoneName: '{style}' }}).format({instant})")
            .AsString().Should().Be(expected);
    }

    // CLDR 48's English names, as Node 26 (ICU 78.3) writes each of these: a metazone's names as CLDR has them (no short
    // ones outside North America), the metazone in use at the instant (Chihuahua was Mexican Pacific Time until 2022), a
    // standard name for a generic one where a zone has no daylight saving time around the instant, and else the zone's
    // country or city ("France Time", "Chihuahua Time"). ECMA-402 makes Etc/GMT UTC; a zero offset is GMT.
    [TestCase("Europe/Paris", "Date.UTC(2024, 0, 15, 12)", "long", "Central European Standard Time")]
    [TestCase("Europe/Paris", "Date.UTC(2024, 0, 15, 12)", "short", "GMT+1")]
    [TestCase("Europe/Paris", "Date.UTC(2024, 0, 15, 12)", "longGeneric", "Central European Time")]
    [TestCase("Europe/Paris", "Date.UTC(2024, 0, 15, 12)", "shortGeneric", "France Time")]
    [TestCase("Asia/Tokyo", "Date.UTC(2024, 0, 15, 12)", "long", "Japan Standard Time")]
    [TestCase("Asia/Tokyo", "Date.UTC(2024, 0, 15, 12)", "short", "GMT+9")]
    [TestCase("Asia/Tokyo", "Date.UTC(2024, 0, 15, 12)", "longGeneric", "Japan Standard Time")]
    [TestCase("Asia/Tokyo", "Date.UTC(2024, 0, 15, 12)", "shortGeneric", "Japan Time")]
    [TestCase("America/Phoenix", "Date.UTC(2024, 6, 15, 12)", "long", "Mountain Standard Time")]
    [TestCase("America/Phoenix", "Date.UTC(2024, 6, 15, 12)", "short", "MST")]
    [TestCase("America/Phoenix", "Date.UTC(2024, 6, 15, 12)", "longGeneric", "Mountain Standard Time")]
    [TestCase("America/Phoenix", "Date.UTC(2024, 6, 15, 12)", "shortGeneric", "MST")]
    [TestCase("America/Los_Angeles", "Date.UTC(2024, 6, 15, 12)", "long", "Pacific Daylight Time")]
    [TestCase("America/Los_Angeles", "Date.UTC(2024, 6, 15, 12)", "short", "PDT")]
    [TestCase("America/Los_Angeles", "Date.UTC(2024, 6, 15, 12)", "longGeneric", "Pacific Time")]
    [TestCase("America/Los_Angeles", "Date.UTC(2024, 6, 15, 12)", "shortGeneric", "PT")]
    [TestCase("Pacific/Honolulu", "Date.UTC(2024, 0, 15, 12)", "long", "Hawaii-Aleutian Standard Time")]
    [TestCase("Pacific/Honolulu", "Date.UTC(2024, 0, 15, 12)", "short", "HST")]
    [TestCase("Europe/Istanbul", "Date.UTC(2024, 0, 15, 12)", "long", "Türkiye Standard Time")]
    [TestCase("Europe/Istanbul", "Date.UTC(2024, 0, 15, 12)", "short", "GMT+3")]
    [TestCase("Europe/Istanbul", "Date.UTC(2024, 0, 15, 12)", "longGeneric", "Türkiye Standard Time")]
    [TestCase("Europe/Istanbul", "Date.UTC(2024, 0, 15, 12)", "shortGeneric", "Türkiye Time")]
    [TestCase("Europe/London", "Date.UTC(2024, 0, 15, 12)", "longGeneric", "United Kingdom Time")]
    [TestCase("Europe/London", "Date.UTC(2024, 0, 15, 12)", "shortGeneric", "United Kingdom Time")]
    [TestCase("Asia/Kolkata", "Date.UTC(2024, 0, 15, 12)", "long", "India Standard Time")]
    [TestCase("Asia/Kolkata", "Date.UTC(2024, 0, 15, 12)", "short", "GMT+5:30")]
    [TestCase("Asia/Kolkata", "Date.UTC(2024, 0, 15, 12)", "longGeneric", "India Standard Time")]
    [TestCase("Asia/Kolkata", "Date.UTC(2024, 0, 15, 12)", "shortGeneric", "India Time")]
    [TestCase("Pacific/Fiji", "Date.UTC(2020, 0, 15, 12)", "longGeneric", "Fiji Time")]
    [TestCase("Antarctica/Troll", "Date.UTC(2024, 6, 15, 12)", "long", "GMT+02:00")]
    [TestCase("Antarctica/Troll", "Date.UTC(2024, 6, 15, 12)", "short", "GMT+2")]
    [TestCase("UTC", "Date.UTC(2024, 0, 15, 12)", "long", "Coordinated Universal Time")]
    [TestCase("UTC", "Date.UTC(2024, 0, 15, 12)", "short", "UTC")]
    [TestCase("UTC", "Date.UTC(2024, 0, 15, 12)", "longGeneric", "GMT+00:00")]
    [TestCase("UTC", "Date.UTC(2024, 0, 15, 12)", "shortGeneric", "GMT+0")]
    [TestCase("Etc/GMT", "Date.UTC(2024, 0, 15, 12)", "long", "Coordinated Universal Time")]
    [TestCase("+00:00", "Date.UTC(2024, 0, 15, 12)", "long", "Greenwich Mean Time")]
    [TestCase("+00:00", "Date.UTC(2024, 0, 15, 12)", "short", "GMT")]
    [TestCase("+00:00", "Date.UTC(2024, 0, 15, 12)", "longGeneric", "Greenwich Mean Time")]
    [TestCase("America/Chihuahua", "Date.UTC(2020, 0, 15, 12)", "long", "Mexican Pacific Standard Time")]
#if !NETFRAMEWORK
    // (.NET Framework has the history of the Windows zone Chihuahua moved to in 2022, UTC-6 in 2020 as well.)
    [TestCase("America/Chihuahua", "Date.UTC(2020, 0, 15, 12)", "short", "GMT-7")]
#endif
    [TestCase("America/Chihuahua", "Date.UTC(2020, 0, 15, 12)", "longGeneric", "Mexican Pacific Time")]
    [TestCase("America/Chihuahua", "Date.UTC(2020, 0, 15, 12)", "shortGeneric", "Chihuahua Time")]
    [TestCase("America/Chihuahua", "Date.UTC(2024, 0, 15, 12)", "long", "Central Standard Time")]
    [TestCase("America/Chihuahua", "Date.UTC(2024, 0, 15, 12)", "short", "CST")]
    [TestCase("America/Whitehorse", "Date.UTC(2020, 0, 15, 12)", "long", "Pacific Standard Time")]
    [TestCase("America/Whitehorse", "Date.UTC(2024, 0, 15, 12)", "long", "Yukon Time")]
    [TestCase("Asia/Almaty", "Date.UTC(2024, 0, 15, 12)", "long", "East Kazakhstan Time")]
    [TestCase("Asia/Almaty", "Date.UTC(2024, 6, 15, 12)", "long", "Kazakhstan Time")]
    [TestCase("Africa/Algiers", "Date.UTC(2024, 0, 15, 12)", "long", "Central European Standard Time")]
    [TestCase("Africa/Algiers", "Date.UTC(2024, 0, 15, 12)", "longGeneric", "Central European Standard Time")]
    [TestCase("Africa/Algiers", "Date.UTC(2024, 0, 15, 12)", "shortGeneric", "Algeria Time")]
    [TestCase("Europe/Zagreb", "Date.UTC(2024, 0, 15, 12)", "shortGeneric", "Croatia Time")]
    [TestCase("Etc/GMT+0", "Date.UTC(2024, 0, 15, 12)", "long", "Greenwich Mean Time")]
    public void NamesAZoneByCldrsEnglishNames(string timeZone, string instant, string style, string expected)
    {
        EveryLanguage.NewEngine().Evaluate($"new Intl.DateTimeFormat('en-US', {{ timeZone: '{timeZone}', timeZoneName: '{style}' }}).formatToParts({instant}).find(p => p.type === 'timeZoneName').value")
            .AsString().Should().Be(expected);
    }

    // A zone is named in the formatter's locale, as Node 26 (ICU 78.3, CLDR 48) writes each of these: its names, and its
    // offset in the locale's GMT format (fr's "UTC+1", fi's "UTC+5.30", he's marks around it, the numbering system's digits).
    // A locale's names are its CLDR parent's with its own over them: en-GB has Europe's abbreviations and none of North
    // America's. The countries and cities a generic name's last resort names are English's alone, so another locale writes
    // the offset there - the shortGeneric cases - where Node writes the location ("heure : France", "ロサンゼルス時間").
    [TestCase("de-DE", "Europe/Berlin", "Date.UTC(2024, 0, 15, 12)", "long", "Mitteleuropäische Normalzeit")]
    [TestCase("de-DE", "Europe/Berlin", "Date.UTC(2024, 0, 15, 12)", "short", "MEZ")]
    [TestCase("de-DE", "Europe/Berlin", "Date.UTC(2024, 0, 15, 12)", "longGeneric", "Mitteleuropäische Zeit")]
    [TestCase("de-DE", "Europe/Berlin", "Date.UTC(2024, 0, 15, 12)", "shortGeneric", "MEZ")]
    [TestCase("de-DE", "Europe/Berlin", "Date.UTC(2024, 0, 15, 12)", "longOffset", "GMT+01:00")]
    [TestCase("de-DE", "Europe/Berlin", "Date.UTC(2024, 0, 15, 12)", "shortOffset", "GMT+1")]
    [TestCase("de-DE", "Europe/Berlin", "Date.UTC(2024, 6, 15, 12)", "long", "Mitteleuropäische Sommerzeit")]
    [TestCase("de-DE", "Europe/Berlin", "Date.UTC(2024, 6, 15, 12)", "short", "MESZ")]
    [TestCase("de-AT", "Europe/Vienna", "Date.UTC(2024, 0, 15, 12)", "short", "MEZ")]
    [TestCase("fr-FR", "Europe/Paris", "Date.UTC(2024, 0, 15, 12)", "long", "heure normale d’Europe centrale")]
    [TestCase("fr-FR", "Europe/Paris", "Date.UTC(2024, 0, 15, 12)", "short", "UTC+1")]
    [TestCase("fr-FR", "Europe/Paris", "Date.UTC(2024, 0, 15, 12)", "longGeneric", "heure d’Europe centrale")]
    [TestCase("fr-FR", "Europe/Paris", "Date.UTC(2024, 0, 15, 12)", "shortGeneric", "UTC+1")]
    [TestCase("fr-FR", "Europe/Paris", "Date.UTC(2024, 0, 15, 12)", "longOffset", "UTC+01:00")]
    [TestCase("fi-FI", "Asia/Kolkata", "Date.UTC(2024, 0, 15, 12)", "long", "Intian aika")]
    [TestCase("fi-FI", "Asia/Kolkata", "Date.UTC(2024, 0, 15, 12)", "short", "UTC+5.30")]
    [TestCase("fi-FI", "Asia/Kolkata", "Date.UTC(2024, 0, 15, 12)", "shortGeneric", "UTC+5.30")]
    [TestCase("fi-FI", "Asia/Kolkata", "Date.UTC(2024, 0, 15, 12)", "longOffset", "UTC+05.30")]
    [TestCase("he-IL", "Asia/Jerusalem", "Date.UTC(2024, 0, 15, 12)", "long", "שעון ישראל (חורף)")]
    [TestCase("he-IL", "Asia/Jerusalem", "Date.UTC(2024, 0, 15, 12)", "short", "GMT‎+2‎")]
    [TestCase("he-IL", "Asia/Jerusalem", "Date.UTC(2024, 0, 15, 12)", "longOffset", "GMT‎+02:00‎")]
    [TestCase("ja-JP", "America/Los_Angeles", "Date.UTC(2024, 0, 15, 12)", "long", "米国太平洋標準時")]
    [TestCase("ja-JP", "America/Los_Angeles", "Date.UTC(2024, 0, 15, 12)", "shortGeneric", "GMT-8")]
    [TestCase("es-ES", "America/New_York", "Date.UTC(2024, 0, 15, 12)", "long", "hora estándar oriental")]
    [TestCase("es-ES", "America/New_York", "Date.UTC(2024, 0, 15, 12)", "short", "GMT-5")]
    [TestCase("es-ES", "America/New_York", "Date.UTC(2024, 0, 15, 12)", "shortGeneric", "GMT-5")]
    [TestCase("en-GB", "Europe/Paris", "Date.UTC(2024, 0, 15, 12)", "short", "CET")]
    [TestCase("en-GB", "America/Los_Angeles", "Date.UTC(2024, 0, 15, 12)", "short", "GMT-8")]
    [TestCase("zh-CN", "Asia/Shanghai", "Date.UTC(2024, 0, 15, 12)", "long", "中国标准时间")]
    [TestCase("zh-CN", "Asia/Shanghai", "Date.UTC(2024, 0, 15, 12)", "shortGeneric", "GMT+8")]
    [TestCase("ru-RU", "Europe/Moscow", "Date.UTC(2024, 0, 15, 12)", "long", "Москва, стандартное время")]
    [TestCase("de-DE", "UTC", "Date.UTC(2024, 0, 15, 12)", "long", "Koordinierte Weltzeit")]
    [TestCase("de-DE", "UTC", "Date.UTC(2024, 0, 15, 12)", "short", "UTC")]
    [TestCase("de-DE", "UTC", "Date.UTC(2024, 0, 15, 12)", "longGeneric", "GMT+00:00")]
    [TestCase("fr-FR", "UTC", "Date.UTC(2024, 0, 15, 12)", "longOffset", "UTC+00:00")]
    [TestCase("fr-FR", "UTC", "Date.UTC(2024, 0, 15, 12)", "shortOffset", "UTC+0")]
    [TestCase("fr-FR", "+05:30", "Date.UTC(2024, 0, 15, 12)", "long", "UTC+05:30")]
    [TestCase("fr-FR", "+05:30", "Date.UTC(2024, 0, 15, 12)", "short", "UTC+5:30")]
    [TestCase("fr-FR", "+00:00", "Date.UTC(2024, 0, 15, 12)", "long", "heure moyenne de Greenwich")]
    [TestCase("ar-EG-u-nu-arab", "Europe/Paris", "Date.UTC(2024, 0, 15, 12)", "short", "غرينتش+١")]
    [TestCase("ar-EG", "Europe/Paris", "Date.UTC(2024, 0, 15, 12)", "short", "غرينتش+١")]
    public void NamesAZoneInTheFormattersLocale(string locale, string timeZone, string instant, string style, string expected)
    {
        EveryLanguage.NewEngine().Evaluate($"new Intl.DateTimeFormat('{locale}', {{ timeZone: '{timeZone}', timeZoneName: '{style}' }}).formatToParts({instant}).find(p => p.type === 'timeZoneName').value")
            .AsString().Should().Be(expected);
    }

    // longOffset and shortOffset are the zone's offset at the instant in CLDR's GMT format, not the machine's: short drops
    // a leading zero and zero minutes, and a zero offset is GMT+00:00 and GMT+0 - as Node (ICU 78) writes them.
    [TestCase("America/New_York", "longOffset", "8 AM GMT-04:00")]
    [TestCase("America/New_York", "shortOffset", "8 AM GMT-4")]
    [TestCase("Asia/Kolkata", "longOffset", "5 PM GMT+05:30")]
    [TestCase("Asia/Kolkata", "shortOffset", "5 PM GMT+5:30")]
    [TestCase("America/St_Johns", "longOffset", "9 AM GMT-02:30")]
    [TestCase("America/St_Johns", "shortOffset", "9 AM GMT-2:30")]
    [TestCase("Africa/Abidjan", "longOffset", "12 PM GMT+00:00")]
    [TestCase("Africa/Abidjan", "shortOffset", "12 PM GMT+0")]
    [TestCase("UTC", "longOffset", "12 PM GMT+00:00")]
    [TestCase("UTC", "shortOffset", "12 PM GMT+0")]
    [TestCase("Europe/London", "longOffset", "1 PM GMT+01:00")]
    public void WritesAnOffsetNameAsTheZonesOffset(string timeZone, string style, string expected)
    {
        EveryLanguage.NewEngine().Evaluate($"new Intl.DateTimeFormat('en-US', {{ timeZone: '{timeZone}', hour: 'numeric', timeZoneName: '{style}' }}).format(Date.UTC(2024, 6, 15, 12))")
            .AsString().Should().Be(expected);
    }

    [Test]
    public void EveryFormattingEntryShowsTheZonesWallClock()
    {
        var engine = EveryLanguage.NewEngine();
        engine.Execute($"var tokyo = new Intl.DateTimeFormat('en-US', {{ timeZone: 'Asia/Tokyo', {Clock} }});");

        engine.Evaluate("tokyo.format(new Date(0))").AsString().Should().Be("09:00");
        engine.Evaluate("tokyo.formatToParts(0).filter(p => p.type === 'hour')[0].value").AsString().Should().Be("09");
        engine.Evaluate("tokyo.formatRange(0, 3600000)").AsString().Should().Be("09:00 – 10:00");
        engine.Evaluate("tokyo.format(Temporal.Instant.fromEpochMilliseconds(0))").AsString().Should().Be("09:00");
        engine.Evaluate("new Date(0).toLocaleTimeString('en-US', { timeZone: 'Asia/Tokyo', hourCycle: 'h23' })")
            .AsString().Should().Be("09:00:00");
    }

    [Test]
    public void AnOffsetIsNamedWithoutAskingTheProviderForTransitions()
    {
        EveryLanguage.NewEngine(options => options.Temporal.TimeZoneProvider = new HasNoTransitions())
            .Evaluate($"new Intl.DateTimeFormat('en-US', {{ timeZone: '+00:00', {Clock}, timeZoneName: 'long' }}).format(Date.UTC(2024, 6, 15, 12))")
            .AsString().Should().Be("12:00 Greenwich Mean Time");
    }

    [Test]
    public void AZoneTheProviderCannotResolveIsRefusedAtConstruction()
    {
        var engine = EveryLanguage.NewEngine(options => options.Temporal.TimeZoneProvider = new KnowsNoRiga());

        engine.Evaluate("try { new Intl.DateTimeFormat('en-US', { timeZone: 'Europe/Riga' }); 'accepted' } catch (e) { e.constructor.name }")
            .AsString().Should().Be("RangeError");
        engine.Evaluate("try { new Temporal.ZonedDateTime(0n, 'Europe/Riga'); 'accepted' } catch (e) { e.constructor.name }")
            .AsString().Should().Be("RangeError");
    }
}

file sealed class KnowsNoRiga : DefaultTimeZoneProvider
{
    public override bool IsValidTimeZone(string timeZoneId) => timeZoneId != "Europe/Riga" && base.IsValidTimeZone(timeZoneId);

    public override string? CanonicalizeTimeZone(string timeZoneId) => timeZoneId == "Europe/Riga" ? null : base.CanonicalizeTimeZone(timeZoneId);
}

file sealed class HasNoTransitions : DefaultTimeZoneProvider
{
    public override BigInteger? GetNextTransition(string timeZoneId, BigInteger epochNanoseconds) => throw new NotSupportedException();

    public override BigInteger? GetPreviousTransition(string timeZoneId, BigInteger epochNanoseconds) => throw new NotSupportedException();
}

/// <summary>
/// A host provider whose offsets are an hour ahead of each zone's .NET rules - so a formatter cannot take those rules' word
/// for summer time - and whose transitions are exact, found from its offsets as a provider over a time zone database
/// answers them (<see cref="DefaultTimeZoneProvider"/>'s own read a rule's local time as UTC).
/// </summary>
file sealed class AnHourAheadWithExactTransitions : DefaultTimeZoneProvider
{
    private static readonly BigInteger Day = 86_400L * 1_000_000_000L;
    private const long Hour = 3_600L * 1_000_000_000L;
    private const int MaxDays = 800;

    public override long GetOffsetNanosecondsFor(string timeZoneId, BigInteger epochNanoseconds)
        => base.GetOffsetNanosecondsFor(timeZoneId, epochNanoseconds) + Hour;

    public override BigInteger? GetNextTransition(string timeZoneId, BigInteger epochNanoseconds)
    {
        var offset = GetOffsetNanosecondsFor(timeZoneId, epochNanoseconds);
        var before = epochNanoseconds;
        for (var day = 1; day <= MaxDays; day++)
        {
            var after = epochNanoseconds + day * Day;
            if (GetOffsetNanosecondsFor(timeZoneId, after) != offset)
            {
                return FirstWithNewOffset(timeZoneId, offset, before, after);
            }

            before = after;
        }

        return null;
    }

    public override BigInteger? GetPreviousTransition(string timeZoneId, BigInteger epochNanoseconds)
    {
        var after = epochNanoseconds - 1;
        var offset = GetOffsetNanosecondsFor(timeZoneId, after);
        for (var day = 1; day <= MaxDays; day++)
        {
            var before = epochNanoseconds - 1 - day * Day;
            var earlier = GetOffsetNanosecondsFor(timeZoneId, before);
            if (earlier != offset)
            {
                return FirstWithNewOffset(timeZoneId, earlier, before, after);
            }

            after = before;
        }

        return null;
    }

    // The first instant in (before, after] whose offset is no longer the one at before.
    private BigInteger FirstWithNewOffset(string timeZoneId, long offsetAtBefore, BigInteger before, BigInteger after)
    {
        while (after - before > 1)
        {
            var middle = (before + after) / 2;
            if (GetOffsetNanosecondsFor(timeZoneId, middle) == offsetAtBefore)
            {
                before = middle;
            }
            else
            {
                after = middle;
            }
        }

        return after;
    }
}
