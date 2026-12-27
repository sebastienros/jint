---
title: "Jint.Localization"
description: "Let scripts write every language, and know the full history of every time zone."
---
Jint alone writes dates, numbers and names in English. This package adds the other languages of CLDR 48.2, and the time
zones of the tz database.

## Install

Until Jint 5 is released, [register the preview feed](../../guide/preview-packages.md) first:

```bash
dotnet add package Jint.Localization --prerelease
```

Jint 4.x has this package from 4.20, without a preview feed: see
[Languages other than English](../../4.x/guide/internationalization.md#languages-other-than-english).

## Use it

<!-- snippet: localization-use -->
```csharp
var engine = new Engine(options =>
{
    options.UseLocalization();
    options.Culture = CultureInfo.GetCultureInfo("de-DE");
    options.TimeZone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");
});

string text = engine.Evaluate("new Date(0).toLocaleString()").AsString(); // 1.1.1970, 01:00:00
```
<!-- endSnippet -->

`UseLocalization` is an extension method in the namespace `Jint`. The order of these settings does not matter.

## What it changes

With `options.Culture` set to `de-DE`:

| Script | Jint alone | With the package |
| --- | --- | --- |
| `(1234567.5).toLocaleString()` | `1,234,567.5` | `1.234.567,5` |
| `new Date(2026, 11, 24).toLocaleDateString()` | `12/24/2026` | `24.12.2026` |
| `new Intl.RelativeTimeFormat().format(-2, "day")` | `2 days ago` | `vor 2 Tagen` |
| `new Intl.DisplayNames("de", { type: "region" }).of("FR")` | `France` | `Frankreich` |
| `Intl.NumberFormat.supportedLocalesOf(["de", "en-GB"])` | `en-GB` | `de`, `en-GB` |

A locale without data becomes `en-US`, and `resolvedOptions().locale` says so. That is also true for the culture of the
engine.

These know every language without the package: `Intl.PluralRules`, `Intl.Collator`, `Intl.Segmenter`, `Intl.Locale`,
`localeCompare`, `toLocaleUpperCase` and `toLocaleLowerCase`.

### Time zones

Jint alone takes the offsets of .NET. They are right for current dates in most zones, but on Windows .NET knows little of
the past:

| In `Europe/London` | Jint alone on Windows | With the package |
| --- | --- | --- |
| `new Date(0).getHours()` | `0` | `1` |

With the package, `Date`, `Intl.DateTimeFormat` and `Temporal` all use the tz database. A `TimeZoneInfo` that you made
yourself keeps its own rules.

## Keep your own settings

A `CldrProvider`, `TimeZoneProvider` or `TimeSystem` that you set after `UseLocalization` replaces that part of it. A
`TimeSystem` that you set before stays too.

A provider that implements `ICldrProvider` itself keeps every language for what it does not answer, when you set it after
`UseLocalization`. If it passes questions on, pass them to the provider that `UseLocalization` has set:
`DefaultCldrProvider.Instance` knows only English.

To change single names, derive from `DefaultCldrProvider` and build your provider on the one that is set:

<!-- snippet: localization-provider -->
```csharp
var engine = new Engine(options =>
{
    options.UseLocalization();
    options.Intl.CldrProvider = new CreditNames(options.Intl.CldrProvider);
});
```
<!-- endSnippet -->

<!-- snippet: localization-provider-class -->
```csharp
sealed class CreditNames(ICldrProvider localeData) : DefaultCldrProvider(localeData)
{
    public override string? GetCurrencyDisplayName(string locale, string code)
        => code == "XCR" ? "Credits" : base.GetCurrencyDisplayName(locale, code);
}
```
<!-- endSnippet -->

## Good to know

- Call it for each engine that needs it. Engines with and without it can run side by side.
- A [worker](../../guide/web-apis/workers.md) gets options of its own: call it for them too.
- [Jint.Browser](../jint-browser/index.md) already uses it.
- The package needs exactly its own version of Jint. Update both together.
- A language takes memory when a script first uses it, and all engines share it.
- It works in trimmed and [Native AOT](../../reference/native-aot.md) applications.
