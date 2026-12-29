using Jint.Browser.Dom;
using Jint.Browser.Events;
using Jint.Native;
using Jint.Runtime;
using Jint.WebApi.Events;

namespace Jint.Browser.Runtime;

/// <summary>
/// Dispatches page lifecycle events through the Browser event realm.
/// </summary>
/// <remarks>
/// Events use the same dispatcher and listener lists as script-created events, on the owning page loop.
/// </remarks>
internal static class PageEvents
{
    /// <summary>Fires a plain trusted event at <paramref name="target"/> and answers whether it survived.</summary>
    internal static bool Fire(PageRuntime runtime, JsEventTarget target, string type, bool bubbles = false, bool cancelable = false)
        => Dispatch(runtime, target, target._realm.Intrinsics.Event.CreateTrustedEvent(
            JsString.Create(type), new EventInit(bubbles, cancelable, Composed: false)));

    /// <summary>
    /// Fires <c>load</c> or <c>unload</c> at <paramref name="window"/>. Its target is the document, as for a page transition.
    /// </summary>
    internal static void FireLoadOrUnload(PageRuntime runtime, JsEventTarget window, string type)
        => Dispatch(runtime, window, window._realm.Intrinsics.Event.CreateTrustedEvent(JsString.Create(type)), DocumentOf(runtime, window));

    /// <summary>
    /// The document of <paramref name="window"/>, for the events that HTML fires with the
    /// <a href="https://dom.spec.whatwg.org/#concept-event-dispatch">legacy target override flag</a>.
    /// </summary>
    private static DomNodeObject? DocumentOf(PageRuntime runtime, JsEventTarget window)
        => runtime.Dom.Find(window._realm) is { Document: { } document } dom ? dom.WrapNode(document) : null;

    /// <summary>Fires <c>popstate</c>, a <c>PopStateEvent</c>, at <paramref name="window"/>.</summary>
    internal static void FirePopState(PageRuntime runtime, JsEventTarget window, JsValue state)
    {
        var events = BrowserEventRealm.Of(runtime.Engine, window._realm);
        Dispatch(runtime, window, events.CreateTrusted(BrowserEventInterfaces.PopStateEvent, new JsPopStateEvent(
            runtime.Engine, JsString.Create("popstate"), default, events.TimeStamp, state, hasUaVisualTransition: false)));
    }

    /// <summary>Fires <c>hashchange</c>, a <c>HashChangeEvent</c>, at <paramref name="window"/>.</summary>
    internal static void FireHashChange(PageRuntime runtime, JsEventTarget window, string oldUrl, string newUrl)
    {
        var events = BrowserEventRealm.Of(runtime.Engine, window._realm);
        Dispatch(runtime, window, events.CreateTrusted(BrowserEventInterfaces.HashChangeEvent, new JsHashChangeEvent(
            runtime.Engine, JsString.Create("hashchange"), default, events.TimeStamp, oldUrl, newUrl)));
    }

    /// <summary>
    /// Fires <c>pageshow</c> or <c>pagehide</c>, a <c>PageTransitionEvent</c>, at <paramref name="window"/>. It is never
    /// <c>persisted</c>, because nothing here restores a document from a cache.
    /// </summary>
    /// <remarks>
    /// https://html.spec.whatwg.org/multipage/nav-history-apis.html#the-pagetransitionevent-interface sets <c>bubbles</c> and
    /// <c>cancelable</c>, and says that neither means anything here.
    /// </remarks>
    internal static void FirePageTransition(PageRuntime runtime, JsEventTarget window, string type)
    {
        var events = BrowserEventRealm.Of(runtime.Engine, window._realm);
        Dispatch(runtime, window, events.CreateTrusted(BrowserEventInterfaces.PageTransitionEvent, new JsPageTransitionEvent(
            runtime.Engine, JsString.Create(type), new EventInit(Bubbles: true, Cancelable: true, Composed: false), events.TimeStamp, persisted: false)),
            DocumentOf(runtime, window));
    }

    /// <summary>
    /// Fires <c>beforeunload</c>, a cancelable <c>BeforeUnloadEvent</c>, at <paramref name="window"/>, and answers whether a
    /// listener asked to stay on the page.
    /// </summary>
    internal static bool FireBeforeUnload(PageRuntime runtime, JsEventTarget window)
    {
        var events = BrowserEventRealm.Of(runtime.Engine, window._realm);
        var ev = events.CreateTrusted(BrowserEventInterfaces.BeforeUnloadEvent, new JsBeforeUnloadEvent(
            runtime.Engine, JsString.Create("beforeunload"), new EventInit(Bubbles: false, Cancelable: true, Composed: false), events.TimeStamp));
        Dispatch(runtime, window, ev);
        return ev.WantsPrompt;
    }

    /// <summary>
    /// Dispatches <paramref name="ev"/> and answers <see langword="false"/> when a listener cancelled it.
    /// </summary>
    /// <remarks>
    /// A listener that throws is already the diagnostics sink's business — the engine reports it and carries
    /// on to the next listener — so what is caught here is only what a page with no sink would otherwise
    /// erupt with, which must never fault the navigation that dispatched it.
    /// </remarks>
    internal static bool Dispatch(PageRuntime runtime, JsEventTarget target, JsEvent ev, JsEventTarget? targetOverride = null)
    {
        try
        {
            return target.DispatchEvent(ev, targetOverride);
        }
        catch (JavaScriptException exception)
        {
            runtime.Recorder.Add(
                PageErrorKind.UncaughtCallbackError,
                PageRecorder.Diagnostics.Describe(exception.Error, exception),
                ev.TypeName);
            return true;
        }
    }
}
