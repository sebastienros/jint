using Jint.Native;
using Jint.WebApi.Events;

namespace Jint.Browser.Events;

/// <summary>
/// A <c>SubmitEvent</c> instance.
/// <para>
/// https://html.spec.whatwg.org/multipage/form-events.html#submitevent
/// </para>
/// </summary>
internal sealed class JsSubmitEvent : JsEvent
{
    internal JsSubmitEvent(Engine engine, JsString type, EventInit init, double timeStamp, JsValue submitter)
        : base(engine, type, init, timeStamp)
    {
        Submitter = submitter;
    }

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/form-events.html#dom-submitevent-submitter — the button that
    /// started the submission, or <see cref="JsValue.Null"/> when the form submitted itself.
    /// </summary>
    internal JsValue Submitter { get; }
}

/// <summary>
/// A <c>FormDataEvent</c> instance.
/// <para>
/// https://html.spec.whatwg.org/multipage/form-events.html#formdataevent
/// </para>
/// </summary>
/// <remarks>
/// <c>formData</c> is a required dictionary member with no default, so constructing one without it is a
/// <c>TypeError</c> — the only event interface here with that shape.
/// </remarks>
internal sealed class JsFormDataEvent : JsEvent
{
    internal JsFormDataEvent(Engine engine, JsString type, EventInit init, double timeStamp, JsValue formData)
        : base(engine, type, init, timeStamp)
    {
        FormData = formData;
    }

    /// <summary>https://html.spec.whatwg.org/multipage/form-events.html#dom-formdataevent-formdata.</summary>
    internal JsValue FormData { get; }
}

/// <summary>
/// A <c>HashChangeEvent</c> instance.
/// <para>
/// https://html.spec.whatwg.org/multipage/nav-history-apis.html#the-hashchangeevent-interface
/// </para>
/// </summary>
internal sealed class JsHashChangeEvent : JsEvent
{
    internal JsHashChangeEvent(Engine engine, JsString type, EventInit init, double timeStamp, string oldUrl, string newUrl)
        : base(engine, type, init, timeStamp)
    {
        OldUrl = oldUrl;
        NewUrl = newUrl;
    }

    /// <summary>https://html.spec.whatwg.org/multipage/nav-history-apis.html#dom-hashchangeevent-oldurl.</summary>
    internal string OldUrl { get; }

    /// <summary>https://html.spec.whatwg.org/multipage/nav-history-apis.html#dom-hashchangeevent-newurl.</summary>
    internal string NewUrl { get; }
}

/// <summary>
/// A <c>PopStateEvent</c> instance.
/// <para>
/// https://html.spec.whatwg.org/multipage/nav-history-apis.html#the-popstateevent-interface
/// </para>
/// </summary>
/// <remarks>
/// <c>state</c> is <c>any</c>, so it is whatever the history entry holds — a structured clone in a browser,
/// and here the value the history layer (campaign item R5) hands over.
/// </remarks>
internal sealed class JsPopStateEvent : JsEvent
{
    internal JsPopStateEvent(Engine engine, JsString type, EventInit init, double timeStamp, JsValue state, bool hasUaVisualTransition)
        : base(engine, type, init, timeStamp)
    {
        State = state;
        HasUaVisualTransition = hasUaVisualTransition;
    }

    /// <summary>https://html.spec.whatwg.org/multipage/nav-history-apis.html#dom-popstateevent-state.</summary>
    internal JsValue State { get; }

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/nav-history-apis.html#dom-popstateevent-hasuavisualtransition —
    /// always false here, because there is nothing to animate.
    /// </summary>
    internal bool HasUaVisualTransition { get; }
}

/// <summary>
/// A <c>PageTransitionEvent</c> instance — <c>pageshow</c> and <c>pagehide</c>.
/// <para>
/// https://html.spec.whatwg.org/multipage/nav-history-apis.html#the-pagetransitionevent-interface
/// </para>
/// </summary>
internal sealed class JsPageTransitionEvent : JsEvent
{
    internal JsPageTransitionEvent(Engine engine, JsString type, EventInit init, double timeStamp, bool persisted)
        : base(engine, type, init, timeStamp)
    {
        Persisted = persisted;
    }

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/nav-history-apis.html#dom-pagetransitionevent-persisted — false
    /// for every page here, because one engine per navigation is the runtime model and nothing is restored
    /// from a back/forward cache.
    /// </summary>
    internal bool Persisted { get; }
}

/// <summary>
/// A <c>BeforeUnloadEvent</c> instance.
/// <para>
/// https://html.spec.whatwg.org/multipage/nav-history-apis.html#the-beforeunloadevent-interface
/// </para>
/// </summary>
/// <remarks>
/// <para>
/// The interface has no constructor arguments of its own and no init dictionary: <c>returnValue</c> is a
/// mutable <c>DOMString</c> a listener writes, and it is the legacy half of asking to stay on the page. The
/// modern half is <c>preventDefault()</c>, and both are honoured — HTML says the dialog is shown when the
/// event was canceled <i>or</i> <c>returnValue</c> is not the empty string.
/// </para>
/// <para>
/// A <c>BeforeUnloadEvent</c> is constructible from script (it has the default <c>Event</c> constructor), but
/// only one dispatched by the unload path can stop anything.
/// </para>
/// </remarks>
internal sealed class JsBeforeUnloadEvent : JsEvent
{
    internal JsBeforeUnloadEvent(Engine engine, JsString type, EventInit init, double timeStamp)
        : base(engine, type, init, timeStamp)
    {
    }

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/nav-history-apis.html#dom-beforeunloadevent-returnvalue.
    /// </summary>
    internal string ReturnValue { get; set; } = "";

    /// <summary>
    /// Whether a listener asked to stay — HTML's <i>unload prompt</i> condition: the canceled flag, or a
    /// non-empty <c>returnValue</c>.
    /// </summary>
    internal bool WantsPrompt => CanceledFlag || ReturnValue.Length != 0;
}

/// <summary>
/// A <c>DragEvent</c> instance.
/// <para>
/// https://html.spec.whatwg.org/multipage/dnd.html#the-dragevent-interface
/// </para>
/// </summary>
/// <remarks>
/// <para>
/// <b>The interface is constructible and nothing dispatches one.</b> HTML's drag-and-drop processing model
/// needs a pointer that can be held down across a document, and this browser has none — <c>Events/AGENTS.md</c>
/// names every algorithm point that fires an event, and no drag is among them. What a page can do is what the
/// corpus tests: construct one from its dictionary and dispatch it itself, which is exactly how every drag-and-drop
/// test suite and every library's own synthetic drag works.
/// </para>
/// <para>
/// <b><c>dataTransfer</c> is a real <c>DataTransfer</c>, not a stand-in.</b> The drag data store is already
/// here for file inputs (<c>Dom/Files/</c>), so <c>DragEventInit</c>'s <c>DataTransfer?</c> member is
/// brand-checked against that interface and kept: a page that builds one, fills it with
/// <c>setData</c>/<c>items.add</c> and dispatches a <c>drop</c> reads back what it put in.
/// </para>
/// </remarks>
internal sealed class JsDragEvent : JsMouseEvent
{
    internal JsDragEvent(
        Engine engine,
        JsString type,
        EventInit init,
        double timeStamp,
        JsValue view,
        double detail,
        double? which,
        in MouseEventState state,
        JsValue dataTransfer)
        : base(engine, type, init, timeStamp, view, detail, which, state)
    {
        DataTransfer = dataTransfer;
    }

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/dnd.html#dom-dragevent-datatransfer — the drag data store the
    /// dictionary supplied, or <see cref="JsValue.Null"/>, which is what a browser answers for a
    /// <c>DragEvent</c> nobody gave one to.
    /// </summary>
    internal JsValue DataTransfer { get; }
}

/// <summary>
/// A <c>StorageEvent</c> instance.
/// <para>
/// https://html.spec.whatwg.org/multipage/webstorage.html#the-storageevent-interface
/// </para>
/// </summary>
/// <remarks>
/// <para>
/// <b>Every member is mutable, because <c>initStorageEvent</c> is still in the standard.</b> Web Storage is
/// one of the few specifications that kept its legacy initializer, so the eight members it writes are settable
/// for the length of that call and the dispatch-flag short-circuit every other legacy initializer here obeys
/// applies to it too.
/// </para>
/// <para>
/// <b>Nothing fires one.</b> HTML's <i>send a storage notification</i> broadcasts to the other documents of the
/// same storage area, and a page here is the only document of its own context — <c>Runtime/PageStorage</c>
/// says where a partition comes from. So the interface exists for the page that constructs and dispatches one,
/// which is what the corpus tests and what a storage-synchronisation shim does.
/// </para>
/// </remarks>
internal sealed class JsStorageEvent : JsEvent
{
    internal JsStorageEvent(
        Engine engine,
        JsString type,
        EventInit init,
        double timeStamp,
        string? key,
        string? oldValue,
        string? newValue,
        string url,
        JsValue storageArea)
        : base(engine, type, init, timeStamp)
    {
        Key = key;
        OldValue = oldValue;
        NewValue = newValue;
        Url = url;
        StorageArea = storageArea;
    }

    /// <summary>https://html.spec.whatwg.org/multipage/webstorage.html#dom-storageevent-key — <c>DOMString?</c>.</summary>
    internal string? Key { get; private set; }

    /// <summary>https://html.spec.whatwg.org/multipage/webstorage.html#dom-storageevent-oldvalue.</summary>
    internal string? OldValue { get; private set; }

    /// <summary>https://html.spec.whatwg.org/multipage/webstorage.html#dom-storageevent-newvalue.</summary>
    internal string? NewValue { get; private set; }

    /// <summary>https://html.spec.whatwg.org/multipage/webstorage.html#dom-storageevent-url — a <c>USVString</c>.</summary>
    internal string Url { get; private set; }

    /// <summary>https://html.spec.whatwg.org/multipage/webstorage.html#dom-storageevent-storagearea.</summary>
    internal JsValue StorageArea { get; private set; }

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/webstorage.html#dom-storageevent-initstorageevent — <i>initialize
    /// an event</i>, then this interface's own five members.
    /// </summary>
    internal void Initialize(
        JsString type,
        bool bubbles,
        bool cancelable,
        string? key,
        string? oldValue,
        string? newValue,
        string url,
        JsValue storageArea)
    {
        InitializeEvent(type, bubbles, cancelable);
        Key = key;
        OldValue = oldValue;
        NewValue = newValue;
        Url = url;
        StorageArea = storageArea;
    }
}

/// <summary>
/// A <c>ToggleEvent</c> instance — a popover's or a dialog's <c>beforetoggle</c> and <c>toggle</c>, and a
/// <c>details</c> element's <c>toggle</c>.
/// <para>
/// https://html.spec.whatwg.org/multipage/interaction.html#the-toggleevent-interface
/// </para>
/// </summary>
internal sealed class JsToggleEvent : JsEvent
{
    internal JsToggleEvent(Engine engine, JsString type, EventInit init, double timeStamp, string oldState, string newState, JsEventTarget? source)
        : base(engine, type, init, timeStamp)
    {
        OldState = oldState;
        NewState = newState;
        Source = source;
    }

    /// <summary>https://html.spec.whatwg.org/multipage/interaction.html#dom-toggleevent-oldstate.</summary>
    internal string OldState { get; }

    /// <summary>https://html.spec.whatwg.org/multipage/interaction.html#dom-toggleevent-newstate.</summary>
    internal string NewState { get; }

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/interaction.html#dom-toggleevent-source — the element that
    /// caused the toggle, which the getter retargets against the current target.
    /// </summary>
    internal JsEventTarget? Source { get; }

    /// <summary>
    /// A trusted <c>ToggleEvent</c> in <paramref name="dom"/>'s realm, which is what HTML's "fire an event
    /// named <i>e</i> using <c>ToggleEvent</c>" builds for a dialog, a details element or a popover; a popover's
    /// carries the invoker that showed or hid it as its <paramref name="source"/>.
    /// </summary>
    internal static JsToggleEvent CreateTrusted(Dom.DomRealm dom, string type, string oldState, string newState, bool cancelable, JsEventTarget? source = null)
    {
        var events = BrowserEventRealm.Of(dom.Engine, dom.OwningRealm);
        var created = new JsToggleEvent(
            dom.Engine,
            JsString.Create(type),
            new EventInit(Bubbles: false, Cancelable: cancelable, Composed: false),
            EventConstructor.TimeStampNow(dom.Engine),
            oldState,
            newState,
            source)
        {
            IsTrusted = true,
        };

        created._prototype = events.PrototypeOf(BrowserEventInterfaces.ToggleEvent);
        return created;
    }
}

/// <summary>
/// A <c>CommandEvent</c> instance.
/// <para>
/// https://html.spec.whatwg.org/multipage/interaction.html#the-commandevent-interface
/// </para>
/// </summary>
/// <remarks>
/// A page can construct and dispatch one; the runtime fires none, because a <c>commandfor</c> button runs no
/// command here (see <c>BrowserFormDefaults</c>, which only stops such a button submitting its form).
/// </remarks>
internal sealed class JsCommandEvent : JsEvent
{
    internal JsCommandEvent(Engine engine, JsString type, EventInit init, double timeStamp, JsEventTarget? source, string command)
        : base(engine, type, init, timeStamp)
    {
        Source = source;
        Command = command;
    }

    /// <summary>https://html.spec.whatwg.org/multipage/interaction.html#dom-commandevent-source.</summary>
    internal JsEventTarget? Source { get; }

    /// <summary>https://html.spec.whatwg.org/multipage/interaction.html#dom-commandevent-command.</summary>
    internal string Command { get; }
}
