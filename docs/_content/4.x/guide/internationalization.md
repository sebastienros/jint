---
title: Dates, numbers and languages
description: Set the culture and the time zone, and know which languages 4.x can write.
---
<!-- snippet: v4-culture -->
```csharp
var engine = new Engine(options => options
    .Culture(CultureInfo.GetCultureInfo("de-DE"))
    .LocalTimeZone(TimeZoneInfo.Utc));

string number = engine.Evaluate("(1234.5).toLocaleString()").AsString(); // 1.234,5
string date = engine.Evaluate("new Date(0).toString()").AsString(); // Thu Jan 01 1970 00:00:00 GMT+0000 …
```
<!-- endSnippet -->

Without these settings, scripts use the culture and the time zone of the computer. Set both when results must be the same everywhere.

:::caution[Two places ignore the time zone of the engine]
Up to 4.18.2, `Intl.DateTimeFormat` without a `timeZone` option and `Temporal.Now` use the time zone of the **computer**. Pass the zone in the script: `new Intl.DateTimeFormat('en', { timeZone: 'Europe/Helsinki' })`. `Date` and its `toLocaleString` use the zone of the engine.
:::

## What is written in which language

Jint contains English data. Some parts come from the cultures of .NET.

| Text | Languages |
|---|---|
| Decimal and group separators | Those of the .NET culture |
| Names of months | Those of the .NET culture |
| Lists (`Intl.ListFormat`) and relative times (`Intl.RelativeTimeFormat`) | English, German, Spanish and Polish. English for all others |
| Units, names of countries, languages and time zones | English in almost all languages |
| Order of the parts of a date | Simplified. The text can differ from that of a browser |

Do not parse these texts, and do not compare them with the output of a browser. Results can also differ between .NET versions and operating systems. Jint 5 writes [the same text as browsers](../../upgrade/intl.md) in most cases.

## Add your own data

<!-- snippet: v4-providers -->
```csharp
var engine = new Engine(options =>
{
    options.Temporal.TimeZoneProvider = timeZones;
    options.Temporal.CalendarProvider = calendars;
    options.Intl.CldrProvider = cldr;
});
```
<!-- endSnippet -->

| Option | Default | Replace it for |
|---|---|---|
| `Intl.CldrProvider` (since 4.6) | English data and .NET cultures | Names, currencies and patterns of other languages |
| `Temporal.TimeZoneProvider` (since 4.6) | `TimeZoneInfo` of .NET | The complete history of time zones |
| `Temporal.CalendarProvider` (since 4.9) | Calendars of .NET | Dates outside the range of the .NET calendars, such as Chinese or Persian. It supplies the fields only; adding and subtracting use built-in rules |

Two providers are ready to copy. They are part of the tests of Jint and use the MIT license. They are not a package, so their code can change:

- [`NodaTimeZoneProvider.cs`](https://github.com/sebastienros/jint/blob/4.x/Jint.Tests.Test262/NodaTimeZoneProvider.cs), with the package `NodaTime`
- [`IcuCldrProvider.cs`](https://github.com/sebastienros/jint/blob/4.x/Jint.Tests.Test262/IcuCldrProvider.cs), with the package `ICU4N`
