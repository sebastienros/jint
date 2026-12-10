#nullable enable

using Jint.Native.Temporal;

namespace Jint.Tests.Runtime;

/// <summary>
/// The IANA name <see cref="DefaultTimeZoneProvider"/> gives a Windows zone: it names the machine's zone on Windows
/// (<c>GetDefaultTimeZone</c>), and a zone a host gave the engine by its Windows Id (<c>Temporal.Now</c>).
/// </summary>
public class TemporalWindowsZoneNameTests
{
    [TestCase("FLE Standard Time", "Europe/Helsinki")]       // not EET, a Link to Europe/Athens since tzdata 2024b
    [TestCase("Romance Standard Time", "Europe/Paris")]      // not CET or MET
    [TestCase("GMT Standard Time", "Europe/London")]         // not WET
    [TestCase("UTC", "Etc/UTC")]
    [TestCase("Tokyo Standard Time", "Asia/Tokyo")]
    public void AWindowsZoneIsNamedByItsCity(string windowsId, string ianaId)
    {
        DefaultTimeZoneProvider.TryGetIanaIdForWindowsId(windowsId, out var name).Should().BeTrue();
        name.Should().Be(ianaId);
    }

    [Test]
    public void AHostZoneGivenByItsWindowsIdIsReportedByItsCity()
    {
        TimeZoneInfo zone;
        try
        {
            zone = TimeZoneInfo.FindSystemTimeZoneById("FLE Standard Time");
        }
        catch (TimeZoneNotFoundException)
        {
            Assert.Ignore("FLE Standard Time is not a time zone this system knows.");
            return;
        }

        if (zone.Id != "FLE Standard Time")
        {
            Assert.Ignore($"This system answers FLE Standard Time as {zone.Id}, which is not a Windows Id.");
        }

        var engine = new Engine(options => options.TimeZone = zone);

        engine.Evaluate("Temporal.Now.timeZoneId()").AsString().Should().Be("Europe/Helsinki");
    }
}
