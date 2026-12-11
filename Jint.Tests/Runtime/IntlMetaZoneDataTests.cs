#nullable enable

using Jint.Native.Intl.Data;

namespace Jint.Tests.Runtime;

/// <summary>
/// <see cref="MetaZoneData"/>'s names are generated from CLDR by tools/cldr-metazones/generate.py, from the release the
/// other CLDR tables are, and cover every zone the engine lists.
/// </summary>
public class IntlMetaZoneDataTests
{
    [Test]
    public void ComesFromTheCldrReleaseThePatternsDo()
    {
        MetaZoneData.CldrVersion.Should().Be(DateTimePatternData.CldrVersion);
    }

    [Test]
    public void KnowsEveryPrimaryIdentifier()
    {
        // A zone CLDR does not know would be named by the system's names, not CLDR's GMT format.
        TimeZoneData.GetPrimaryTimeZones().Where(zone => !MetaZoneData.IsKnown(zone)).Should().BeEmpty();
    }
}
