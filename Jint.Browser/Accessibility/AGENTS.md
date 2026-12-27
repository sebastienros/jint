# Accessibility and extraction

Governs `Accessibility/` and `Extraction/`: roles, names, snapshots, and a page as text or markdown.

- **Nothing here touches an engine or creates a realm.** The code reads native nodes and the shared cascade.
  `DomRealm.Of(engine)` creates a realm if there is none, so do not call it. Use the engine-free helpers, such as
  `Dom/AriaElementReferences`.
- **A snapshot and a `role=` target use one walk** (`AccessibilityTree.Query`). A change to what a snapshot prints changes
  what a target finds.
- Hidden is `ElementVisibility`. The tree asks `ReasonFor`. Text extraction asks `RenderingReasonFor`, because
  `aria-hidden` does not change what is shown. Off screen, covered and clipped are unknown here.
- `display:none` hides everything below it. Under `visibility:hidden` a descendant can be visible again.
- The table in `HtmlDisplay` decides whether an element is a block, unless the page's style says otherwise.
- `innerText` does not wrap: a paragraph is one line.
- Names follow accname 1.2, except for generated content, `text-transform` and the `<title>` and `<desc>` of SVG. A role
  that is not a WAI-ARIA role becomes `generic`.
- `AccessibilityOptions.Default` is the pruned tree, `Snapshot` adds text between nodes, `Full` answers the protocol. They
  are not interchangeable. A snapshot states each text once.
- One snapshot uses one cascade for its walk and its names. When a style query fails for one element, the others keep
  their visibility rules.

`JINT_BROWSER_GOLDEN=update` rewrites the expected outputs in `Jint.Tests.Browser/Accessibility/Golden/`. Read the diff: it
is what an agent will read.
