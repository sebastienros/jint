#nullable enable

using Jint.Native.Intl;

namespace Jint.Tests.Runtime;

/// <summary>
/// <c>Intl.Locale.prototype.getNumberingSystems</c>, https://tc39.es/ecma402/#sec-numberingsystemsoflocale:
/// the numbering system a formatter defaults to in the locale, then CLDR's native one where that is another. It used to
/// answer <c>latn</c> for every locale that named no system itself.
/// </summary>
public class IntlLocaleNumberingSystemsTests
{
    private static string NumberingSystems(Engine engine, string tag)
        => engine.Evaluate($"new Intl.Locale('{tag}').getNumberingSystems().join()").AsString();

    [Theory]
    [InlineData("en", "latn")]
    [InlineData("ar", "latn,arab")]
    [InlineData("ar-SA", "arab")]
    [InlineData("hi", "latn,deva")]
    [InlineData("hi-IN", "latn,deva")]
    [InlineData("ne", "deva")]
    [InlineData("fa", "arabext")]
    [InlineData("th-TH", "latn,thai")]
    [InlineData("zh-TW", "latn,hanidec")]
    [InlineData("ar-u-nu-beng", "beng")]
    [InlineData("ar-u-ca-gregory", "latn,arab")]
    // A formatter has no locale for these, so nothing is read off the region or an unknown language.
    [InlineData("und-BD", "latn")]
    [InlineData("und-SA", "latn")]
    [InlineData("xx", "latn")]
    public void TheDefaultComesFirstAndTheNativeOneAfterIt(string tag, string expected)
    {
        NumberingSystems(EveryLanguage.NewEngine(), tag).Should().Be(expected);
    }

    [Theory]
    [InlineData("ar")]
    [InlineData("ar-SA")]
    [InlineData("hi")]
    [InlineData("ne")]
    public void TheFirstOneIsTheOneNumberFormatDefaultsTo(string tag)
    {
        var engine = EveryLanguage.NewEngine();

        engine.Evaluate($"new Intl.Locale('{tag}').getNumberingSystems()[0] === new Intl.NumberFormat('{tag}').resolvedOptions().numberingSystem")
            .AsBoolean().Should().BeTrue();
    }

    /// <summary>
    /// The default is the CLDR provider's to answer, and a native system the provider has no digits for is one no
    /// formatter of the engine can write.
    /// </summary>
    [Fact]
    public void AHostProviderMovesTheDefaultAndCanLeaveTheNativeOneOut()
    {
        NumberingSystems(new Engine(options => options.Intl.CldrProvider = new DefaultsToThai()), "ar").Should().Be("thai,arab");
        NumberingSystems(new Engine(options => options.Intl.CldrProvider = new HasNoArabicDigits()), "ar").Should().Be("latn");
    }

    private sealed class DefaultsToThai() : DefaultCldrProvider(EveryLanguage.Provider)
    {
        public override string? GetDefaultNumberingSystem(string locale) => "thai";
    }

    private sealed class HasNoArabicDigits() : DefaultCldrProvider(EveryLanguage.Provider)
    {
        public override string? GetNumberingSystemDigits(string numberingSystem)
            => numberingSystem == "arab" ? null : base.GetNumberingSystemDigits(numberingSystem);
    }
}
