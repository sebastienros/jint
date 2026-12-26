#nullable enable

using System.Globalization;
using System.Numerics;
using Jint.Native.Intl;
using Jint.Native.Temporal;
using Jint.Runtime;

namespace Jint.Tests.PublicInterface;

/// <summary>
/// The time zones a host gets with <c>UseLocalization</c> of the package <c>Jint.Localization</c>: the tz database's, in
/// <c>Date</c>, <c>Intl.DateTimeFormat</c> and <c>Temporal</c> alike. .NET's leave out much of their history on Windows.
/// </summary>
public class HostLocalizationTimeZoneTests
{
    /// <summary>The seconds east of UTC that <c>Date</c>, <c>Intl.DateTimeFormat</c> and <c>Temporal</c> give for the engine's zone.</summary>
    private const string OffsetsOfTheEnginesZone = """
        (instant => {
            const epoch = Date.parse(instant);
            const seconds = local => (local - epoch) / 1000;
            const date = new Date(epoch);
            const parts = {};
            const formatter = new Intl.DateTimeFormat("en", {
                era: "short", year: "numeric", month: "numeric", day: "numeric", hour: "numeric", minute: "numeric", second: "numeric", hourCycle: "h23",
            });
            for (const { type, value } of formatter.formatToParts(date)) {
                parts[type] = Number(value);
            }
            const temporal = Temporal.Instant.fromEpochMilliseconds(epoch).toZonedDateTimeISO(Temporal.Now.timeZoneId());
            return [
                seconds(Date.UTC(date.getFullYear(), date.getMonth(), date.getDate(), date.getHours(), date.getMinutes(), date.getSeconds())),
                seconds(Date.UTC(parts.year, parts.month - 1, parts.day, parts.hour, parts.minute, parts.second)),
                temporal.offsetNanoseconds / 1e9,
            ].join();
        })
        """;

    private static Engine NewEngine(string timeZone, bool localized = true) => new(options =>
    {
        options.TimeZone = SystemTimeZone(timeZone);
        options.Culture = CultureInfo.GetCultureInfo("en-US");
        if (localized)
        {
            options.UseLocalization();
        }
    });

    /// <summary>.NET Framework knows a zone by its Windows name alone.</summary>
    private static TimeZoneInfo SystemTimeZone(string id)
    {
#if NETFRAMEWORK
        id = id switch
        {
            "Europe/London" => "GMT Standard Time",
            "Europe/Dublin" => "GMT Standard Time",
            "Europe/Helsinki" => "FLE Standard Time",
            "Europe/Istanbul" => "Turkey Standard Time",
            "Europe/Moscow" => "Russian Standard Time",
            "America/New_York" => "Eastern Standard Time",
            "America/Sao_Paulo" => "E. South America Standard Time",
            "America/Anchorage" => "Alaskan Standard Time",
            "Asia/Kolkata" => "India Standard Time",
            "Asia/Tokyo" => "Tokyo Standard Time",
            "Australia/Sydney" => "AUS Eastern Standard Time",
            "Pacific/Auckland" => "New Zealand Standard Time",
            _ => id,
        };
#endif
        return TimeZoneInfo.FindSystemTimeZoneById(id);
    }

    /// <summary>
    /// Offsets of the tz database that Node.js gives too, from the zones' local mean time to today.
    /// </summary>
    [Theory]
    [InlineData("Europe/London", "1900-01-01T00:00Z", 0)]
    [InlineData("Europe/London", "1950-07-01T00:00Z", 3600)]
    [InlineData("Europe/London", "1970-01-01T00:00Z", 3600)]
    [InlineData("Europe/London", "2025-07-01T00:00Z", 3600)]
    [InlineData("Europe/Helsinki", "1900-01-01T00:00Z", 5989)]
    [InlineData("Europe/Helsinki", "1970-07-01T00:00Z", 7200)]
    [InlineData("Europe/Istanbul", "1980-07-01T00:00Z", 10800)]
    [InlineData("Europe/Istanbul", "2015-01-01T00:00Z", 7200)]
    [InlineData("Europe/Moscow", "1930-01-01T00:00Z", 7200)]
    [InlineData("Europe/Moscow", "1930-07-01T00:00Z", 10800)]
    [InlineData("Europe/Moscow", "1985-07-01T00:00Z", 14400)]
    [InlineData("Europe/Moscow", "2012-01-01T00:00Z", 14400)]
    [InlineData("America/New_York", "1970-07-01T00:00Z", -14400)]
    [InlineData("America/New_York", "1974-02-01T00:00Z", -14400)]
    [InlineData("America/Sao_Paulo", "2010-01-01T00:00Z", -7200)]
    [InlineData("America/Sao_Paulo", "2025-01-01T00:00Z", -10800)]
    [InlineData("America/Anchorage", "1970-01-01T00:00Z", -36000)]
    [InlineData("Asia/Kolkata", "1943-01-01T00:00Z", 23400)]
    [InlineData("Asia/Tokyo", "1950-07-01T00:00Z", 36000)]
    [InlineData("Australia/Sydney", "1970-01-01T00:00Z", 36000)]
    [InlineData("Pacific/Auckland", "1930-01-01T00:00Z", 43200)]
    public void OneInstantHasOneLocalTimeInDateIntlAndTemporal(string timeZone, string instant, int seconds)
        => NewEngine(timeZone).Evaluate($"{OffsetsOfTheEnginesZone}('{instant}')").AsString().Should().Be($"{seconds},{seconds},{seconds}");

#if !NETFRAMEWORK
    /// <summary>
    /// Greenland's east coast moved to UTC-2 with a summer time of UTC-1 in 2024. .NET on Windows has UTC-1 with a summer time of
    /// UTC+0 for it, before and after.
    /// </summary>
    [Theory]
    [InlineData("2025-01-01T12:00Z", -7200)]
    [InlineData("2025-07-01T12:00Z", -3600)]
    [InlineData("1970-01-01T12:00Z", -7200)]
    public void AZoneThatMovedHasItsNewOffset(string instant, int seconds)
    {
        var engine = NewEngine("America/Scoresbysund");

        engine.Evaluate($"{OffsetsOfTheEnginesZone}('{instant}')").AsString().Should().Be($"{seconds},{seconds},{seconds}");
        var hour = 12 + seconds / 3600;
        engine.Evaluate($"new Date('{instant}').toString()").AsString().Should().Contain($" {hour}:00:00 GMT-0{-seconds / 3600}00 (");
        engine.Evaluate($"new Date('{instant}').toLocaleTimeString()").AsString().Should().Be($"{hour}:00:00 AM");
        engine.Evaluate($"new Date('{instant}').getTime() === new Date('{instant.Substring(0, 10)}T{hour}:00').getTime()").AsBoolean().Should().BeTrue();
    }
#endif

    /// <summary>
    /// A date that names a time zone, whichever zone the engine has.
    /// </summary>
    [Theory]
    [InlineData("Europe/Dublin", "1900-01-01T12:00Z", "11:34:39", "-00:25:21")]
    [InlineData("Europe/Dublin", "1970-01-01T12:00Z", "13:00:00", "+01:00")]
    [InlineData("Africa/Monrovia", "1970-01-01T12:00Z", "11:15:30", "-00:44:30")]
    [InlineData("Asia/Kathmandu", "1980-01-01T12:00Z", "17:30:00", "+05:30")]
    [InlineData("europe/dublin", "2025-07-01T12:00Z", "13:00:00", "+01:00")]
    public void ANamedZoneHasTheSameOffsetInIntlAndTemporal(string timeZone, string instant, string time, string offset)
    {
        var engine = NewEngine("Asia/Tokyo");

        engine.Evaluate($"new Date('{instant}').toLocaleTimeString('en-GB', {{ timeZone: '{timeZone}' }})").AsString().Should().Be(time);
        engine.Evaluate($"Temporal.Instant.from('{instant}').toZonedDateTimeISO('{timeZone}').offset").AsString().Should().Be(offset);
    }

    /// <summary>
    /// Without the package the offsets are .NET's, right or wrong, in all three places.
    /// </summary>
    [Fact]
    public void WithoutThePackageDateIntlAndTemporalAgreeOnDotNetsOffsets()
    {
        var zone = SystemTimeZone("Europe/Moscow");
        var engine = NewEngine("Europe/Moscow", localized: false);

        foreach (var instant in new[] { "1970-07-01T00:00Z", "1985-07-01T00:00Z", "2012-01-01T00:00Z", "2025-07-01T00:00Z" })
        {
            var seconds = zone.GetUtcOffset(DateTimeOffset.Parse(instant, CultureInfo.InvariantCulture)).TotalSeconds;
            engine.Evaluate($"{OffsetsOfTheEnginesZone}('{instant}')").AsString().Should().Be($"{seconds},{seconds},{seconds}", instant);
        }
    }

    [Fact]
    public void TheOrderOfTheSettingsDoesNotMatter()
    {
        const string Script = "new Date(0).toLocaleString() + ' ' + new Date(0).getHours()";
        var london = SystemTimeZone("Europe/London");
        var german = CultureInfo.GetCultureInfo("de-DE");

        var first = new Engine(options =>
        {
            options.UseLocalization();
            options.TimeZone = london;
            options.Culture = german;
        });
        var last = new Engine(options =>
        {
            options.TimeZone = london;
            options.Culture = german;
            options.UseLocalization();
        });
        var afterARead = new Engine(options =>
        {
            options.TimeZone = london;
            options.Culture = german;
            _ = options.TimeSystem;
            options.UseLocalization();
        });

        foreach (var engine in new[] { first, last, afterARead })
        {
            engine.Evaluate(Script).AsString().Should().Be("1.1.1970, 01:00:00 1");
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ATimeSystemOfTheHostStays(bool before)
    {
        var engine = new Engine(options =>
        {
            if (before)
            {
                options.TimeSystem = new ThreeHoursEast();
            }

            options.UseLocalization();
            if (!before)
            {
                options.TimeSystem = new ThreeHoursEast();
            }
        });

        engine.Evaluate("new Date(0).getHours()").AsNumber().Should().Be(3);
        engine.Evaluate("new Date(0).toLocaleTimeString('de')").AsString().Should().Be("03:00:00");
    }

    [Fact]
    public void AProviderSetAfterwardsWins()
    {
        var engine = new Engine(options =>
        {
            options.UseLocalization();
            options.Intl.CldrProvider = DefaultCldrProvider.Instance;
            options.Temporal.TimeZoneProvider = new EveryZoneIsUtc();
        });

        engine.Evaluate("new Intl.ListFormat('de').format(['a', 'b'])").AsString().Should().Be("a and b");
        engine.Evaluate("Temporal.Instant.fromEpochMilliseconds(0).toZonedDateTimeISO('Asia/Tokyo').offset").AsString().Should().Be("+00:00");
        engine.Evaluate("new Date(0).toLocaleTimeString('en-GB', { timeZone: 'Asia/Tokyo' })").AsString().Should().Be("00:00:00");
    }

    /// <summary>
    /// A zone the host made is no zone of the tz database, also when it has the name of one.
    /// </summary>
    [Theory]
    [InlineData("Mars/Olympus")]
    [InlineData("Asia/Tokyo")]
    public void AZoneOfTheHostKeepsItsRules(string id)
    {
        var engine = new Engine(options =>
        {
            options.TimeZone = TimeZoneInfo.CreateCustomTimeZone(id, TimeSpan.FromMinutes(-95), "Mars", "Mars");
            options.UseLocalization();
        });

        engine.Evaluate("new Date(0).getTimezoneOffset()").AsNumber().Should().Be(95);
        engine.Evaluate("new Date(0).toLocaleTimeString('en-GB')").AsString().Should().Be("22:25:00");
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-getnamedtimezoneepochnanoseconds: London had double summer time in 1945, and summer time all
    /// year in 1970.
    /// </summary>
    [Theory]
    [InlineData("1900, 0, 1", "1900-01-01T00:00:00.000Z")]
    [InlineData("1945, 6, 1, 12", "1945-07-01T10:00:00.000Z")]
    [InlineData("1970, 0, 1", "1969-12-31T23:00:00.000Z")]
    [InlineData("2025, 6, 1", "2025-06-30T23:00:00.000Z")]
    public void ALocalTimeIsReadWithTheSameOffsets(string components, string instant)
    {
        var engine = NewEngine("Europe/London");

        engine.Evaluate($"new Date({components}).toISOString()").AsString().Should().Be(instant);
        engine.Evaluate($$"""
            (([year, month, day, hour = 0]) =>
                new Temporal.PlainDateTime(year, month + 1, day, hour).toZonedDateTime("Europe/London").toInstant().epochMilliseconds)([{{components}}])
            """).AsNumber().Should().Be(engine.Evaluate($"Date.parse('{instant}')").AsNumber());
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-utc-t reads a local time that a change of clocks skips or repeats with the offset before the
    /// change, which is what Temporal calls compatible.
    /// </summary>
    [Theory]
    [InlineData("America/New_York", "2024-03-10", "01:59", "2024-03-10T06:59:00.000Z")]
    [InlineData("America/New_York", "2024-03-10", "02:00", "2024-03-10T07:00:00.000Z")]
    [InlineData("America/New_York", "2024-03-10", "02:30", "2024-03-10T07:30:00.000Z")]
    [InlineData("America/New_York", "2024-03-10", "03:00", "2024-03-10T07:00:00.000Z")]
    [InlineData("America/New_York", "2024-11-03", "00:59", "2024-11-03T04:59:00.000Z")]
    [InlineData("America/New_York", "2024-11-03", "01:00", "2024-11-03T05:00:00.000Z")]
    [InlineData("America/New_York", "2024-11-03", "01:30", "2024-11-03T05:30:00.000Z")]
    [InlineData("America/New_York", "2024-11-03", "02:00", "2024-11-03T07:00:00.000Z")]
    [InlineData("Europe/Helsinki", "2024-03-31", "02:59", "2024-03-31T00:59:00.000Z")]
    [InlineData("Europe/Helsinki", "2024-03-31", "03:00", "2024-03-31T01:00:00.000Z")]
    [InlineData("Europe/Helsinki", "2024-03-31", "03:30", "2024-03-31T01:30:00.000Z")]
    [InlineData("Europe/Helsinki", "2024-03-31", "04:00", "2024-03-31T01:00:00.000Z")]
    [InlineData("Europe/Helsinki", "2024-10-27", "02:59", "2024-10-26T23:59:00.000Z")]
    [InlineData("Europe/Helsinki", "2024-10-27", "03:00", "2024-10-27T00:00:00.000Z")]
    [InlineData("Europe/Helsinki", "2024-10-27", "03:30", "2024-10-27T00:30:00.000Z")]
    [InlineData("Europe/Helsinki", "2024-10-27", "04:00", "2024-10-27T02:00:00.000Z")]
    public void ALocalTimeAtAChangeOfClocksHasTheOffsetBeforeIt(string timeZone, string date, string time, string instant)
    {
        foreach (var localized in new[] { true, false })
        {
            NewEngine(timeZone, localized).Evaluate($$"""
                (([year, month, day], [hour, minute]) => {
                    const set = new Date(year, month - 1, day, 12);
                    set.setHours(hour, minute);
                    return [
                        new Date(year, month - 1, day, hour, minute),
                        Date.parse("{{date}}T{{time}}:00"),
                        set,
                        Temporal.PlainDateTime.from("{{date}}T{{time}}").toZonedDateTime(Temporal.Now.timeZoneId()).epochMilliseconds,
                    ].map(value => new Date(value).toISOString()).join();
                })("{{date}}".split("-").map(Number), "{{time}}".split(":").map(Number))
                """).AsString().Should().Be($"{instant},{instant},{instant},{instant}", localized ? "with the package" : "without the package");
        }
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-date.prototype.gettimezoneoffset is a division, so the seconds of Helsinki's local mean time,
    /// 1:39:49, are a fraction of a minute.
    /// </summary>
    [Fact]
    public void TheTimezoneOffsetKeepsItsSeconds()
    {
        var engine = NewEngine("Europe/Helsinki");

        engine.Evaluate("new Date(1899, 11, 1).getTimezoneOffset()").AsNumber().Should().Be(-5989 / 60d);
        engine.Evaluate("(date => date - date.getTimezoneOffset() * 60000 === Date.UTC(1899, 11, 1))(new Date(1899, 11, 1))").AsBoolean().Should().BeTrue();
    }

    /// <summary>
    /// https://tc39.es/proposal-temporal/#sec-temporal-disambiguatepossibleepochnanoseconds refuses an instant past the last one,
    /// also for a local time that a change of clocks would skip.
    /// </summary>
    [Theory]
    [InlineData("compatible")]
    [InlineData("earlier")]
    [InlineData("later")]
    [InlineData("reject")]
    public void ASkippedTimePastTheLastInstantIsARangeError(string disambiguation)
    {
        var engine = NewEngine("Asia/Tokyo");

        engine.Invoking(e => e.Evaluate($"Temporal.ZonedDateTime.from('+275760-10-05T02:30[Australia/Sydney]', {{ disambiguation: '{disambiguation}' }})"))
            .Should().Throw<JavaScriptException>().Which.Error.AsObject().Get("name").AsString().Should().Be("RangeError");
    }

    /// <summary>A local time that a change of clocks skips, and one that it repeats.</summary>
    [Theory]
    [InlineData("2025-03-30T01:30", "earlier", "2025-03-30T00:30:00+00:00[Europe/London]")]
    [InlineData("2025-03-30T01:30", "later", "2025-03-30T02:30:00+01:00[Europe/London]")]
    [InlineData("1945-07-15T02:30", "earlier", "1945-07-15T02:30:00+02:00[Europe/London]")]
    [InlineData("1945-07-15T02:30", "later", "1945-07-15T02:30:00+01:00[Europe/London]")]
    public void TemporalDisambiguatesALocalTime(string local, string disambiguation, string expected)
        => NewEngine("Asia/Tokyo").Evaluate($"Temporal.PlainDateTime.from('{local}').toZonedDateTime('Europe/London', {{ disambiguation: '{disambiguation}' }}).toString()")
            .AsString().Should().Be(expected);

    /// <summary>
    /// The changes of clocks around an instant, also far away, where a zone repeats its last rule or had its last change long ago.
    /// </summary>
    [Theory]
    [InlineData("2025-01-01[Europe/London]", "2025-03-30T02:00:00+01:00[Europe/London]", "2024-10-27T01:00:00+00:00[Europe/London]")]
    [InlineData("1968-06-01[Europe/London]", "1971-10-31T02:00:00+00:00[Europe/London]", "1968-02-18T03:00:00+01:00[Europe/London]")]
    [InlineData("1800-01-01[Europe/London]", "1847-12-01T00:01:15+00:00[Europe/London]", null)]
    [InlineData("+012026-01-01[Europe/London]", "+012026-03-29T02:00:00+01:00[Europe/London]", "+012025-10-26T01:00:00+00:00[Europe/London]")]
    [InlineData("+275760-09-13T01:00[Europe/London]", null, "+275760-03-30T02:00:00+01:00[Europe/London]")]
    [InlineData("+012026-01-01[Asia/Tokyo]", null, "1951-09-09T00:00:00+09:00[Asia/Tokyo]")]
    public void AZoneHasItsTransitions(string dateTime, string? next, string? previous)
    {
        var engine = NewEngine("Asia/Tokyo");
        engine.SetValue("dateTime", dateTime);

        engine.Evaluate("['next', 'previous'].map(direction => String(Temporal.ZonedDateTime.from(dateTime).getTimeZoneTransition(direction))).join(' ')")
            .AsString().Should().Be($"{next ?? "null"} {previous ?? "null"}");
    }

    /// <summary>
    /// The last instants <c>Date</c> and <c>Temporal</c> have are 270,000 years away, where a zone still has its last rule, and
    /// long before 1847 London has its local mean time.
    /// </summary>
    [Theory]
    [InlineData("8640000000000000", "1:0:0", 3600)]
    [InlineData("Date.UTC(12026, 6, 1)", "1:0:0", 3600)]
    [InlineData("Date.UTC(12026, 0, 1)", "0:0:0", 0)]
    [InlineData("Date.UTC(-12026, 0, 1)", "23:58:45", -75)]
    [InlineData("-8640000000000000", "23:58:45", -75)]
    public void AnInstantFarAwayHasAnOffset(string epochMilliseconds, string time, int seconds)
    {
        var engine = NewEngine("Europe/London");

        engine.Evaluate($"(date => [date.getHours(), date.getMinutes(), date.getSeconds()].join(':'))(new Date({epochMilliseconds}))").AsString().Should().Be(time);
        engine.Evaluate($"Temporal.Instant.fromEpochMilliseconds({epochMilliseconds}).toZonedDateTimeISO('Europe/London').offsetNanoseconds").AsNumber().Should().Be(seconds * 1e9);
    }

    // tzdb 2026d restores these POSIX-compatible Zones, whose pre-standard-time
    // histories differ from the cities they were linked to in tzdb 2026b/c.
    // https://data.iana.org/time-zones/tzdb-2026d/NEWS
    // TimeZoneEquals compares primary identifiers, not the offset at one instant:
    // https://tc39.es/proposal-temporal/#sec-temporal-timezoneequals
    [Theory]
    [InlineData("CST6CDT", "America/Chicago", "-06:00", "-05:50:36")]
    [InlineData("EST5EDT", "America/New_York", "-05:00", "-04:56:02")]
    [InlineData("MST7MDT", "America/Denver", "-07:00", "-06:59:56")]
    [InlineData("PST8PDT", "America/Los_Angeles", "-08:00", "-07:52:58")]
    public void PosixZonesHaveDistinctIdentitiesAndHistories(string posixZone, string cityZone, string posixOffset, string cityOffset)
    {
        var engine = NewEngine("Asia/Tokyo");
        engine.SetValue("posixZone", posixZone);
        engine.SetValue("cityZone", cityZone);
        engine.Execute("""
            const posix = new Temporal.ZonedDateTime(0n, posixZone);
            const city = new Temporal.ZonedDateTime(0n, cityZone);
            const historicalInstant = Temporal.Instant.from('1880-01-01T00:00:00Z');
            """);

        engine.Evaluate("posix.timeZoneId").AsString().Should().Be(posixZone);
        engine.Evaluate("posix.offset === city.offset").AsBoolean().Should().BeTrue();
        engine.Evaluate("posix.equals(city)").AsBoolean().Should().BeFalse();
        engine.Evaluate("city.equals(posix)").AsBoolean().Should().BeFalse();
        engine.Evaluate("historicalInstant.toZonedDateTimeISO(posixZone).offset").AsString().Should().Be(posixOffset);
        engine.Evaluate("historicalInstant.toZonedDateTimeISO(cityZone).offset").AsString().Should().Be(cityOffset);
    }

    [Theory]
    [InlineData("US/Central", "America/Chicago")]
    [InlineData("US/Eastern", "America/New_York")]
    [InlineData("US/Mountain", "America/Denver")]
    [InlineData("US/Pacific", "America/Los_Angeles")]
    public void LinksStillCompareEqualToTheirPrimaryZones(string link, string zone)
    {
        var engine = NewEngine("Asia/Tokyo");
        engine.SetValue("link", link);
        engine.SetValue("zone", zone);
        engine.Evaluate("""
            const instant = Temporal.Instant.from('1880-01-01T00:00:00Z');
            const linked = instant.toZonedDateTimeISO(link);
            const primary = instant.toZonedDateTimeISO(zone);
            linked.timeZoneId === link && linked.equals(primary) &&
                primary.equals(linked) && linked.offset === primary.offset;
            """).AsBoolean().Should().BeTrue();
    }

    /// <summary>
    /// The names stay Jint's, so script sees the same list and the same spelling with and without the package.
    /// </summary>
    [Fact]
    public void TheNamesOfTheZonesAreTheSame()
    {
        const string Names = "Intl.supportedValuesOf('timeZone').join()";
        const string Resolved = """
            ["asia/calcutta", "Etc/GMT+5", "gmt", "Europe/Kiev", "US/Eastern"]
                .map(timeZone => new Intl.DateTimeFormat("en", { timeZone }).resolvedOptions().timeZone).join()
            """;
        var localized = NewEngine("Asia/Tokyo");
        var plain = NewEngine("Asia/Tokyo", localized: false);

        localized.Evaluate(Names).AsString().Should().Be(plain.Evaluate(Names).AsString());
        localized.Evaluate(Resolved).AsString().Should().Be(plain.Evaluate(Resolved).AsString());
        localized.Evaluate("Temporal.Now.timeZoneId()").AsString().Should().Be("Asia/Tokyo");
        localized.Evaluate("Intl.supportedValuesOf('timeZone').filter(timeZone => { try { Temporal.Now.zonedDateTimeISO(timeZone); } catch { return true; } }).join()")
            .AsString().Should().BeEmpty("each name has a zone");
    }

    private sealed class ThreeHoursEast() : DefaultTimeSystem(TimeZoneInfo.Utc, CultureInfo.InvariantCulture)
    {
        public override TimeSpan GetUtcOffset(long epochMilliseconds) => TimeSpan.FromHours(3);
    }

    private sealed class EveryZoneIsUtc : DefaultTimeZoneProvider
    {
        public override long GetOffsetNanosecondsFor(string timeZoneId, BigInteger epochNanoseconds) => 0;
    }
}
