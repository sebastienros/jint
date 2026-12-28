#nullable enable

using Jint.Native.Temporal;

namespace Jint.Tests.Runtime;

/// <summary>
/// <c>Intl.Locale.prototype.getTimeZones</c>, https://tc39.es/ecma402/#sec-timezonesoflocale: the zones of the tag's own
/// region, sorted. It used to answer one zone for each of ten countries and none for the others (sebastienros/jint#5188).
/// The expected values are Node 26's.
/// </summary>
public class IntlLocaleTimeZonesTests
{
    private static string Evaluate(Engine engine, string tag)
        => engine.Evaluate($$"""
            (() => {
              const zones = new Intl.Locale('{{tag}}').getTimeZones();
              return zones === undefined ? 'undefined' : [zones.length, ...zones.slice(0, 2)].join();
            })()
            """).AsString();

    [Theory]
    [InlineData("en-US", "29,America/Adak,America/Anchorage")]
    [InlineData("en-AU", "12,Antarctica/Macquarie,Australia/Adelaide")]
    [InlineData("ko-KR", "1,Asia/Seoul")]
    [InlineData("es-ES", "3,Africa/Ceuta,Atlantic/Canary")]
    [InlineData("de-DE", "2,Europe/Berlin,Europe/Busingen")]
    [InlineData("zh-CN", "2,Asia/Shanghai,Asia/Urumqi")]
    [InlineData("pt-BR", "16,America/Araguaina,America/Bahia")]
    [InlineData("ru-RU", "26,Asia/Anadyr,Asia/Barnaul")]
    [InlineData("en-AQ", "10,Antarctica/Casey,Antarctica/Davis")]
    [InlineData("zh-Hans-TW", "1,Asia/Taipei")]
    // Zones that tzdata links to another country's.
    [InlineData("nl-NL", "1,Europe/Amsterdam")]
    [InlineData("is-IS", "1,Atlantic/Reykjavik")]
    // A region is canonical in the tag: UK is GB.
    [InlineData("en-UK", "1,Europe/London")]
    // Regions with no zone.
    [InlineData("es-419", "0")]
    [InlineData("sq-XK", "0")]
    [InlineData("en-ZZ", "0")]
    // Only the region subtag counts: no likely region, no -u-rg- and no -u-sd-.
    [InlineData("en", "undefined")]
    [InlineData("en-u-rg-uszzzz", "undefined")]
    [InlineData("en-u-sd-usca", "undefined")]
    [InlineData("en-GB-u-rg-uszzzz", "1,Europe/London")]
    public void ListsTheZonesOfTheRegion(string tag, string expected)
    {
        // Which zones resolve depends on the system, so the provider answers for every one.
        Evaluate(new Engine(options => options.Temporal.TimeZoneProvider = new ResolvesEveryZone()), tag).Should().Be(expected);
    }

    /// <summary>
    /// Every zone with a country is listed for one, and only as <c>Intl.supportedValuesOf</c> lists it, on every system.
    /// </summary>
    [Fact]
    public void TheRegionsTogetherHaveTheSupportedZones()
    {
        new Engine().Evaluate("""
            const letters = [...'ABCDEFGHIJKLMNOPQRSTUVWXYZ'];
            const supported = new Set(Intl.supportedValuesOf('timeZone'));
            const listed = new Set();
            const faults = [];
            for (const region of letters.flatMap(a => letters.map(b => a + b))) {
              const zones = new Intl.Locale('und-' + region).getTimeZones();
              if (!zones.every((zone, i) => i === 0 || zones[i - 1] < zone)) faults.push(region + ' is not sorted');
              zones.forEach(zone => listed.add(zone));
            }
            faults.push(...listed.difference(supported));
            // Etc/GMT+5, UTC and EST5EDT are in no country.
            faults.push(...[...supported.difference(listed)].filter(zone => zone.includes('/') && !zone.startsWith('Etc/')));
            faults.join();
            """).AsString().Should().BeEmpty();
    }

    [Fact]
    public void AProviderThatMergesZonesNamesTheOneItMergedInto()
    {
        Evaluate(new Engine(options => options.Temporal.TimeZoneProvider = new MergesAmsterdamAndBusingen()), "nl-NL").Should().Be("1,Europe/Brussels");
        Evaluate(new Engine(options => options.Temporal.TimeZoneProvider = new MergesAmsterdamAndBusingen()), "de-DE").Should().Be("1,Europe/Berlin");
    }

    [Fact]
    public void AZoneTheProviderCannotResolveIsLeftOut()
    {
        Evaluate(new Engine(options => options.Temporal.TimeZoneProvider = new KnowsNoCeuta()), "es-ES").Should().Be("2,Atlantic/Canary,Europe/Madrid");
    }

    private class ResolvesEveryZone : DefaultTimeZoneProvider
    {
        public override bool IsValidTimeZone(string timeZoneId) => true;
    }

    private sealed class KnowsNoCeuta : ResolvesEveryZone
    {
        public override bool IsValidTimeZone(string timeZoneId) => !string.Equals(timeZoneId, "Africa/Ceuta", StringComparison.Ordinal);
    }

    private sealed class MergesAmsterdamAndBusingen : ResolvesEveryZone
    {
        public override string? GetPrimaryTimeZoneIdentifier(string timeZoneId) => timeZoneId switch
        {
            "Europe/Amsterdam" => "Europe/Brussels",
            "Europe/Busingen" => "Europe/Berlin",
            _ => base.GetPrimaryTimeZoneIdentifier(timeZoneId),
        };
    }
}
