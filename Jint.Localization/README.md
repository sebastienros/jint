# Jint.Localization

Lets [Jint](https://github.com/sebastienros/jint), the JavaScript interpreter for .NET, write every language of Unicode
CLDR. Jint alone writes dates, numbers and names in English. It also gives scripts the full history of time zones.

```bash
dotnet add package Jint.Localization
```

```csharp
var engine = new Engine(options =>
{
    options.UseLocalization();
    options.Culture = CultureInfo.GetCultureInfo("de-DE");
    options.TimeZone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");
});

string text = engine.Evaluate("new Date(0).toLocaleString()").AsString(); // 1.1.1970, 01:00:00
```

The package needs exactly its own version of Jint, so update both together.

A host with an `ICldrProvider` of its own calls `UseLocalization()` first and sets `options.Intl.CldrProvider` after it. A
provider that passes questions on passes them to the one `UseLocalization()` has set: `DefaultCldrProvider.Instance` knows only
English.

## Requirements

.NET Standard 2.0, so .NET Framework 4.6.2 and every later .NET. The package is AOT-compatible.

Licensed under BSD-2-Clause. The locale data is from Unicode CLDR, under the Unicode License v3: see `CREDITS.txt` in the
package.
