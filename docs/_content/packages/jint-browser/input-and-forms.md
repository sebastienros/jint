---
title: "Input and forms"
description: "Click, type, choose files and submit forms as a user does."
---
```csharp
await page.FillAsync("#email", "ada@example.org");
await page.SelectAsync("#country", "FR");
await page.SetInputFilesAsync("#avatar", ["/tmp/portrait.png"]);
await page.ClickAsync("#save");
```

The page receives trusted events, the same as from a DevTools client. A target is a CSS selector, a `ref=` or a locator; see [Name an element](dom-and-evaluation.md#name-an-element).

## Choose a method

| Method | What it does |
| --- | --- |
| `ClickAsync`, `DoubleClickAsync` | Scrolls to the element, clicks its centre, and waits for a navigation it causes |
| `FillAsync` | Replaces the value with one `input` event. Date and time controls also fire `change`; an invalid date throws `ArgumentException` |
| `TypeAsync(target, text)` | Keeps the value and sends each character as keys |
| `TypeAsync(text)` | Types at the focused element, for editors such as CodeMirror and Monaco |
| `PressAsync(key, modifiers)` | Presses a key at the focused element, or at the body |
| `PressAsync(target, key)` | Waits for a focusable target, focuses it and presses the key |
| `FocusAsync`, `BlurAsync` | Moves focus to the target, or away from it |
| `SelectAsync` | Chooses an option by value, then by visible text |
| `SetInputFilesAsync` | Reads the files into memory and selects them. `PageFile` gives content without a path; an empty list clears |
| `HoverAsync` | Sends `pointermove` and `mousemove`, and sets `:hover`; no `mouseenter` or `mouseover` |
| `ScrollToAsync(y)` | Scrolls the page |
| `TapAsync` | Taps an element or a point |

Modifiers are `KeyModifiers.Alt`, `Control`, `Meta` and `Shift`. An input without `multiple` keeps only the first file.

## When a method returns false

A method that names an element returns `false` when the target:

- does not exist;
- is not rendered (`display: none`, `hidden`, `visibility: hidden`, or inside a closed `<details>`). `SetInputFilesAsync` also works on a hidden file input;
- is inside an `inert` subtree (all but `ClickAsync`, `TapAsync`, `HoverAsync` and `SetInputFilesAsync`);
- is covered at its centre by another element (`ClickAsync`);
- is disabled, read-only or a control without a text or date value (`FillAsync`).

`true` means that the input was sent, not that the page reacted: a click on a disabled button returns `true`.

`ClickAsync` also returns `false` when the page moves the element during the click, so that the click lands elsewhere. Input was sent in that case, and it is not sent again.

By default these methods look once. `BrowserContextOptions.ActionTimeout` makes `ClickAsync`, `FillAsync`, `TypeAsync`, `SelectAsync`, `HoverAsync` and `SetInputFilesAsync` wait for a usable target. `FocusAsync`, `BlurAsync` and `PressAsync(target, key)` always wait, 30 seconds unless you pass a `timeout`.

`ClickAsync` first runs one requested animation frame and the timers due within 16 ms. A page that ignores clicks for longer, such as during a transition, needs a wait of your own.

## Submit a form

```csharp
PageResponse? response = await page.SubmitFormAsync("#login");
```

This runs validation, the `submit` and `formdata` events, and the GET or POST. The result is `null` when nothing matched, validation failed or the page cancelled the event.

Pressing Enter in a text field, or Enter or Space on a submit button, submits as in a browser. Enter on a focused link follows it.

:::note[Color inputs]
`<input type=color>` accepts CSS names, hex, RGB, HSL and HWB. An invalid color becomes black. The `alpha` attribute, `display-p3`, system colors and other color functions throw. `FillAsync` returns `false`, so set the value with a script and dispatch `input` yourself.
:::

## Drag with the mouse

```csharp
ElementBox? from = await page.BoundingBoxAsync("#card");
ElementBox? to = await page.BoundingBoxAsync("#done");

await page.MouseMoveAsync(from!.Value.X + 5, from.Value.Y + 5);
await page.MouseDownAsync();
await page.MouseMoveAsync(to!.Value.X + 5, to.Value.Y + 5, steps: 5);
await page.MouseUpAsync();
```

The pointer and its pressed buttons stay as they are between calls and navigations. `BoundingBoxAsync` returns `null` for an element without a box.

On a draggable element, a move of 4 pixels starts HTML drag and drop, from `dragstart` to `drop` and `dragend`. No `mouseup` or `click` follows a drag.

## Tap and emulate a phone

```csharp
var phone = await browser.NewContextAsync(new BrowserContextOptions
{
    Viewport = new Viewport(390, 844, 3),
    HasTouch = true,
});
var page = await phone.NewPageAsync();

await page.TapAsync("#save");
await page.SetViewportSizeAsync(320, 640);
```

A tap sends `touchstart` and `touchend`, then `mousemove`, `mousedown`, `mouseup` and `click`. The page prevents those four with `preventDefault()` on `touchstart`.

`HasTouch` and `SetTouchEmulationAsync(enabled, maxTouchPoints)` change only what a page **detects**: `ontouchstart`, `navigator.maxTouchPoints`, `(pointer: coarse)` and `(hover: none)`. A tap works without them.

`SetViewportSizeAsync` keeps the scale factor, and `SetViewportAsync` sets both. The page gets `resize` and media query `change` events, and may load another `srcset` image; `WaitForIdleAsync` waits for it.

## Emulate media settings

```csharp
await page.EmulateMediaAsync(new MediaEmulation { ReducedMotion = "reduce" });
await page.EmulateMediaAsync(new MediaEmulation { ColorScheme = "dark" }); // reduced motion stays
await page.EmulateMediaAsync(new MediaEmulation { ColorScheme = "" });     // back to the default
```

| Property | Values |
| --- | --- |
| `Media` | `screen`, `print` |
| `ColorScheme` | `light`, `dark`, `no-preference` |
| `ReducedMotion` | `reduce`, `no-preference` |
| `ForcedColors` | `active`, `none`. Removes shadows and gradients, but does not replace colors with system colors |
| `Contrast` | `no-preference`, `more`, `less`, `custom` |

`null` keeps a setting, an empty string clears it, and another value throws `ArgumentException`.

Viewport, touch and media settings stay after a navigation. Set the defaults in `BrowserContextOptions`, which wins, or in `BrowserOptions`: `Viewport`, `HasTouch` and `MediaEmulation`.

## Sign in with a passkey

```csharp
page.Context.AddVirtualAuthenticator(new VirtualAuthenticator());
await page.NavigateAsync("http://localhost:5000/login");
```

`navigator.credentials.create()` and `get()` then complete without a prompt, with ES256 keys and `none` attestation. `VirtualAuthenticator.Credentials` lists the passkeys. Add the same instance to another context to sign in there.

- Add it before you load the page. A document that is already open has no WebAuthn.
- Use `localhost` for a local site; an IP address is not a valid relying party.
