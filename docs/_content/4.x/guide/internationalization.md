---
title: Dates, numbers and languages
description: Set the culture and the time zone, and add the languages that scripts write.
---
<!-- snippet: v4-culture -->
```csharp
var engine = new Engine(options => options
    .Culture(CultureInfo.GetCultureInfo("en-GB"))
    .LocalTimeZone(TimeZoneInfo.Utc));

string number = engine.Evaluate("(1234.5).toLocaleString()").AsString(); // 1,234.5
string date = engine.Evaluate("new Date(0).toString()").AsString(); // Thu Jan 01 1970 00:00:00 GMT+0000 …
```
<!-- endSnippet -->

Without these settings, scripts use the culture and the time zone of the computer. Set both when results must be the same everywhere.

:::caution[Two places ignore the time zone of the engine]
Up to 4.18.2, `Intl.DateTimeFormat` without a `timeZone` option and `Temporal.Now` use the time zone of the **computer**. Pass the zone in the script: `new Intl.DateTimeFormat('en', { timeZone: 'Europe/Helsinki' })`. `Date` and its `toLocaleString` use the zone of the engine.
:::

## Languages other than English

From 4.20, Jint alone writes dates, numbers and names in English, whatever culture you set. The package `Jint.Localization` adds all other languages, and the full history of the time zones:

```bash
dotnet add package Jint.Localization
```

```csharp
var engine = new Engine(options => options
    .UseLocalization()
    .Culture(CultureInfo.GetCultureInfo("de-DE")));
```

With the culture `de-DE`:

| Script | Up to 4.19 | From 4.20 | From 4.20 with the package |
|---|---|---|---|
| `(1234567.5).toLocaleString()` | `1.234.567,5` | `1,234,567.5` | `1.234.567,5` |
| `new Date(2026, 11, 24).toLocaleDateString()` | `24.12.2026` | `12/24/2026` | `24.12.2026` |
| `(9.5).toLocaleString(undefined, { style: "currency", currency: "EUR" })` | `9,50 €` | `€9.50` | `9,50 €` |
| `new Intl.DisplayNames(undefined, { type: "region" }).of("FR")` | `France` | `France` | `Frankreich` |

:::caution[Check this before you update to 4.20]
You need the package if a script calls `toLocaleString`, `toLocaleDateString`, `toLocaleTimeString` or `Intl` in another language than English. That is the language that the script names, or else that of `options.Culture`, or else that of the process. Search your scripts for `toLocale` and `Intl.`, or run `new Intl.NumberFormat().resolvedOptions().locale` in your engine: with a German culture, 4.20 alone answers `en-US`.
:::

These know every language without the package: `Intl.PluralRules`, `Intl.Collator`, `localeCompare`, `toLocaleUpperCase` and `toLocaleLowerCase`. Texts without a language, such as that of `toString()`, do not change.

The texts are those of CLDR 48.2, which browsers also use. They are the same on every operating system and .NET version, except for dates in the Chinese and Dangi calendars, which come from .NET. Jint 5 writes the same texts. Some differ from 4.19 also in English and with the package: [Dates, numbers and languages](../../upgrade/intl.md) lists the changes, and names the release of 4.x that has them.

Up to 4.19, separators and names of months come from .NET, so they can differ between computers. Lists and relative times are in English, German, Spanish and Polish. Units and names of countries, languages and time zones are in English.

Do not parse these texts. Another release can change them.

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
| `Intl.CldrProvider` (since 4.6) | English data | Names, currencies and patterns |
| `Temporal.TimeZoneProvider` (since 4.6) | `TimeZoneInfo` of .NET | Time zones and their history |
| `Temporal.CalendarProvider` (since 4.9) | Calendars of .NET | Dates outside the range of the .NET calendars, such as Chinese or Persian. It supplies the fields only; adding and subtracting use built-in rules |

From 4.20, `UseLocalization` sets the first two. To change single names and keep every language, call it first, and build your provider on the one that it has set:

```csharp
sealed class CreditNames(ICldrProvider localeData) : DefaultCldrProvider(localeData)
{
    public override string? GetCurrencyDisplayName(string locale, string code)
        => code == "XCR" ? "Credits" : base.GetCurrencyDisplayName(locale, code);
}

var engine = new Engine(options =>
{
    options.UseLocalization();
    options.Intl.CldrProvider = new CreditNames(options.Intl.CldrProvider);
});
```

:::caution[If you have a provider from before 4.20]
- It still runs, with English below it. For the other languages, call `UseLocalization` first and set your provider after it.
- If it passes questions on to `DefaultCldrProvider.Instance`, pass them to the provider that `UseLocalization` has set. `Instance` knows only English.
- Remove a copy of the samples `MeziantouCldrProvider.cs`, `IcuCldrProvider.cs` and `NodaTimeZoneProvider.cs`. The package does what they did.
:::
