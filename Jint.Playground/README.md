# Jint.Playground

The Jint side of the documentation site's [playground](../docs/_content/playground.md): Jint compiled to WebAssembly, run in
a Web Worker. It is not a page and has no UI; the markup of the page is
[`docs/_includes/playground.html`](../docs/_includes/playground.html), and its scripts are in
[`docs/_content/assets/playground/`](../docs/_content/assets/playground/).

## Build it

```bash
dotnet run tools/docs/docs.cs -- inputs
```

That also builds the API reference. It runs `dotnet publish` and copies `wwwroot/` (this project's `worker.js` and the `_framework/` folder) to
`docs/_content/playground-runtime/`, which Douze serves and copies into the site as is.
[`.github/workflows/docs.yml`](../.github/workflows/docs.yml) does the same before building the site. No workload
is needed: the publish is trimmed and interpreted, without ahead-of-time compilation.

The project is deliberately not in `Jint.slnx`: the solution-wide build and test legs of every operating system would
otherwise restore and build the WebAssembly SDK for a project that only the documentation deploys.

## How a run works

- **Two workers, one protocol.** The page sends `{ code, options }` and receives console lines as they are printed,
  then a result: `ok` with the formatted completion value, `error`, `timeout` or `stopped`. Jint runs in a module
  worker (`wwwroot/worker.js`, which boots .NET once and keeps it); the browser's engine runs in a worker created
  from a Blob inside an `<iframe sandbox="allow-scripts">`, so code from a shared link has an opaque origin and
  cannot reach the site's storage. The price is that this worker is not a secure context: `crypto.subtle` and
  `crypto.randomUUID` do not exist there.
- **One formatter.** `docs/_content/assets/playground/runtime/format.js` is evaluated inside both engines before the
  code, and prints console arguments and results the way Node's `util.inspect` does, without running getters. So the
  Compare tab shows differences between the engines rather than between two printers.
- **A deadline of its own.** `PlaygroundRunner` evaluates the script or module with `EvaluateAsync` or `ImportAsync`,
  then pumps `engine.Tasks` until nothing is scheduled. `LimitExecutionTime` counts the time the engine works, not the time
  it waits (see [`Jint/Constraints/AGENTS.md`](../Jint/Constraints/AGENTS.md)), so it stops a loop but not a
  `setInterval` that does little: the pump has its own deadline, and the page terminates a worker that outlives it.
- **Nothing blocks.** Browser WebAssembly has no threads, so every wait is an `await` back to the worker's event loop.
- **No CLR interop.** The `Jint.Runtime.Interop.ReflectionEnabled` feature switch is off, as in
  `Jint.TrimmedExample`, which trims the reflection-based interop away and keeps the trim analysis clean.

## Known differences from Jint on desktop .NET

- `Date.prototype.toString()` prints a time zone abbreviation (`PDT`) instead of its name: .NET on WebAssembly ships
  time zone rules without localized names.
- The browser's time zone and culture are .NET's current ones unless the options name others.
