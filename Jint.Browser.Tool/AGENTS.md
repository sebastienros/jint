# The `jint-browser` command line

Governs `Jint.Browser.Tool/` and `Jint.Tests.Browser/Tool/`. The `mcp` command serves what
[`Jint.Browser.Mcp`](../Jint.Browser.Mcp/AGENTS.md) describes.

- **This project gets no friend access to `Jint.Browser`.** It shows that the public API is enough. When something is
  missing, publish a documented `Page` member over the existing internal one. Do not copy code here.
- A target is a selector, a `ref=` from a snapshot, or a `role=`, `label=` or `text=` locator, joined with `>>`. Only
  `Runtime/ElementLocator` decides which. A `ref=` number is not the protocol's `backendNodeId`, and it ends with its
  document.
- An unknown option is a usage error, not the next argument. An option that a command cannot use is refused, not ignored.
- The exit codes are a contract. A new one changes `ExitCode`, `--help` and the README.
- Standard output is the answer, and everything else goes to standard error, a page's errors too. While `mcp` runs, standard
  output is the protocol: print nothing. Output is UTF-8 without a byte order mark.
- Keep `Program.cs` empty of logic. The tests run `ToolProgram.RunAsync`.
- `mcp` hardens its pages unless it gets `--trusted`. The other commands harden only with `--untrusted`.
- Only `eval` runs a script of the user. The dumps read through `Page`. Add no output format around them.
- Every package reference is one more download for each user. That is why the parser is `CommandLine.cs`.
- The nightly run of `wpt-scoreboard.yml` depends on the defaults of `serve`. Check it when you change one.

## Packaging

- Set Native AOT on this project only. A global `PublishAot=true` reaches Jint's older targets and its generators, and fails.
- The distribution build sets `BrowserToolNative=true` and builds `net10.0`. Ordinary builds are managed.
- Suppress no trimming warning. The distribution workflow rejects new ones outside `Jint/`.
- No pull request runs the native builds. After a change to packaging, start `browser-tool.yml` by hand.
- `PublishedToolTests` run only when `JINT_BROWSER_TOOL` is set. `JINT_BROWSER_TOOL_VERSION` names the version they expect.
- Do not turn on server GC or the instruction set `apple-m1`. Server GC gains at most 13% on the largest page and takes 2 to
  5.6 times the memory. `apple-m1` gains nothing.
- NuGet shows `README.md`. It has to say that this browser renders nothing.
