// Generated from CLDR 48.2 (https://github.com/unicode-org/cldr/releases/tag/release-48-2) by tools/cldr-dates;
// do not edit. The locale data is cldr-json 48.2.0's, which resolves each locale's inheritance itself:
//   cldr-dates-full-48.2.0.tgz, npm integrity sha512-zMrKvjMO414HDftLr6vKH1fNQHakFNe+F1h4S0eg+zmL4WRi9pI41fxB3UrTJDY42MEM87jCuAw/qlqCgYKcAQ==
//   cldr-core-48.2.0.tgz, npm integrity sha512-zfmLothncSwfv2jlevoSrgI2VGgH8SDGHXst6jUEotHA8nq9Igeg9jzdJDFtBso9pgJuG89DK16TzrmZDdo2Bg==
// and the parent locales are common/supplemental/supplementalData.xml at release-48-2, SHA-256 cd2af39aef82fdbfba4d591c87548203350538ad2318486d104b3b38b8d62f1a.
// DateTimePatterns.bin carries, for each of the 766 locales cldr-json has, the Gregorian calendar's availableFormats
// (without the skeletons with a quarter or week field and the -count- and -alt- variants), dateTimeFormats and their atTime
// variants, dateFormats, timeFormats, appendItems with the field display names they use, the month, weekday, era,
// am/pm and flexible day-period names, the intervalFormats with their fallback, and the day period rules of
// cldr-core's supplemental/dayPeriods.json as ICU looks them up for the locale. Every locale but the root stores only
// what differs from its CLDR parent, and the records are deflated one block per language (323 blocks).
// tools/cldr-dates/README.md describes the layout.
//   Jint/Native/Intl/Data/English/DateTimePatterns.bin, English and the root: 10110 bytes, SHA-256 3800af7371fc1f5cf15eb4369af894868df2e15c505e4b93641feb711cb5d3f2
//   inflated content: 39970 bytes, SHA-256 4026e7a97689bf5a21ae5125470ef421f591052ea22c35dd101e3caf27425ace
//   Jint.Localization/Data/DateTimePatterns.bin, the other languages: 214592 bytes, SHA-256 8fbd89d07e59043d70e5063c2b893246d8d4501d1efc6ef77e16402829f04ad3
//   inflated content: 744938 bytes, SHA-256 8729bcdd6c84ec0deeaef52a528eb4560deebe486ccf5edf830c54ef68b99268
// Unicode License v3 (CREDITS.txt). The data is CLDR's own: update it from a later release, not entry by entry.

namespace Jint.Native.Intl.Data;

internal sealed partial class DateTimePatternData
{
    internal const string CldrVersion = "48.2";
    internal const int LocaleCount = 766;
    internal const int SlotCount = 207;

    /// <summary>
    /// The SHA-256 of the inflated index followed by every inflated block in order, which does not depend on the
    /// deflate encoder that wrote the resource. This is the one with English, in Jint.
    /// </summary>
    internal const string EnglishPayloadSha256 = "4026e7a97689bf5a21ae5125470ef421f591052ea22c35dd101e3caf27425ace";

    /// <summary>
    /// The same for the resource with the other languages, in Jint.Localization.
    /// </summary>
    internal const string OtherLanguagesPayloadSha256 = "8729bcdd6c84ec0deeaef52a528eb4560deebe486ccf5edf830c54ef68b99268";
}
