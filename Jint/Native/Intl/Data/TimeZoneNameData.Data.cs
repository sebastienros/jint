// Generated from CLDR 48.2 (https://github.com/unicode-org/cldr/releases/tag/release-48-2) by tools/cldr-dates;
// do not edit. The data is cldr-json 48.2.0's, which resolves each locale's inheritance itself:
//   cldr-dates-full-48.2.0.tgz (timeZoneNames.json), npm integrity sha512-zMrKvjMO414HDftLr6vKH1fNQHakFNe+F1h4S0eg+zmL4WRi9pI41fxB3UrTJDY42MEM87jCuAw/qlqCgYKcAQ==
//   cldr-localenames-full-48.2.0.tgz (territories.json), npm integrity sha512-4o0paYDz0UXhfhChAVFkmVl2CP0YTSEqE6WrC0fNafaSC5u5DAXphxH3SZ1Ujczarikr8DToKZfiok6EqWLdNQ==
// TimeZoneNames.bin carries, for each of the 766 locales cldr-json has, 1399 slots: the offset and region formats and
// each metazone's and each named zone's long and short names, and English's exemplar cities and countries a zone's
// generic location names. Which zones and countries are named is MetaZoneData.Data.cs's.
// Every locale but the root stores only what differs from its CLDR parent, in DateTimePatterns.bin's language blocks
// (323). tools/cldr-dates/README.md describes the layout.
//   Jint/Native/Intl/Data/English/TimeZoneNames.bin, English and the root: 16310 bytes, SHA-256 d1e83b3fb052d8acb10f888d6b809762126d8dfa4ddd6ae15bb0903deefb7500
//   inflated content: 73983 bytes, SHA-256 14bccdad2321edc0bd58a888e628274b94ac9f69cc014893fd96015059704d14
//   Jint.Localization/Data/TimeZoneNames.bin, the other languages: 358826 bytes, SHA-256 65a9a267567e2076ed4ab8f4bf4d47339556b526d73b412d8be0037cfb4325ef
//   inflated content: 1761096 bytes, SHA-256 dd59531d2942bf0d60266c47096c5e03108328d18d33deed23b68d29b1070c11
// Unicode License v3 (CREDITS.txt). The data is CLDR's own: update it from a later release, not entry by entry.

namespace Jint.Native.Intl.Data;

internal sealed partial class TimeZoneNameData
{
    internal const string CldrVersion = "48.2";
    internal const int LocaleCount = 766;
    internal const int SlotCount = 1399;

    /// <summary>
    /// The SHA-256 of the inflated index followed by every inflated block in order, which does not depend on the
    /// deflate encoder that wrote the resource. This is the one with English, in Jint.
    /// </summary>
    internal const string EnglishPayloadSha256 = "14bccdad2321edc0bd58a888e628274b94ac9f69cc014893fd96015059704d14";

    /// <summary>
    /// The same for the resource with the other languages, in Jint.Localization.
    /// </summary>
    internal const string OtherLanguagesPayloadSha256 = "dd59531d2942bf0d60266c47096c5e03108328d18d33deed23b68d29b1070c11";
}
