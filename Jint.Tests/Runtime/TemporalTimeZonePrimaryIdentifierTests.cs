#nullable enable

using Jint.Native.Intl.Data;
using Jint.Native.Temporal;

namespace Jint.Tests.Runtime;

/// <summary>
/// The primary identifier of a time zone name, which TimeZoneEquals compares
/// (https://tc39.es/proposal-temporal/#sec-temporal-timezoneequals). ECMA-402 makes every Zone and every zone.tab
/// name primary and resolves any other Link to a zone of its own country
/// (https://tc39.es/ecma402/#sec-use-of-iana-time-zone-database), so two zones that merely share a Windows zone, or
/// that the tz database links across a border, are different time zones.
/// </summary>
public class TemporalTimeZonePrimaryIdentifierTests
{
    // Every pair is resolvable on net472 too, where the default provider knows IANA names only through its own
    // Windows table and the tz database's links.
    [Theory]
    [InlineData("Europe/Helsinki", "Europe/Kyiv", false)]          // both FLE Standard Time
    [InlineData("Europe/Athens", "Europe/Bucharest", false)]       // both GTB Standard Time
    [InlineData("Europe/Amsterdam", "Europe/Berlin", false)]       // both W. Europe Standard Time
    [InlineData("Europe/Amsterdam", "Europe/Brussels", false)]     // a tz database Link across a border
    [InlineData("Asia/Calcutta", "Asia/Kolkata", true)]
    [InlineData("Europe/Kiev", "Europe/Kyiv", true)]
    [InlineData("Atlantic/Jan_Mayen", "Arctic/Longyearbyen", true)]
    [InlineData("Etc/UTC", "UTC", true)]
    [InlineData("GMT", "Etc/UTC", true)]
    public void ZonedDateTimesAtOneInstantAreEqualExactlyWhenTheirZonesShareAPrimaryIdentifier(string one, string two, bool equal)
    {
        var engine = new Engine();
        engine.SetValue("one", one).SetValue("two", two);

        engine.Evaluate("""
            const instant = Temporal.Instant.from('2024-01-15T12:00:00Z');
            instant.toZonedDateTimeISO(one).equals(instant.toZonedDateTimeISO(two));
            """).AsBoolean().Should().Be(equal);
    }

    [Theory]
    [InlineData("Europe/Helsinki", "Europe/Helsinki")]
    [InlineData("europe/amsterdam", "Europe/Amsterdam")]
    [InlineData("asia/calcutta", "Asia/Kolkata")]
    [InlineData("Antarctica/South_Pole", "Antarctica/McMurdo")]
    [InlineData("Etc/GMT0", "UTC")]
    [InlineData("Zulu", "UTC")]
    [InlineData("UTC", "UTC")]
    [InlineData("CST6CDT", "CST6CDT")]
    [InlineData("+05:30", "+05:30")]
    public void TheDefaultProviderAnswersTheEcma402PrimaryIdentifier(string timeZone, string primary)
    {
        DefaultTimeZoneProvider.Instance.GetPrimaryTimeZoneIdentifier(timeZone).Should().Be(primary);
    }

    [Theory]
    [InlineData("Mars/Olympus_Mons")]
    [InlineData("Asia/Mumbai")]    // India's zone is Asia/Kolkata; the tz database has no Mumbai
    public void TheDefaultProviderAnswersNothingForANameTheTzDatabaseDoesNotHave(string timeZone)
    {
        DefaultTimeZoneProvider.Instance.IsValidTimeZone(timeZone).Should().BeFalse();
        DefaultTimeZoneProvider.Instance.CanonicalizeTimeZone(timeZone).Should().BeNull();
        DefaultTimeZoneProvider.Instance.GetPrimaryTimeZoneIdentifier(timeZone).Should().BeNull();
    }

    // The table resolves a name on Windows only, so one the tz database lacks is a time zone there and nowhere else.
    [Fact]
    public void EveryNameOfTheWindowsTableIsInTheTzDatabase()
    {
        DefaultTimeZoneProvider.IanaToWindows.Keys.Should().BeSubsetOf(TimeZoneData.GetAllTimeZones());
    }

    [Theory]
    [InlineData("asia/kolkata", "+05:30 Asia/Kolkata", "Asia/Kolkata")]
    [InlineData("asia/calcutta", "+05:30 Asia/Calcutta", "Asia/Calcutta")]
    [InlineData("Asia/Mumbai", "RangeError", "RangeError")]
    public void TemporalAndIntlAgreeOnTheNamesOfIndiasZone(string timeZone, string temporal, string intl)
    {
        var engine = new Engine();
        engine.SetValue("timeZone", timeZone);
        engine.Execute("function answer(read) { try { return read(); } catch (e) { return e.name; } }");

        engine.Evaluate("""
            answer(() => {
                const epoch = new Temporal.ZonedDateTime(0n, timeZone);
                return `${epoch.offset} ${epoch.timeZoneId}`;
            })
            """).AsString().Should().Be(temporal);
        engine.Evaluate("answer(() => new Intl.DateTimeFormat('en', { timeZone }).resolvedOptions().timeZone)")
            .AsString().Should().Be(intl);
    }

    [Fact]
    public void EveryNonPrimaryNameResolvesToAPrimaryOneThatKeepsItsRules()
    {
        var known = new HashSet<string>(TimeZoneData.GetAllTimeZones(), StringComparer.Ordinal);

        foreach (var pair in TimeZoneData.NonPrimaryIdentifiers)
        {
            var name = pair.Key;
            var primary = pair.Value;
            known.Should().Contain(name, "the table only answers for names the engine knows");
            known.Should().Contain(primary, $"{name} resolves to a name the engine knows");
            TimeZoneData.NonPrimaryIdentifiers.Should().NotContainKey(primary, $"{name} resolves in one step");

            if (primary != "UTC")
            {
                // A name and its primary are one time zone, so where the tz database merges zones it merges both.
                ZoneOf(name).Should().Be(ZoneOf(primary), $"{name} and {primary} keep the same rules");
            }
        }

        static string ZoneOf(string name) => TimeZoneData.TryGetLinkTarget(name, out var zone) ? zone : name;
    }
}
