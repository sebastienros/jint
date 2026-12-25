---
title: "Events and workers"
description: "Read page errors and console output, answer dialogs, and see what observers and workers do."
---
## Diagnostics and dialogs

```csharp
page.DialogOpened += (_, dialog) =>
{
    dialog.Accepted = true;
    dialog.PromptText = "answer";
};
```

The handler runs on the page thread; do not call back into the page from it. Without a handler, dialogs are dismissed. Dialogs do not block the page as a graphical browser dialog would.

Read script failures and console output from:

```csharp
IReadOnlyList<PageError> errors = page.Errors;
IReadOnlyList<string> messages = page.ConsoleMessages;
IReadOnlyList<PageConsoleMessage> entries = page.ConsoleEntries; // each with its ConsoleLogLevel
var consoleErrors = entries.Where(entry => entry.Level == ConsoleLogLevel.Error);
```

For console-only customization, set `BrowserOptions.ConsoleSinkDecorator` rather than registering a
general `ConfigureEngine` callback:

```csharp
var options = new BrowserOptions
{
    ConsoleSinkDecorator = sink => new LoggingConsoleSink(sink),
};
```

The decorator runs for each document before general engine configuration. It must return a non-null
`Jint.WebApi.ConsoleSink`; forward messages to the supplied sink to retain `Page.ConsoleMessages`.
Console-only decoration preserves native layout and collection caching. General engine callbacks
disable that reuse because they can install native writers that bypass browser invalidation.

## Observers and workers

`MutationObserver` delivers at the microtask checkpoint. `IntersectionObserver` and `ResizeObserver` deliver initial entries using the synthetic box model. With no real layout, an observed target is reported once as fully intersecting or at its current synthetic size.

A `Worker` runs on a thread of its own, with the network rules and limits of the page. `Page.Workers` is the number that are running. `SharedWorker` works [with limits](limitations.md#workers); service workers are not supported.
