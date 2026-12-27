---
title: Dates, numbers and languages
description: What changed in Intl and Temporal. Text now matches browsers.
---
Jint alone writes English. What this page says of other languages is true with the package
[`Jint.Localization`](../packages/jint-localization/index.md). Jint 4.20 already works this way, so most of these changes
come with it. With `options.Culture` set to `de-DE`:

| Script | Up to 4.19 | From 4.20 | With `UseLocalization()` |
|---|---|---|---|
| `(1234567.5).toLocaleString()` | `1.234.567,5` | `1,234,567.5` | `1.234.567,5` |
| `new Date(2026, 11, 24).toLocaleDateString()` | `24.12.2026` | `12/24/2026` | `24.12.2026` |
| `new Intl.RelativeTimeFormat().format(-2, "day")` | `vor 2 Tagen` | `2 days ago` | `vor 2 Tagen` |
| `new Intl.DisplayNames("de", { type: "region" }).of("FR")` | `France` | `France` | `Frankreich` |

{% include "changes", area: "intl" %}
