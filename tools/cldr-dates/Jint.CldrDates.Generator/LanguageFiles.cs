namespace Jint.CldrDates.Generator;

/// <summary>
/// The two files of one resource: <paramref name="English"/> with English and the root, which <c>Jint</c> carries, and
/// <paramref name="OtherLanguages"/>, which the <c>Jint.Localization</c> package carries. Both name every locale and its parent, and
/// each language has its values in one of them.
/// </summary>
internal sealed record LanguageFiles(PatternFileResult English, PatternFileResult OtherLanguages)
{
    /// <summary>
    /// Writes both files and has them verified.
    /// </summary>
    /// <param name="write">Writes the file of the languages it is given.</param>
    /// <param name="verifyRoundTrip">Requires the two files to decode to what was written.</param>
    internal static LanguageFiles Write(Func<Func<string, bool>, PatternFileResult> write, Action<byte[][]> verifyRoundTrip)
    {
        var english = write(IsEnglish);
        var otherLanguages = write(static language => !IsEnglish(language));
        verifyRoundTrip([english.Bytes, otherLanguages.Bytes]);
        return new LanguageFiles(english, otherLanguages);
    }

    /// <summary>Whether <paramref name="language"/> is one Jint itself carries the values of: English, and the root below it.</summary>
    internal static bool IsEnglish(string language) => language is "en" or ParentLocales.Root;
}
