using System.Globalization;
using Jint;
using Jint.Native.Intl;

namespace Documentation.Samples;

public static class LocalizationSamples
{
    public static string Use()
    {
        #region docs:localization-use

        var engine = new Engine(options =>
        {
            options.UseLocalization();
            options.Culture = CultureInfo.GetCultureInfo("de-DE");
            options.TimeZone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");
        });

        string text = engine.Evaluate("new Date(0).toLocaleString()").AsString(); // 1.1.1970, 01:00:00

        #endregion

        return text;
    }

    public static Engine Provider()
    {
        #region docs:localization-provider

        var engine = new Engine(options =>
        {
            options.UseLocalization();
            options.Intl.CldrProvider = new CreditNames(options.Intl.CldrProvider);
        });

        #endregion

        return engine;
    }

    #region docs:localization-provider-class

    sealed class CreditNames(ICldrProvider localeData) : DefaultCldrProvider(localeData)
    {
        public override string? GetCurrencyDisplayName(string locale, string code)
            => code == "XCR" ? "Credits" : base.GetCurrencyDisplayName(locale, code);
    }

    #endregion
}
