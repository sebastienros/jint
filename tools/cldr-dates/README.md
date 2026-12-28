# CLDR date and time patterns and time zone names

`Jint.CldrDates.Generator` writes [`DateTimePatterns.bin`](../../Jint/Native/Intl/Data/English/DateTimePatterns.bin),
an embedded resource with CLDR's Gregorian date and time patterns and names for every locale cldr-json carries, and
[`DateTimePatternData.Data.cs`](../../Jint/Native/Intl/Data/DateTimePatternData.Data.cs), the header that says where
it came from. [`DateTimePatternData`](../../Jint/Native/Intl/Data/DateTimePatternData.cs) reads it. It writes the other
calendars' patterns and names beside them, into
[`DateTimeCalendarPatterns.bin`](../../Jint/Native/Intl/Data/English/DateTimeCalendarPatterns.bin) and its header
[`DateTimeCalendarPatternData.Data.cs`](../../Jint/Native/Intl/Data/DateTimeCalendarPatternData.Data.cs), which
[`DateTimeCalendarPatternData`](../../Jint/Native/Intl/Data/DateTimeCalendarPatternData.cs) reads
([the other calendars](#the-other-calendars)). It is the
`[[LocaleData]]` [issue #4158](https://github.com/sebastienros/jint/issues/4158) moves `Intl.DateTimeFormat` onto:
a component bag is resolved against it by the format matcher,
[`DateTimePatternGenerator`](../../Jint/Native/Intl/DateTimePatternGenerator.cs), which resolves a `dateStyle` and
`timeStyle` too, and the ranges of both are written with their interval patterns by
[`DateTimeIntervalFormat`](../../Jint/Native/Intl/DateTimeIntervalFormat.cs); their reference models and golden tables
are under [`reference/`](#the-format-matchers-reference-model). It also writes every locale's time zone names into
[`TimeZoneNames.bin`](../../Jint/Native/Intl/Data/English/TimeZoneNames.bin) and its header
[`TimeZoneNameData.Data.cs`](../../Jint/Native/Intl/Data/TimeZoneNameData.Data.cs), which
[`TimeZoneNameData`](../../Jint/Native/Intl/Data/TimeZoneNameData.cs) reads, and CLDR's account of each zone in no
language, [`MetaZoneData.Data.cs`](../../Jint/Native/Intl/Data/MetaZoneData.Data.cs), with which
[`MetaZoneData`](../../Jint/Native/Intl/Data/MetaZoneData.cs) chooses a zone's name ([time zone names](#time-zone-names)).
It writes every locale's relative-time patterns into
[`RelativeTimePatterns.bin`](../../Jint/Native/Intl/Data/English/RelativeTimePatterns.bin) and its header
[`RelativeTimePatternData.Data.cs`](../../Jint/Native/Intl/Data/RelativeTimePatternData.Data.cs), which
[`RelativeTimePatternData`](../../Jint/Native/Intl/Data/RelativeTimePatternData.cs) reads for `Intl.RelativeTimeFormat`
([relative-time patterns](#relative-time-patterns)), and every locale's list patterns into
[`ListPatterns.bin`](../../Jint/Native/Intl/Data/English/ListPatterns.bin) and its header
[`ListPatternData.Data.cs`](../../Jint/Native/Intl/Data/ListPatternData.Data.cs), which
[`ListPatternData`](../../Jint/Native/Intl/Data/ListPatternData.cs) reads for `Intl.ListFormat`
([list patterns](#list-patterns)). Every locale's unit patterns go into
[`UnitPatterns.bin`](../../Jint/Native/Intl/Data/English/UnitPatterns.bin) and its header
[`UnitPatternData.Data.cs`](../../Jint/Native/Intl/Data/UnitPatternData.Data.cs), which
[`UnitPatternData`](../../Jint/Native/Intl/Data/UnitPatternData.cs) reads for `Intl.NumberFormat` and
`Intl.DurationFormat` ([unit patterns](#unit-patterns)), and every locale's compact number patterns into
[`CompactPatterns.bin`](../../Jint/Native/Intl/Data/English/CompactPatterns.bin) and its header
[`CompactPatternData.Data.cs`](../../Jint/Native/Intl/Data/CompactPatternData.Data.cs), which
[`CompactPatternData`](../../Jint/Native/Intl/Data/CompactPatternData.cs) reads for `Intl.NumberFormat`
([compact patterns](#compact-patterns)). Every locale's currency symbols and names go into
[`CurrencyNames.bin`](../../Jint/Native/Intl/Data/English/CurrencyNames.bin) and its header
[`CurrencyNameData.Data.cs`](../../Jint/Native/Intl/Data/CurrencyNameData.Data.cs), which
[`CurrencyNameData`](../../Jint/Native/Intl/Data/CurrencyNameData.cs) reads for `Intl.NumberFormat` and
`Intl.DisplayNames` ([currency names](#currency-names)), and the other names `Intl.DisplayNames` answers with into
[`DisplayNames.bin`](../../Jint/Native/Intl/Data/English/DisplayNames.bin) and its header
[`DisplayNameData.Data.cs`](../../Jint/Native/Intl/Data/DisplayNameData.Data.cs), which
[`DisplayNameData`](../../Jint/Native/Intl/Data/DisplayNameData.cs) reads
([display names](#display-names)). It writes each locale's default and native numbering systems too,
CLDR's `defaultNumberingSystem` and `otherNumberingSystems.native`, into
[`DefaultNumberingSystemData.Data.cs`](../../Jint/Native/Intl/Data/DefaultNumberingSystemData.Data.cs), and
[`DefaultNumberingSystemData`](../../Jint/Native/Intl/Data/DefaultNumberingSystemData.cs) reads them: the 84 locales whose
default is not `latn`, which [`DefaultCldrProvider`](../../Jint/Native/Intl/DefaultCldrProvider.cs) answers for every
formatter with a `[[NumberingSystem]]`, and the 131 whose native system is not, which
`Intl.Locale.prototype.getNumberingSystems` lists after the default. It compiles CLDR's plural
rules, cardinal and ordinal for every locale, and its plural ranges into
[`PluralRulesData.Data.cs`](../../Jint/Native/Intl/Data/PluralRulesData.Data.cs): each distinct rule set a method over the
plural operands, which [`PluralRulesData`](../../Jint/Native/Intl/Data/PluralRulesData.cs) selects by for
`Intl.PluralRules`, `Intl.RelativeTimeFormat` and the units, abbreviations and currency names of `Intl.NumberFormat`. And it writes the
symbols a number is written with, each locale's decimal, group, percent, plus, minus, monetary, time and exponent symbols and
its texts for NaN and infinity in
each numbering system, its minimum grouping digits and what its number patterns say, into
[`NumberSymbolData.Data.cs`](../../Jint/Native/Intl/Data/NumberSymbolData.Data.cs), which
[`NumberSymbolData`](../../Jint/Native/Intl/Data/NumberSymbolData.cs) looks up for `Intl.NumberFormat` and
`Intl.DurationFormat` ([number symbols](#number-symbols)). It writes CLDR's alias rules into
[`LocaleAliasData.Data.cs`](../../Jint/Native/Intl/Data/LocaleAliasData.Data.cs), which
[`LocaleAliasData`](../../Jint/Native/Intl/Data/LocaleAliasData.cs) canonicalizes a tag with ([aliases](#aliases)).
Last, it writes CLDR's default-content locales into
[`AvailableLocaleData.Data.cs`](../../Jint/Native/Intl/Data/AvailableLocaleData.Data.cs), with which
[`AvailableLocaleData`](../../Jint/Native/Intl/Data/AvailableLocaleData.cs) gives `Intl` the locales it negotiates a
tag against ([available locales](#available-locales)).

**The build never runs the generator.** Its outputs are committed, and regenerating them is a manual step taken
when the pinned release changes.

## Two files for each resource

Jint has the data of English, and the package [`Jint.Localization`](../../Jint.Localization/README.md) has that of every
other language. So the generator writes each resource twice, with the same name:

| Folder | Has |
| --- | --- |
| [`Jint/Native/Intl/Data/English`](../../Jint/Native/Intl/Data/English) | The blocks of `en` and of the root |
| [`Jint.Localization/Data`](../../Jint.Localization/Data) | The blocks of every other language |

Nothing is in both. The index of each file still names every locale, and a block of the other file has the length 0 there.
[`LanguageFiles.cs`](Jint.CldrDates.Generator/LanguageFiles.cs) decides which language goes where. The number symbols are
code, and are divided the same way: into `NumberSymbolData.Data.cs` and
[`OtherLanguagesNumberSymbols.cs`](../../Jint.Localization/Data/OtherLanguagesNumberSymbols.cs). What writes no text, such as
the plural rules, the aliases and the list of locales, is in Jint for every language. The sizes below are those of both
files together.

## Inputs

[`pin.json`](pin.json) pins CLDR 48.2 (`release-48-2`):

| Input | What it gives | Pinned by |
| --- | --- | --- |
| [`cldr-dates-full-48.2.0.tgz`](https://www.npmjs.com/package/cldr-dates-full/v/48.2.0) | `main/<locale>/ca-gregorian.json`, `dateFields.json` and `timeZoneNames.json` for 766 locales, each already resolved through CLDR's inheritance | npm integrity `sha512-zMrKvjMO414HDftLr6vKH1fNQHakFNe+F1h4S0eg+zmL4WRi9pI41fxB3UrTJDY42MEM87jCuAw/qlqCgYKcAQ==` |
| [`cldr-core-48.2.0.tgz`](https://www.npmjs.com/package/cldr-core/v/48.2.0) | `availableLocales.json` (the locale list, cross-checked), `defaultContent.json`, `supplemental/likelySubtags.json`, `supplemental/parentLocales.json` (cross-checked), `supplemental/dayPeriods.json`, `supplemental/plurals.json`, `ordinals.json` and `pluralRanges.json`, and `supplemental/aliases.json` | npm integrity `sha512-zfmLothncSwfv2jlevoSrgI2VGgH8SDGHXst6jUEotHA8nq9Igeg9jzdJDFtBso9pgJuG89DK16TzrmZDdo2Bg==` |
| [`common/supplemental/supplementalData.xml`](https://github.com/unicode-org/cldr/blob/release-48-2/common/supplemental/supplementalData.xml) at `release-48-2` | `<parentLocales>`, the parent table, as the other CLDR tables under `Jint/Native/Intl/Data` are read from it | SHA-256 `cd2af39aef82fdbfba4d591c87548203350538ad2318486d104b3b38b8d62f1a` |
| [`cldr-localenames-full-48.2.0.tgz`](https://www.npmjs.com/package/cldr-localenames-full/v/48.2.0) | `main/<locale>/territories.json`, the countries a time zone's generic location names, resolved as `cldr-dates-full` is | npm integrity `sha512-4o0paYDz0UXhfhChAVFkmVl2CP0YTSEqE6WrC0fNafaSC5u5DAXphxH3SZ1Ujczarikr8DToKZfiok6EqWLdNQ==` |
| [`cldr-numbers-full-48.2.0.tgz`](https://www.npmjs.com/package/cldr-numbers-full/v/48.2.0) | `main/<locale>/numbers.json`'s `defaultNumberingSystem` and `otherNumberingSystems.native`, resolved through CLDR's inheritance; cldr-core's `supplemental/numberingSystems.json` checks each is a numeric system. Its `symbols-numberSystem-<nu>` check the [number symbols](#number-symbols), and its short and long formats are the [compact patterns](#compact-patterns). `currencies.json` has the [currency names](#currency-names) | npm integrity `sha512-0EQ+UkVDsyXOlxnWnL1RIENVZFqCnb04D1Yrku0obnOyttbuZz8tHmUd5c5AEvhGS/Gg2zI4fTaCm51LSGITog==` |
| [`cldr-misc-full-48.2.0.tgz`](https://www.npmjs.com/package/cldr-misc-full/v/48.2.0) | `main/<locale>/listPatterns.json`, the [list patterns](#list-patterns), resolved as `cldr-dates-full` is | npm integrity `sha512-dSc2Tr53dQcUGwsTinamEeoP2YXOhQrIZ+SyeuUrv4MzJOSjT/Q0qkSmX11ZwfcTbYSkIqbrgALQLhAm1yf5fA==` |
| [`cldr-units-full-48.2.0.tgz`](https://www.npmjs.com/package/cldr-units-full/v/48.2.0) | `main/<locale>/units.json`, the [unit patterns](#unit-patterns), resolved as `cldr-dates-full` is | npm integrity `sha512-BjDC7V46eeXzgalnIumrJ1XQDk8wJaOxNLME4hmkBT9Q0hnzxn3XgtavigPUwnljk7FxlNQW9Wx+hbFrARPrQg==` |
| `cldr-cal-{buddhist,chinese,coptic,dangi,ethiopic,hebrew,indian,islamic,japanese,persian,roc}-full-48.2.0.tgz` | `main/<locale>/ca-<calendar>.json` for the other calendars, resolved as `cldr-dates-full` is | each package's npm integrity, in `pin.json` |
| [`cldr-common-48.2.zip`](https://unicode.org/Public/cldr/48.2/cldr-common-48.2.zip), 36 MB | `common/main/*.xml`, CLDR's unresolved locale files: which calendar values a locale defines itself, which ICU's data is built from and resolved JSON cannot show ([the other calendars](#the-other-calendars)); and `common/bcp47/timezone.xml`, `common/supplemental/metaZones.xml` and `windowsZones.xml`, what a time zone is ([time zone names](#time-zone-names)); and the `<symbols>` each locale defines, with its number patterns, for each numbering system ([number symbols](#number-symbols)) | SHA-256 `d2844f9dbf6124d11a7b047f5381a467902d82a673be3d658f4c0791ffa0b83b` |

Each file is downloaded into a cache directory (by default `jint-cldr-dates` under the temporary directory; `--cache`
changes it) and checked against its pin before anything reads it. A cached copy that does not match is fetched again,
and a download that does not match fails the run: do not update the pin to whatever came back without finding out why
it changed.

## What is extracted

For each locale, from the `gregorian` calendar:

- `dateTimeFormats/availableFormats`, less the skeletons with a quarter (`Q`) or week (`w`, `W`) field, which ECMA-402
  has no option for, and CLDR's `-count-` and `-alt-` variants. That leaves 49 to 61 per locale.
- `dateTimeFormats` `full`/`long`/`medium`/`short`, and `dateTimeFormats-atTime/standard`, which ICU 72 and later join a
  date and a time with ("at", "um", "à").
- `dateFormats` and `timeFormats`, the four style patterns each.
- `dateTimeFormats/appendItems`, and the wide display name of each field they name (`dateFields.json`'s
  `fields/<field>/displayName`), which is what ICU puts in their `{2}`.
- `months` and `days`, `format` and `stand-alone`, every width; `eras` (`eraAbbr`, `eraNames`, `eraNarrow`); and the
  `format` `am`/`pm` day periods in three widths.
- The flexible day periods a `B` field writes, `format` context, in the same three widths: `noon` and `morning1` to
  `night2`, empty where CLDR has no name, and a missing wide or narrow one filled with the abbreviated one, as ICU's
  `DateFormatSymbols` fills it. ICU writes only the `format` context and has not written `midnight` since ICU 57, so the
  stand-alone names and `midnight` are left out.
- The day period rules that pick a flexible day period for an hour, from cldr-core's `supplemental/dayPeriods.json`,
  looked up for each locale as ICU's `DayPeriodRules::getInstance` looks them up: the locale, then each truncation of
  it, not the CLDR parent chain, so `zh-Hant` (whose parent is the root) has `zh`'s. A locale whose language has none
  gets the root's, `am` and `pm`, which ICU writes the same as no rules. Each is written as one character per hour —
  the period's position in the names (`1` `morning1` to `8` `night2`), or `a`/`p` — then `n` where the rules have
  `noon` at 12:00; English's is `111111111111222222333444n`. A rule set fails the run unless every hour of the day is
  in exactly one period, every period is whole hours, and only `midnight` at 00:00 and `noon` at 12:00 are `at` rules.
- `dateTimeFormats/intervalFormats`: `intervalFormatFallback`, and each skeleton's pattern for each greatest-difference
  letter ICU reads (`G y M d a B h H m`; CLDR's `-alt-` variants are left out). They are stored as ICU's
  `DateIntervalInfo` ends up holding them, one pattern per skeleton and field (`a` and `B` are one field, and so are `h`
  and `H`): each from the nearest locale of the parent chain that has it — a locale's own being the letters whose
  pattern differs from its parent's — and within one locale the first letter in binary order, so `zh-Hant`'s `B`
  pattern for `h` is read and its `a` one is not.

The other calendars are extracted into a resource of their own ([the other calendars](#the-other-calendars)).

The run fails, listing every problem at once, unless: cldr-dates-full and `availableLocales.json` name the same
locales; every value is present and non-empty (a flexible day period may be missing), with twelve months, seven weekdays, two eras and am/pm; every pattern
parses (every quote closed) and uses only the letters ECMA-402's fields map to, `GyMLdEcabBhHKkmsSzvO`; every join
and appendItems pattern places `{0}` and `{1}` (and appendItems only `{2}` besides) with no letter outside quotes; the
XML's and cldr-core's parent tables agree; every locale's parent chain reaches the root through locales cldr-json
carries; and every interval pattern splits into its two dates where a field letter recurs (ICU's
`splitPatternInto2Part`), and every fallback places both. Then it decodes what it wrote, independently of the writer, and requires every locale to come back exactly.

CLDR 48.2 itself breaks the letter rule six times — `de-CH` `GyMEd` and `gd` `yMMM`, `ksh` `yM` and `sc` `yM` use the
week-numbering year `Y`, and `fa` and `fa-AF` have an `HHmmZ` skeleton — and writes one numbering-system override,
`haw`'s short date (`M=romanlow`). They are kept as CLDR writes them (the override is dropped: the resource has
nowhere to put it) and are listed by name in `CldrLocale.cs`, so a new one fails the run, and so does a listed one
that no longer occurs. `Jint.Tests` pins the same list. So is `fa`'s (and `fa-AF`'s) `GyMMM` month pattern,
`LLL تا MMM y G`, which repeats no letter (`KnownUnsplittableIntervals`).

## The other calendars

`DateTimeCalendarPatterns.bin` carries twelve calendars, for every locale: `buddhist`, `japanese`, `roc`, `hebrew`,
`persian`, `indian`, `coptic`, `ethiopic`, `ethiopic-amete-alem` (`ethioaa`), `islamic`, `chinese` and `dangi`. `islamic`
serves all five Islamic identifiers (the generator requires `ca-islamic-civil.json`, `-rgsa`, `-tbla` and `-umalqura` to be
`ca-islamic.json` in every locale, and their XML to define nothing). For each locale and calendar it holds the calendar's
`availableFormats`, `dateFormats`, `timeFormats`, atTime joining patterns, `appendItems`, `intervalFormats` and fallback, its
month names (none for the three calendars that write the Gregorian months; thirteen for the Coptic and Ethiopic ones;
thirteen and Adar II for the Hebrew one) and its eras (the Japanese calendar keeps Meiji to Reiwa, CLDR's 232 to 236; the
Chinese and Dangi ones have none). Weekdays, day periods, field names and the `dateTimeFormats` a range joins its date and
time with are the Gregorian locale's, as in ICU.

`chinese` and `dangi` patterns also write a related Gregorian year (`r`) and a year's name in the cycle of sixty (`U`), so
the two carry three things more: the sixty `cyclicNameSets/years` names, in the abbreviated width, the only one ICU reads;
the `monthPatterns` a leap month is written in, by context and width and for a number (`{0}bis`, `闰{0}`); and the numerals
a style pattern writes its day in, where CLDR overrides them (`hanidays`' `初一` to `三十`, `hanidec`). ICU applies such an
override to the style's own pattern only, so it is no part of the pattern.

cldr-json resolves every element through CLDR's inheritance, which is what ICU reads for most of this. Three things ICU
decides by which locale defines a value (icu4c `dtptngen.cpp`, `smpdtfmt.cpp`), and the generator reads those from
`cldr-common`'s XML ([`CldrXml.cs`](Jint.CldrDates.Generator/CldrXml.cs)), counting an element as ICU's data build does:
a pattern of its own, not an alias, not the inheritance marker `↑↑↑`, not `draft="unconfirmed"` or `"provisional"`.
So read, CLDR 48.2's XML says which locales have each calendar's `DateTimePatterns` and `DateTimePatterns%atTime`
exactly as ICU 78.3's data does, 2,724 of 2,724.

- **Style patterns.** ICU keeps a calendar's date, time and joining patterns in one array, `calendar/<name>/DateTimePatterns`,
  which the root aliases to the generic calendar's. A locale has it only where it defines one of them, so a calendar's
  time styles are those of the nearest locale defining its (or the generic calendar's) date patterns: `en-GB`'s Buddhist
  `h:mm a` is `en-001`'s. The date and time formats are written from that locale.
- **Joining patterns.** A date and a time are joined with the calendar's `%atTime`, which the root aliases to nothing;
  failing that with the Gregorian `%atTime` of the nearest locale defining one (`zh-Hant`'s `{1}\u2009{0}`, identical to
  its standard pattern); failing both, with the calendar's own joining patterns (`lv`'s `{1}, {0}`).
- **availableFormats order.** ICU adds a calendar's own entries from every locale of the chain before those of the calendar
  the root aliases it to: the generic one, and for `dangi` the Chinese one. Each record lists the skeletons its locale
  defines for each calendar before the generic one, and the format matcher adds those first, in that order. It decides
  ties (`en-GB`'s Hebrew `Sat, 30 Kislev`).

The validation lists are their own: `CalendarExtraction.KnownNumberingOverrides` (`haw`'s Roman months, `ja`'s 元年,
`he` and `yi`'s Hebrew numerals, all dropped as the Gregorian `haw` override is; a Chinese or Dangi override is kept, and
fails the run unless the day is all it is for), `KnownLetterExceptions` (the generic
calendar's week-numbering `Y` in six locales, `fa`'s `Z` and `ko`'s `e`) and `KnownUnsplittableIntervals` (`fa`'s), each
keyed by locale, calendar (none for every calendar) and path, each failing the run when it no longer occurs.

## Time zone names

[`TimeZones.cs`](Jint.CldrDates.Generator/TimeZones.cs) reads two things, the way ICU's `TimeZoneNames` and
`TimeZoneGenericNames` read them for `Intl.DateTimeFormat`'s `timeZoneName`:

- **What a zone is, in no language**, into `MetaZoneData.Data.cs`. Every zone `timezone.xml` has (but `Etc/Unknown`) is
  keyed by its IANA name, its `iana` attribute where CLDR's identifier is an older one, with every alias CLDR lists. Each
  zone has its metazone history from `metaZones.xml`: the metazone that names an instant is the one in use then, so
  America/Chihuahua before 30 October 2022 is Mexican Pacific Time. Each zone also has its country: its territory in
  `windowsZones.xml`, else the first two letters of its BCP 47 identifier (Antarctica/Troll's `aq`). The country names
  the zone's generic location when the zone is its only one or its primary one (`<primaryZones>`), and the zone's
  exemplar city names it otherwise. `Intl.Locale.prototype.getTimeZones` lists the zones of a country. Each zone but
  Antarctica/Troll, which CLDR leaves out, also has the Windows zone `windowsZones.xml` puts it in, and each Windows zone
  identifier maps to the zone its territory 001 row names:
  [`DefaultTimeZoneProvider`](../../Jint/Native/Temporal/DefaultTimeZoneProvider.cs) reads both where .NET knows only
  Windows zones.
- **Every locale's names**, into `TimeZoneNames.bin`. Each locale has the `hourFormat`, `gmtFormat` and `regionFormat`
  of its `timeZoneNames.json`, and each metazone's and each named zone's long and short, standard, daylight and generic
  names. An English locale also has the exemplar city of each zone its city names, defaulting to the last part of CLDR's
  identifier as ICU's does (`America/Los_Angeles` is "Los Angeles" where CLDR says nothing), and the name of each country
  a location names, from `territories.json`. These are 1,399 slots. A name a locale's parent has and the locale does
  not is kept as a removal: `en-001`, which `en-GB` inherits from, drops North America's abbreviations.

The resource is 367,436 bytes. The countries and cities are English's alone: every locale's would cost 467,331 bytes
more (834,767 in all), and they serve only a generic name's last resort, the location ICU writes where no generic or
standard name applies - mostly `shortGeneric` outside English. Another locale writes the offset there; English's cost
5,677 bytes and keep its generic names ICU's ("France Time").

## Relative-time patterns

[`RelativeTimes.cs`](Jint.CldrDates.Generator/RelativeTimes.cs) reads each locale's `dateFields.json` into
`RelativeTimePatterns.bin`: for each unit `Intl.RelativeTimeFormat` formats (`year` to `second`) in each style (the field
itself, `-short` and `-narrow`), the future and the past pattern of each plural category, and the `relative-type-<n>`
phrases `numeric: "auto"` writes for -2 to 2 ("yesterday", "vorgestern"). These are 408 slots, and the resource is
79,877 bytes. A pattern or a phrase a locale does not have is empty; the formatter picks a pattern by the category
[`PluralRulesData`](../../Jint/Native/Intl/Data/PluralRulesData.cs) selects for the number as it is written.

## List patterns

[`ListPatterns.cs`](Jint.CldrDates.Generator/ListPatterns.cs) reads each locale's `listPatterns.json` into
`ListPatterns.bin`: for each type `Intl.ListFormat` formats, as CLDR names them (`standard` for `conjunction`, `or`
for `disjunction`, and `unit`), in each style (the type itself, `-short` and `-narrow`), the `start`, `middle`,
`end` and two-element (`2`) patterns ECMA-402's CreatePartsFromList composes. These are 36 slots, and the resource is
9,838 bytes. The run fails unless every pattern is present and places `{0}` before `{1}`, each once. Nineteen of
CLDR 48.2's patterns write text after `{1}` (Maori's and Mongolian's "or", Tigrinya's "and"), and one locale's start
pattern is not its middle one (`ff-Adlm`'s `unit`).

The patterns ICU writes instead before some elements are not data: `JsListFormat` writes Spanish "e" for "y" and "u"
for "o", and Hebrew "ו-" for "ו", where the pattern is exactly CLDR's, as icu4c's `ListFormatter` does.

## Unit patterns

[`UnitPatterns.cs`](Jint.CldrDates.Generator/UnitPatterns.cs) reads each locale's `units.json` into `UnitPatterns.bin`: in
each style (`long`, `short` and `narrow`), for each of the 45 simple units ECMA-402 sanctions, the pattern of each plural
category and the pattern the unit gives a number per it (`{0}/h`, which 18 of them have), and the style's pattern of any
other compound (`{0}/{1}`). Five compounds have patterns of their own, `kilometer-per-hour` among them, and the run fails if
CLDR gains another. These are 1,053 slots, and the resource is 133,718 bytes.

`UnitPatternData` composes the other compounds as ICU does: the numerator's pattern in the denominator's "per" pattern, or
else in the style's, with the denominator named as one of it is. The formatter picks the pattern by the category
[`PluralRulesData`](../../Jint/Native/Intl/Data/PluralRulesData.cs) selects for the number as it is written. Every unit, style
and category, and compounds with and without a "per" pattern, write what Node 26 writes in 636 of its 637 locales; the
other is `sr-Cyrl-ME`, which Node writes in Latin script.

CLDR has patterns for `percent` too, but ICU writes the short and the narrow one as the percent style does, and so does the
formatter.

## Compact patterns

[`CompactPatterns.cs`](Jint.CldrDates.Generator/CompactPatterns.cs) reads the patterns `notation: "compact"` abbreviates with
from each locale's `numbers.json` into `CompactPatterns.bin`: the short and the long decimal ones and the short currency ones,
for each power of ten CLDR has (10³ to 10¹⁴, and to 10¹⁹ in Japanese) and each plural category. A pattern has a zero for each
digit that is left of the number (`00K`, `0 mille`), and `1` is an explicit pattern for that number alone (`mille`). These are
198 slots, and the resource is 28,449 bytes. Lao's own digits are the only system with patterns that differ from the locale's
Latin ones.

The generator leaves out what the runtime reads back without it: a category whose pattern is that of `other`, and a power
whose pattern is `0`, which says that the number is written out (German's short thousands). A negative subpattern is kept
only for what it says about the sign's place, as in Swahili's `elfu 0;elfu -0`. The run fails if a power scales
by more than one number of digits, or if a pattern has anything else a number format would read as syntax.

The formatter scales by the pattern's digits, rounds, moves on if that carried into the next power, and picks the pattern by
the category [`PluralRulesData`](../../Jint/Native/Intl/Data/PluralRulesData.cs) selects for the scaled number. Node 26 writes
the same abbreviations and exponents for the locales it has, with these exceptions:

- 1000 in Venetian, whose short pattern is `0` for one thousand and `0 mila` for more: ICU writes `1`, and the formatter `1000`.
- The long form of `ast`, `ps` and `wo`, which have some long patterns but not all. The root aliases the others to the short
  ones, as cldr-json resolves them, but ICU writes the number out.

## Currency names

[`CurrencyNames.cs`](Jint.CldrDates.Generator/CurrencyNames.cs) reads each locale's `currencies.json` into
`CurrencyNames.bin`: for each currency code its symbol, its narrow symbol, its name, alone and for each plural category, and
the pattern and separators that an amount of this one currency has in the locale (`en-DE` writes `¤0` for the euro alone,
`pt-CV` has `$` as the escudo's decimal separator). The patterns that put a name beside a number come first, from `numbers.json`
(`{0} {1}`, and Romanian's `{0} de {1}`). These are 313 slots, and the resource is 595,899 bytes. 154 of its 307 codes are of
currencies no longer in use, which cost about a quarter of it: `Intl.NumberFormat` takes any code, and CLDR names these too.

The generator leaves out what the runtime reads back without it: a symbol that is the code, a narrow symbol that is the
symbol, and a name or a category's pattern that is that of `other`. Every locale has the root's `currencySpacing`, a no-break
space between a letter and a digit, so the formatter has it in its code, and the run fails if a locale's differs.

Every currency in every locale, and the 20 option sets that move a sign, a space or a name, write what Node 26 writes in the
locales it has, with these exceptions:

- The currency of a locale's region: ICU gives its pattern and separators to every other currency in the locale, so `en-DE`
  has `US$1,234.50`. CLDR says it of the euro alone, and the formatter writes `1.234,50 US$`. The same holds for the other
  English locales of the euro area and for `pt-CV`.
- The separators of such a pattern: CLDR's `en-DE` has none for the euro, so the formatter writes the locale's, `€1.234,50`.
  ICU writes `€1,234.50`, with those of `en-150`.
- The name of a currency with a pattern of its own: ICU writes its symbol too, `₺2 Türk lirası`.
- Burmese, whose pattern is `{1} {0}`: ICU writes the number first.
- `sr-Cyrl-ME`, which Node writes in Latin script.
- The form of a name beside a long abbreviation in Lithuanian: ICU takes the category of the number before it is rounded and
  abbreviated, so 1234561 is `1,2 milijono JAV doleris`. The formatter takes that of 1.2 million, `dolerių`.
- Two types of `formatToParts`, for the same text: ICU makes a minus sign of the hyphen in Nheengatu's `miliãu-ita`, and an
  integer of Dzongkha's text for infinity.
- Fraction digits: ECMA-402 has ISO 4217's, and ICU CLDR's, which are none for the rupiah.

## Display names

[`DisplayNames.cs`](Jint.CldrDates.Generator/DisplayNames.cs) reads what `Intl.DisplayNames` answers with into
`DisplayNames.bin`: each locale's names of languages, regions, scripts and language variants from cldr-localenames-full, its
calendars and the patterns that join a language with its qualifiers (`{0} ({1})`, `{0}, {1}`) from its
`localeDisplayNames.json`, and the twelve fields ECMA-402 lists from `dateFields.json`. These are 1,339 slots, and the
resource is 1,188,650 bytes, the largest one. A currency's name is in `CurrencyNames.bin`, beside its plural ones. The few
currencies that a locale names only beside a number (`CNX` in Catalan) have the name of `other`.

It has every locale, as the other resources do. Languages are 43 % of it, regions 39 %, scripts 13 % and variants 5 %. The
languages CLDR does not cover at its modern level are a third of the size and two thirds of the 323: without them,
`Intl.DisplayNames` would accept their locales and answer in English.

A language, a region and a script have a short name where CLDR has an `alt="short"` (`UK`), and `narrow` is the same, as in
ICU; a field has its own three. Of CLDR's other alternatives only a script's `stand-alone` is kept. The runtime composes the
name of a tag by the
[locale display name algorithm](https://www.unicode.org/reports/tr35/tr35-general.html#locale_display_name_algorithm).

Node 26 writes the same names in the 641 locales it has, for the codes English has a name for, 33 currencies and the
languages with a script, region or variant that the algorithm has cases for, with these exceptions:

- A script by itself: ICU gives the name that stands beside a language, `Simplified`, and not the stand-alone one,
  `Simplified Han` (ICU-9301).
- The dialect of a language with both a script and a region: where only one of them has a name with the language, ICU does not
  find it, and names `zh-Hans-CN` as `Chinese (Simplified, China)`. The algorithm has `Simplified Chinese (China)`.
- `und`, which CLDR names (`Unknown language`) and ICU does not.
- A tag with a subtag that has no name: ICU puts the code into the name, `English (XY)`. `Intl.DisplayNames` treats the tag as
  one without a name, and `fallback` decides.
- A currency without a name but those beside a number.
- `sr-Cyrl-ME`, which Node writes in Latin script.

## Number symbols

[`NumberSymbols.cs`](Jint.CldrDates.Generator/NumberSymbols.cs) resolves the symbols ICU's `DecimalFormatSymbols`
reads for each locale and each of the 78 numeric systems: `decimal`, `group`, `percentSign`, `plusSign`,
`minusSign`, `approximatelySign`, `currencyDecimal`, `currencyGroup`, `timeSeparator`, `exponential`, `nan` and `infinity`.
It reads them from `common/main/*.xml` as ICU's data build does (no alias, no `alt`, no inheritance marker, nothing
`unconfirmed` or `provisional`) and resolves each symbol as ICU does: in the numbering system's own `<symbols>` through the locale's parents, else in the `latn` ones, and a monetary
separator nobody defines is the ordinary one. The root defines `latn`, `arab` and `arabext` and aliases every other
system to the locale's `latn` symbols, so `en-u-nu-arab` writes the root's Arabic separators and `de-u-nu-thai`
German's Latin ones.

cldr-json carries a locale's own systems only, so it cannot say what `fr-u-nu-arab` writes; French's XML defines Arabic
symbols of its own, and ICU uses them. Every `symbols-numberSystem-<nu>` that cldr-json does carry must equal what the
XML resolves, or the run fails.

The time separator, which `Intl.DurationFormat` writes in `1:02:03`, is the one symbol ICU looks up otherwise: the nearest
locale with any symbol of the system decides, and a colon stands in if it has no time separator. Urdu has `arabext` symbols
but no such separator, so `ur-IN` writes a colon where cldr-json, inheriting from the root, has U+066B. The run does not
compare this symbol with cldr-json's; it equals Node 26's in its 637 locales in six numbering systems.

`exponential` is what stands between a number and its exponent: `E` in most locales, `×10^` in Swedish. CLDR's
`superscriptingExponent` is not here, since ICU writes it only before an exponent in superscript, which `Intl` has no
option for.

The two files keep a symbol set only where it differs from what the locale's parent gives: 350 entries
over 124 distinct sets stand for all 766 × 78 pairs, and the generator checks that the runtime's lookup reproduces every
one of them. A key is the locale for `latn` and the locale with a `-u-nu-` extension for any other system.

The same files have each locale's `minimumGroupingDigits`, how many digits the first group separator needs before it under
`useGrouping: "auto"`: `es` writes 1234 and 12.345. It is one number per locale, whatever the numbering system, so it is
a table of its own, read from cldr-json as resolved there. The 19 entries are again the locales that differ from their
parent (`es` has 2 and `es-419` 1; `ee` is the only one with 3), and the run fails if the root's is not 1, which is what
the lookup ends with. Node 26 (ICU 78.3) starts grouping at the same number of digits in all 637 of these locales it has.

It has the group sizes as well, how many digits stand in the group before the decimal separator and in each one before
that: 3 and 2 in `#,##,##0.###`. ICU takes them from the pattern it writes with, and a locale's patterns need not agree
(`mr` has `#,##,##0.###` and `#,##0%`), so an entry has them for the decimal, percent, currency and accounting patterns.
They are resolved from the same XML in the same way as the symbols, except that the root aliases an accounting pattern to
the standard currency one. The root defines percent and currency patterns for `arab`, which is why `hi-u-nu-arab` has an
entry. A pattern without a separator has the sizes 0 and 0: CLDR 48.2 has `0%` for `sd-Deva`'s own digits, and a decimal
pattern for `az-u-nu-arab` that starts with stray text. Every pattern cldr-json carries must have the sizes the XML gives,
and Node 26 groups alike in its 637 locales in 14 numbering systems.

The same entry has the percent pattern itself, as that of a negative number with one digit: `-0%`, `-0 %` with a no-break
space, Turkish's `-%0`, Anii's `% -0`. The run fails on one with anything but a number, a sign, a percent sign and spaces.
It has the currency and the accounting pattern too, with `0` for the digits and the negative subpattern where there is one:
`¤0`, `¤0;(¤0)`, Dutch's `¤ 0;¤ -0`. And it has the separator of `miscPatterns`' `range`, what stands between `{0}` and
`{1}`: an en dash in most locales, `～` in Japanese. The run fails on a range pattern with anything else. 508 entries over
97 distinct sets stand for the sizes and the patterns of all 766 × 78 pairs.

## Aliases

[`LocaleAliases.cs`](Jint.CldrDates.Generator/LocaleAliases.cs) reads cldr-core's `supplemental/aliases.json`: the
language aliases (`iw` to `he`, `sh` to `sr-Latn`), the rules of several fields that legacy and grandfathered tags are
(`art-lojban`, `sgn-BR`, `und-aaland`), and the territory, script and variant aliases. It keeps only what a tag ECMA-402
accepts can match: no `i-klingon`, extlang (`zh-cmn-Hans`) or three-letter region (`AFG`). The rules of several fields
are written most fields first, the order UTS #35 Annex C tries them in. `LocaleAliasData` applies them as that annex
does, for `Intl.getCanonicalLocales`, every constructor and `Intl.Locale`. A territory that split into several becomes
the one the tag's language and script are likeliest in, if it is among them, and the first otherwise (`hy-SU` to
`hy-AM`, `und-Arab-SU` to `und-Arab-RU`).

## Available locales

[`DefaultContentLocales.cs`](Jint.CldrDates.Generator/DefaultContentLocales.cs) reads cldr-core's `defaultContent.json`:
the 355 locales cldr-json leaves out because their data is their parent's (`en-US`, `de-DE`, `zh-Hant-TW`). The run fails
if cldr-json carries one of them, or if one's parent is neither carried nor default content. `AvailableLocaleData` adds
them to the locales `DateTimePatterns.bin` carries, less the root, and adds each language-script-region name's form
without its script (`zh-TW`, `sr-RS`, `pa-PK`), as V8 does to ICU's locales. Every service whose data is CLDR's negotiates
against that set; `Intl.PluralRules` negotiates against the locales its rules are for, and `Intl.Collator` against .NET's
cultures, since it compares with .NET.

The set is wider than ICU's: ICU does not build some of the locales cldr-json carries (`aa`, `an`, `bal`, `mn-Mong`,
`nr`), and Node resolves them to its default locale, where Jint writes their CLDR data, most of which is the root's.

## Regenerating

From the repository root:

```pwsh
dotnet run --project tools/cldr-dates/Jint.CldrDates.Generator -c Release
```

It prints each resource's size, in total and for the largest blocks, and leaves a resource whose content is the
committed one as it is. `--check` regenerates in memory and compares the content of the nine resources
(`DateTimePatterns.bin`, `DateTimeCalendarPatterns.bin`, `TimeZoneNames.bin`, `RelativeTimePatterns.bin`,
`ListPatterns.bin`, `UnitPatterns.bin`, `CompactPatterns.bin`, `CurrencyNames.bin` and `DisplayNames.bin`, two files each) with their
committed headers instead of writing anything, and the files that are code alone,
`MetaZoneData.Data.cs`, `DefaultNumberingSystemData.Data.cs`, `PluralRulesData.Data.cs`, `NumberSymbolData.Data.cs`,
`OtherLanguagesNumberSymbols.cs`, `AvailableLocaleData.Data.cs` and `LocaleAliasData.Data.cs`, as text.

The deflated bytes depend on the runtime's zlib, so a different .NET can write a different `.bin` from the same
inputs. The header therefore records the hash of each file's **payload**: the inflated index followed by
every inflated block, which does not depend on the encoder. `--check` compares the payload, and
`IntlDateTimePatternDataTests`, `IntlDateTimeCalendarPatternDataTests`, `IntlTimeZoneNameDataTests`,
`IntlRelativeTimePatternDataTests`, `IntlListPatternDataTests`, `IntlUnitPatternDataTests`,
`IntlCompactPatternDataTests`, `IntlCurrencyNameDataTests` and `IntlDisplayNameDataTests` recompute it from the embedded
resources, so a `.bin` and a header from different runs fail the test.

## The resource

All integers are unsigned LEB128 varints; a string is a varint byte length followed by UTF-8.

```text
file:   "JDTP"  version=2  varint indexLength  varint indexDeflatedLength  index (raw deflate)  blocks
index:  string cldrVersion
        varint slotCount, slotCount x string slotName
        varint blockCount, blockCount x { string language, varint offset, varint deflatedLength, varint length,
                                          varint localeCount, localeCount x string locale }
        varint parentCount, parentCount x { string locale, string parent }
block:  one record per locale, in the index's order (raw deflate; offset counted from the end of the index);
        length 0 is a language that the other file has
record: varint n, n x { varint gap, string value }        slots: the index is the previous one + gap + 1
        varint n, n x { string skeleton, string pattern } availableFormats entries new or different, in ordinal order
        varint n, n x string skeleton                     availableFormats entries the parent has and this locale drops
        varint n, n x { string skeleton, byte field, string pattern }
                                                          interval patterns new or different, in ordinal order
        varint n, n x { string skeleton, byte field }     interval patterns the parent has and this locale drops
```

An interval pattern's field is one of `G y M d a h m`, the letter ICU's interval index names it by. Version 1 had no
interval lists.

A **slot** is one fixed-position value; the 207 of them are listed in
[`SlotLayout.cs`](Jint.CldrDates.Generator/SlotLayout.cs), each named by its JSON path (the day period rules by
`supplemental/dayPeriodRuleSet`), and the index carries the
names so the loader can check them against its own offsets. Every locale but the root (`und`) stores only what
differs from its **CLDR parent** ([TR35](https://www.unicode.org/reports/tr35/#Parent_Locales)): the parent table's
entry, else the root for a language-and-script locale whose script is not the language's likely one, else the
locale with its last subtag removed (a language's parent is the root). cldr-json leaves out the default-content
locales, so a parent it does not carry is skipped for that parent's own (`ca-ES-valencia` inherits from `ca`, past
`ca-ES`). The index lists every parent that is not plain truncation; the loader truncates for the rest.

There is one deflated block per language (the locale's first subtag), so a process inflates only the languages it
uses — plus the root's, which every language's records are relative to, and a parent's in another language where
CLDR has one (`nb` and `nn` inherit from `no`, `hi-Latn` from `en-IN`, `ht` from `fr-HT`).

`DateTimeCalendarPatterns.bin` follows `DateTimePatterns.bin`'s language blocks, locales and parents without repeating
them:

```text
file:   "JDTC"  version=2  varint indexLength  varint indexDeflatedLength  index (raw deflate)  blocks
index:  string cldrVersion
        varint calendarCount, calendarCount x { string cldrName, varint n, n x string identifier, varint monthCount,
                                                varint n, n x string eraKey, varint yearNameCount, varint chainLength,
                                                varint slotCount, slotCount x string slotName }
        varint blockCount, blockCount x { string language, varint offset, varint deflatedLength, varint length,
                                          varint localeCount }
block:  each locale of the language in DateTimePatterns.bin's order, and for each, each calendar in the index's order:
record: a DateTimePatterns.bin record over the calendar's own slots, relative to the parent's record of the calendar,
        then chainLength x { varint n, n x string skeleton }
                                                          the availableFormats the locale defines for the calendar, and for
                                                          each one ICU reads after it and before the generic calendar
```

A calendar's slots are its date, time and atTime formats, appendItems and interval fallback (24), its months by context
and width, its eras by width, and for the Chinese and Dangi ones the leap-month patterns, the year names and each date
style's day numerals; the index names them. Version 1 had no year names and one list of skeletons. Holding a locale's
records of every calendar side by side is what lets deflate find what the calendars share, most of them being the generic
calendar's patterns under other eras and months: 193 KB deflated for the twelve, where one block per calendar and language
cost 860 KB for the first ten. A process inflates a block the first time a calendar is asked for in its language, and reads
only that calendar's records out of it.

`TimeZoneNames.bin`, `RelativeTimePatterns.bin`, `ListPatterns.bin`, `UnitPatterns.bin`, `CompactPatterns.bin`,
`CurrencyNames.bin` and `DisplayNames.bin` follow `DateTimePatterns.bin`'s language blocks, locales and parents the same way,
in one format of slots per locale that [`SlotFile.cs`](Jint.CldrDates.Generator/SlotFile.cs) writes and
[`LocaleSlotData`](../../Jint/Native/Intl/Data/LocaleSlotData.cs) reads, each with its own signature:

```text
file:   "JTZN" | "JRTP" | "JLPT" | "JUPT" | "JCPT" | "JCUR" | "JDSP"  version=1  varint indexLength  varint indexDeflatedLength  index (raw deflate)  blocks
index:  string cldrVersion
        varint slotCount, slotCount x string slotName
        varint blockCount, blockCount x { string language, varint offset, varint deflatedLength, varint length,
                                          varint localeCount }
block:  one record per locale, in DateTimePatterns.bin's order
record: varint n, n x { varint gap, string value }        the slots that differ from the parent's; the root's parent's are empty
```

`TimeZoneNames.bin`'s slots are named `hourFormat`, `gmtFormat`, `regionFormat`, then
`metazone/<id>/<long|short>/<standard|daylight|generic>` and `zone/<IANA name>/…` in that order,
`zone/<IANA name>/exemplarCity` and `territory/<code>`. `RelativeTimePatterns.bin`'s are, for each unit and style,
`<unit><style>/future/<category>` and `<unit><style>/past/<category>` for the six plural categories, then
`<unit><style>/relative/<n>` for -2 to 2. `ListPatterns.bin`'s are `<type><style>/<pattern>`, CLDR's names for each
(`standard/start` to `unit-narrow/2`). `UnitPatterns.bin`'s are, for each style, `<style>/<unit>/<category>` for the six
plural categories and `<style>/<unit>/per` for each unit, then `<style>/per`. `CompactPatterns.bin`'s are
`<form>/<power of ten>/<category>` (`short/03/other`, `currency/06/one`), with `/laoo` after them for Lao's own digits, and
only those that some locale has. `CurrencyNames.bin`'s are `unitPattern/<category>` for the six plural categories, then each
currency's code; a currency's value is its texts separated by line feeds, in the order
[`CurrencyNames.cs`](Jint.CldrDates.Generator/CurrencyNames.cs) lists them. `DisplayNames.bin`'s are `<type>/<code>` in
ordinal order, for the types `calendar`, `field`, `language`, `region`, `script` and `variant`, with `pattern/locale` and
`pattern/separator` among them; a name's value is its forms separated by line feeds, as
[`DisplayNames.cs`](Jint.CldrDates.Generator/DisplayNames.cs) says. An empty value is one the locale does not have, which is
how a removal is written. Each loader checks the names against the layout it reads.

## The format matcher's reference model

[`reference/format_matcher.py`](reference/format_matcher.py) is a Python model of ICU's `DateTimePatternGenerator` as
V8 drives it, over the same cldr-json inputs, and `DateTimePatternGenerator` is its C# port. Neither the build nor the
tests run it; it writes [`reference/golden.tsv`](reference/golden.tsv), which `Jint.Tests`
(`IntlDateTimeFormatMatcherTests`) embeds straight from here and checks the port against: 51 locales by 25 option bags,
each formatted at two instants, with the pattern the model chose and the options `resolvedOptions()` reports.

The table is the model's output over CLDR 48.2, not an engine's, so a difference between the CLDR an ICU build carries
and the one Jint embeds cannot hide in it. Its last column is what ICU writes where it differs, taken from
[`reference/probe-golden.js`](reference/probe-golden.js) run under Node: with Node 24.19 (ICU 78.3, CLDR 48.0) every
row's text agrees, and 21 rows' `resolvedOptions()` differ, deliberately — 20 where V8 reads a letter inside a quoted
literal as a field (Spanish `MMMM 'de' y` "has" a day), and Japanese `hour12: true`, which test262 puts on `h11` and V8
on `h12`. `IntlDateTimeFormatMatcherTests.KnownIcuDifferences` lists them.

To regenerate, with cldr-json unpacked as the model's docstring describes:

```sh
node reference/probe-golden.js > icu-golden.tsv
python reference/format_matcher.py compare <cldr-json-root> icu-golden.tsv
python reference/format_matcher.py golden <cldr-json-root> icu-golden.tsv > reference/golden.tsv
```

`compare` prints every row where the model and ICU disagree. Run with the design's wider set — every cldr-json
locale ICU resolves to itself, 641 of them, in the comma-separated `PROBE_LOCALES` both scripts read — the model agreed
with Node on 16,023 of 16,025 formatted strings. The two that differ are data rather than matching: CLDR 48.2 joins an
`fr-ML` date and time with `{1}, {0}` where Node's CLDR 48.0 writes `{1} {0}` (its `dateStyle` + `timeStyle` output
shows the same), and `tok` (Toki Pona) writes a date and time from data that differs between the two releases. A change
to the matcher goes into the model first, then into the port, and the table is regenerated in the same pull request.

## The interval format's reference model

[`reference/interval_format.py`](reference/interval_format.py) is a model of ICU's `DateIntervalFormat` as V8 drives it,
on top of `format_matcher.py`, and `DateTimeIntervalFormat` is its C# port: V8 creates the interval format for the
skeleton of the pattern a single date is written with — the one the matcher chose, or a `dateStyle`/`timeStyle`'s —
with the resolved hour cycle; the skeleton is split into a date and a time
and normalized, the nearest interval skeleton is found and its pattern widened to the request, a date skeleton is
extended by the field that differs (`MMMd` to `yMMMd`), a date and a time on one day are the date once joined to the
time's interval by the medium `dateTimeFormats`, and any other range is the two whole dates in the fallback. It writes
[`reference/range-golden.tsv`](reference/range-golden.tsv), which `IntlDateTimeFormatRangeTests` embeds: the 51 locales,
23 bags — 15 component bags, the four date styles, the `short` and `medium` time styles and two pairs of them — and up
to six pairs of dates, each differing first in the field it is named after, with the text and every part's type, source
and length. A range keeps the U+2009 THIN SPACE CLDR writes around its dash, as V8 does; U+202F is U+0020, as in every
lane (V8 keeps it in a range).

```sh
node reference/probe-range-golden.js > icu-range-golden.tsv
python reference/interval_format.py compare <cldr-json-root> icu-range-golden.tsv
python reference/interval_format.py golden <cldr-json-root> icu-range-golden.tsv > reference/range-golden.tsv
python reference/interval_format.py ties <cldr-json-root>
```

With Node 24.19 every one of the table's 5,610 rows has the same text, and 5,600 the same parts. The other ten are
V8 reporting as `shared` a part ICU writes from the end date, which the specification does not allow a shared part:
`fa` writes the month stand-alone before the dash and in the format context after it, two fields to ICU, and `sw`
writes the month of a month range once, after the second day; the model and Jint report those parts as the end date's.
Over the 641 locales the model agrees with Node on 70,443 of 70,510 rows; the others are those two shapes (`fa`,
`fa-AF`, `sw` and its regions, `wae`), `fr-ML` and `tok`'s data as above, `haw`'s short date, whose `M=romanlow` override
the resource drops, and `yo`'s (and `yo-BJ`'s) `yMMMEd` year pattern,
which repeats the year inside its first date, so that ICU splits it there and writes part of the start from the end
date where Jint writes each part from the date its source names. `ties` reports every interval skeleton lookup with
two candidates at the least distance, where ICU's hash-table order would decide: there is none, so walking the
skeletons in ordinal order is exact.

### The other calendars' table

`format_matcher.py` reads a calendar's data from its `ca-<calendar>.json` and, for the three things ICU decides by which
locale defines a value, from `cldr-common`'s XML, as the generator does ([the other calendars](#the-other-calendars)); it
expects the calendar packages unpacked under `<cldr-json-root>/cal/<package>/package` and `cldr-common-48.2.zip` beside
them. It writes [`reference/golden-calendars.tsv`](reference/golden-calendars.tsv), which `IntlDateTimeFormatCalendarTests`
embeds: 11 locales chosen to exercise ICU's rules, every calendar but `islamic-tbla` (whose data is `islamic-civil`'s), and
21 component bags and styles, at the two instants, each instant dated in the calendar as ICU dates it
(`CALENDAR_DATES`). The model writes the Chinese and Dangi calendars' related years, year names, leap months and day
numerals as well.

```sh
python reference/format_matcher.py calendar-cases > calendar-cases.tsv
node reference/probe-calendars.js calendar-cases.tsv > icu-calendars.tsv
python reference/format_matcher.py compare-calendars <cldr-json-root> icu-calendars.tsv
python reference/format_matcher.py golden-calendars <cldr-json-root> icu-calendars.tsv > reference/golden-calendars.tsv
```

With Node 26.15 (ICU 78.3, CLDR 48.0), 2,997 of the table's 3,003 rows have the same text; the six others are `he`'s
Hebrew date styles, which ICU writes in Hebrew numerals (`numbers="hebr"`) and Jint in the formatter's digits. 754 rows'
`resolvedOptions()` differ, in three ways V8 reads a format record that the specification does not: it recognizes an era
only in a run of three or more `G`, so the `M/d/y G` most of these calendars write reports no era; it recognizes a year
only in a `y`, so a Chinese or Dangi related year or year name reports none; and it reads a letter inside a quoted literal
as a field. `calendar-cases` and `compare-calendars` take a file of locales as an extra argument, and then run every
calendar and all 31 cases: over the 641 cldr-json locales ICU resolves to themselves the model agreed with Node on 278,129
of 278,194 rows' text. The 65 others are `he` and `yi`'s Hebrew numerals, `haw`'s Roman months, the week-numbering `Y` that
`gl`, `ksh`, `my` and `te` patterns use (ICU writes it as the Gregorian week year in these calendars), `fr-ML`'s joining
pattern, which differs between CLDR 48.0 and 48.2, and `cs`'s Dangi abbreviated months, which ICU writes as the wide ones
where CLDR's resolved data has `M07`.

### `dateStyle` and `timeStyle`

The model also writes the style table, [`reference/golden-styles.tsv`](reference/golden-styles.tsv), which
`IntlDateTimeFormatStyleTests` embeds the same way: the 51 locales by 53 cases — each date and time style alone and in
all sixteen pairs, twelve with an `hourCycle` or `hour12` the locale does not write, and seventeen Temporal values —
with the pattern, the text at the two instants, the UTC zone name the text writes, and what `resolvedOptions()`
reports. A style is modelled as V8 drives ICU: the locale's `dateFormats`/`timeFormats`, a date and a time joined by
the `atTime` connector of the date's width, and where the resolved hour cycle is not the pattern's, its skeleton
without the day period and with the cycle's hour letter matched again. A Temporal value without all of a style's
fields gets Temporal's AdjustDateTimeStyleFormat: the matcher over the fields it has. For the text only, the model
reads one more cldr-json file than the generator, `timeZoneNames.json` (the `Etc/UTC` name), and writes the flexible
day period `zh-Hant`'s time patterns use from `supplemental/dayPeriods.json` as the generator reads it.

Node's V8 does not ship Temporal, so the case list the probe reads is the model's own, and a Temporal case is asked of
ICU as the component bag AdjustDateTimeStyleFormat matched:

```sh
python reference/format_matcher.py style-cases <cldr-json-root> > style-cases.tsv
node reference/probe-styles.js style-cases.tsv > icu-styles.tsv
python reference/format_matcher.py compare-styles <cldr-json-root> icu-styles.tsv
python reference/format_matcher.py golden-styles <cldr-json-root> icu-styles.tsv > reference/golden-styles.tsv
```

With Node 24.19 every row's text agrees, and 22 rows' `resolvedOptions()` differ for the reasons above: 20 quoted
literals V8 reads as fields, in the component bags the Temporal cases match to, and Japanese `hour12: true`. Jint's
text differs from the table only in the long zone name, which it writes in English in every locale; the test counts
those rows. `style-cases` and `compare-styles` take a file of locales as an extra argument: over the 641 cldr-json
locales ICU resolves to themselves the model agreed with Node on 33,951 of 33,973 rows, and the 22 that differ are data
— `fr-ML`'s connector as above, `haw`'s short date, whose `M=romanlow` override the resource drops (ICU writes `xii`),
`sr-Cyrl-ME`'s long UTC name (ICU's is in Latin script), and `tok`.

## Moving to a later CLDR release

1. Update `pin.json`: the versions and tag, each tarball's URL and npm `dist.integrity` (from
   `https://registry.npmjs.org/<package>/<version>`), the XML's URL and SHA-256, and `cldr-common`'s.
2. Run the generator. A validation failure is upstream data to read, not a list to widen: decide for each new entry
   whether it belongs in `KnownLetterExceptions` or `KnownNumberingOverrides`, with a comment saying what it is.
3. Update the expectations in `Jint.Tests/Runtime/IntlDateTimePatternDataTests.cs`: CLDR's values for a handful of
   locales, the locale count and the list of known letter exceptions. Check `IntlTimeZoneNameDataTests`' and the
   time zone name tests' values, `IntlRelativeTimePatternDataTests`' and `IntlRelativeTimeFormatTests`', and
   `IntlListPatternDataTests`' and `IntlListFormatTests`', against Node on an ICU built from the new release.
4. Regenerate [`reference/golden.tsv`](#the-format-matchers-reference-model),
   [`reference/golden-styles.tsv`](#datestyle-and-timestyle),
   [`reference/range-golden.tsv`](#the-interval-formats-reference-model) and
   [`reference/golden-calendars.tsv`](#the-other-calendars-table) from the new release.
5. Run `Jint.Tests`.

Update from a release, never entry by entry: the data is CLDR's own, under the Unicode License v3
([`CREDITS.txt`](../../CREDITS.txt)).
