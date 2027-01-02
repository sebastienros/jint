# Jint documentation

The pages of <https://sebastienros.github.io/jint/>, built with [Douze](https://github.com/sebastienros/douze). You need the .NET SDK and nothing else.

| Folder | What is in it |
|---|---|
| `_content/` | The pages. `guide/`, `packages/`, `reference/` and `architecture/` describe Jint 5, `4.x/` the stable version, `upgrade/` the way from one to the other |
| `_data/` | Menus (`sidebar.yml`, `sidebars/`), versions, redirects, `changes/`, one file per change from 4.x to 5, and `comparison.json`, which `Jint.Benchmark/write-engine-comparison.ps1` writes |
| `_includes/` | What differs from the theme of Douze |
| `_scripts/` | The code editor of the playground, made with CodeMirror. The build downloads the packages of `package-lock.json`, without Node.js |
| `snippets/` | The samples that the pages show. They compile |
| `tests/` | Tests of the playground's scripts |
| `design/`, `integration/`, `releases/`, `benchmarks/` | Notes for contributors. They are not on the site |

## Write

From the root of the repository:

```shell
dotnet tool restore
dotnet douze serve -s docs
```

The site opens at <http://localhost:8080/jint/> and reloads when you save. The API reference and the playground are missing until you run `dotnet run tools/docs/docs.cs -- inputs` once, which builds them from the code.

- Say first what the reader came for, then the rules, then the rare cases. Prefer a sample or a table to a paragraph.
- Each page has a `title` and a one-sentence `description` in the front matter. The site shows both, so the text does not repeat them.
- Link to other pages with relative paths to their files, such as `constraints.md#limit-one-call`.
- A diagram is a `mermaid` block with a title and an `accDescr`. It replaces text, and is at most three boxes wide, to fit a phone.

## Show a sample

Write it as a region in `snippets/Jint.Documentation.Samples`, or in `snippets/Jint.Documentation.Samples.V4` for a page of 4.x:

```csharp
#region docs:guide-evaluate
var answer = new Engine().Evaluate("6 * 7").AsNumber();
#endregion
```

Name it on the page, and run `dotnet run tools/docs/docs.cs -- samples`, which copies the code between the two comments. Commit the page too: GitHub and nuget.org show it as well.

```markdown
<!-- snippet: guide-evaluate -->
<!-- endSnippet -->
```

## Record a change for the upgrade guide

A pull request that changes what an application on 4.x relies on adds one file to `_data/changes/`, also when everything still compiles. The upgrade guide builds its tables from them.

```yaml
page: limits
kind: change
title: "`LimitExecutionTime` counts work, not waiting"
v4: "The clock ran on while the script awaited; the script then failed with `TimeoutException`."
v5: "The clock stops while the engine waits. `PromiseTimeout`, 10 seconds by default, still limits the wait."
todo: "To limit the total time, pass a `CancellationToken` to the `*Async` call. `OperationDeadlineConstraint` acts only when script runs."
refs: [4955]
```

| Field | Value |
|---|---|
| `page` | The page of `_content/upgrade/` that shows it |
| `title` | Names the change, in at most 12 words |
| `kind` | `change` if a reader may have to act. `fix` if the old result was wrong and nobody has to do anything: then `v4`, `v5` and `todo` are left out |
| `v4`, `v5`, `todo` | At most 20 words each. A test checks it. Longer explanations belong on the page of the feature |
| `restore` | Optional: the code that brings the old behavior back |
| `must` | `true` if code no longer compiles or common code breaks. These rows come first |
| `also` | Optional: a release of 4.x that already behaves like 5, such as `"4.18.2"`, or `"the next 4.x"` |
| `refs` | The issue or pull request, which has the reasons |

A renamed or removed name goes into the tables of `_content/upgrade/names.md`. A new feature goes on its page and needs no file.

## After a release of 4.x

1. In `_data/versions.yml` set `package`.
2. In `_data/changes/` replace `the next 4.x` with the new version. The upgrade guide then lists these changes as already known.
3. Run the check below: it compiles the samples of 4.x against the new release.

No page needs a new number, because the site says "4.x". On a page of 4.x, name a release only where one changed something, in words
that stay true: "Up to 4.18.2, …" for a fault that is fixed, and "(since 4.16)" for a feature that came later.

## Check

```shell
dotnet run tools/docs/docs.cs -- build
```

compiles the samples, builds the API reference and the playground, builds the site into `_site/`, and fails on a dead link, a missing heading or an old copy of a sample. It is what the pull request runs. After a change to the playground's scripts also run `node --test docs/tests/*.test.mjs`.

Dependabot updates the packages of the editor. To do it by hand, run `npm update --package-lock-only` in `docs/`.
