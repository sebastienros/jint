---
title: "Internationalization"
description: "Set the culture and the time zone that scripts see, add languages, and change locale data."
---
Set both, so that dates, times and numbers do not depend on the machine:

```csharp
var engine = new Engine(options =>
{
    options.Culture = CultureInfo.GetCultureInfo("en-GB");
    options.TimeZone = TimeZoneInfo.Utc;
});

var text = engine.Evaluate("(1234.5).toLocaleString()").AsString();
```

`Date`, `Intl.DateTimeFormat` and `Temporal.Now` use `TimeZone` when a script names no zone.

## Languages other than English

Jint alone writes English, whatever culture you set. For every other language add the package
[`Jint.Localization`](../packages/jint-localization/index.md):

```csharp
options.UseLocalization();
```

It also gives scripts the full history of time zones, of which .NET leaves out much on Windows.

## `Intl` and `Temporal` data

Names and patterns are those of CLDR 48.2, the same on every platform. The order in which `Intl.Collator` sorts comes
from .NET.

This is with `Jint.Localization`:

<div data-playground>

```js
const date = new Date(Date.UTC(2022, 11, 24));
const options = { weekday: "short", day: "numeric", month: "long", timeZone: "UTC" };

console.log(new Intl.DateTimeFormat("de", options).format(date));               // Sa., 24. Dezember
console.log(new Intl.DateTimeFormat("ja", options).format(date));               // 12月24日(土)
console.log(new Intl.DisplayNames("ja", { type: "language" }).of("fr"));        // フランス語
console.log(new Intl.ListFormat("cs").format(["a", "b", "c"]));                 // a, b a c
```

</div>

Some results differ from a browser:

- In the Chinese and Dangi calendars, a range between a month and its leap month names both, one between two cycles of
  sixty years has both years, and `resolvedOptions()` reports the year.
- A Japanese date before the Meiji era has its Gregorian year.
- Hebrew dates in `he` and `yi` have digits where CLDR writes Hebrew numerals.

## Replace locale data

| Option | Type | Decides |
| --- | --- | --- |
| `Options.Intl.CldrProvider` | `ICldrProvider` | Names, symbols, and defaults of a locale |
| `Options.Temporal.TimeZoneProvider` | `ITimeZoneProvider` | Time zones and their transitions |
| `Options.Temporal.CalendarProvider` | `ICalendarProvider` | The calendars that exist, and their arithmetic |

To change one value, derive from `DefaultCldrProvider`, `DefaultTimeZoneProvider` or `DefaultCalendarProvider`, and
override one member. A provider that should keep every language is
[built on the one of the package](../packages/jint-localization/index.md#keep-your-own-settings).

```csharp
sealed class MyCldr : DefaultCldrProvider
{
    public override string? GetCurrencyDisplayName(string locale, string code)
        => code == "EUR" ? "Space Credits" : base.GetCurrencyDisplayName(locale, code);
}

var engine = new Engine(options => options.Intl.CldrProvider = new MyCldr());
```

Set `TimeZone` to choose the zone of an engine: `GetDefaultTimeZone` of a provider answers only for an engine
without it.

### Defaults of a locale

These members can return `null` to keep the data of Jint. A keyword in the locale, such as `-u-hc-`, or an option of
the call comes first.

| Member | Used by |
| --- | --- |
| `GetWeekInfo` | `Intl.Locale.prototype.getWeekInfo` |
| `GetHourCycles` | `getHourCycles`, and the 12-hour or 24-hour clock of `Intl.DateTimeFormat` |
| `GetCalendars` | `getCalendars` |
| `GetDefaultCalendar` | The default calendar of `Intl.DateTimeFormat` |

The `Intl.Locale` methods pass the whole tag, with `-u-rg-` and `-u-sd-`. `Intl.DateTimeFormat` passes the locale it
matched, without extensions. To change the calendar in both places, override both members:

```csharp
sealed class HebrewByDefault : DefaultCldrProvider
{
    public override string? GetDefaultCalendar(string locale) => "hebrew";

    public override string[]? GetCalendars(string locale) => ["hebrew", "gregory"];
}
```

Hour cycles other than `h11`, `h12`, `h23` and `h24` are ignored, and so are calendars that Jint does not know.

### Names in dates

`GetMonthNames`, `GetWeekdayNames`, `GetEraNames` and `GetDayPeriods` replace a name where they return something else
than `DefaultCldrProvider`. `GetEraNames` applies only to the Gregorian calendar, and `GetDayPeriods` only to AM and
PM.

You cannot replace the patterns of dates, or names in `Intl.DisplayNames` other than those of currencies.

### Add a calendar

Override three members of `DefaultCalendarProvider`:

| Member | Returns |
| --- | --- |
| `GetSupportedCalendars` | The list of the base class and your identifier |
| `IsoToCalendarFields` | The fields of an ISO date in your calendar |
| `CalendarFieldsToIso` | The ISO date of such fields |

`Temporal` then accepts the identifier. If a conversion is missing, script gets a `RangeError`.
