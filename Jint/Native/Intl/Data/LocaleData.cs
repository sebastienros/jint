namespace Jint.Native.Intl.Data;

/// <summary>
/// CLDR's aliases for Unicode extension values (<c>ca-islamicc</c> is <c>islamic-civil</c>), which
/// https://tc39.es/ecma402/#sec-canonicalizeunicodelocaleid replaces; the data is in LocaleData.Data.cs. The language,
/// territory, script and variant aliases are <see cref="LocaleAliasData"/>'s.
/// </summary>
internal static partial class LocaleData
{
    /// <summary>
    /// Unicode extension value mappings, keyed by extension key (e.g., "ca", "tz").
    /// </summary>
    public static Dictionary<string, Dictionary<string, string>> UnicodeMappings => _unicodeMappings;
}
