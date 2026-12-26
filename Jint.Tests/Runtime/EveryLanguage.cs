#nullable enable

using Jint.Native.Intl;
using Jint.Native.Intl.Data;

namespace Jint.Tests.Runtime;

/// <summary>
/// CLDR's texts in every language, those of the others than English from <c>Jint.Localization</c>: for a test of such a language.
/// A plain <c>new Engine()</c> writes every locale in English.
/// </summary>
internal static class EveryLanguage
{
    internal static ICldrProvider Provider { get; } = new Options().UseLocalization().Intl.CldrProvider;

    internal static CldrDataSet Data => ((DefaultCldrProvider) Provider).LocaleData;

    /// <summary>An engine that writes every language; <paramref name="configure"/> runs last.</summary>
    internal static Engine NewEngine(Action<Options>? configure = null) => new(options =>
    {
        options.UseLocalization();
        configure?.Invoke(options);
    });

    /// <summary>A resource of <c>tools/cldr-dates</c> with the values of the languages other than English.</summary>
    internal static Stream OpenResource(string fileName) => typeof(LocalizationExtensions).Assembly.GetManifestResourceStream("Jint.Localization.Data." + fileName)!;

    /// <summary>Whether Jint has the values of <paramref name="language"/>, so that the package leaves its block empty.</summary>
    internal static bool IsEnglish(string language) => language is "en" or DateTimePatternData.Root;

    /// <summary>The same resource with the values of English and the root.</summary>
    internal static Stream OpenEnglishResource(string fileName) => typeof(Engine).Assembly.GetManifestResourceStream("Jint.Native.Intl.Data.English." + fileName)!;
}
