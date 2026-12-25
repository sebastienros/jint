---
title: "DOM and evaluation"
description: "Run JavaScript in a page, find elements, and wait for a state."
---
```csharp
await page.SetContentAsync("<main><h1>Hello</h1></main>");

string? title = await page.EvaluateAsync<string>("document.querySelector('h1').textContent");
int headings = await page.CountAsync("h1");
string html = await page.ContentAsync();
```

## Run JavaScript

| To | Use |
| --- | --- |
| Read a value | `EvaluateAsync<T>("document.title")` |
| Pass data to the script | `EvaluateAsync<T>("arg => …", data)` |
| Wait for a promise | `EvaluateAndAwaitAsync<T>(…)`, with or without data |

`EvaluateAsync` does not wait for a promise. Return only the value you need: `window` and other cyclic graphs cannot be converted.

Pass data as an argument instead of building source text. Quotes and line breaks in it cannot change the script:

```csharp
int count = await page.EvaluateAndAwaitAsync<int>(
    "async arg => { const r = await fetch(arg.url); return (await r.json()).length; }",
    new { url = "/data" },
    cancellationToken);
```

With an argument, these rules apply:

- The script is a **function expression** and gets exactly one argument. Use an object or an array for several values.
- The argument is copied as JSON when you call. Later changes to your object are not seen.
- The result follows `JSON.stringify`: objects become `Dictionary<string, object?>`, arrays `object?[]`, numbers `double`, and `undefined`, `NaN` and infinities `null`. A cycle or a `BigInt` is an error.
- `T` can be a compatible CLR type or a scalar. Results are not deserialized into your own classes.

A rejected promise faults the task. Cancellation, closing the page or a new document ends the wait. Cancellation does not stop a script that is running; [`MaxTaskDuration`](budgets.md) does.

## Run a script before the page's own

```csharp
await context.AddInitScriptAsync(
    "seed => localStorage.setItem('theme', seed.theme)", new { theme = "dark" });
await page.AddInitScriptAsync("Element.prototype.scrollIntoView = function () {}");
```

- An init script runs in every **new** document of the main frame, before any markup is parsed. It does not run in the current document or in child frames.
- Scripts of the context run before those of the page, each in the order you added them. They also reach pages that are already open.
- A script that throws is recorded in `Page.Errors`, and the document still loads.

## Name an element

A target is a CSS selector, a [`ref=` of a snapshot](extraction.md), or a locator in Playwright's syntax. Locators run no page script.

```csharp
await page.ClickAsync("role=button[name=\"Next\"]");
await page.FillAsync("label=Email", "someone@example.com");
await page.ClickAsync("[data-group=type] >> role=checkbox[name=\"Integration\"]");
```

| Form | Finds |
| --- | --- |
| `role=button` | Elements with that computed role |
| `[name="Next"]`, `[name="Next"s]` | A role whose accessible name contains the text in any case, or is exactly the text |
| `[level=2]`, `[checked]`, `[checked=false]`, `[checked="mixed"]`, `[pressed]`, `[expanded]`, `[selected]`, `[disabled]` | A role in that state. A role that cannot have the state never matches |
| `[include-hidden]` | Also elements that a snapshot leaves out as hidden |
| `label=Email`, `label="Email"` | Controls by `aria-labelledby`, `aria-label` or `<label>`: part of it, or exact |
| `text=Save`, `text="Save"` | The deepest elements with that text: part of it in any case, or exact. Hidden text counts |
| `aria/Next[role="button"]` | Puppeteer's form: an exact name and an optional role |
| `css=…`, `internal:role=…`, `internal:label=…`, `internal:text=…` | CSS, and what a Playwright locator sends |
| `a >> b` | `b` inside each match of `a` |
| `a >> nth=1`, `a >> nth=-1` | The second or the last match |
| `a >> visible=true` | Only visible matches; `false` for the others |
| `a >> has-text=Save`, `has-text="Save"s`, `has-not-text=` | Matches that contain the text, are exactly the text, or do not contain it |

`nth=`, `visible=` and `has-text=` filter the part before them, so they cannot come first. Quote a `text=` value that contains an apostrophe.

A selector or locator that is not valid throws a `DomException` from `CountAsync` and `TextsAsync`. The input methods and `IsVisibleAsync` return `false`.

## Read a state

| Method | Result |
| --- | --- |
| `CountAsync(target, visibleOnly)` | Number of matches |
| `TextsAsync(target, visibleOnly)` | `textContent` of each match, not trimmed, with hidden descendants |
| `InnerTextAsync(target)` | `innerText`, or `null` when nothing matches |
| `IsVisibleAsync(target)` | `false` when nothing matches |
| `GetAttributeAsync(target, name)` | `null` when the attribute or the element is missing |
| `InputValueAsync(target)` | Current value of an `input`, `textarea` or `select`, else `null` |
| `IsCheckedAsync(target)` | State of a checkbox, a radio button or an `aria-checked` role; `null` for `mixed` and for other elements |
| `IsFocusedAsync(target)` | Whether it has focus. In a shadow tree this is the inner control |

**Visible** means `element.checkVisibility({ visibilityProperty: true })`: attached, without `display: none` or `hidden` on it or an ancestor, not `display: contents`, and not `visibility: hidden`. Opacity, `aria-hidden`, scrolling and covering elements do not count.

## Wait for a state

```csharp
bool ready = await page.WaitForCountAsync(".recipe", 3, TimeSpan.FromSeconds(5), visibleOnly: true);
bool paged = await page.WaitForUrlAsync("?page=2", TimeSpan.FromSeconds(5));
bool filled = await page.WaitForValueAsync("#search", new Regex("^asp"), TimeSpan.FromSeconds(5));
```

| Method | Waits until |
| --- | --- |
| `WaitForSelectorAsync` | A match exists, visible or not |
| `WaitForCountAsync` | There are exactly that many matches; `0` waits for them to go |
| `WaitForVisibleAsync` | The target is visible. With `visible: false`: hidden or missing |
| `WaitForTextAsync` | The page, or a target, contains a text. A target also accepts a `Regex` |
| `WaitForUrlAsync` | `Page.Url` equals a string, matches a `Regex` or passes a `Func<Uri, bool>`; `pushState` counts |
| `WaitForAttributeAsync` | The attribute has a value. `value: null`: it is absent, on an element that exists |
| `WaitForValueAsync`, `WaitForCheckedAsync`, `WaitForFocusAsync` | The control has that state |
| `WaitForAsync` | A JavaScript expression or function returns a truthy value |

- Every wait returns `false` at the timeout, looks at the current document each time, and does not block the page.
- `WaitForAsync` treats an exception as "not yet". At the timeout, the last exception is thrown. A syntax error or an exceeded budget ends the wait at once.
- Write `value: null` with its name in `WaitForAttributeAsync`; a positional `null` is ambiguous.
- A relative string in `WaitForUrlAsync` is resolved against the current URL, or against `BrowserContextOptions.BaseUrl` when it is set.
