# Agent instructions: the web-platform-tests

Governs `Jint.Tests/Wpt/`: the vendored files, the shim, the driver, the server and the exclusions.

`Vendor/` holds unchanged files from one upstream commit. This project runs the `.any.js` files against an engine, one test case
for each file. `Vendor/README.md` has the commit, how to update, and the files that are left out.

### Exclusions

- **A test that does not pass has a row in `WptTestRunner._exclusions`, with a category.** A row must match a failing test and no
  passing one, or the run fails. Write `\*` for a star that is part of a test's name.
- **A file that cannot report a single test goes into `_notVendored`**, with the reason. That is a file that throws at its top
  level, that never ends, or whose tests have no names. Name another file that tests the same behaviour, if there is one.
- **Do not change a vendored file.**

### Debt

- **`NeedsTriage` marks a fault that the engine still has to fix.** Record it in the change that adds the tests, and fix it in
  another.
- **`AssertsWhatNothingRequires` is not debt.** It needs a citation and a decision: no standard asks for what the test asserts.

### The count of failures

- **"Not passing" in the table of `Vendor/README.md` is an upper limit.** When it rises, find the regression.
- `JINT_WPT_CENSUS=update` rewrites the table and the check for changed files. It never raises that number
  (`WptCensusTests`). `update-raising-the-ceiling` does. Use it only when new test files are added.

### Network

- **No file reaches the network.** Only the files that `WptHarness.IsServerBacked` names get `fetch`, and only to the local
  `WptServer` (`request-bad-port` is answered in process). The files in `_localSchemeFiles` use `blob:` and `data:` URLs, and every
  other URL is refused for them. Tests check both lists.
- **`WptServer` has one origin.** A test about a second origin would see the same one, so leave it out.
- **What the server cannot resolve is a 500**, never the unchanged text. Otherwise a gap in the server looks like a fault of the
  engine.
- **The server copies upstream's Python handlers.** `WptServerTests` states what each does at the vendored commit; read the
  handlers again when the commit changes.

### The driver

- **`Prelude/testharness-shim.js` is ours.** `WptHarnessTests` proves for each assertion that it can fail. Add both cases for a
  new one: a shim that passes everything makes every result worthless.
- **An uncaught error in a callback fails the whole file**, unless the file calls
  `setup({allow_uncaught_exception: true})`.
- **`// META: variant=` is ignored.** One run covers all variants of a file.
- **One file runs on a controlled clock, `WptTimerClock`, and is pinned by its hash.** Do not add files by a name pattern. The
  clock is wrong for a file that also reads `Date`, `performance` or a worker.

### The browser lane

`Jint.Tests.Browser/Wpt/` loads the `.html` files into a real page. It uses these files, this server and these rules. Its
differences are in [its own file](../../Jint.Tests.Browser/Wpt/AGENTS.md).

- **Do not copy anything into that project.** It refers to this one; two copies would drift apart.
- **A vendored document must be in a folder that `WptCorpus.BrowserSuites` names**, or in a shared helper folder. Otherwise no
  lane runs it, and `EveryVendoredFileIsAccountedFor` fails.
