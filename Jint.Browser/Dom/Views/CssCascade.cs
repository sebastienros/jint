using System.Runtime.CompilerServices;
using Jint.Browser.Dom;
using Jint.Browser.Styling;
using Jint.Browser.Runtime;
using Jint.Browser.Events;
using Jint.HtmlParser;
using Jint.HtmlParser.Css.Selectors;
using Jint.HtmlParser.Css.Values;

namespace Jint.Browser.Dom.Views;

// CSS Cascade 5 §§6–7. All Browser consumers enter the same native, on-demand query: script, layout, the
// accessibility tree and the protocol. A read that goes around it is missed by CssRuleUsage. A traversal is reused
// while nothing a style observes has changed; docs/design/layout-invalidation.md lists what ends it.
internal static class CssCascade
{
    internal static NativeCssComputedStyle? Of(Element element)
        => element.OwnerDocument is { } document ? Traversal.Current(document).Of(element) : null;

    internal static string? ValueOf(NativeCssComputedStyle declaration, string property)
        => declaration.GetNormalizedPropertyValue(property);

    // Scopes retain the existing caller vocabulary. Lazy getters eliminate eager scope filtering.
    internal enum StyleScope { All, Visibility, Layout }

    internal sealed class Traversal(NativeCssQuery query, SelectorMatchWork matching, Action? witness = null)
    {
        private readonly Dictionary<Element, NativeCssComputedStyle> _views = new();
        private readonly Dictionary<(Element, SelectorPseudoElement), NativeCssComputedStyle> _pseudoViews = new();
        private SelectorMatchWork _matching = matching;
        private DomRealm? _realm;
        private Func<bool>? _witnessIsCurrent;
        internal NativeCssReadContext? ReadContext { get; private set; }

        internal static Traversal Current(Document document)
        {
            var realm = NativeCssStyleSheets.RealmOf(document);
            // Pending control changes are flushed before a query captures their revision, reused or not.
            if (realm is not null)
                BrowserSelectorControlFacts.PrepareControlFactsRead(realm, realm.NativeReadCheckpoint, realm.CancellationToken);
            // Coverage observes matched rules when a view is created; a reused view would skip it.
            // Only this document's coverage needs a fresh view, not a window on another page.
            var canUseDocumentSlot = realm is null || realm.CanUseNodeHostSlots;
            if (!CssRuleUsage.IsTrackingDocument(document))
            {
                if (canUseDocumentSlot)
                {
                    if (document._browserCssTraversal is Traversal cached && cached.IsReusable(realm))
                        return cached;
                }
                else if (realm!.CssTraversals.TryGetValue(document, out var cached) && cached.IsReusable(realm))
                {
                    return cached;
                }
            }
            var created = For(document)!;
            created._realm = realm;
            if (canUseDocumentSlot)
            {
                document._browserCssTraversal = created;
            }
            else
            {
                realm!.CssTraversals.AddOrUpdate(document, created);
            }
            return created;
        }

        private bool IsReusable(DomRealm? realm)
            => ReferenceEquals(_realm, realm) && query.IsReusable() && _witnessIsCurrent?.Invoke() != false;

        internal static Traversal? For(Document? document, StyleScope scope = StyleScope.All,
            NativeCssQueryDiagnostics? diagnostics = null, Action? checkpoint = null,
            CancellationToken cancellationToken = default)
        {
            if (document is null) return null;
            var runtime = NativeCssStyleSheets.RealmOf(document) is { } host
                ? PageRuntime.FindBrowsingContext(host.Engine, document) : null;
            var displayedDocument = runtime?.Document;
            var context = DomBrowsingContext.Of(document);
            var displayedContext = DomBrowsingContext.Of(displayedDocument);
            var media = runtime?.Media;
            var layout = runtime?.Layout;
            var styleRevision = layout?.CaptureStyleRevision() ?? 0;
            var events = runtime is null ? null : BrowserEventRealm.Of(runtime.Engine);
            var focus = events?.FocusedElement;
            var focusIndicated = events?.FocusIndicated ?? false;
            var press = events?.MousePressTarget;
            var hover = events?.MouseHoverTarget;
            var documentState = DomDocumentState.Of(document);
            var url = documentState.Url;
            var target = documentState.TargetElement;
            var input = NativeCssStyleSheets.RealmOf(document) is { } realm
                ? NativeCssStyleSheets.CreateQuery(document, realm, diagnostics, checkpoint, cancellationToken)
                : NativeCssStyleSheets.CreateInertQuery(document, new CssValueWork(cancellationToken, checkpoint), checkpoint, diagnostics);
            // Child documents share the principal runtime. Once FindBrowsingContext proved context is a
            // descendant of displayedContext (whose Parent chain is immutable) and both are active, checking
            // context.Active and displayedContext.Active avoids 7 ConditionalWeakTable lookups per Verify().
            Func<bool>? witnessIsCurrent = runtime is null ? null : () =>
                (context is not null ? ReferenceEquals(context.Active, document) : DomBrowsingContext.Of(document) is null) &&
                (displayedContext is not null
                    ? ReferenceEquals(runtime.Document, displayedDocument) && ReferenceEquals(displayedContext.Active, displayedDocument)
                    : DomBrowsingContext.Of(runtime.Document) is null) &&
                runtime.Media == media && layout!.IsStyleRevisionCurrent(styleRevision) &&
                InteractionsAreCurrent(input.Query, events!, focus, focusIndicated, press, hover) &&
                documentState.Url == url && ReferenceEquals(documentState.TargetElement, target);
            Action? readWitness = witnessIsCurrent is null ? null : () =>
            {
                if (!witnessIsCurrent()) throw new InvalidOperationException(NativeCssQuery.Invalidated);
            };
            if (readWitness is not null) input.Query.AttachReadWitness(readWitness);
            var traversal = new Traversal(input.Query, input.Matching, readWitness) { _witnessIsCurrent = witnessIsCurrent };
            // Child CSS remains valid, but principal-page geometry cannot supply its dimensions.
            if (runtime is not null && ReferenceEquals(runtime.Document, document))
                traversal.ReadContext = new NativeCssReadContext(input.Query, traversal, document,
                    runtime.Layout.Visibility, media!.Viewport.Width, runtime.Layout.Text, readWitness!, input.Query.Work.Token);
            return traversal;
        }

        // A focus, press or hover change can only change a style a rule matches on it; until the rules have
        // been read, any change retires the traversal. Whether focus is indicated is part of the focus, for
        // :focus-visible: a key pressed on an element a click focused changes it and moves nothing.
        private static bool InteractionsAreCurrent(NativeCssQuery query, BrowserEventRealm events,
            Element? focus, bool focusIndicated, Element? press, Element? hover)
        {
            var focusChanged = !ReferenceEquals(events.FocusedElement, focus) || events.FocusIndicated != focusIndicated;
            var pressChanged = !ReferenceEquals(events.MousePressTarget, press);
            var hoverChanged = !ReferenceEquals(events.MouseHoverTarget, hover);
            if (!focusChanged && !pressChanged && !hoverChanged) return true;
            query.TryGetInteractionDependencies(out var dependencies);
            return !(focusChanged && (dependencies & CssInteractionDependencies.Focus) != 0
                || pressChanged && (dependencies & CssInteractionDependencies.Active) != 0
                || hoverChanged && (dependencies & CssInteractionDependencies.Hover) != 0);
        }

        internal NativeCssComputedStyle Of(Element element)
        {
            if (_views.TryGetValue(element, out var cached))
            {
                if (_matching.Token.IsCancellationRequested) _matching.VerifyRead();
                return cached;
            }
            _matching.VerifyRead();
            var view = new NativeCssComputedStyle(query, element, _matching, witness, ReadContext);
            // Matching is separate from computation; coverage observes real matched rule identities.
            if (CssRuleUsage.IsTrackingDocument(element.OwnerDocument)) CssRuleUsage.Observe(element, view.MatchedRules());
            _views.Add(element, view);
            return view;
        }

        // CSS Pseudo-Elements 4 §4: the ::before/::after view of element, shared like the element's own view.
        internal NativeCssComputedStyle Of(Element element, SelectorPseudoElement pseudo)
        {
            _matching.VerifyRead();
            if (_pseudoViews.TryGetValue((element, pseudo), out var cached)) return cached;
            var view = new NativeCssComputedStyle(query, element, _matching, witness, ReadContext) { Pseudo = pseudo };
            // A pseudo-element's rules are used once they apply, as the element's are.
            if (CssRuleUsage.IsTrackingDocument(element.OwnerDocument)) CssRuleUsage.Observe(element, view.MatchedRules());
            _pseudoViews.Add((element, pseudo), view);
            return view;
        }

        internal NativeCssComputedStyle LayoutOf(Element element) => Of(element);

        /// <summary>What <paramref name="element"/>'s layout state is made of (<see cref="NativeCssQuery.LayoutSourcesOf"/>).</summary>
        internal NativeCssQuery.LayoutSource[] LayoutSourcesOf(Element element)
        {
            _matching.VerifyRead();
            return query.LayoutSourcesOf(element, ref _matching);
        }

        /// <summary>Whether <paramref name="element"/>'s layout state is still made of <paramref name="expected"/>.</summary>
        internal bool LayoutSourcesAre(Element element, NativeCssQuery.LayoutSource[] expected)
        {
            _matching.VerifyRead();
            return query.LayoutSourcesAre(element, expected, ref _matching);
        }

        /// <summary>Whether any declaration of <paramref name="sources"/> substitutes a <c>var()</c> or an <c>env()</c>.</summary>
        internal bool SubstitutesVariables(NativeCssQuery.LayoutSource[] sources) => query.SubstitutesVariables(sources);

        /// <summary>The rules declaring a custom property that match <paramref name="element"/> (<see cref="NativeCssQuery.CustomSourcesOf"/>).</summary>
        internal NativeCssQuery.LayoutSource[] CustomSourcesOf(Element element)
        {
            _matching.VerifyRead();
            return query.CustomSourcesOf(element, ref _matching);
        }

        /// <summary>Whether the rules declaring a custom property that match <paramref name="element"/> are still <paramref name="expected"/>.</summary>
        internal bool CustomSourcesAre(Element element, NativeCssQuery.LayoutSource[] expected)
        {
            _matching.VerifyRead();
            return query.CustomSourcesAre(element, expected, ref _matching);
        }

        internal bool MayHaveScrollOffset(Element element) => query.MayHaveScrollOffset(element);

        internal bool MayHaveAuthoredHeight(Element element) => query.MayHaveAuthoredHeight(element);

        internal bool CanUseUserAgentVisibilityFastPath(Document? document) =>
            document is not null && query.HasOnlyUserAgentSheet && !CssRuleUsage.IsTrackingDocument(document);
    }
}
