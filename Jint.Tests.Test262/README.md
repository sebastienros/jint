To generate test suite, run:

```
dotnet tool restore
dotnet test262 generate
```

A build does this for you whenever `Test262Harness.settings.json` or `.config/dotnet-tools.json`
changes. The generator pinned in `.config/dotnet-tools.json` and the `Test262Harness` library pinned
in `Directory.Packages.props` come from one release and carry the same version; the build fails while
they differ.

The test run downloads the archive for the generated suite's exact `SuiteGitSha` into a unique
staging directory, verifies the pinned corpus content digest, and atomically publishes it to the
cache. Transient acquisition failures are retried up to three times. Set `JINT_TEST262_CACHE` to
choose the directory that holds `test262-<sha>.zip`. Set `JINT_TEST262_OFFLINE=1` to require that
exact cached archive and disable network acquisition; a missing, partial, corrupt, or mismatched
archive fails the run rather than falling back to another corpus.

## Languages and time zones

The suite asks for languages other than English and for old offsets of time zones, so it calls `UseLocalization()` of
[`Jint.Localization`](../Jint.Localization/README.md).
