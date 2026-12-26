#nullable enable

using Jint.Native.Intl;

namespace Jint.Tests.Runtime;

public class IntlRelativeTimeFormatTests
{
    private static string Evaluate(string script, ICldrProvider? provider = null)
        => new Engine(options => options.Intl.CldrProvider = provider ?? DefaultCldrProvider.Instance).Evaluate(script).AsString();

    /// <summary>
    /// https://tc39.es/ecma402/#sec-PartitionRelativeTimePattern looks a phrase up by ToString(value), so only a whole number
    /// has one. The value was rounded first, and 1.4 days became "tomorrow".
    /// </summary>
    [Theory]
    [InlineData("1.4", "in 1.4 days")]
    [InlineData("-1.4", "1.4 days ago")]
    [InlineData("0.6", "in 0.6 days")]
    [InlineData("0.4", "in 0.4 days")]
    [InlineData("-0.4", "0.4 days ago")]
    [InlineData("1", "tomorrow")]
    [InlineData("-1", "yesterday")]
    [InlineData("0", "today")]
    [InlineData("-0", "today")]
    [InlineData("2", "in 2 days")]
    [InlineData("4294967297", "in 4,294,967,297 days")]
    public void OnlyAWholeNumberHasAPhrase(string value, string expected)
    {
        Evaluate($"new Intl.RelativeTimeFormat('en', {{ numeric: 'auto' }}).format({value}, 'day')").Should().Be(expected);
        Evaluate($"new Intl.RelativeTimeFormat('en', {{ numeric: 'auto' }}).formatToParts({value}, 'day').map(p => p.value).join('')").Should().Be(expected);
    }

    /// <summary>
    /// https://tc39.es/ecma402/#sec-InitializeRelativeTimeFormat gives its NumberFormat the numbering system it resolved, so
    /// the digits are those of the system it reports: the option's, then the tag's, then the locale's own.
    /// </summary>
    [Theory]
    [InlineData("ar-EG", "{ numberingSystem: 'latn' }", "latn 3")]
    [InlineData("ar-EG", "{ numberingSystem: 'deva' }", "deva \u0969")]
    [InlineData("ar-EG", "{}", "arab \u0663")]
    [InlineData("ar-EG", "{ numberingSystem: 'unknown' }", "arab \u0663")]
    [InlineData("ar-EG-u-nu-latn", "{}", "latn 3")]
    [InlineData("ar-EG-u-nu-deva", "{ numberingSystem: 'latn' }", "latn 3")]
    [InlineData("en", "{}", "latn 3")]
    [InlineData("en", "{ numberingSystem: 'arab' }", "arab \u0663")]
    public void TheDigitsAreThoseOfTheReportedNumberingSystem(string locale, string options, string expected)
    {
        Evaluate(
            $$"""
            var formatter = new Intl.RelativeTimeFormat('{{locale}}', {{options}});
            formatter.resolvedOptions().numberingSystem + ' ' + formatter.format(3, 'day').replace(/[^\p{Nd}]/gu, '');
            """,
            new ArabicDigitsProvider()).Should().Be(expected);
    }

    /// <summary>Only the number is written in the numbering system: the full stop of an abbreviation is no decimal separator.</summary>
    [Fact]
    public void TheTextAroundTheNumberIsNotANumber()
    {
        Evaluate("new Intl.RelativeTimeFormat('ar-EG', { style: 'short' }).format(2.5, 'hour')", new ArabicDigitsProvider())
            .Should().Be("in \u0662\u066b\u0665 hr.");
    }

    private sealed class ArabicDigitsProvider : DelegatingCldrProvider
    {
        public override string? GetDefaultNumberingSystem(string locale) => locale.StartsWith("ar-EG", StringComparison.Ordinal) ? "arab" : null;
    }
}
