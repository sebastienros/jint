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
    [TestCase("Europe/Helsinki", "Europe/Kyiv", false)]          // both FLE Standard Time
    [TestCase("Europe/Athens", "Europe/Bucharest", false)]       // both GTB Standard Time
    [TestCase("Europe/Amsterdam", "Europe/Berlin", false)]       // both W. Europe Standard Time
    [TestCase("Europe/Amsterdam", "Europe/Brussels", false)]     // a tz database Link across a border
    [TestCase("Asia/Calcutta", "Asia/Kolkata", true)]
    [TestCase("Europe/Kiev", "Europe/Kyiv", true)]
    [TestCase("Atlantic/Jan_Mayen", "Arctic/Longyearbyen", true)]
    [TestCase("Etc/UTC", "UTC", true)]
    [TestCase("GMT", "Etc/UTC", true)]
    public void ZonedDateTimesAtOneInstantAreEqualExactlyWhenTheirZonesShareAPrimaryIdentifier(string one, string two, bool equal)
    {
        var engine = new Engine();
        engine.SetValue("one", one).SetValue("two", two);

        engine.Evaluate("""
            const instant = Temporal.Instant.from('2024-01-15T12:00:00Z');
            instant.toZonedDateTimeISO(one).equals(instant.toZonedDateTimeISO(two));
            """).AsBoolean().Should().Be(equal);
    }

    [TestCase("Europe/Helsinki", "Europe/Helsinki")]
    [TestCase("europe/amsterdam", "Europe/Amsterdam")]
    [TestCase("asia/calcutta", "Asia/Kolkata")]
    [TestCase("Antarctica/South_Pole", "Antarctica/McMurdo")]
    [TestCase("Etc/GMT0", "UTC")]
    [TestCase("Zulu", "UTC")]
    [TestCase("UTC", "UTC")]
    [TestCase("CST6CDT", "CST6CDT")]
    [TestCase("+05:30", "+05:30")]
    public void TheDefaultProviderAnswersTheEcma402PrimaryIdentifier(string timeZone, string primary)
    {
        DefaultTimeZoneProvider.Instance.GetPrimaryTimeZoneIdentifier(timeZone).Should().Be(primary);
    }

    [Test]
    public void TheDefaultProviderAnswersNothingForANameNoSystemHas()
    {
        DefaultTimeZoneProvider.Instance.GetPrimaryTimeZoneIdentifier("Mars/Olympus_Mons").Should().BeNull();
    }

    [Test]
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
