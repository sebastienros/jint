# XML documentation style

Every declaration of Jint's public API has a `<summary>`. The reader is an embedder with IntelliSense open, not a
maintainer with the file open.

`Jint.Tests.PublicInterface/PublicApiDocumentationTest.cs` fails when a public declaration has none.
`UndocumentedPublicApi.txt` beside it lists the old ones that are still missing; it may only get shorter.

## Rules

| Element | Rule |
| --- | --- |
| `<summary>` | One sentence, at most 25 words, with a period. Says what the member is or does. No `<para>` inside. |
| Property | Starts with `Gets` or `Gets or sets`, a `bool` with `Whether`. |
| Method | Starts with a verb such as `Registers`, `Converts`, `Returns`. |
| Default | One clause at the end of the summary: `Defaults to <see langword="true"/>.` |
| `<remarks>` | Only what a caller must do or avoid. One rule per `<para>`, at most four of them, each at most four lines. |
| `<param>` | A noun phrase: "The global property name." |
| `<example>` | Only when the signature does not show the call, such as a loop or two calls that belong together. At most 8 lines. |
| `<inheritdoc/>` | Counts as documented. Better than the same text twice. |

- **No history, benchmark results or reasons.** They help nobody who calls the member. Put them into a `//` comment
  beside the code, or into the `AGENTS.md` of the area.
- **Never nest a `<para>` in a `<para>`.** The build does not notice, but the test does.
- **On a `partial` type, put the comment on a part that every target framework compiles.** Inside
  `#if NET8_0_OR_GREATER` it is missing for `netstandard` and `net472`.

## Example

`Options.ConstraintOptions.StackOverflowGuard`, before:

```xml
<para>
It measures the stack rather than counting calls, so it covers every route into a function body
rather than only a call expression: […] Eighteen distinct routes reproduce the overflow, and the
engine's older probe sat in the call expression, so it saw one of them. […]
</para>
<para>
It is enabled by default because the alternative on an unbounded recursion is termination of the
host process. The probe is not free: the benchmark gate measured the recursion rows (<c>Fib</c>,
<c>DeepSum</c>, <c>Tak</c>) roughly 1.5–3% slower with it on […]
</para>
```

After, without the history and the measurement:

```xml
<summary>
Whether every entry into an interpreted function probes the remaining native stack and throws a
catchable <c>RangeError</c> when it runs low. Defaults to <see langword="true"/>.
</summary>
<remarks>
<para>
It is a backstop, not a policy: where <see cref="MaxRecursionDepth"/> is also set that limit fires
first, and where <see cref="MaxExecutionStackCount"/> is, a function continues on another thread before
this throws for it. Set it to <see langword="false"/> to recover the probe's cost when every script
is trusted and independently bounded. Read once, while the engine is being constructed.
</para>
</remarks>
```

## Shorten the list of missing summaries

Document an area, then write the list again and read its diff:

```bash
JINT_PUBLIC_API_DOCS=update dotnet test -c Release --project Jint.Tests.PublicInterface/Jint.Tests.PublicInterface.csproj -f net10.0
```

The test also fails when the list names a declaration that has a summary now, or that no longer exists. Never add a
line: a new public declaration ships documented.

No summary is needed on members whose text comes from another declaration: overrides, explicit interface
implementations, what the compiler adds to a record, and the members of a delegate. A constructor that is only
implicit needs one: declare it.
