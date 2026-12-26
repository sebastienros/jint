#nullable enable

using System.Runtime.InteropServices;

using Jint.Native.Intl.Data;
using Jint.Native.Temporal;

namespace Jint.Tests.Runtime;

/// <summary>
/// Where .NET knows only Windows time zones - .NET Framework, and later versions running without ICU - an IANA name resolves
/// to the Windows zone CLDR puts it in, so every name of the tz database is a time zone there as it is elsewhere.
/// </summary>
public class TimeZoneWindowsMappingTests
{
    [Theory]
    [InlineData("Europe/Riga", "+02:00", "+03:00")]
    [InlineData("Pacific/Apia", "+13:00", "+13:00")]
    [InlineData("Indian/Reunion", "+04:00", "+04:00")]
    [InlineData("Asia/Kathmandu", "+05:45", "+05:45")]
    [InlineData("America/Caracas", "-04:00", "-04:00")]
    [InlineData("America/Ciudad_Juarez", "-07:00", "-06:00")]    // the clocks of El Paso, not Arizona's
    [InlineData("Antarctica/Syowa", "+03:00", "+03:00")]
    [InlineData("Etc/GMT+5", "-05:00", "-05:00")]
    public void AZoneHasItsOffsetInTemporalAndIntl(string timeZone, string january, string july)
    {
        var engine = new Engine();
        engine.SetValue("timeZone", timeZone);
        engine.Execute("""
            const read = month => {
                const instant = Temporal.Instant.from(`2026-${month}-15T12:00:00Z`);
                const written = new Intl.DateTimeFormat("en", { timeZone, timeZoneName: "longOffset" })
                    .formatToParts(instant.epochMilliseconds).find(part => part.type === "timeZoneName").value;
                return `${instant.toZonedDateTimeISO(timeZone).offset} ${written}`;
            };
            """);

        engine.Evaluate("read('01')").AsString().Should().Be($"{january} GMT{january}");
        engine.Evaluate("read('07')").AsString().Should().Be($"{july} GMT{july}");
    }

    [Fact]
    public void EveryNameOfTheTzDatabaseIsATimeZoneOnWindows()
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            Assert.Skip("Another system has the tz database itself, and decides which of its names are installed.");
        }

        var unresolved = TimeZoneData.GetAllTimeZones()
            .Where(name => !DefaultTimeZoneProvider.Instance.IsValidTimeZone(name) && SystemHasTheWindowsZoneOf(name));

        unresolved.Should().BeEmpty();
    }

    // An older Windows lacks the zones added since, Yukon Standard Time (2021) for one.
    private static bool SystemHasTheWindowsZoneOf(string name)
    {
        var zone = TimeZoneData.TryGetFallbackTarget(name, out var target) ? target : name;
        if (!MetaZoneData.TryGetWindowsZone(name, out var windowsZone) && !MetaZoneData.TryGetWindowsZone(zone, out windowsZone))
        {
            return true;
        }

        try
        {
            TimeZoneInfo.FindSystemTimeZoneById(windowsZone);
            return true;
        }
        catch (TimeZoneNotFoundException)
        {
            return false;
        }
    }

    // CLDR keeps names the tz database has dropped, such as US/Pacific-New. One of them must not become a time zone on
    // Windows only, as Asia/Mumbai once was.
    [Fact]
    public void EveryZoneCldrMapsIsInTheTzDatabase()
    {
        MetaZoneData.ZoneNames.Should().BeSubsetOf(TimeZoneData.GetAllTimeZones());
        DefaultTimeZoneProvider.Instance.IsValidTimeZone("Etc/Unknown").Should().BeFalse();
    }
}
