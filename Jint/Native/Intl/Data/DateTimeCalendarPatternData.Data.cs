// Generated from CLDR 48.2 (https://github.com/unicode-org/cldr/releases/tag/release-48-2) by tools/cldr-dates;
// do not edit. The calendar data is cldr-json 48.2.0's, which resolves each locale's inheritance itself:
//   cldr-cal-buddhist-full-48.2.0.tgz, npm integrity sha512-bdc08W3e/uGGypQYUCNIrM2TldixnIQpW0Ybr2ynxQkojmqgkPk9f6FpOR370eblCMTO57SEgSx59ZXYaBE/og==
//   cldr-cal-japanese-full-48.2.0.tgz, npm integrity sha512-9qmtZGuiulBpFO7TZsujRZcgswEmeaxLuzEZwH5G2mlc7AOga6ra0TkjLrYBH4TWxaPKlymT9FJsTOYxAz99Zg==
//   cldr-cal-roc-full-48.2.0.tgz, npm integrity sha512-olySft80D0auJfNSn+qVYqh3Oq4FVO2Fe+1uRQkcz2TXEzfRyqIPf9M1paGsQARkrB6t2pclRoOHtXHFBZFgtg==
//   cldr-cal-hebrew-full-48.2.0.tgz, npm integrity sha512-9Aubz8V76RsZwNFKsFCN6wIubV9gLJ0EGKIvROdfPgt7ip50KuhVz3AYlDiZZKbac8pV3L/AcA3zFP6h4IrNPA==
//   cldr-cal-persian-full-48.2.0.tgz, npm integrity sha512-U3p2xvA1aDgcinhWgM+P3aQtsAV4S2nb1fjcutcS71FID1IjhqfVet54QNjAw6HrSjy+y0QP60KCiwUA7u9EnQ==
//   cldr-cal-indian-full-48.2.0.tgz, npm integrity sha512-nNDa0YRmDQQLDpnNp2mKTUBhQkmovOWiZIb1i1DpOlZ0IovJ0ZR6gFrc7VkF9CYyWqgEEZlE4jkjiGyaai/2Dw==
//   cldr-cal-coptic-full-48.2.0.tgz, npm integrity sha512-7M5D01WMan8VyISCdZmqMDpjUmaYM/7W7Vry4M5SNejZn5F3RfTxSx67XFtHT8gqPgy6t2TUIypCcKFEsJsm2Q==
//   cldr-cal-ethiopic-full-48.2.0.tgz, npm integrity sha512-u/zKRom3PAk2LIk3o/iS30dgg8EHsYhVlbYY6uWq3JtWz6y8tGBO6gR3CVjPmVneoS7PRrB9GE5HIk+x8yM1Lw==
//   cldr-cal-islamic-full-48.2.0.tgz, npm integrity sha512-iMu/LMaU/hN8u7RiD9toZD7UkhaeeqCwWta56RJRENpvS10VWEzYXvOOfcqrJUPzs2PsN4KqYX/9plouOrsVqA==
//   cldr-cal-chinese-full-48.2.0.tgz, npm integrity sha512-sGKamCWxdYLx8o215sSfYkX/Nwq56nU5osVI2eLafpZlNGA0rferEGmlTg6Y2Dn+G5BSTsP6SXEIB84ktVhYhQ==
//   cldr-cal-dangi-full-48.2.0.tgz, npm integrity sha512-4UDwj+PEE9Ki1ydwoz+e9rT98LlVXwLNBzbLI1Rbi6Qn1QIUpbGBZINfbBJ5MFVocVF4/5i7Mceko2XsEt77mw==
// and the generic calendar's availableFormats, from cldr-dates-full-48.2.0.tgz, which DateTimePatternData.Data.cs pins.
// DateTimeCalendarPatterns.bin carries, for each of the 766 locales and each of 12 calendars
// (buddhist, japanese, roc, hebrew, persian, indian, coptic, ethiopic, ethiopic-amete-alem, islamic, chinese, dangi),
// the calendar's availableFormats, dateFormats, the time formats and atTime patterns ICU reads for it, appendItems, the
// month names of a calendar with months of its own, the era names, the leap-month patterns, year names and day numerals
// of the Chinese and Dangi calendars, and the intervalFormats with their fallback. Every locale but the root stores
// only what differs from its CLDR parent's, in DateTimePatterns.bin's language blocks (323). tools/cldr-dates/README.md describes
// the layout.
//   Jint/Native/Intl/Data/English/DateTimeCalendarPatterns.bin, English and the root: 11497 bytes, SHA-256 b6173d342008bac99e9b30c4f5fba1ba7d7bcb992a472593cd7dc231005aa11c
//   inflated content: 237065 bytes, SHA-256 dbdfc9e5125822b4a117fd07eeacf33698c666522ddf2e05ea05bfd5f6e8baba
//   Jint.Localization/Data/DateTimeCalendarPatterns.bin, the other languages: 188603 bytes, SHA-256 5d4975464e1363eb9858b964601f8b7fb2266c73175c8f796ced485d155d876a
//   inflated content: 3579893 bytes, SHA-256 0aa80fa8b748c07d4d962677a5f115e1eebb206375f7e840feebca17385bd1ea
// Unicode License v3 (CREDITS.txt). The data is CLDR's own: update it from a later release, not entry by entry.

namespace Jint.Native.Intl.Data;

internal sealed partial class DateTimeCalendarPatternData
{
    internal const string CldrVersion = "48.2";
    internal const int LocaleCount = 766;
    internal const int CalendarCount = 12;

    /// <summary>
    /// The SHA-256 of the inflated index followed by every inflated block in order, which does not depend on the
    /// deflate encoder that wrote the resource. This is the one with English, in Jint.
    /// </summary>
    internal const string EnglishPayloadSha256 = "dbdfc9e5125822b4a117fd07eeacf33698c666522ddf2e05ea05bfd5f6e8baba";

    /// <summary>
    /// The same for the resource with the other languages, in Jint.Localization.
    /// </summary>
    internal const string OtherLanguagesPayloadSha256 = "0aa80fa8b748c07d4d962677a5f115e1eebb206375f7e840feebca17385bd1ea";
}
