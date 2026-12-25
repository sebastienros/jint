# The web-platform-tests browser lane

Governs `Jint.Tests.Browser/Wpt/`: the driver, the overlays, the tables and the census. The corpus, the pin, the server and the
words of the tables are shared with [the engine's lane](../../Jint.Tests/Wpt/AGENTS.md), and its rules hold here too.
[`README.md`](README.md) says what is here and what the lane found.

## Cases

- One corpus and one pin, in `Jint.Tests/Wpt/Vendor/`. Keep no copy here. `Jint.Tests` does not reference `Jint.Browser`.
- **A case is a path at one variant**, such as `dom/events/handler-count.html?element`. Every key in every table is a case,
  except in `NotVendored` and `FrameBodies`. No spelling means "all variants": a failure in one says nothing about another.
- The server makes a wrapper for each `.any.js` file, so the engine's files run here again. The two lanes may disagree.
- A vendored document that only serves another one is a row in `FrameBodies`.

## Where a failure goes

- **A document that produces no report is a `NotVendored` row, not an exclusion.** That is an error of the harness, a timeout, or
  a page that replaced itself.
- **An exclusion matches at least one failing test and no passing one.** When a fix makes it wrong, the run fails until you
  remove it.
- `NeedsTriage` means a defect that somebody has to fix. The README names each one.
- A document that needs a touch device is a row in `TouchDocuments`, not an exclusion. Its tests then run.
- Each failing test belongs to one cause in `WptBrowserExclusions.Causes`. The name of the cause is also the key of its row in
  the README.
- The nightly scoreboard ([`tools/wpt-scoreboard/`](../../tools/wpt-scoreboard/README.md)) is not a gate. A failure there is not
  an entry here.

## The census

- **"Not passing" only falls.** `JINT_WPT_BROWSER_CENSUS=update` refuses a higher number. The spelling
  `update-raising-the-ceiling` is for a new corpus that brings new failures, and for nothing else.
- An error of the harness makes a census invalid. Do not count it as zero tests, and do not run it again silently.
- The measured part runs on Windows only and only when you ask for it, because a loaded machine can cause a timeout.

## The driver and its overlays

- `testharnessreport.js` and `testdriver-vendor.js` pass strings only, because a value belongs to the page's thread.
- Input goes to `InputDispatcher`, as a protocol client's does. A `test_driver` call that is not implemented stays a rejection:
  a silent success would fail later, where nobody can read it.
- Find the page of a report from its engine (`PageRuntime.Find`). Several pages run at once.
- Uncaught errors are the harness's business. Only `BudgetExceeded` is the driver's, because no script hears of it.
- **`MaxTaskDuration` is infinite and the driver has its own deadline, so a page in an endless loop hangs the lane.** List such a
  document as `NotVendored` and name the defect.
- The culture is the invariant one, so that the result does not depend on the machine. The URL filter allows only the test
  server.

## Adding a suite

1. Vendor its documents and helpers into `Jint.Tests/Wpt/Vendor/` as its [README](../../Jint.Tests/Wpt/Vendor/README.md) says,
   and add the directory to `WptCorpus.BrowserSuites`.
2. Give the suite a `[TestCaseSource]` in `WptBrowserTestRunner`. Two tests fail until every case has a source and every document
   is accounted for.
3. Run it, then write the tables from what it reported, not the other way round.
4. Run the census with `JINT_WPT_BROWSER_CENSUS=update`, and describe the suite in `README.md`.

A directory that both lanes use has its `NotVendored` rows in each. Neither table names a file the other vendors.
