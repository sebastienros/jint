using System.Runtime.CompilerServices;
using Jint.Browser.Events;
using Jint.Browser.Runtime;
using Jint.HtmlParser;
using Jint.Native;
using Jint.Native.Object;
using Jint.Runtime;
using Jint.WebApi.DomException;

namespace Jint.Browser.Dom;

/// <summary>
/// HTML §6.12, the <c>popover</c> attribute: showing and hiding a popover, the <c>auto</c> stack, light dismiss,
/// close requests and the popover target attributes (https://html.spec.whatwg.org/multipage/popover.html).
/// </summary>
/// <remarks>
/// <para>
/// <b>The visibility state is native and everything else is here.</b> <see cref="HtmlPopoverState"/> holds each
/// element's popover visibility state and opened mode and each document's top layer, because the native
/// <c>:popover-open</c> reads them and because the removing steps, which run inside a native mutation and fire
/// nothing, hide a removed popover there. The algorithms that fire <c>beforetoggle</c>, queue <c>toggle</c>, move
/// focus and decide what a press or an Escape dismisses are browser policy, and every one of them changes the
/// native state at the one step the standard names and advances <see cref="BrowserSelectorSemanticRevision"/> so
/// a retained style query or layout does not answer for the old state.
/// </para>
/// <para>
/// <b>Hint popovers behave as auto popovers.</b> <c>popover=hint</c> reflects as <c>"hint"</c>, and is shown and
/// light-dismissed as an auto popover in the one auto stack: the separate hint stack and its hint stack parent
/// are not modelled. <c>command</c>/<c>commandfor</c> invokers run no popover command either (see
/// <see cref="Events.JsCommandEvent"/>), so a target popover is only ever a <c>popovertarget</c> one.
/// </para>
/// <para>
/// <b>Nothing costs a page without a showing popover anything.</b> Light dismiss, the close request and the
/// attribute-change check all start from <see cref="HtmlPopoverState.AnyShowing"/>, one field read on the document.
/// </para>
/// </remarks>
internal static class BrowserPopovers
{
    private static readonly ConditionalWeakTable<Element, ElementState> Elements = new();
    private static readonly ConditionalWeakTable<Document, DocumentState> Documents = new();

    // -------------------------------------------------------------------------------------------------------
    // The IDL members.

    /// <summary>https://html.spec.whatwg.org/multipage/popover.html#dom-showpopover</summary>
    internal static void ShowPopover(DomRealm realm, Element element, JsValue[] arguments)
    {
        var source = DictionarySource(realm, arguments.Length > 0 ? arguments[0] : JsValue.Undefined, "HTMLElement.showPopover", "ShowPopoverOptions");
        using var mutation = realm.MutateLayout();
        Show(realm, element, throwExceptions: true, source);
    }

    /// <summary>https://html.spec.whatwg.org/multipage/popover.html#dom-hidepopover</summary>
    internal static void HidePopover(DomRealm realm, Element element)
    {
        using var mutation = realm.MutateLayout();
        Hide(realm, element, focusPreviousElement: true, fireEvents: true, throwExceptions: true, source: null);
    }

    /// <summary>https://html.spec.whatwg.org/multipage/popover.html#dom-togglepopover</summary>
    internal static JsValue TogglePopover(DomRealm realm, Element element, JsValue[] arguments)
    {
        // (TogglePopoverOptions or boolean): a boolean is the force; undefined, null and an object are the
        // dictionary, whose inherited source is read before its force; anything else converts to a boolean.
        var options = arguments.Length > 0 ? arguments[0] : JsValue.Undefined;
        bool? force = null;
        Element? source = null;
        if (options.IsBoolean())
        {
            force = options.AsBoolean();
        }
        else if (options.IsNullOrUndefined() || options.IsObject())
        {
            source = DictionarySource(realm, options, "HTMLElement.togglePopover", "TogglePopoverOptions");
            if (options is ObjectInstance dictionary && dictionary.Get("force") is { } value && !value.IsUndefined())
            {
                force = TypeConverter.ToBoolean(value);
            }
        }
        else
        {
            force = TypeConverter.ToBoolean(options);
        }

        using var mutation = realm.MutateLayout();
        if (HtmlPopoverState.IsShowing(element) && force is null or false)
        {
            Hide(realm, element, focusPreviousElement: true, fireEvents: true, throwExceptions: true, source: null);
        }
        else if (force is null or true)
        {
            Show(realm, element, throwExceptions: true, source);
        }
        else
        {
            CheckValidity(realm, element, HtmlPopoverState.IsShowing(element), expectedDocument: null, throwExceptions: true, "HTMLElement.togglePopover");
        }

        return HtmlPopoverState.IsShowing(element) ? JsBoolean.True : JsBoolean.False;
    }

    /// <summary>
    /// <c>popoverTargetElement</c>'s getter: the <c>popovertarget</c>-associated element
    /// (https://html.spec.whatwg.org/multipage/common-dom-interfaces.html#attr-associated-element).
    /// </summary>
    internal static JsValue GetTargetElement(DomRealm realm, Element element)
        => realm.WrapNodeValue(TargetAssociatedElement(realm, element));

    /// <summary>
    /// <c>popoverTargetElement</c>'s setter: null removes the attribute; an element is held as the explicitly set
    /// attr-element and the attribute becomes the empty string.
    /// </summary>
    internal static JsValue SetTargetElement(DomRealm realm, Element element, JsValue[] arguments, string member)
    {
        var target = DomBindings.NullableArgument<Element>(arguments, 0, member);
        using var mutation = realm.MutateLayout();
        var state = Elements.GetValue(element, static _ => new ElementState());
        if (target is null)
        {
            state.ExplicitTarget = null;
            element.RemoveAttributeNS(null, "popovertarget");
            return JsValue.Undefined;
        }

        element.SetAttributeNS(null, "popovertarget", string.Empty);
        state.ExplicitTarget = new WeakReference<Element>(target);
        return JsValue.Undefined;
    }

    // -------------------------------------------------------------------------------------------------------
    // Show and hide.

    /// <summary>https://html.spec.whatwg.org/multipage/popover.html#show-popover</summary>
    internal static void Show(DomRealm realm, Element element, bool throwExceptions, Element? source)
    {
        const string Member = "HTMLElement.showPopover";
        var document = element.OwnerDocument!;
        var documentState = Documents.GetValue(document, static _ => new DocumentState());
        if (documentState.ShowingPopover || documentState.HidingNestingCount != 0)
        {
            if (throwExceptions) DomFailures.Refuse(realm, Member, DomExceptionNames.InvalidState, "a popover is already being shown or hidden.");
            return;
        }

        if (!CheckValidity(realm, element, expectedToBeShowing: false, expectedDocument: null, throwExceptions, Member)) return;

        documentState.ShowingPopover = true;
        try
        {
            if (!FireBeforeToggle(realm, element, "closed", "open", cancelable: true, source)) return;
            if (!CheckValidity(realm, element, expectedToBeShowing: false, document, throwExceptions, Member)) return;

            var shouldRestoreFocus = false;
            var originalType = HtmlPopoverState.TypeOf(element);
            var mode = HtmlPopoverMode.None;
            if (originalType is HtmlPopoverType.Auto or HtmlPopoverType.Hint)
            {
                var ancestor = TopmostPopoverAncestor(document, element, source);
                HidePopoverStackUntil(realm, document, ancestor, shouldRestoreFocus, fireEvents: true);
                if (originalType != HtmlPopoverState.TypeOf(element))
                {
                    if (throwExceptions) DomFailures.Refuse(realm, Member, DomExceptionNames.InvalidState, "the popover attribute changed while the popover was being shown.");
                    return;
                }

                if (!CheckValidity(realm, element, expectedToBeShowing: false, document, throwExceptions, Member)) return;
                shouldRestoreFocus = HtmlPopoverState.TopmostAuto(document) is null;
                mode = HtmlPopoverMode.Auto;
            }

            var state = Elements.GetValue(element, static _ => new ElementState());
            state.PreviouslyFocused = null;
            var originallyFocused = FocusedElementOf(realm, document);
            HtmlPopoverState.MarkShowing(element, mode);
            state.ShownAs = originalType;
            BrowserSelectorSemanticRevision.Advance(document);
            RunFocusingSteps(realm, element);
            if (shouldRestoreFocus && HtmlPopoverState.TypeOf(element) != HtmlPopoverType.None)
            {
                state.PreviouslyFocused = originallyFocused is null ? null : new WeakReference<Element>(originallyFocused);
            }

            state.Toggle.Queue(realm, element, "closed", "open", source);
        }
        finally
        {
            documentState.ShowingPopover = false;
        }
    }

    /// <summary>https://html.spec.whatwg.org/multipage/popover.html#hide-popover-algorithm</summary>
    internal static void Hide(DomRealm realm, Element element, bool focusPreviousElement, bool fireEvents, bool throwExceptions, Element? source)
        => Hide(realm, element, focusPreviousElement, fireEvents, throwExceptions, source, attributeChanged: false);

    // attributeChanged is the attribute change steps' own call: the attribute that made the popover one may be gone,
    // and the popover still has to close rather than fail its validity check as No Popover.
    private static void Hide(DomRealm realm, Element element, bool focusPreviousElement, bool fireEvents, bool throwExceptions, Element? source,
        bool attributeChanged)
    {
        const string Member = "HTMLElement.hidePopover";
        if (!CheckValidity(realm, element, expectedToBeShowing: true, expectedDocument: null, throwExceptions, Member, attributeChanged)) return;

        var document = element.OwnerDocument!;
        var documentState = Documents.GetValue(document, static _ => new DocumentState());
        var state = Elements.GetValue(element, static _ => new ElementState());
        var nestedHide = state.Hiding;
        state.Hiding = true;
        if (nestedHide) fireEvents = false;
        documentState.HidingNestingCount++;
        try
        {
            var autoListContainsElement = HtmlPopoverState.ShowingAutoList(document).Contains(element);
            if (HtmlPopoverState.OpenedMode(element) != HtmlPopoverMode.None)
            {
                if (autoListContainsElement)
                {
                    HidePopoverStackUntil(realm, document, element, focusPreviousElement, fireEvents);
                }

                if (!CheckValidity(realm, element, expectedToBeShowing: true, document, throwExceptions, Member, attributeChanged)) return;
            }

            if (fireEvents)
            {
                FireBeforeToggle(realm, element, "open", "closed", cancelable: false, source);
                if (!CheckValidity(realm, element, expectedToBeShowing: true, document, throwExceptions, Member, attributeChanged)) return;
            }

            HtmlPopoverState.MarkHidden(element);
            BrowserSelectorSemanticRevision.Advance(document);
            if (fireEvents) state.Toggle.Queue(realm, element, "open", "closed", source);

            if (state.PreviouslyFocused is { } previous)
            {
                state.PreviouslyFocused = null;
                if (focusPreviousElement && previous.TryGetTarget(out var target)
                    && FocusedElementOf(realm, document) is { } focused && IsShadowIncludingInclusiveDescendant(focused, element))
                {
                    FocusController.Focus(realm, target);
                }
            }
        }
        finally
        {
            if (!nestedHide) state.Hiding = false;
            documentState.HidingNestingCount--;
        }
    }

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/popover.html#check-popover-validity — answers <see langword="false"/>
    /// for a popover already in the other state, and refuses (or, when <paramref name="throwExceptions"/> is false,
    /// answers false for) one that cannot change state at all.
    /// </summary>
    private static bool CheckValidity(DomRealm realm, Element element, bool expectedToBeShowing, Document? expectedDocument,
        bool throwExceptions, string member, bool attributeChanged = false)
    {
        if (!attributeChanged && HtmlPopoverState.TypeOf(element) == HtmlPopoverType.None)
        {
            if (throwExceptions) DomFailures.Refuse(realm, member, DomExceptionNames.NotSupported, "the element is not a popover.");
            return false;
        }

        if (HtmlPopoverState.IsShowing(element) != expectedToBeShowing) return false;

        string? refusal = null;
        if (!expectedToBeShowing && !IsConnected(element)) refusal = "the popover is not connected.";
        else if (!expectedToBeShowing && !IsFullyActive(realm, element.OwnerDocument)) refusal = "the popover's document is not fully active.";
        else if (expectedDocument is not null && !ReferenceEquals(element.OwnerDocument, expectedDocument)) refusal = "the popover moved to another document.";

        if (refusal is null) return true;
        if (throwExceptions) DomFailures.Refuse(realm, member, DomExceptionNames.InvalidState, refusal);
        return false;
    }

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/popover.html#hide-popover-stack-until for the auto stack — every
    /// showing auto popover above <paramref name="endpoint"/>, topmost first, then whatever a <c>beforetoggle</c>
    /// listener showed meanwhile, without events.
    /// </summary>
    private static void HidePopoverStackUntil(DomRealm realm, Document document, Element? endpoint, bool focusPreviousElement, bool fireEvents)
    {
        var list = HtmlPopoverState.ShowingAutoList(document);
        var lastHideIndex = endpoint is null ? 0 : list.IndexOf(endpoint) + 1;
        for (var i = list.Count - 1; i >= lastHideIndex; i--)
        {
            Hide(realm, list[i], focusPreviousElement, fireEvents, throwExceptions: false, source: null);
        }

        var remain = list.GetRange(0, lastHideIndex);
        var check = HtmlPopoverState.ShowingAutoList(document);
        for (var i = check.Count - 1; i >= 0; i--)
        {
            if (remain.Contains(check[i])) continue;
            Hide(realm, check[i], focusPreviousElement, fireEvents: false, throwExceptions: false, source: null);
        }
    }

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/popover.html#topmost-popover-ancestor — the highest showing auto popover
    /// that <paramref name="popover"/> is nested in, or that its invoker <paramref name="source"/> is in.
    /// </summary>
    private static Element? TopmostPopoverAncestor(Document document, Element popover, Element? source)
    {
        var list = HtmlPopoverState.ShowingAutoList(document);
        var index = Math.Max(LastAncestorIndex(list, popover), source is null ? -1 : LastAncestorIndex(list, source));
        return index < 0 ? null : list[index];
    }

    private static int LastAncestorIndex(List<Element> list, Node node)
    {
        var found = -1;
        for (var i = 0; i < list.Count; i++)
        {
            if (!ReferenceEquals(list[i], node) && IsFlatTreeInclusiveDescendant(node, list[i])) found = i;
        }

        return found;
    }

    // -------------------------------------------------------------------------------------------------------
    // Light dismiss and close requests.

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/popover.html#light-dismiss-open-popovers, for a trusted
    /// <c>pointerdown</c> or <c>pointerup</c> at <paramref name="target"/>.
    /// </summary>
    internal static void LightDismiss(DomRealm realm, Node target, bool pointerDown)
    {
        var document = target as Document ?? target.OwnerDocument;
        if (document is null || !HtmlPopoverState.AnyShowing(document) || HtmlPopoverState.TopmostAuto(document) is null) return;
        var documentState = Documents.GetValue(document, static _ => new DocumentState());
        var clicked = TopmostClickedPopover(realm, target);
        if (pointerDown)
        {
            documentState.PointerDownTarget = clicked is null ? null : new WeakReference<Element>(clicked);
            return;
        }

        Element? pressed = null;
        documentState.PointerDownTarget?.TryGetTarget(out pressed);
        documentState.PointerDownTarget = null;
        if (!ReferenceEquals(pressed, clicked)) return;

        using var mutation = realm.MutateLayout();
        HidePopoverStackUntil(realm, document, clicked, focusPreviousElement: false, fireEvents: true);
    }

    /// <summary>
    /// The close request steps' processing of close watchers for a document whose only close watchers are its auto
    /// popovers: the topmost hides, as its close watcher's close action says
    /// (https://html.spec.whatwg.org/multipage/interaction.html#close-requests).
    /// </summary>
    /// <returns>Whether something was closed.</returns>
    internal static bool CloseRequest(DomRealm realm, Document document)
    {
        if (!HtmlPopoverState.AnyShowing(document) || HtmlPopoverState.TopmostAuto(document) is not { } topmost) return false;
        using var mutation = realm.MutateLayout();
        Hide(realm, topmost, focusPreviousElement: true, fireEvents: true, throwExceptions: false, source: null);
        return true;
    }

    private static Element? TopmostClickedPopover(DomRealm realm, Node node)
    {
        var clicked = NearestInclusiveOpenPopover(node);
        var targeted = NearestInclusiveTargetPopover(realm, node);
        return StackPosition(clicked) > StackPosition(targeted) ? clicked : targeted;
    }

    private static int StackPosition(Element? popover)
    {
        if (popover?.OwnerDocument is not { } document) return 0;
        return HtmlPopoverState.ShowingAutoList(document).IndexOf(popover) + 1;
    }

    private static Element? NearestInclusiveOpenPopover(Node node)
    {
        for (Node? current = node; current is not null; current = FocusController.FlatParent(current))
        {
            if (current is Element element && HtmlPopoverState.OpenedMode(element) != HtmlPopoverMode.None && HtmlPopoverState.IsShowing(element))
                return element;
        }

        return null;
    }

    private static Element? NearestInclusiveTargetPopover(DomRealm realm, Node node)
    {
        for (Node? current = node; current is not null; current = FocusController.FlatParent(current))
        {
            if (current is Element element && TargetElement(realm, element) is { } target
                && HtmlPopoverState.TypeOf(target) is HtmlPopoverType.Auto or HtmlPopoverType.Hint && HtmlPopoverState.IsShowing(target))
                return target;
        }

        return null;
    }

    // -------------------------------------------------------------------------------------------------------
    // The popover target attributes.

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/popover.html#popover-target-attribute-activation-behavior, run by a
    /// button's or an input's activation behaviour after its own.
    /// </summary>
    internal static void RunTargetActivation(DomRealm realm, Element node, Node? eventTarget)
    {
        if (TargetElement(realm, node) is not { } popover) return;
        if (eventTarget is not null && IsShadowIncludingInclusiveDescendant(eventTarget, popover)
            && !ReferenceEquals(popover, node) && IsShadowIncludingInclusiveDescendant(popover, node))
            return;

        var action = TargetAction(node);
        var showing = HtmlPopoverState.IsShowing(popover);
        if (action == "show" && showing || action == "hide" && !showing) return;

        using var mutation = realm.MutateLayout();
        if (showing)
        {
            Hide(realm, popover, focusPreviousElement: true, fireEvents: true, throwExceptions: false, source: node);
        }
        else if (CheckValidity(realm, popover, expectedToBeShowing: false, expectedDocument: null, throwExceptions: false, "HTMLElement.showPopover"))
        {
            Show(realm, popover, throwExceptions: false, source: node);
        }
    }

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/popover.html#popover-target-element — a button that is not disabled
    /// and not a submit button with a form owner, whose <c>popovertarget</c>-associated element is a popover.
    /// </summary>
    internal static Element? TargetElement(DomRealm realm, Element node)
    {
        // Both an explicitly set element and an ID need the content attribute, and a button without one is every
        // button a page activates or a press walks past: one attribute read, before disabledness or the form owner.
        if (node.GetAttributeNS(null, "popovertarget") is null || !IsButton(node) || EventDom.Disabled(realm, node)) return null;
        if (HtmlFormOwner.Of(node) is not null && BrowserFormDefaults.IsSubmitButton(node)) return null;
        return TargetAssociatedElement(realm, node) is { } popover && HtmlPopoverState.TypeOf(popover) != HtmlPopoverType.None ? popover : null;
    }

    // HTML's "button": a button element, or an input whose type is Submit Button, Reset Button, Image Button or Button.
    private static bool IsButton(Element element)
        => element.NamespaceUri == Namespaces.Html && (element.LocalName == "button"
            || element.LocalName == "input" && EventDom.InputType(element) is "submit" or "reset" or "image" or "button");

    private static string TargetAction(Element node)
    {
        var value = node.GetAttributeNS(null, "popovertargetaction");
        return value is not null && IsKeyword(value, "show") ? "show" : value is not null && IsKeyword(value, "hide") ? "hide" : "toggle";
    }

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/common-dom-interfaces.html#attr-associated-element for
    /// <c>popovertarget</c>: the explicitly set element while it is in scope, else the first element in the button's
    /// root whose ID is the attribute's value.
    /// </summary>
    private static Element? TargetAssociatedElement(DomRealm realm, Element element)
    {
        var value = element.GetAttributeNS(null, "popovertarget");
        if (Elements.TryGetValue(element, out var state) && state.ExplicitTarget is { } reference)
        {
            // The attribute change steps clear an explicitly set element when anything else writes the attribute;
            // the setter's own write is the empty string, which is how a later write is told from it.
            if (value is "" && reference.TryGetTarget(out var target))
            {
                return IsInScope(target, element) ? target : null;
            }

            state.ExplicitTarget = null;
        }

        return value is null ? null : DomDocumentReads.ById(realm, Root(element), value);
    }

    // "A descendant of any of element's shadow-including ancestors": the explicitly set element's root is one of
    // them.
    private static bool IsInScope(Element target, Element element)
    {
        var root = Root(target);
        for (Node? current = element; current is not null; current = current.ParentNode ?? (current as ShadowRoot)?.Host)
        {
            if (ReferenceEquals(current, root)) return true;
        }

        return false;
    }

    // -------------------------------------------------------------------------------------------------------
    // The attribute change steps.

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/infrastructure.html#concept-element-attributes-change-ext for
    /// <c>popover</c>: a showing popover whose attribute moved to another state hides, with its events, before the
    /// mutation returns to script.
    /// </summary>
    /// <remarks>
    /// It runs from <see cref="DomFailures.CompleteMutation"/>, which every generated mutator reaches after its native
    /// call: a native attribute write may not run script, so the hide waits for the write to complete. A document
    /// with no showing popover pays one field read. One that keeps a popover open while it mutates around it — a
    /// manual toast region — reads the live top layer in place and allocates nothing; only a mutation that does
    /// change a showing popover's attribute takes a snapshot, because the hide's listeners may change the layer.
    /// </remarks>
    internal static void AfterMutation(DomRealm realm, Document document)
    {
        if (!HtmlPopoverState.AnyShowing(document)) return;
        var layer = HtmlPopoverState.TopLayerView(document);
        for (var i = 0; i < layer.Count; i++)
        {
            if (AttributeChangeHides(layer[i]))
            {
                HideChangedPopovers(realm, document);
                return;
            }
        }
    }

    // A showing popover whose attribute is no longer in the state it was shown in, and which no hide is already under way for.
    private static bool AttributeChangeHides(Element popover)
        => HtmlPopoverState.IsShowing(popover) && Elements.TryGetValue(popover, out var state) && !state.Hiding
            && HtmlPopoverState.TypeOf(popover) != state.ShownAs;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void HideChangedPopovers(DomRealm realm, Document document)
    {
        foreach (var popover in HtmlPopoverState.TopLayer(document))
        {
            if (!AttributeChangeHides(popover)) continue;
            using var mutation = realm.MutateLayout();
            Hide(realm, popover, focusPreviousElement: true, fireEvents: true, throwExceptions: false, source: null, attributeChanged: true);
        }
    }

    // -------------------------------------------------------------------------------------------------------

    private static bool FireBeforeToggle(DomRealm realm, Element element, string oldState, string newState, bool cancelable, Element? source)
        => realm.WrapNode(element).DispatchEvent(JsToggleEvent.CreateTrusted(realm, "beforetoggle", oldState, newState, cancelable,
            source is null ? null : realm.WrapNode(source)));

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/popover.html#popover-focusing-steps — the popover itself when it has
    /// <c>autofocus</c>, else its first focusable descendant that has, and nothing otherwise.
    /// </summary>
    private static void RunFocusingSteps(DomRealm realm, Element popover)
    {
        if (popover.GetAttributeNS(null, "autofocus") is not null)
        {
            FocusController.Focus(realm, popover);
            return;
        }

        foreach (var descendant in NodeTraversal.DescendantElements(popover, realm.CancellationToken))
        {
            if (descendant.GetAttributeNS(null, "autofocus") is not null && FocusController.IsFocusable(realm, descendant))
            {
                FocusController.Focus(realm, descendant);
                return;
            }
        }
    }

    private static Element? FocusedElementOf(DomRealm realm, Document document)
        => BrowserEventRealm.Of(realm.Engine).FocusedElement is { } focused && ReferenceEquals(focused.OwnerDocument, document) ? focused : null;

    private static bool IsFullyActive(DomRealm realm, Document? document)
        => document is not null && PageRuntime.FindBrowsingContext(realm.Engine, document) is not null;

    private static bool IsConnected(Node node)
    {
        var current = node;
        while (true)
        {
            if (current.ParentNode is { } parent) current = parent;
            else if (current is ShadowRoot { Host: { } host }) current = host;
            else return current is Document;
        }
    }

    private static Node Root(Node node)
    {
        var current = node;
        while (current.ParentNode is { } parent) current = parent;
        return current;
    }

    private static bool IsShadowIncludingInclusiveDescendant(Node node, Node ancestor)
    {
        for (Node? current = node; current is not null; current = current.ParentNode ?? (current as ShadowRoot)?.Host)
        {
            if (ReferenceEquals(current, ancestor)) return true;
        }

        return false;
    }

    private static bool IsFlatTreeInclusiveDescendant(Node node, Node ancestor)
    {
        for (Node? current = node; current is not null; current = FocusController.FlatParent(current))
        {
            if (ReferenceEquals(current, ancestor)) return true;
        }

        return false;
    }

    private static bool IsKeyword(string value, string keyword) => value.Equals(keyword, StringComparison.OrdinalIgnoreCase) && IsAscii(value);

    private static bool IsAscii(string value)
    {
        foreach (var c in value)
        {
            if (c > 0x7F) return false;
        }

        return true;
    }

    /// <summary>The <c>source</c> member of a <c>ShowPopoverOptions</c> dictionary, which must be an <c>HTMLElement</c>.</summary>
    private static Element? DictionarySource(DomRealm realm, JsValue options, string member, string dictionaryName)
    {
        if (options.IsNullOrUndefined()) return null;
        if (options is not ObjectInstance dictionary)
        {
            Throw.TypeError(realm.OwningRealm, "Failed to execute '" + member + "': The provided value is not of type '" + dictionaryName + "'.");
            return null;
        }

        var source = dictionary.Get("source");
        return source.IsUndefined() ? null : DomBindings.Argument<Element>([source], 0, member, "HTMLElement");
    }

    /// <summary>
    /// A popover's browser-side state — the element focus returns to, its hiding flag, the attribute state it was
    /// shown in and its toggle task tracker — and a button's explicitly set <c>popoverTargetElement</c>. The popover
    /// trigger is not kept: nothing reads it until popover focus navigation exists.
    /// </summary>
    private sealed class ElementState
    {
        internal WeakReference<Element>? PreviouslyFocused;

        internal WeakReference<Element>? ExplicitTarget;

        internal bool Hiding;

        internal HtmlPopoverType ShownAs;

        internal readonly ToggleTaskTracker Toggle = new();
    }

    /// <summary>A document's showing-popover flag, hiding nesting count and popover pointerdown target.</summary>
    private sealed class DocumentState
    {
        internal bool ShowingPopover;

        internal int HidingNestingCount;

        internal WeakReference<Element>? PointerDownTarget;
    }
}
