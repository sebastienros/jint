# Jint documentation

The documentation site is built with VitePress.

## Run locally

From the repository root:

```bash
cd docs
npm ci
npm run dev
```

VitePress prints the local URL, normally `http://localhost:5173/`.

## Build the production site

```bash
cd docs
npm ci
npm run build
npm run check-links
npm run preview
```

GitHub Actions runs the same production build for pull requests. A push to
`main` that changes the site or its workflow publishes the result to GitHub
Pages.

The link checker reads the generated site under its configured base path. It
validates internal pages, assets, and heading anchors without requesting
external URLs, so links to packages or services that are not published yet do
not block the build.

## Validate documentation changes

From `docs/`:

```bash
npm run test:tools
npm run samples:check
dotnet build snippets/Jint.Documentation.Samples/Jint.Documentation.Samples.csproj -c Release
npm run playground:publish
DOCS_BASE=/jint/ npm run build
DOCS_BASE=/jint/ npm run check-links
npm run lint
```

## Playground

The playground page (`playground.md`) runs JavaScript in Jint, compiled to
WebAssembly, and in the browser's own engine. Its Jint side is the
`Jint.Playground` project, which is published into `public/playground-runtime/`
(git-ignored). Publish it once before `npm run dev` or `npm run build`, and again
after changing the engine:

```bash
cd docs
npm run playground:publish
npm run dev
```

Without it, the page loads and runs code in the browser's engine only. The page
logic is under `.vitepress/theme/playground/`, and `npm run test:tools` tests its
link state, its option clamping, its output comparison, and the value formatter
both engines share. See [`Jint.Playground/README.md`](../Jint.Playground/README.md)
for how the two engines are isolated.

## Compiled C# samples

High-traffic examples are maintained as `#region docs:name` blocks in
`snippets/Jint.Documentation.Samples`. The sample project compiles in Release,
and the Markdown references each region with stable markers:

```markdown
<!-- snippet: name -->
<!-- endSnippet -->
```

Run `npm run samples:sync` after changing a sample. Commit the resulting
Markdown so GitHub, NuGet.org, and the documentation site all show the reviewed
code. CI runs `npm run samples:check` and fails if a block is stale or missing.

## Native parser documentation

The [docs-site API guide](packages/jint-htmlparser/index.md) covers standalone API usage with compiled
examples. The [package README](https://github.com/sebastienros/jint/blob/main/Jint.HtmlParser/README.md)
covers standalone embedding. The [contributor guide](https://github.com/sebastienros/jint/blob/main/Jint.HtmlParser/CONTRIBUTING.md)
covers parser contracts, regeneration, corpora and package verification, and the
[acceptance tracker](design/html-parser-completeness.md) records open gates. Markdown lint covers both
package and contributor documents; the instruction guardian tests check parser routing and local anchors.
