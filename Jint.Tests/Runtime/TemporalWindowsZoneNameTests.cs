#nullable enable

using Jint.Native.Temporal;

namespace Jint.Tests.Runtime;

/// <summary>
/// The IANA name <see cref="DefaultTimeZoneProvider"/> gives a Windows zone: it names the machine's zone on Windows
/// (<c>GetDefaultTimeZone</c>), and a zone a host gave the engine by its Windows Id (<c>Temporal.Now</c>).
/// </summary>
public class TemporalWindowsZoneNameTests
{
    [Theory]
    [InlineData("FLE Standard Time", "Europe/Helsinki")]       // not EET, a Link to Europe/Athens since tzdata 2024b
    [InlineData("Romance Standard Time", "Europe/Paris")]      // not CET or MET
    [InlineData("GMT Standard Time", "Europe/London")]         // not WET
    [InlineData("W. Europe Standard Time", "Europe/Berlin")]   // not Antarctica/Troll, an approximation
    [InlineData("UTC", "Etc/UTC")]
    [InlineData("Tokyo Standard Time", "Asia/Tokyo")]
    public void AWindowsZoneIsNamedByItsCity(string windowsId, string ianaId)
    {
        DefaultTimeZoneProvider.TryGetIanaIdForWindowsId(windowsId, out var name).Should().BeTrue();
        name.Should().Be(ianaId);
    }

    // The table maps Antarctica/Vostok and Asia/Urumqi to these zones only because the system has nothing closer;
    // neither is where the zone is. .NET 8 and later name them from CLDR, .NET Framework not at all.
    [Theory]
    [InlineData("Qyzylorda Standard Time")]
    [InlineData("Central Asia Standard Time")]
    public void AZoneTheTableOnlyApproximatesIsNotNamedByTheApproximation(string windowsId)
    {
        var named = DefaultTimeZoneProvider.TryGetIanaIdForWindowsId(windowsId, out var name);

        new[] { "Antarctica/Vostok", "Asia/Urumqi", "Asia/Kashgar" }.Should().NotContain(name);
#if NETFRAMEWORK
        named.Should().BeFalse();
#else
        named.Should().BeTrue();
#endif
    }

    [Fact]
    public void AHostZoneGivenByItsWindowsIdIsReportedByItsCity()
    {
        TimeZoneInfo zone;
        try
        {
            zone = TimeZoneInfo.FindSystemTimeZoneById("FLE Standard Time");
        }
        catch (TimeZoneNotFoundException)
        {
            Assert.Skip("FLE Standard Time is not a time zone this system knows.");
            return;
        }

        if (zone.Id != "FLE Standard Time")
        {
            Assert.Skip($"This system answers FLE Standard Time as {zone.Id}, which is not a Windows Id.");
        }

        var engine = new Engine(options => options.TimeZone = zone);

        engine.Evaluate("Temporal.Now.timeZoneId()").AsString().Should().Be("Europe/Helsinki");
    }
}
