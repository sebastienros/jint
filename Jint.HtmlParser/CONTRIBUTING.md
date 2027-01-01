# Contributing to Jint.HtmlParser

Read [AGENTS.md](AGENTS.md) and the repository [instructions](../AGENTS.md) before editing.
The [package pages](../docs/_content/packages/jint-htmlparser/index.md) own supported embedding usage, parse defaults
and [threading limits](../docs/_content/packages/jint-htmlparser/limits-and-threading.md#share-immutable-inspection-safely).
This guide owns implementation and verification recipes. The [architecture](../docs/design/html-parser.md)
and [acceptance tracker](../docs/design/html-parser-completeness.md) retain design history and open gates;
current contracts here take precedence over historical typed CSS proposals.

## Verification and acceptance

Run fresh Release builds and relevant tests. The package ships net10.0 and net11.0; exercise both in CI.
A locally restricted framework run is partial evidence, not permission to remove a shipped framework.
For a focused .NET 10 run from the repository root:

```sh
dotnet test --project Jint.Tests.HtmlParser/Jint.Tests.HtmlParser.csproj -c Release --framework net10.0
# Instruction routing, links and CRLF size budgets:
dotnet test --project Jint.Tests/Jint.Tests.csproj -c Release --framework net10.0 \
  --filter 'FullyQualifiedName~AgentInstructionFileTests' --timeout 30s
```

Review public API snapshots in `Jint.Tests.HtmlParser/Parsing/Verify/` when signatures change.
Browser integration changes also need the Browser suite and its internal-surface snapshot; do not
accept snapshots as a substitute for verifying observable behavior.

ACC-06 remains open. The package stays experimental even for repository GA version inputs: a prerelease
version such as `5.0.0-preview.123` is kept, a stable one becomes `5.0.0-experimental-<BuildNumber>`
(`-0` without a build number), also for an explicit `Version` or `PackageVersion`. Promotion needs a reviewed
policy change and external acceptance evidence, not only friend tests. Browser's packed dependency must
be an exact range around the calculated parser version because it binds parser internals. Treat NuGet
NU1608 as an error in integrations that directly override that dependency.

### Regeneration

Generated C# is reviewed output, not the source to edit. Change the vocabulary inputs or generator,
regenerate, inspect the diff and run both currency checks and generator tests:

```sh
python3 -B Jint.HtmlParser/Html/generate_known_names.py --check
python3 -B Jint.HtmlParser/Parsing/generate_parser_lookups.py --check
python3 -B -m unittest discover -s Jint.HtmlParser/Html -p test_generate_known_names.py
python3 -B -m unittest discover -s Jint.HtmlParser/Parsing -p test_generate_parser_lookups.py
```

Omit `--check` to regenerate. [Known-name recognition](Html/known-name-lookup.md) describes the proof
and inputs. `Html/generate_entities.py` verifies the pinned WHATWG entity input hash; retain its pin and
review any update against the current HTML Standard. CI runs the lookup checks and Python tests.

### Parser corpora

`Jint.Tests.HtmlParser/Html/TreeConstruction/Corpus/corpus.lock.json` pins the vendored html5lib
bytes and license. Verify offline with `python3 tools/sync_html5lib_corpus.py`; `--download` restores
that exact pin. Never edit upstream fixtures to make a result pass. `Html5libCorpusTests` checks the
file digests, 1,792 inert cases and precise `file:ordinal:mode` exclusions. Scripted fixtures are preserved
separately and require Browser execution. Every exclusion must name a failing case, the current-spec
reason and exact expected tree; stale exclusions fail. The historical pin does not override the living
HTML Standard. Keep current-spec authored coverage for each excluded algorithm.

The [XML corpus design](../docs/design/html-parser-xml-conformance.md) describes its string-input
profile, manifest exclusions and adapters. Its pinned download cache is integrity checked;
network-dependent corpus availability is separate from parser correctness. The shared parser lookup
CI job restores and verifies the pinned W3C archive, then runs the Python Japanese-input preparation
tests. These tests use only the verified archive; they do not need the Clark FTP archive.

```sh
python3 -B -m unittest discover -s Jint.Tests.HtmlParser/Xml/Conformance/Tools -p 'test_*.py' -v
```

### Packed consumers and Native AOT

Follow the [unsigned package-consumer recipe](../tools/html-parser-package-consumer/README.md).
Clear disposable feeds and caches, pack the actual packages, check framework assets, dependencies,
licenses and exact Browser/parser version alignment, then verify restored package provenance.
Run the no-friend parser probes and packaged Browser smoke probe. The shared
`html-parser-package-consumer.yml` CI workflow covers preview and GA inputs, both shipped frameworks,
and, in release builds only, a parser-only Linux net10.0 Native AOT publish/run. A regular-runtime Browser probe does not claim
Browser AOT compatibility. Preserve `IsAotCompatible` only with warning-free trimming/AOT evidence.
Private nuget.org trusted-publishing authorization remains an owner check before release.

When changing these Markdown files, run the build of the site from [the documentation instructions](../docs/README.md#check).
When you move a contract, update the links to it.

## Parser layers and demand

Parsing a document builds the structure needed by that document grammar, not every language embedded
in its text and attributes. Grammar implementations may live in this package; the browser consumer
decides when to invoke them. This follows the separation in Lightpanda's
[CSS parser](https://github.com/lightpanda-io/browser/blob/5932638bafb5c6584457c0cae037e6b395b265e5/src/browser/css/Parser.zig)
and [style manager](https://github.com/lightpanda-io/browser/blob/5932638bafb5c6584457c0cae037e6b395b265e5/src/browser/StyleManager.zig),
with its renderless text-value boundary, while retaining this package's existing selectors and media queries.

| Input | Structural layer | Consumer that demands interpretation |
| --- | --- | --- |
| HTML | Tokenization, tree construction, decoded attributes and text, required parser/control history | Browser script preparation/execution, resource scheduling, reflected attributes and control operations. Event handlers compile on first use, not while reading their attributes. |
| XML and SVG | Well-formedness, namespaces, entities and native nodes | Processing-instruction pseudo-attributes are parsed when read. Embedded CSS, JavaScript, URLs and SVG data remain text; no stylesheet or script execution occurs in the native parser. |
| CSS | Rule kinds and raw source spans; a streaming lexical scan finds balanced boundaries without retaining tokens or component trees | Browser CSSOM reads or styling explicitly parse the requested rule lists. Conditional bodies remain raw until applicable, or until explicitly inspected through CSSOM. |
| Media queries | Raw condition text | Matching, serialization or indexed CSSOM reads explicitly parse the condition with the current operation's work budget. Import loading does not need that interpretation. |
| Selectors and XPath | Document construction does not compile either language | Query APIs compile their arguments; stylesheet selector compilation happens when its containing rule list is demanded. |
| CSS declarations and functions | Names, raw value text and importance | CSSOM reads/mutations parse declaration syntax on demand; a limited visibility/layout grammar gate rejects invalid literal declarations, while other values remain text. |

The internal `CssParser` entrypoints make these boundaries explicit:

```csharp
var rule = CssParser.ParseMediaRule(rawRuleText, work); // Raw prelude and body slices.
var media = CssParser.ParseMediaQueryList(rule.Prelude, work);
var children = CssParser.ParseRuleList(rule.Body.Value.Text, work);
var declarations = CssParser.ParseDeclarationList(rawDeclarations, work);
```

String and source-slice overloads let the next parser run independently while preserving original
UTF-16 offsets. `ParseMediaRule` does not interpret its condition or body. Browser integration uses
the block-context overload of `ParseRuleList` for mixed declaration/nesting recovery. The existing
public `MarkupParser.ParseCss*` APIs still return the explicitly requested complete syntax; the new
layer-specific entrypoints and mutable CSSOM remain internal.

`NativeCssParsing` in `Jint.Browser` owns parse-result caches, source generations and invalidation.
Native rule-list and media-list getters only read already parsed data; they have no `IsDeferred`
state and cannot invoke parsers. Raw slices retain only their source string and offsets, not a token
tape, parser snapshot, diagnostic collector, cancellation token or engine callback. They can keep the
source string alive, like source-backed HTML text.
The initial scan still checks lexical limits, nesting, cancellation and diagnostics.

Browser stylesheet installation retains source; import discovery promotes only the prefix needed to
find valid imports, not unrelated rules or nested bodies. The explicit internal validated-sheet parser
and CSSOM insertion parse the requested rule tree. Generic at-rules preserve text without
interpreting their bodies; retained media/nesting grammar limitations still fail only when demanded.

Each explicit parse uses the current operation's budget, publishes completed state only, preserves rule/list
identity and source offsets, and does not advance mutation stamps. Source replacement invalidates
pending work; detached descendants retain their historical parent links without mutating the old sheet.
Required history is not optional work: HTML repair, namespace/entity processing, radio/select state,
script ordering and resource discovery must still happen at their specification-defined points.

## HTML scanning

The UTF-16 tokenizer uses cached `SearchValues<char>` sets to append ordinary
text, names, attribute values and comment runs in bulk. Each run stays within
the current input slice and work quota; CR/LF preprocessing, diagnostics,
token limits and insertion markers retain their scalar handling. The scanner only
attempts a run in a state that has one, and not on the unit that ended the
previous run; both would fail, and each unit still costs one unit of work. Names still
use HTML's ASCII-only case folding. Common names use generated, length-first
decision trees with discriminating UTF-16 positions and wide integer comparisons.
Heavy vocabularies are split into one method per length so that each stays within
the JIT's budget.
Every character is verified before returning the canonical string literal;
no input string is materialized. A bounded, parse-local cache reuses other short
names before allocating strings. The generator, safety model and isolated
comparison are documented in [Known-name recognition](Html/known-name-lookup.md).
The cache uses xxHash3 over the UTF-16 bytes without an encoding allocation.
Long names and cache collisions remain correct without process-global interning.

Generated recognition also covers fixed HTML/SVG tree-construction names, XML
keywords and catalog identifiers, and CSS units, selectors, media features and at-rules. CSS keyword sets return canonical literals without
allocating a normalized string or scanning a space-delimited list. Property metadata is a data-only catalog.
The vocabularies and regeneration commands are documented in
[Parser-wide recognition](Html/known-name-lookup.md#parser-wide-recognition).

Parser dispatch uses `switch` statements or expressions for alternatives on the
same token-kind, mode, grammar or status enum. Guarded cases retain their original
priority and fallback behavior. Independent checks and sequential state updates
remain separate when more than one branch must execute; XML's character and
prefix recognition does not introduce enums solely to replace those checks.

Ordinary text and attribute values carry internal immutable source slices from
the tokenizer into the DOM. Each slice owns a reference to its source string and
exposes a `ReadOnlySpan<char>` internally. Entities, line normalization and
noncontiguous input fall back to owned decoded storage; only adjacent ranges of
the same source can coalesce without copying. Caller arrays and reusable
tokenizer buffers are never retained as immutable values.

Tokenizer slices stay immutable. DOM value storage keeps fixed offsets and a
separate string cache; concurrent materialization publishes the cache with an
atomic reference operation before releasing the original source reference.
Racing cold readers may allocate equivalent strings, but return the published
winner. No read rewrites a multi-field slice, and span readers can safely retain
either the original source or the materialized string.

Public `Text.Data` and `Attr.Value` remain strings. Their first read materializes
and caches the current value when needed; source-backed values then release their
reference to the larger input. Internal span consumers, including HTML
serialization, can read without materialization. Mutation, cloning and old-value
notifications preserve the existing string and ownership contracts.

This trades fewer copies for source retention: an unread value can keep its whole
input string alive, including on a detached node. Shared text/attribute storage
also has a layout cost for already materialized values such as XML input. The
DOM cache adds one reference per text/attribute value, without a per-value heap
object; tokenizer slices keep their existing layout.
Source slices are not a new public API or raw-markup provenance contract.

For supported immutable inspection and synchronization requirements, see
[Threading](../docs/_content/packages/jint-htmlparser/limits-and-threading.md#share-immutable-inspection-safely).

`HtmlParserValueAccessBenchmark` measures complete parsing plus string or span
consumption separately, so parse-only measurements cannot hide deferred work.

Named character references advance through a shared immutable trie built from
the pinned WHATWG table. Prefix recognition does not allocate candidate strings;
longest-match recovery and the attribute-specific semicolon rules remain part
of the tokenizer. `Html/generate_entities.py` verifies the pinned input hash
when regenerating the table.

## Tree construction hot paths

Parsing time is dominated by per-token tree-builder bookkeeping, not by the
spec algorithms themselves, so these structures are kept flat:

- Open-element lookup by name (`OpenNameIndex`) is a `Dictionary<string, List<int>>`
  for the HTML namespace, whose default string comparer starts non-randomized and
  switches itself on collisions. Foreign names use a lazily created tuple-keyed
  dictionary. Tuple keys always pay Marvin hashing; do not reintroduce them for HTML.
- The active formatting list is intrusive: each entry carries its own list, name
  and Noah's Ark key links, so pushing a formatting element allocates only the
  entry and its owned attribute copy. The fourteen formatting tag names index a
  fixed bucket array per marker (`FormattingNameIndex`), not a dictionary. Up to
  eight creation attributes are compared by scanning arrays; only larger sets get
  a counted map, so hostile input still cannot make a comparison quadratic.
- Prepared start-tag attributes reuse one builder-owned scratch array; only a
  formatting entry, which outlives the token, copies them. The tokenizer writes
  each token straight into the builder's slot (`TokenSlot`), because copying the
  reference-bearing token struct through a local costs a bulk write barrier.
- Body-mode character tokens are appended as one run, split only at U+0000
  (`AppendBodyCharacterRun`). Each `InsertText` call carries commit, live-range
  and mutation bookkeeping, so splitting at whitespace boundaries is not free.
- Named references walk the trie over the whole buffered span before falling back
  to per-character resumption.
- Insertion hooks that rarely apply (`HtmlSelectedContent`, `HtmlSelectMutations`,
  `HtmlFormAssociation`) are an inlined guard plus a `NoInlining` core. A large
  method with an early return still pays its full frame prologue on every insert.

DOM nodes keep only tree links and identity inline. Rarely set state (form and
radio indexes, slots, shadow roots, live ranges, iterators, mutation observers,
and on elements custom-element, template, select/option and shadow state) lives in
one lazily allocated `NodeRareData`/`ElementRareData`; attributes reuse the same
type for their live-range state. An element stores its attributes in an exact
`Attr[]` plus count rather than a `List<Attr>`.

Documents record which element kinds they have ever created or adopted
(`DocumentElementKinds`: `selectedcontent`, `base`). Consumers use the flags to
skip document-wide walks; the flags are conservative and never cleared.

Jint.Browser attaches to parsing through internal hooks that stay cheap when
unused: `MutationSubscription.OmitInertCharacterRecords` skips records for
parser-inserted text no observer can see, `INodeAdoptionObserver` replaces an
eager per-node creation-realm record with one adoption-time notification, and
`HtmlMetaInsertionCapture.MayContainMeta` gates meta scanning.
`BrowserPageParseBenchmark` measures a full page load of the same corpus as
`HtmlParserComparisonBenchmark`; the difference is Browser's per-page overhead.

## Temporary parsing buffers

Synchronous, method-local text assembly (CSS token values, XML attribute/line
normalization, the HTML/XML/CSS serializers, media queries) uses a stack-backed
`ValueStringBuilder` with pooled growth; serializers thread one builder by `ref`
instead of building and concatenating intermediate strings. Buffers retained
between HTML tokenizer yields or XML entity frames are a reusable `CharBuffer`,
which exposes its content as one span so names can be compared and interned
without allocating. Completed values own their strings, and pooled buffers are
returned on success, errors and cancellation. `StringBuilder` remains only where
a builder outlives one call (processing-instruction attribute scanning) or the
path is cold (XPath guards, range text, option labels).

The `ValueStringBuilder` implementation is copied from [.NET's pinned source](https://github.com/dotnet/dotnet/blob/9cc5eb8d49d3381ff9890b959faca397b8d537e7/src/runtime/src/libraries/Common/src/System/Text/ValueStringBuilder.cs),
with only namespace and formatting changes. Its [MIT license](Parsing/ValueStringBuilder.LICENSE.txt)
is included in the package. The parser does not acquire a dependency on the Jint engine
to reuse its separate, engine-specific builder.

Other allocation rules the hot paths rely on:

- A string is returned unchanged when nothing needs escaping, normalizing or
  lowercasing; check with `SearchValues` before copying.
- CSS component value lists produced while parsing a block are slices of that
  block's storage, not copies.
- Scratch collections (selector compound builders, XML attribute sets, the
  declaration-block winner table) are reused, and hash sets are only created
  once a linear scan becomes more expensive than hashing.
- Work quotas are charged in bulk when nothing can observe the intermediate
  state. Keep per-character charging where a test polls cancellation during an
  allocated copy.

## Renderless CSS boundary

CSS intentionally targets [LightPanda](https://github.com/lightpanda-io/browser), not a rendering
engine. Syntax, the complete existing selector engine, media queries, CSSOM mutation and
style/media/supports/layer/scope/import/font-face models remain. Every other at-rule is an opaque
`CSSRule` retaining its source `cssText`; it contributes nothing to matching or the cascade.

Declarations store property names, text and importance. A data-only catalog supplies known names,
inheritance flags, a small initial-value table and the layout shorthands (overflow, flex, flex-flow,
margin, padding, inset, gap, border-width/style) and the box shorthands (`background`, `background-position`,
`border`, its four sides, `border-color` and `mask`, in `CssBoxShorthands`; the `-webkit-mask` names are
legacy aliases resolved by `CssPropertyRegistry.NormalizeName`), `animation`/`transition` in
`CssMotionShorthands`, `font` in `CssFontShorthand` and `white-space` in `CssWhiteSpaceShorthand`. A shorthand holding `var()` defers its
expansion to the cascade, after substitution. A small token grammar gate discards invalid
visibility/layout keywords, lengths, numeric ranges and shorthand arity before declarations replace
earlier valid values. It covers display, visibility, position, float/clear, box sizing, direction/writing
mode, whitespace, dimensions, physical insets, margins/padding, border widths/styles, font
size/weight/style/stretch, line height, letter/word spacing, text transform, flex, alignment, gaps, overflow and
z-index. Keyword escapes and case are decoded. Other catalog properties remain text; this is not a full property grammar engine.
Colors, lengths, fonts, transforms and functions are returned as declared, with only light CSSOM
normalization. There is no math evaluation, color conversion, typed URL resolution, `all` reset,
container query, keyframe model or `@property` registration.

Browser retains origin/importance/layer/specificity/order and inline precedence, inheritance,
per-element caching, live invalidation and cooperative work checks. `getComputedStyle` answers
text; width and height come from synthetic layout when a box exists. Unknown catalog defaults
are empty text. `CSS.supports` accepts a known or custom name with nonempty text, not a validated
value grammar; its condition/selector parser remains.

Intentional conveniences beyond LightPanda include the existing UA/shadow/import cascade,
broader selectors/media conditions, synthetic flex geometry, and small textual `var()` substitution
for ordinary properties (depth 32, bounded expansion). Custom properties themselves remain
declared text and inherit. Variables resolve at the consuming element, not in a typed declaration
environment; there is no token-graph substitution engine.
Literal invalid declarations are discarded before cascading ([CSS Cascade §4.1](https://drafts.csswg.org/css-cascade-5/#declared)).
CSS-wide keywords remain accepted; a declaration containing `var()` defers validity until substitution.
An invalid substituted visibility/layout value defaults to inheritance or the initial value instead of
reviving an earlier declaration ([CSS Variables §3.1](https://drafts.csswg.org/css-variables-1/#invalid-variables)).
Recognized math and sizing functions remain declared text; their arguments are not evaluated or fully
grammar-checked. Text extraction interprets `white-space-collapse` keywords without a typed typography engine.

Typed grammars are read only on demand. `Css/Values/CssTransformList` parses the `transform`
property's `<transform-list>` for Geometry's `DOMMatrix` string initializer, normalizing absolute lengths to
pixels and angles to degrees and refusing relative lengths, percentages in translations and math
functions, as that initializer requires. `Css/Values/CssFontFaceValues` parses and serializes the
`@font-face` descriptors and the `src` list for CSS Font Loading's `FontFace`, and takes the family list for
`FontFaceSet` from `CssFontShorthand`, which declarations read too. `Css/Values/CssEasingValues` parses and serializes Web Animations easing
functions (keywords, cubic Bezier curves, steps, and piecewise `linear()`), returning an immutable,
allocation-free evaluator with support for step boundary before-flags. Declarations never call the readers of
transforms, descriptors and easings: a style sheet's `@font-face` descriptors and animation declarations stay text.

HTML parsing still performs no eager CSS work. Browser owns on-demand sheet and declaration
parsing. Public `MarkupParser.ParseCss*` stays syntax-only; mutable CSSOM and selectors remain
internal. See the [remaining public/integration work](../docs/design/html-parser-completeness.md).

## SVG attribute readers

The internal `Svg.SvgParser` raw-source APIs parse numbers, number-optional-number, scalar lengths
(including percentages), number/length lists, points, viewBox, preserveAspectRatio and SVG transform
lists. They are called explicitly by Browser when script asks for an SVG value or geometry, never while
building a tree. `Parsing.NumberScanner` shares decimal/exponent recognition with CSS tokenization;
SVG's trailing decimal point and comma-whitespace grammar remain distinct from CSS's token grammar.
Single values and fixed-arity readers use spans; list readers allocate only their requested values.
Invalid values return null, while an invalid transform list returns an empty list, not a valid prefix.
Negative viewBox dimensions are invalid.

Browser owns string-keyed parse caches, viewport/font-unit resolution, live DOM value identity and
serialization back to attributes. Native elements retain no SVG parse state. These readers are internal
integration APIs, not new public parser surface, and `Jint.Tests.HtmlParser/SvgParserTests.cs` covers
each grammar and its rejection cases.

## HTML sanitization

`Sanitization/` implements the [HTML sanitization algorithms](https://html.spec.whatwg.org/multipage/dynamic-markup-insertion.html#sanitization)
natively: `SanitizerConfiguration` owns canonicalization, validity, the modifier methods, `remove unsafe`
and `get()` ordering; `SanitizerBuiltins` holds the built-in safe default and the unsafe baselines;
`HtmlSanitizer.Sanitize` walks an already-parsed node, its template contents and its shadow roots with
an explicit stack, checkpoint and cancellation. Browser owns only WebIDL conversion and the parse/replace
steps of `setHTML`, `parseHTML` and friends.

It runs after parsing. The tree builder has no sanitize-while-parsing hook yet
([whatwg/html#12756](https://github.com/whatwg/html/pull/12756)); the observable differences are listed in
[the Browser divergences](../Jint.Browser/Dom/divergences.md#sanitizer-sanitize-after-parsing-not-while-parsing).
`SanitizerBuiltins.EventHandlerContentAttributes` must remain a superset of every handler Browser compiles;
`SanitizerApiTests` asserts it.

## Browser integration contract

Jint.Browser is the one production consumer of the parser's internals (the
`InternalsVisibleTo` grant in `Parsing/AssemblyInfo.cs`); other callers see only
the public document API. The grant is a reviewed contract, not a convenience:

- It covers native DOM hooks (`INodeAdoptionObserver`, mutation subscriptions,
  character data, shadow trees and slot assignment, live ranges), the form-control
  state the selector matcher also reads (`Html*State`, `HtmlFormState`, and the popover
  visibility state and top layer in `HtmlPopoverState`, whose removing steps run natively), the
  parser session and host requests Browser pumps on its page loop
  (`HtmlParserSession`, `HtmlHostRequest`), and the CSSOM, selector and cascade
  inputs (`Css.Model`, `SelectorMatcher`, `SelectorEnvironment`, `CssValueWork`,
  `SelectorSubjectKeys`).
- The parser never references Browser. Where it needs host behaviour it declares
  the interface or delegate (`INodeAdoptionObserver`, `ISelectorControlFactsFactory`,
  `IHtmlShadowHostContextProvider`), and a hook must cost no more than an inlined guard when unused:
  no per-node work during parsing on Browser's behalf.
- Extraction views (reader text, agent-facing markdown/HTML dumps) shape markup
  through `HtmlSerializationOptions.Filter` (`HtmlSerializationFilter`) instead of a
  second serializer: descendants of the operation root can be included, skipped or
  unwrapped, attributes dropped, and markup injected after a start tag. Every callback
  runs inside the serializer's work and mutation-stamp checks, so a filter that
  mutates the tree invalidates the operation, and an unwrapped host never emits its
  declarative shadow root (the template would re-attach to a different host).
- `Jint.Tests.Browser/HtmlParserInternalSurfaceTest` snapshots every non-public
  type and member Browser's IL references into
  `Jint.Tests.Browser/Verify/HtmlParserInternalSurfaceTest.verified.txt`. A new
  line there is a decision to review: reuse or add a deliberate hook rather than
  reaching an incidental helper.
- `Jint.Tests.HtmlParser` compiles the Browser cascade (`Jint.Browser/Styling/NativeCss*`
  and a few DOM read helpers) as linked sources to test it without an engine. Those
  files must build against the parser alone, and a new partial of them must be
  linked there too.
