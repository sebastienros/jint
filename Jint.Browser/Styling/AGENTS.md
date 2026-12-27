# Styles

Governs `Styling/` and the cascade in `Dom/Views/` (`CssCascade`, `ResolvedStyle`, `CssRuleUsage`).

- Read styles only through `CssCascade`. Coverage, layout and `getComputedStyle` must see the same matches.
- Values are text, not typed values ([the limit](../../Jint.HtmlParser/CONTRIBUTING.md#renderless-css-boundary)).
  `ResolvedStyle` turns some of them into the numbers and colors that script reads.
- `NativeCssQuery.Index` may offer a rule that does not match. It must not leave out one that does.
- Script reads share one traversal per document. **A change to anything a query reads must end that traversal**, through the
  document's mutation stamp, a CSS stamp or a page-state witness.
  [The table](../../docs/design/layout-invalidation.md#the-computed-style-traversal) lists them.
- An open mutation scope is not such a sign, because `createElement` opens one too.
