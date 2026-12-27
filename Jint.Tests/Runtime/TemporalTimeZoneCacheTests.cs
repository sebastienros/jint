#nullable enable

using Jint.Native.Temporal;

namespace Jint.Tests.Runtime;

/// <summary>
/// <c>DefaultTimeZoneProvider.Instance</c> is the provider every unconfigured engine gets, so its resolution
/// cache is process-wide in practice. These tests pin that a script cannot grow it without bound, and that the named
/// zones stay in it.
/// </summary>
/// <remarks>
/// Non-parallelizable because the assertions are about a static shared by the whole test run: a fixture
/// running beside this one would add its own zones to the same dictionary.
/// </remarks>
[NonParallelizable]
public class TemporalTimeZoneCacheTests
{
    /// <summary>
    /// <c>IsValidTimeZone</c> ends in the same resolution the working paths use, so validation used to
    /// populate the cache and every <i>rejected</i> identifier became a permanent entry.
    /// </summary>
    [Test]
    public void RejectedTimeZoneIdentifiersDoNotGrowTheProcessWideCache()
    {
        var engine = new Engine();
        var before = DefaultTimeZoneProvider.Instance.TimeZoneCacheCount;

        engine.Execute("""
            for (var i = 0; i < 500; i++) {
                try { Temporal.ZonedDateTime.from({ year: 2020, month: 1, day: 1, timeZone: 'A/' + i }); }
                catch (e) { }
            }
            """);

        DefaultTimeZoneProvider.Instance.TimeZoneCacheCount.Should().Be(before);
    }

    /// <summary>
    /// The offsets are a large key space too, and none of them is a zone: they have no transitions to look up.
    /// </summary>
    [Test]
    public void OffsetTimeZoneIdentifiersAreNotCached()
    {
        var engine = new Engine();
        var before = DefaultTimeZoneProvider.Instance.TimeZoneCacheCount;

        engine.Evaluate("""
            function pad(n) { return (n < 10 ? '0' : '') + n; }
            var instant = Temporal.Instant.from('2020-01-01T00:00Z');
            var wrong = [];
            for (var h = 0; h < 24; h++) {
                for (var m = 0; m < 60; m++) {
                    for (var sign of '+-') {
                        var id = sign + pad(h) + ':' + pad(m);
                        var zoned = instant.toZonedDateTimeISO(id);
                        if (zoned.offsetNanoseconds !== (sign === '-' ? -1 : 1) * (h * 60 + m) * 6e10
                            || zoned.getTimeZoneTransition('next') !== null
                            || zoned.getTimeZoneTransition('previous') !== null) {
                            wrong.push(id);
                        }
                    }
                }
            }
            wrong.join();
            """).AsString().Should().BeEmpty();

        DefaultTimeZoneProvider.Instance.TimeZoneCacheCount.Should().Be(before);
    }

    /// <summary>
    /// A script can go through all zones, as test262 does for each pair of them. When they did not fit, the cache was
    /// emptied again and again, and each lookup went back to the system, under a lock of the whole process.
    /// </summary>
    [Test]
    public void EveryNamedTimeZoneStaysInTheCache()
    {
        var provider = DefaultTimeZoneProvider.Instance;
        var zones = new Dictionary<string, TimeZoneRules>(StringComparer.OrdinalIgnoreCase);
        foreach (var id in Jint.Native.Intl.Data.TimeZoneData.GetAllTimeZones().Concat(provider.GetAvailableTimeZones()))
        {
            if (provider.ResolveTimeZone(id) is { } zone)
            {
                zones[id] = zone;
            }
        }

        zones.Count.Should().BeGreaterThan(400);
        zones.Where(pair => !ReferenceEquals(provider.ResolveTimeZone(pair.Key), pair.Value)).Select(pair => pair.Key).Should().BeEmpty();
    }

    /// <summary>
    /// The syntactic screen that answers an impossible identifier without a system lookup must never decline
    /// an identifier the system can actually resolve, so every zone this machine has has to survive it.
    /// </summary>
    [Test]
    public void EverySystemTimeZoneIdentifierSurvivesTheSyntacticScreen()
    {
        var provider = DefaultTimeZoneProvider.Instance;
        var screened = 0;

        foreach (var zone in TimeZoneInfo.GetSystemTimeZones())
        {
            if (!zone.Id.Contains('/'))
            {
                // Windows identifiers ("Eastern Standard Time") are declined by the IANA naming rule that
                // predates this change, and the screen is not what decides them.
                continue;
            }

            provider.IsValidTimeZone(zone.Id).Should().BeTrue(because: $"'{zone.Id}' is a zone this machine has");
            screened++;
        }

        foreach (var id in provider.GetAvailableTimeZones())
        {
            if (id.Contains('/'))
            {
                provider.IsValidTimeZone(id).Should().BeTrue(because: $"'{id}' is reported as available");
                screened++;
            }
        }

#if !NETFRAMEWORK
        // On Windows the first loop does nothing, because the system's zones are Windows identifiers. Ask
        // .NET for the IANA name of each instead: that is the key space the screen actually has to survive,
        // and it is a real check on the platform where the first loop is empty.
        foreach (var zone in TimeZoneInfo.GetSystemTimeZones())
        {
            if (TimeZoneInfo.TryConvertWindowsIdToIanaId(zone.Id, out var ianaId))
            {
                DefaultTimeZoneProvider.IsPlausibleIanaName(ianaId)
                    .Should().BeTrue(because: $"'{ianaId}' is what .NET calls '{zone.Id}'");
                screened++;
            }
        }
#endif

        // never vacuous: Linux fills the first loop, Windows the second and third
        screened.Should().BeGreaterThan(0);
    }

    /// <summary>
    /// A rejection is not merely bounded, it is not remembered at all -- which is what stops a script that
    /// invents plausible-looking identifiers from paying the cache in entries.
    /// </summary>
    [Test]
    public void ARejectedIdentifierIsNotRemembered()
    {
        var provider = DefaultTimeZoneProvider.Instance;

        // survives the syntactic screen, so it reaches the system lookup and is rejected there
        var unknown = "Europe/Nowhere_" + Guid.NewGuid().ToString("N");
        var before = provider.TimeZoneCacheCount;

        provider.IsValidTimeZone(unknown).Should().BeFalse();

        provider.TimeZoneCacheCount.Should().Be(before);
    }

    /// <summary>
    /// Every shape the TZDB actually uses has to survive the screen, or it would decline an identifier the
    /// system could resolve.
    /// </summary>
    [Test]
    [TestCase("America/New_York")]
    [TestCase("America/Argentina/Buenos_Aires")]
    [TestCase("America/Port-au-Prince")]
    [TestCase("Antarctica/DumontDUrville")]
    [TestCase("Asia/Ho_Chi_Minh")]
    [TestCase("Etc/GMT+5")]
    [TestCase("Etc/GMT-14")]
    [TestCase("Pacific/Chatham")]
    [TestCase("US/Eastern")]
    [TestCase("posix/America/New_York")]
    [TestCase("right/UTC")]
    public void TheSyntacticScreenAcceptsEveryTzdbNameShape(string id)
    {
        DefaultTimeZoneProvider.IsPlausibleIanaName(id).Should().BeTrue();
    }

    /// <summary>
    /// And nothing that cannot be one, which is the half that costs an invented identifier nothing.
    /// </summary>
    [Test]
    [TestCase("A/0")]
    [TestCase("Europe/0London")]
    [TestCase("Europe/")]
    [TestCase("/Europe")]
    [TestCase("Europe//London")]
    [TestCase("Europe/Lond on")]
    [TestCase("Europe/Lond*on")]
    [TestCase("Europe/Lond\u00f6n")]
    [TestCase("")]
    public void TheSyntacticScreenDeclinesWhatCannotNameAZone(string id)
    {
        DefaultTimeZoneProvider.IsPlausibleIanaName(id).Should().BeFalse();
    }

    [Test]
    public void TheSyntacticScreenDeclinesAnAbsurdlyLongIdentifier()
    {
        DefaultTimeZoneProvider.IsPlausibleIanaName("Europe/" + new string('a', 1_000_000)).Should().BeFalse();
    }

    /// <summary>
    /// A rejected identifier stays rejected and a valid one stays valid, whether or not the answer was
    /// remembered.
    /// </summary>
    [Test]
    [TestCase("A/0", false)]
    [TestCase("Not A Zone", false)]
    [TestCase("Europe/Nowhere", false)]
    [TestCase("ACT", false)]
    [TestCase("Europe/Helsinki", true)]
    [TestCase("europe/helsinki", true)]
    [TestCase("UTC", true)]
    [TestCase("Etc/UTC", true)]
    [TestCase("America/Argentina/Buenos_Aires", true)]
    [TestCase("+01:00", true)]
    [TestCase("-05:30", true)]
    [TestCase("+0130", true)]
    [TestCase("+01", true)]
    [TestCase("+01:00:00", false)]
    public void AnAnswerIsTheSameOnEveryAsking(string timeZoneId, bool expected)
    {
        var provider = DefaultTimeZoneProvider.Instance;

        provider.IsValidTimeZone(timeZoneId).Should().Be(expected);
        provider.IsValidTimeZone(timeZoneId).Should().Be(expected);
    }
}
