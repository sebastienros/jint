#if NET10_0_OR_GREATER

using Jint.Native.Intl;
using Jint.Tests.Test262;

namespace Jint.Tests.PublicInterface;

/// <summary>
/// The provider samples of README.md, used as a host that copied them uses them. The digits and separators of a number are
/// .NET's; the text around it is the provider's.
/// </summary>
public class HostProviderSampleTests
{
    private const string Lists = "['A', 'B', 'C', 'D']";

    [Theory]
    // French: no-break spaces, and the singular below two
    [InlineData("fr", "0", "0\u00a0jour")]
    [InlineData("fr", "1.5", "1,5\u00a0jour")]
    [InlineData("fr", "2", "2\u00a0jours")]
    [InlineData("fr", "1000000", "1000000\u00a0jours")]
    // Polish: three forms for whole numbers and one for fractions
    [InlineData("pl", "1", "1 dzień")]
    [InlineData("pl", "2", "2 dni")]
    [InlineData("pl", "5", "5 dni")]
    [InlineData("pl", "1.5", "1,5 dnia")]
    // Arabic: one and two are words, Egypt has digits of its own, and the tag can ask for others
    [InlineData("ar", "1", "يوم")]
    [InlineData("ar", "2", "يومان")]
    [InlineData("ar", "3", "3 أيام")]
    [InlineData("ar", "11", "11 يومًا")]
    [InlineData("ar", "100", "100 يوم")]
    [InlineData("ar-EG", "3", "٣ أيام")]
    [InlineData("ar-EG-u-nu-latn", "3", "3 أيام")]
    [InlineData("ja", "2", "2 日")]
    // Norwegian Bokmål has its data under "no"
    [InlineData("nb", "2", "2 døgn")]
    [InlineData("nb-NO", "1", "1 døgn")]
    public void Units(string locale, string days, string expected)
        => Evaluate($"new Intl.NumberFormat('{locale}', {{ style: 'unit', unit: 'day', unitDisplay: 'long', useGrouping: false }}).format({days})").Should().Be(expected);

    [Theory]
    [InlineData("fr", "long", "50\u00a0kilomètres par heure")]
    [InlineData("ja", "long", "時速 50 キロメートル")]
    [InlineData("pl", "short", "50 km/godz.")]
    public void CompoundUnits(string locale, string display, string expected)
        => Evaluate($"new Intl.NumberFormat('{locale}', {{ style: 'unit', unit: 'kilometer-per-hour', unitDisplay: '{display}' }}).format(50)").Should().Be(expected);

    [Theory]
    [InlineData("fr", "-2", "always", "il y a 2 jours")]
    [InlineData("fr", "-2", "auto", "avant-hier")]
    [InlineData("fr", "-1.5", "auto", "il y a 1,5 jour")]
    [InlineData("fr", "-0", "auto", "aujourd’hui")]
    [InlineData("pl", "1", "auto", "jutro")]
    [InlineData("pl", "2", "always", "za 2 dni")]
    [InlineData("pl", "-1.5", "always", "1,5 dnia temu")]
    [InlineData("ar", "-1", "always", "قبل يوم واحد")]
    [InlineData("ar", "-2", "always", "قبل يومين")]
    [InlineData("ar-EG", "-3", "always", "قبل ٣ أيام")]
    [InlineData("ar-EG-u-nu-latn", "-3", "always", "قبل 3 أيام")]
    [InlineData("ja", "-1", "auto", "昨日")]
    [InlineData("ja", "3", "auto", "3 日後")]
    [InlineData("nb", "1", "auto", "i morgen")]
    [InlineData("nb", "-3", "auto", "for 3 døgn siden")]
    public void RelativeTimes(string locale, string days, string numeric, string expected)
        => Evaluate($"new Intl.RelativeTimeFormat('{locale}', {{ numeric: '{numeric}' }}).format({days}, 'day')").Should().Be(expected);

    [Theory]
    [InlineData("fr", "conjunction", "A, B, C et D")]
    [InlineData("pl", "disjunction", "A, B, C lub D")]
    [InlineData("ar", "conjunction", "A وB وC وD")]
    [InlineData("ja", "conjunction", "A、B、C、D")]
    [InlineData("nb", "conjunction", "A, B, C og D")]
    [InlineData("he", "conjunction", "A, B, C וD")]
    public void ListsOfNames(string locale, string type, string expected)
        => Evaluate($"new Intl.ListFormat('{locale}', {{ type: '{type}' }}).format({Lists})").Should().Be(expected);

    [Theory]
    [InlineData("pl", "2 dni, 5 godzin i 1 minuta")]
    [InlineData("nb", "2 døgn, 5 timer og 1 minutt")]
    public void Durations(string locale, string expected)
        => Evaluate($"new Intl.DurationFormat('{locale}', {{ style: 'long' }}).format({{ days: 2, hours: 5, minutes: 1 }})").Should().Be(expected);

    [Theory]
    [InlineData("ar-EG", "arab")]
    [InlineData("ar-EG-u-nu-latn", "latn")]
    [InlineData("pl-u-nu-deva", "deva")]
    [InlineData("nb", "latn")]
    public void DefaultDigits(string locale, string expected)
        => MeziantouCldrProvider.Instance.GetDefaultNumberingSystem(locale).Should().Be(expected);

    [Theory]
    [InlineData("ia")]
    [InlineData("tlh")]
    [InlineData("not a tag")]
    public void ALocaleWithoutDataHasTheAnswersOfTheDefaultProvider(string locale)
    {
        var sample = MeziantouCldrProvider.Instance;
        var fallback = DefaultCldrProvider.Instance;

        sample.GetListPatterns(locale, "conjunction", "long").Should().BeEquivalentTo(fallback.GetListPatterns(locale, "conjunction", "long"));
        sample.GetRelativeTimePatterns(locale, "day", "long").Should().BeEquivalentTo(fallback.GetRelativeTimePatterns(locale, "day", "long"));
        sample.GetRelativeTimeSpecialPhrase(locale, "day", 1, past: false, "long").Should().Be(fallback.GetRelativeTimeSpecialPhrase(locale, "day", 1, past: false, "long"));
        sample.GetUnitPatterns(locale, "day", "long").Should().BeEquivalentTo(fallback.GetUnitPatterns(locale, "day", "long"));
    }

    [Fact]
    public void AUnitWithoutDataHasTheAnswerOfTheDefaultProvider()
        => MeziantouCldrProvider.Instance.GetUnitPatterns("pl", "parsec", "long")
            .Should().BeEquivalentTo(DefaultCldrProvider.Instance.GetUnitPatterns("pl", "parsec", "long"));

    [Theory]
    [InlineData("fr")]
    [InlineData("pl")]
    [InlineData("ar-u-nu-latn")]
    [InlineData("ja")]
    [InlineData("nb")]
    [InlineData("cy")]
    [InlineData("he")]
    public void ThePartsAreThoseOfTheText(string locale)
        => Evaluate($$"""
            const wrong = [];
            const join = parts => parts.map(p => p.value).join('');
            const check = (format, ...args) => {
                const text = format.format(...args), parts = join(format.formatToParts(...args));
                if (text !== parts) wrong.push(`${text} <> ${parts}`);
            };
            for (const style of ['long', 'short', 'narrow']) {
                for (const unit of ['day', 'second', 'kilometer-per-hour', 'percent', 'celsius'])
                    for (const n of [-2, -1, 0, 1, 1.5, 2, 3, 5, 11, 100, 1000000, NaN, Infinity])
                        check(new Intl.NumberFormat('{{locale}}', { style: 'unit', unit, unitDisplay: style }), n);
                for (const numeric of ['always', 'auto'])
                    for (const n of [-1000000, -2, -1, -0, 0, 1, 1.5, 2, 3, 11, 100])
                        check(new Intl.RelativeTimeFormat('{{locale}}', { style, numeric }), n, 'week');
                for (const days of [1, 2, 3, 11, 100, 1234567, -1, -2, -3])
                    check(new Intl.DurationFormat('{{locale}}', { style }), { days, hours: days });
                check(new Intl.ListFormat('{{locale}}', { style }), ['A', 'B']);
                check(new Intl.ListFormat('{{locale}}', { style }), {{Lists}});
            }
            wrong.join('\n')
            """).Should().BeEmpty();

    [Fact]
    public void SeveralEnginesShareTheProvider()
    {
        // A locale and a unit no other test asks for, so that the threads meet at the first use
        var texts = new string[16];
        Parallel.For(0, texts.Length, i => texts[i] = Evaluate("new Intl.NumberFormat('cs', { style: 'unit', unit: 'week', unitDisplay: 'long' }).format(3)"));

        texts.Should().AllBe("3 týdny");
    }

    [Theory]
    [InlineData("1970-01-01T00:00:00")]
    [InlineData("2024-02-29T12:34:56.789012345")]
    [InlineData("1900-02-28T23:59:59")]
    [InlineData("-000001-03-01T00:00:00")]
    [InlineData("+200000-12-31T23:59:59")]
    [InlineData("-200000-02-29T01:00:00")]
    public void ALocalTimeInAZoneIsTheTimeOfItsInstant(string dateTime)
        => Evaluate($"Temporal.PlainDateTime.from('{dateTime}').toZonedDateTime('Europe/Helsinki').toPlainDateTime().toString()").Should().Be(dateTime);

    private static string Evaluate(string script)
        => new Engine(options =>
        {
            options.Intl.CldrProvider = MeziantouCldrProvider.Instance;
            options.Temporal.TimeZoneProvider = NodaTimeZoneProvider.Instance;
        }).Evaluate(script).AsString();
}

#endif
