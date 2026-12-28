using Jint.HtmlParser;
using Jint.Browser.Dom;
using Jint.Browser.Events;
using Jint.Native;
using Jint.Native.Function;
using Jint.Native.Object;
using Jint.Runtime;
using Jint.Runtime.Descriptors;
using Jint.Runtime.Interop;
using Jint.WebApi.Events;
using Jint.WebApi;
using Jint.WebApi.DomException;
using Jint.WebApi.Messaging;
using Jint.WebApi.StructuredClone;

namespace Jint.Browser.Runtime;

/// <summary>
/// Turns a Jint global object into a <c>Window</c>: one prototype in its chain, and the per-document
/// singletons as own globals.
/// </summary>
/// <remarks>
/// <para>
/// <b>The global stays <c>GlobalObject</c>.</b> Substituting a host global would forfeit the global-identifier
/// inline cache and mean re-installing every intrinsic; instead the global's <c>[[Prototype]]</c> becomes
/// <c>Window.prototype → WindowProperties → EventTarget.prototype → Object.prototype</c>, which the global
/// environment record already resolves names through. That is what makes <c>window instanceof EventTarget</c> hold and what lets
/// <c>window.addEventListener</c> reach the engine's own global event target.
/// </para>
/// <para>
/// <b>The singletons are own lazy globals</b> — <c>window</c>, <c>self</c>, <c>frames</c>, <c>top</c>,
/// <c>parent</c>, <c>document</c>, <c>location</c>, <c>screen</c> — installed through the public
/// <c>Engine.AddLazyGlobal</c>, which keeps them on the identifier cache the way every web-API global is.
/// Putting them on the prototype instead would answer, and would cost every read of <c>document</c> a
/// prototype walk.
/// </para>
/// <para>
/// Every member below is a static lambda: it reaches its page through <see cref="PageRuntime.Of"/>, so the
/// shapes are built once for the process and shared by every engine, which is what a shaped prototype is for.
/// </para>
/// </remarks>
internal static class WindowInstaller
{
    /// <summary>
    /// The event-handler content attributes a <c>Window</c> carries, from HTML's <c>GlobalEventHandlers</c>
    /// and <c>WindowEventHandlers</c>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The list is the subset a page reasonably reaches through the window; a handler this does not name is
    /// still reachable with <c>addEventListener</c>, which is what a page written after 2015 uses. It is
    /// declared above the shapes because a static field initializer runs in declaration order and
    /// <see cref="BuildWindowShape"/> reads it.
    /// </para>
    /// <para>
    /// <c>onerror</c> is the ordinary one-argument handler rather than HTML's legacy
    /// <c>(message, source, lineno, colno, error)</c> form, so a page reading its extra arguments reads
    /// <see langword="undefined"/>. It is here rather than absent because the engine really does fire
    /// <c>error</c> at the global target, and a handler assigned to a name nothing listens on would fail
    /// without a sound.
    /// </para>
    /// </remarks>
    private static readonly string[] _eventHandlers =
    [
        // GlobalEventHandlers
        "abort", "animationend", "animationiteration", "animationstart", "auxclick", "beforeinput",
        "blur", "cancel", "canplay", "canplaythrough", "change", "click", "close", "contextmenu",
        "copy", "cuechange", "cut", "dblclick", "drag", "dragend", "dragenter", "dragleave", "dragover",
        "dragstart", "drop", "durationchange", "emptied", "ended", "focus", "formdata", "input",
        "invalid", "keydown", "keypress", "keyup", "load", "loadeddata", "loadedmetadata", "loadstart",
        "mousedown", "mouseenter", "mouseleave", "mousemove", "mouseout", "mouseover", "mouseup",
        "paste", "pause", "play", "playing", "pointercancel", "pointerdown", "pointerenter",
        "pointerleave", "pointermove", "pointerout", "pointerover", "pointerup", "progress",
        "ratechange", "reset", "resize", "scroll", "scrollend", "securitypolicyviolation", "seeked",
        "seeking", "select", "selectionchange", "selectstart", "slotchange", "stalled", "submit",
        "suspend", "timeupdate", "toggle", "transitionend", "volumechange", "waiting", "wheel",
        // WindowEventHandlers
        "afterprint", "beforeprint", "beforeunload", "hashchange", "languagechange", "message",
        "messageerror", "offline", "online", "pagehide", "pageshow", "popstate", "storage", "unload",
        // The three the engine's global event target fires itself.
        "error", "unhandledrejection", "rejectionhandled",
    ];

    private static readonly string[] _selfAliases = ["window", "self", "frames", "top", "parent"];
    private static readonly JsObjectShape _frameWindowShape = BuildFrameWindowShape();
    private static readonly JsObjectShape _windowShape = BuildWindowShape();
    private static readonly JsObjectShape _mediaQueryListShape = BuildMediaQueryListShape();

    private static ObjectInstance GetMediaQueryListPrototype(PageRuntime runtime)
    {
        if (runtime.MediaQueryListPrototype is { } existing)
        {
            return existing;
        }

        var engine = runtime.Engine;
        var realm = engine._mainRealm;
        var prototype = _mediaQueryListShape.Instantiate(engine, realm.Intrinsics.EventTarget.PrototypeObject);
        var iface = new MediaQueryListInterfaceObject(engine, realm, prototype);
        prototype.DefineOwnPropertyUnchecked(
            "constructor",
            new PropertyDescriptor(iface, PropertyFlag.NonEnumerable));
        runtime.MediaQueryListPrototype = prototype;
        runtime.MediaQueryListInterface = iface;
        return prototype;
    }

    private static ObjectInstance GetMediaQueryListInterface(PageRuntime runtime)
    {
        if (runtime.MediaQueryListInterface is { } existing)
        {
            return existing;
        }

        GetMediaQueryListPrototype(runtime);
        return runtime.MediaQueryListInterface!;
    }


    /// <summary>Installs <c>Window</c> on <paramref name="runtime"/>'s engine. Called once, at construction.</summary>
    internal static void Install(PageRuntime runtime)
    {
        var engine = runtime.Engine;
        var realm = engine._mainRealm;
        var global = realm.GlobalObject;

        InstallCookieStore(runtime.Dom);
        FormDataConstruction.Install(runtime);

        // https://html.spec.whatwg.org/multipage/nav-history-apis.html#named-access-on-the-window-object —
        // WebIDL's named properties object sits between the interface prototype object and its parent, which
        // is what makes named access a *miss* path: `document`, `alert` and every other name the global owns
        // or `Window.prototype` declares is found before it is asked. See WindowNamedProperties.
        var namedProperties = new WindowNamedProperties(runtime)
        {
            Prototype = realm.Intrinsics.EventTarget.PrototypeObject,
            Global = realm.GlobalObject,
        };

        var windowPrototype = _windowShape.Instantiate(engine, namedProperties);
        var windowInterface = new WindowInterfaceObject(engine, realm, windowPrototype);

        // The per-realm `constructor` slot, filled the way the DOM binding fills its own: the shape declared
        // the name, so this is the sanctioned in-place slot replacement and the prototype stays shaped.
        windowPrototype.DefineOwnPropertyUnchecked(
            "constructor",
            new PropertyDescriptor(windowInterface, PropertyFlag.NonEnumerable));

        runtime.WindowPrototype = windowPrototype;

        // Before anything reads a property off the global, so no cached lookup predates the new chain.
        global.Prototype = windowPrototype;

        // The window is the engine's global event target, and a document's event path ends at it. Publishing
        // it here rather than in the binding is what keeps the binding free of any notion of a window.
        var windowTarget = engine._webApi?.GlobalEventTarget;
        runtime.Dom.WindowTarget = windowTarget;

        if (windowTarget is not null)
        {
            // This global scope is a `Window`, which is the fact two DOM rules turn on and which no engine
            // without a document can claim: the default passive value
            // (https://dom.spec.whatwg.org/#default-passive-value) and the current event
            // (https://dom.spec.whatwg.org/#window-current-event) the accessor below reads.
            windowTarget.IsWindow = true;

            // `window.event` is an *own* property of the global rather than an accessor on `Window.prototype`,
            // which is where every other Window member here lives. WebIDL's [Global] puts an interface's
            // members on the global object itself, and this is the one a page can tell apart:
            // `dom/events/event-global.html` opens with `assert_own_property(window, "event")`. One property
            // per engine, installed the way `PageStorage` installs its own.
            var scope = windowTarget;
            global.SetProperty(
                "event",
                new GetSetPropertyDescriptor(
                    ClrFunction.CreateBuiltIn(engine, "get event", (_, _) => scope.CurrentEvent),
                    set: null,
                    PropertyFlag.Configurable | PropertyFlag.Enumerable));
        }

        foreach (var name in _selfAliases)
        {
            engine.AddLazyGlobal(name, static e => e._mainRealm.GlobalObject);
        }

        // https://html.spec.whatwg.org/multipage/nav-history-apis.html#the-window-object - `document` and
        // `location` are the two members of Window that carry [LegacyUnforgeable], so a page can neither
        // delete them nor redefine them out of the way. That is not decoration: a library that could replace
        // `document` could replace it for every other script on the page, which is the whole reason the
        // attribute exists. Enumerable, because a Web IDL member is.
        engine.AddLazyGlobal(
            "document",
            static e => (JsValue?) PageRuntime.Find(e)?.DocumentWrapper ?? JsValue.Null,
            PropertyFlag.OnlyEnumerable);

        // `location` is [LegacyUnforgeable] *and* [PutForwards=href], so it is an accessor rather than a
        // value: `window.location = '/next'` is `location.href = '/next'`, which is a navigation. It used to
        // be a writable data property, so that assignment - which is how a great many pages navigate at all -
        // replaced the global and went nowhere.
        global.SetProperty(
            "location",
            new GetSetPropertyDescriptor(
                ClrFunction.CreateBuiltIn(engine, "get location", (_, _) => LocationOf(engine)),
                ClrFunction.CreateBuiltIn(engine, "set location", (_, arguments) =>
                {
                    PageRuntime.Find(engine)?.Page.RequestNavigation(
                        TypeConverter.ToString(arguments.At(0)),
                        replace: false,
                        engine: engine);
                    return JsValue.Undefined;
                }),
                PropertyFlag.Enumerable | PropertyFlag.ConfigurableSet));
        engine.AddLazyGlobal("history", static e => HistoryInstaller.Create(e));
        Navigation.NavigationRealm.Install(runtime.Dom);
        engine.AddLazyGlobal("screen", static e => PageRuntime.Find(e)!.SystemState.Screen);
        // Both interface objects are handed in as state rather than built by the factory, because the one the
        // global names has to be the one the prototype's `constructor` slot already holds.
        engine.AddLazyGlobal("Window", windowInterface, static (_, value) => value, PropertyFlag.NonEnumerable);
        engine.AddLazyGlobal("MediaQueryList", static e => GetMediaQueryListInterface(PageRuntime.Find(e)!), PropertyFlag.NonEnumerable);

        // The observers and the views the window carries, each as lazy globals of their own so that a page
        // touching none of them builds none of their prototypes.
        Observers.ObserverInstaller.Install(runtime);
        Dom.Views.ViewInstaller.Install(runtime);
        CustomElements.CustomElementInstaller.Install(runtime);

        // The page's own navigator members, over the engine's one-member Navigator, and the emulation a
        // client set before this document existed: both are read on every access, so this is only the
        // installation and never a snapshot.
        NavigatorInstaller.Install(runtime);
        WebAuthnInstaller.Install(runtime);
        SystemState.SystemStateRealm.Install(runtime);
        PerformanceNavigation.Install(runtime);
        TouchEmulation.Apply(runtime);

        // https://html.spec.whatwg.org/multipage/interaction.html#dom-document-hasfocus — a headless page is
        // focused unless Emulation.setFocusEmulationEnabled(false) said otherwise, and the same flag is what
        // document.visibilityState answers from.
        BrowserEventRealm.Of(engine).DocumentHasFocus = runtime.Emulation.FocusEmulation != false;

        // The UI event interface objects — MouseEvent, KeyboardEvent and their family — as lazy, non-clobbering
        // globals, the same way DomBindings.Install adds the DOM's.
        BrowserEventRealm.Install(engine);
    }

    /// <summary>Installs the child global's Window brand and its independent event-handler slots.</summary>
    internal static void InstallFrame(PageRuntime runtime, DomRealm dom, Document document)
    {
        InstallCookieStore(dom);
        Navigation.NavigationRealm.Install(dom);
        var engine = runtime.Engine;
        var realm = dom.OwningRealm;
        var target = engine._webApi!.GlobalEventTargetFor(realm);
        dom.WindowTarget = target;
        target.IsWindow = true;
        var named = new WindowNamedProperties(runtime, document) { Prototype = realm.Intrinsics.EventTarget.PrototypeObject, Global = realm.GlobalObject };
        var prototype = _frameWindowShape.Instantiate(engine, named);
        var constructor = new WindowInterfaceObject(engine, realm, prototype);
        prototype.DefineOwnPropertyUnchecked("constructor", new PropertyDescriptor(constructor, PropertyFlag.NonEnumerable));
        realm.GlobalObject.Prototype = prototype;
        realm.GlobalObject.SetProperty("Window", new PropertyDescriptor(constructor, PropertyFlag.NonEnumerable));
        realm.GlobalObject.SetProperty("event", new GetSetPropertyDescriptor(
            ClrFunction.CreateBuiltIn(engine, realm, "get event", (_, _) => target.CurrentEvent, 0), null,
            PropertyFlag.Configurable | PropertyFlag.Enumerable));
    }

    /// <summary>https://cookiestore.spec.whatwg.org/#dom-window-cookiestore - readonly, SameObject, not Replaceable.</summary>
    private static void InstallCookieStore(DomRealm dom)
    {
        var realm = dom.OwningRealm;
        realm.GlobalObject.SetProperty("cookieStore", new GetSetPropertyDescriptor(
            ClrFunction.CreateBuiltIn(dom.Engine, realm, "get cookieStore", (receiver, _) =>
            {
                if (!ReferenceEquals(receiver, realm.GlobalObject))
                {
                    Throw.TypeError(realm, "Illegal invocation of Window.cookieStore");
                }
                return dom.Cookies.Store;
            }, 0), null, PropertyFlag.Configurable | PropertyFlag.Enumerable));
    }

    private static JsObjectShape BuildFrameWindowShape()
    {
        var builder = JsObjectShape.CreateBuiltInBuilder().PerRealmSlot("constructor").ToStringTag("Window")
            .PerRealmSlot("getComputedStyle", static prototype =>
            {
                var engine = prototype.Engine;
                var realm = prototype.CreationRealm;
                var dom = DomRealm.Of(engine, realm);
                return ClrFunction.CreateBuiltIn(engine, realm, "getComputedStyle", (_, arguments) =>
                    GetComputedStyle(RuntimeOf(engine, "getComputedStyle"), dom, arguments), 1);
            }, enumerable: true)
            .PerRealmSlot("postMessage", static prototype =>
            {
                var engine = prototype.Engine;
                var realm = prototype.CreationRealm;
                return ClrFunction.CreateBuiltIn(engine, realm, "postMessage", (_, arguments) =>
                    PostMessage(RuntimeOf(engine, "postMessage"), realm, arguments), 1);
            }, enumerable: true);
        foreach (var type in _eventHandlers)
        {
            var handler = new EventHandlerAccessor(type);
            builder.Accessor("on" + type, handler.Get, handler.Set);
        }
        return builder.Build();
    }

    /// <summary>
    /// Adds the members of <c>document</c> that belong to this page rather than to its interface.
    /// </summary>
    /// <remarks>
    /// <para>
    /// There is one left. Everything else this used to attach — <c>defaultView</c>, <c>currentScript</c>,
    /// <c>readyState</c>, <c>URL</c>, <c>documentURI</c>, <c>baseURI</c>, <c>referrer</c> and <c>cookie</c> —
    /// is an accessor on <c>Document.prototype</c> now, answered through <c>DomHostHooks</c>, which is where a
    /// browser has them and what makes <c>Object.getOwnPropertyNames(document)</c> empty. They were own
    /// properties only because the binding generator had no way to hook the <em>read</em> half of an
    /// attribute; it has one.
    /// </para>
    /// <para>
    /// <c>ontouchstart</c> stays, and is not an interface member at all: it is a presence test a responsive
    /// page writes (<c>'ontouchstart' in document</c>), and what it must answer depends on the emulation a
    /// client set. <c>TouchEmulation</c> also places the inherited copy on <c>Element.prototype</c>.
    /// </para>
    /// </remarks>
    internal static void AttachDocumentMembers(PageRuntime runtime, ObjectInstance wrapper)
        => TouchEmulation.Attach(runtime, wrapper);

    /// <summary>Adds every <c>Location</c> member to the location wrapper; see <see cref="LocationInstaller"/>.</summary>
    internal static void AttachLocationMembers(PageRuntime runtime, ObjectInstance wrapper)
        => LocationInstaller.Attach(runtime, wrapper);

    private static JsValue LocationOf(Engine engine)
    {
        var runtime = PageRuntime.Find(engine);
        if (runtime?.Document is not { } document)
        {
            return JsValue.Null;
        }

        return runtime.Location;
    }

    internal static JsEventTarget WindowTargetOf(JsValue thisObject, string member, string verb)
    {
        if (thisObject is ObjectInstance instance
            && instance.Engine._webApi is { } webApi
            && WebApiRegistration.TryGetInstalledRealm(instance.Engine, instance, out var realm))
        {
            return webApi.GlobalEventTargetFor(realm);
        }

        if (thisObject is JsEventTarget target)
        {
            return target;
        }

        var message = "Failed to " + verb + " the '" + member + "' property on 'Window': Illegal invocation";

        if (thisObject is ObjectInstance other)
        {
            Throw.TypeError(other.Engine.Realm, message);
        }

        Throw.TypeErrorNoEngine(message);
        return null!;
    }

    /// <summary>
    /// The <c>Window</c> interface: the members a page reads off its window, minus the singletons, which are
    /// own globals instead.
    /// </summary>
    /// <remarks>
    /// <c>event</c> is not here: DOM's <i>current event</i> is the one member a page can tell apart from an
    /// accessor on <c>Window.prototype</c>, because WebIDL's <c>[Global]</c> makes it an own property of the
    /// global object. <see cref="Install"/> installs it there.
    /// <para>
    /// <c>customElements</c> is
    /// <a href="https://html.spec.whatwg.org/multipage/custom-elements.html#dom-window-customelements">a
    /// <c>[SameObject]</c> attribute</a>, so the registry is the runtime's and the member only names it. It
    /// is an accessor rather than an operation, which is what keeps it clear of the unqualified-call trap
    /// above.
    /// </para>
    /// </remarks>
    private static JsObjectShape BuildWindowShape()
    {
        var builder = JsObjectShape.CreateBuiltInBuilder()
            .PerRealmSlot("constructor")
            .ToStringTag("Window")
            .Accessor("innerWidth", static (t, _) => JsNumber.Create(PageRuntime.Of(t, "innerWidth").Viewport.Width))
            .Accessor("innerHeight", static (t, _) => JsNumber.Create(PageRuntime.Of(t, "innerHeight").Viewport.Height))
            .Accessor("outerWidth", static (t, _) => JsNumber.Create(PageRuntime.Of(t, "outerWidth").Viewport.Width))
            .Accessor("outerHeight", static (t, _) => JsNumber.Create(PageRuntime.Of(t, "outerHeight").Viewport.Height))
            .Accessor("devicePixelRatio", static (t, _) => JsNumber.Create(PageRuntime.Of(t, "devicePixelRatio").Viewport.DeviceScaleFactor))
            .Accessor("visualViewport", static (t, _) => PageRuntime.Of(t, "visualViewport").SystemState.VisualViewport)
            .Accessor("scrollX", static (_, _) => JsNumber.PositiveZero)
            .Accessor("scrollY", static (t, _) => JsNumber.Create(PageRuntime.Of(t, "scrollY").Layout.ScrollY))
            .Accessor("pageXOffset", static (_, _) => JsNumber.PositiveZero)
            .Accessor("pageYOffset", static (t, _) => JsNumber.Create(PageRuntime.Of(t, "pageYOffset").Layout.ScrollY))
            .Accessor("screenX", static (_, _) => JsNumber.PositiveZero)
            .Accessor("screenY", static (_, _) => JsNumber.PositiveZero)
            .Accessor("screenLeft", static (_, _) => JsNumber.PositiveZero)
            .Accessor("screenTop", static (_, _) => JsNumber.PositiveZero)
            .Accessor("closed", static (t, _) => PageRuntime.Of(t, "closed").Page.IsClosed ? JsBoolean.True : JsBoolean.False)
            .Accessor("length", static (t, _) => JsNumber.Create(FrameCount(PageRuntime.Of(t, "length"))))
            .Accessor("name", static (t, _) => JsString.Create(PageRuntime.Of(t, "name").WindowName),
                static (t, args) =>
                {
                    PageRuntime.Of(t, "name").WindowName = TypeConverter.ToString(args.At(0));
                    return JsValue.Undefined;
                })
            .Accessor("origin", static (t, _) => JsString.Create(DomDocumentMetadata.CreatorOrigin(PageRuntime.Of(t, "origin").Dom).Serialized))
            .Method("stop", static (_, _) => JsValue.Undefined)
            .Method("focus", static (_, _) => JsValue.Undefined)
            .Method("blur", static (_, _) => JsValue.Undefined)
            .Accessor("opener", static (t, _) =>
            {
                var runtime = PageRuntime.Of(t, "opener");
                return runtime.Page.Opener is { } opener ? runtime.WindowProxyFor(opener.WindowHandle) : JsValue.Null;
            }, static (t, args) =>
            {
                var runtime = PageRuntime.Of(t, "opener");
                if (args.At(0).IsNull()) runtime.Page.WindowHandle.Disown();
                else runtime.Engine._mainRealm.GlobalObject.DefineOwnPropertyUnchecked("opener",
                    new PropertyDescriptor(args.At(0), PropertyFlag.ConfigurableEnumerableWritable));
                return JsValue.Undefined;
            })
            .PerRealmSlot("close", Operation("close", 0, static (runtime, _) =>
            {
                runtime.Page.WindowHandle.Close(runtime.Page);
                return JsValue.Undefined;
            }), enumerable: true)
            .PerRealmSlot("open", Operation("open", 0, WindowOpen.Open), enumerable: true)
            .PerRealmSlot("scrollTo", Operation("scrollTo", 0, static (runtime, args) =>
            {
                runtime.Layout.ScrollTo(ScrollTarget(args, runtime.Layout.ScrollY, absolute: true));
                return JsValue.Undefined;
            }), enumerable: true)
            .PerRealmSlot("scroll", Operation("scroll", 0, static (runtime, args) =>
            {
                runtime.Layout.ScrollTo(ScrollTarget(args, runtime.Layout.ScrollY, absolute: true));
                return JsValue.Undefined;
            }), enumerable: true)
            .PerRealmSlot("scrollBy", Operation("scrollBy", 0, static (runtime, args) =>
            {
                runtime.Layout.ScrollBy(ScrollTarget(args, 0, absolute: false));
                return JsValue.Undefined;
            }), enumerable: true)
            .PerRealmSlot("getSelection", Operation("getSelection", 0, static (runtime, _) => runtime.Views.Selection), enumerable: true)
            .PerRealmSlot("alert", Operation("alert", 1, static (runtime, args) =>
            {
                RaiseDialog(runtime, DialogKind.Alert, Text(args, 0), "");
                return JsValue.Undefined;
            }), enumerable: true)
            .PerRealmSlot("confirm", Operation("confirm", 1, static (runtime, args) =>
            {
                var dialog = RaiseDialog(runtime, DialogKind.Confirm, Text(args, 0), "");
                return dialog.Accepted ? JsBoolean.True : JsBoolean.False;
            }), enumerable: true)
            .PerRealmSlot("prompt", Operation("prompt", 2, static (runtime, args) =>
            {
                var dialog = RaiseDialog(runtime, DialogKind.Prompt, Text(args, 0), Text(args, 1));
                return dialog.Accepted ? JsString.Create(dialog.PromptText) : JsValue.Null;
            }), enumerable: true)
            .PerRealmSlot("matchMedia", Operation("matchMedia", 1, static (runtime, args) =>
                new JsMediaQueryList(runtime, GetMediaQueryListPrototype(runtime), TypeConverter.ToString(args.At(0)))), enumerable: true)
            .PerRealmSlot("getComputedStyle", Operation("getComputedStyle", 1, GetComputedStyle), enumerable: true)
            .PerRealmSlot("requestAnimationFrame", Operation("requestAnimationFrame", 1, static (runtime, args) =>
            {
                if (args.At(0) is not ICallable callback)
                {
                    Throw.TypeError(runtime.Engine.Realm, "Failed to execute 'requestAnimationFrame' on 'Window': parameter 1 is not of type 'Function'.");
                    return JsValue.Undefined;
                }

                return JsNumber.Create(runtime.AnimationFrames.Request(callback));
            }), enumerable: true)
            .PerRealmSlot("cancelAnimationFrame", Operation("cancelAnimationFrame", 1, static (runtime, args) =>
            {
                runtime.AnimationFrames.Cancel(TypeConverter.ToInt32(args.At(0)));
                return JsValue.Undefined;
            }), enumerable: true)
            .PerRealmSlot("postMessage", Operation("postMessage", 1, PostMessage), enumerable: true);

        foreach (var type in _eventHandlers)
        {
            var handler = new EventHandlerAccessor(type);
            builder.Accessor("on" + type, handler.Get, handler.Set);
        }

        return builder.Build();
    }

    /// <summary>
    /// The <c>MediaQueryList</c> interface. <c>addListener</c> and <c>removeListener</c> are the aliases a
    /// page written before 2018 uses; they forward to <c>EventTarget</c> rather than reimplementing it, so
    /// the listener list stays the one the engine owns.
    /// </summary>
    private static JsObjectShape BuildMediaQueryListShape() => JsObjectShape.CreateBuiltInBuilder()
        .PerRealmSlot("constructor")
        .ToStringTag("MediaQueryList")
        .Accessor("media", static (t, _) => JsString.Create(JsMediaQueryList.Brand(t, "media").Media))
        .Accessor("matches", static (t, _) => JsMediaQueryList.Brand(t, "matches").Matches ? JsBoolean.True : JsBoolean.False)
        .Accessor("onchange",
            static (t, _) => EventHandlerAttributes.Get(JsMediaQueryList.Brand(t, "onchange"), JsMediaQueryList.ChangeEventType),
            static (t, args) => EventHandlerAttributes.Set(JsMediaQueryList.Brand(t, "onchange"), JsMediaQueryList.ChangeEventType, args.At(0)))
        .Method("addListener", static (t, args) => Forward(t, "addEventListener", args), length: 1)
        .Method("removeListener", static (t, args) => Forward(t, "removeEventListener", args), length: 1)
        .Build();

    private static JsValue Forward(JsValue thisObject, string member, JsValue[] arguments)
    {
        var target = JsMediaQueryList.Brand(thisObject, member);
        var method = target.Engine._mainRealm.Intrinsics.EventTarget.PrototypeObject.Get(member);
        return target.Engine.Call(method, thisObject, [JsString.Create(JsMediaQueryList.ChangeEventType), arguments.At(0)]);
    }

    /// <summary>
    /// Raises a dialog. <see cref="Page.DialogOpened"/> runs the embedder's handler, so the call goes through a function
    /// of the host, whose exceptions are redacted; the conversion of the arguments stays the built-in's own step.
    /// </summary>
    private static DialogEventArgs RaiseDialog(PageRuntime runtime, DialogKind kind, string message, string defaultPromptText)
    {
        DialogEventArgs? dialog = null;
        new ClrFunction(runtime.Engine, "dialog", (_, _) =>
        {
            dialog = runtime.Page.RaiseDialog(kind, message, defaultPromptText);
            return JsValue.Undefined;
        }).Call(JsValue.Undefined, []);
        return dialog!;
    }

    /// <summary>
    /// A window operation that needs its page, declared as a per-realm slot holding a function bound to the
    /// engine rather than as a shape method reading its receiver.
    /// </summary>
    /// <remarks>
    /// A page calls <c>alert(…)</c> and <c>requestAnimationFrame(…)</c> unqualified, and an unqualified call
    /// to a member of the global object passes <see langword="undefined"/> as the receiver — the global
    /// environment record has no <c>with</c> base object. A shape method reading its receiver therefore has
    /// no engine to find the page through and could only answer <c>Illegal invocation</c>. One function per
    /// engine, made on first read of the slot, carries the engine instead.
    /// </remarks>
    private static Func<ObjectInstance, JsValue> Operation(string name, int length, Func<PageRuntime, JsValue[], JsValue> body)
        => prototype =>
        {
            var engine = prototype.Engine;
            var realm = prototype.Engine._mainRealm;
            return ClrFunction.CreateBuiltIn(engine, realm, name, (_, arguments) => body(RuntimeOf(engine, name), arguments), length);
        };

    /// <summary>The page behind an engine, or a <c>TypeError</c> when the engine is not a page's.</summary>
    private static PageRuntime RuntimeOf(Engine engine, string member)
    {
        if (PageRuntime.Find(engine) is { } runtime)
        {
            return runtime;
        }

        Throw.TypeError(engine.Realm, "Failed to execute '" + member + "' on 'Window': Illegal invocation");
        return null!;
    }

    private static string Text(JsValue[] arguments, int index)
    {
        var value = arguments.At(index);
        return value.IsUndefined() ? "" : TypeConverter.ToString(value);
    }

    private static int FrameCount(PageRuntime runtime) => FrameWindows.Count(runtime, runtime.Document);

    /// <summary>
    /// https://drafts.csswg.org/cssom-view/#dom-window-scroll — the vertical coordinate the two argument
    /// forms mean, which is <c>(x, y)</c> or a <c>ScrollToOptions</c> dictionary's <c>top</c>.
    /// </summary>
    /// <param name="arguments">What the page passed.</param>
    /// <param name="fallback">What an omitted <c>top</c> means: where the page already is, or no movement.</param>
    /// <param name="absolute">
    /// Whether the answer is a position (<c>scrollTo</c>, <c>scroll</c>) or a delta (<c>scrollBy</c>). It
    /// decides only what an absent <c>top</c> falls back to; both forms read the same member.
    /// </param>
    /// <remarks>
    /// The horizontal half is read and discarded: every box is exactly as wide as the viewport, so there is
    /// never anything to scroll to the side. <c>behavior</c> is likewise accepted and ignored — a page that
    /// asks for a smooth scroll gets the destination immediately, which is the only honest answer with
    /// nothing to animate.
    /// </remarks>
    private static double ScrollTarget(JsValue[] arguments, double fallback, bool absolute)
    {
        var first = arguments.At(0);

        if (first is ObjectInstance options)
        {
            var top = options.Get("top");
            return top.IsUndefined() ? (absolute ? fallback : 0) : TypeConverter.ToNumber(top);
        }

        var y = arguments.At(1);
        return y.IsUndefined() ? (absolute ? fallback : 0) : TypeConverter.ToNumber(y);
    }

    private static JsValue GetComputedStyle(PageRuntime runtime, JsValue[] arguments)
        => GetComputedStyle(runtime, runtime.Dom, arguments);

    // CSSOM §7: the returned declaration belongs to the operation's realm. Its live read
    // chooses the element's actual document and browsing context rather than principal geometry.
    private static JsValue GetComputedStyle(PageRuntime runtime, DomRealm dom, JsValue[] arguments)
    {
        if (arguments.At(0) is not IDomWrapper { DomTarget: Element element })
        {
            Throw.TypeError(
                dom.OwningRealm,
                "Failed to execute 'getComputedStyle' on 'Window': parameter 1 is not of type 'Element'.");
            return JsValue.Undefined;
        }

        return dom.Wrap(new Dom.Views.ReadOnlyStyleDeclaration(runtime, element, PseudoElementArgument(arguments.At(1))));
    }

    // CSSOM §9 getComputedStyle() step 4: a pseudoElt that is provided, non-empty and starts with ':' names a
    // pseudo-element. ::before and ::after (and their legacy single-colon forms) answer from their own cascade;
    // any other string keeps answering for the element, the renderless divergence for other pseudo-elements.
    private static Jint.HtmlParser.Css.Selectors.SelectorPseudoElement? PseudoElementArgument(JsValue value)
    {
        if (value.IsNullOrUndefined()) return null;
        var text = TypeConverter.ToString(value);
        if (text.Length == 0 || text[0] != ':') return null;
        var name = text.Substring(text.Length > 1 && text[1] == ':' ? 2 : 1);
        if (Jint.HtmlParser.Css.Syntax.CssAscii.EqualsIgnoreCase(name, "before")) return Jint.HtmlParser.Css.Selectors.SelectorPseudoElement.Before;
        if (Jint.HtmlParser.Css.Syntax.CssAscii.EqualsIgnoreCase(name, "after")) return Jint.HtmlParser.Css.Selectors.SelectorPseudoElement.After;
        return null;
    }

    private static JsValue PostMessage(PageRuntime runtime, JsValue[] arguments)
        => PostMessage(runtime, runtime.Engine._mainRealm, arguments);

    // https://html.spec.whatwg.org/multipage/web-messaging.html#window-post-message-steps
    private static JsValue PostMessage(PageRuntime runtime, Realm targetRealm, JsValue[] arguments)
    {
        var engine = runtime.Engine;
        var sender = DomRealm.Of(engine, engine.Realm);
        var source = engine.Realm.GlobalObject;
        var sourceOrigin = DomDocumentMetadata.CreatorOrigin(sender);
        var (expectedOrigin, transfers) = ReadMessageOptions(runtime, engine.Realm, sourceOrigin, arguments);
        var target = DomRealm.Of(engine, targetRealm);

        var record = new StructuredSerializer(engine, engine.Realm).Serialize(arguments[0], transfers);

        engine.Tasks.Post(() =>
        {
            if (target.Document is not { } document ||
                !ReferenceEquals(DomBrowsingContext.Of(document)?.Active, document) ||
                expectedOrigin is not null && !expectedOrigin.IsSameOrigin(DomDocumentMetadata.CreatorOrigin(target))) return;
            using var scope = new RealmScope(engine, targetRealm);
            var message = new StructuredDeserializer(engine, targetRealm).DeserializeWithTransfer(in record);
            var constructor = targetRealm.Intrinsics.MessageEvent;
            var ports = constructor.CreateTrustedMessageEvent(JsString.Create("message"), message.Value, message.Ports).Ports;
            var ev = new JsMessageEvent(engine, JsString.Create("message"), default,
                EventConstructor.TimeStampNow(engine), message.Value, JsString.Create(sourceOrigin.Serialized),
                JsString.Empty, source, ports)
            {
                IsTrusted = true,
                _prototype = constructor.PrototypeObject,
            };
            PageEvents.Dispatch(runtime, engine._webApi!.GlobalEventTargetFor(targetRealm), ev);
        });

        return JsValue.Undefined;
    }

    internal static (DomDocumentOrigin? Origin, List<JsValue>? Transfers) ReadMessageOptions(
        PageRuntime runtime, Realm realm, DomDocumentOrigin sourceOrigin, JsValue[] arguments)
    {
        if (arguments.Length == 0) Throw.TypeError(realm, "postMessage requires a message.");
        var second = arguments.At(1);
        string targetOrigin;
        List<JsValue>? transfers;
        if (arguments.Length < 3 && (second is ObjectInstance || second.IsNullOrUndefined()))
        {
            // WindowPostMessageOptions inherits StructuredSerializeOptions, whose transfer is read (and
            // converted) before targetOrigin (https://webidl.spec.whatwg.org/#es-dictionary step 4).
            transfers = StructuredSerializeOptions.ReadTransferOption(realm, second, "postMessage");
            var origin = second is ObjectInstance options ? options.Get("targetOrigin") : JsValue.Undefined;
            targetOrigin = origin.IsUndefined() ? "/" : TypeConverter.ToString(origin);
        }
        else
        {
            targetOrigin = TypeConverter.ToString(second);
            transfers = arguments.At(2).IsUndefined() ? null
                : StructuredSerializeOptions.ReadTransferSequence(realm, arguments[2], "postMessage");
        }
        DomDocumentOrigin? expectedOrigin = null;
        if (targetOrigin == "/") expectedOrigin = sourceOrigin;
        else if (targetOrigin != "*")
        {
            var parsed = PageUrl.Parse(targetOrigin, null);
            if (parsed is null) WindowOpen.ThrowDom(runtime, DomExceptionNames.Syntax, "Invalid target origin '" + targetOrigin + "'.");
            expectedOrigin = DomDocumentOrigin.FromUrl(parsed!.Serialize());
        }
        return (expectedOrigin, transfers);
    }

    /// <summary>One <c>on<i>type</i></c> attribute pair, holding the event type and nothing engine-specific.</summary>
    /// <remarks>
    /// Reachable outside the shape because touch emulation installs the same pair on the global object for a
    /// handler name this shape cannot declare: whether <c>ontouchstart</c> is there at all is a client's
    /// decision, and a shared shape is built once for the process (<c>Runtime/TouchEmulation</c>).
    /// </remarks>
    internal sealed class EventHandlerAccessor
    {
        private readonly string _type;

        internal EventHandlerAccessor(string type)
        {
            _type = type;
        }

        /// <summary>
        /// Read through the content-attribute path rather than <c>EventHandlerAttributes</c>, because the
        /// window's handler slot may hold a <c>&lt;body onload&gt;</c> that has not been compiled yet: the
        /// compile-on-read placeholder must never reach script, whichever of the two names it is read
        /// through.
        /// </summary>
        internal JsValue Get(JsValue thisObject, JsValue[] arguments)
            => EventHandlerContentAttributes.CurrentValue(WindowTargetOf(thisObject, "on" + _type, "read"), _type);

        internal JsValue Set(JsValue thisObject, JsValue[] arguments)
            => EventHandlerAttributes.Set(WindowTargetOf(thisObject, "on" + _type, "set"), _type, arguments.At(0));
    }

    /// <summary>The global <c>Window</c>, so that <c>window instanceof Window</c> holds.</summary>
    private sealed class WindowInterfaceObject : Constructor
    {
        internal WindowInterfaceObject(Engine engine, Realm realm, ObjectInstance prototype)
            : base(engine, realm, new JsString("Window"))
        {
            // Object.getPrototypeOf(Window) === EventTarget, as WebIDL says for an interface that inherits.
            _prototype = realm.Intrinsics.EventTarget;
            _length = new PropertyDescriptor(JsNumber.PositiveZero, PropertyFlag.Configurable);
            _prototypeDescriptor = new PropertyDescriptor(prototype, PropertyFlag.AllForbidden);
        }

        protected internal override JsValue Call(JsValue thisObject, JsValue[] arguments)
        {
            Throw.TypeError(_realm, "Illegal constructor");
            return JsValue.Undefined;
        }

        public override ObjectInstance Construct(JsValue[] arguments, JsValue newTarget)
        {
            Throw.TypeError(_realm, "Illegal constructor");
            return null!;
        }

        public override string ToString() => "function Window() { [native code] }";
    }

    /// <summary>The global <c>MediaQueryList</c>, for the same reason.</summary>
    private sealed class MediaQueryListInterfaceObject : Constructor
    {
        internal MediaQueryListInterfaceObject(Engine engine, Realm realm, ObjectInstance prototype)
            : base(engine, realm, new JsString("MediaQueryList"))
        {
            _prototype = realm.Intrinsics.EventTarget;
            _length = new PropertyDescriptor(JsNumber.PositiveZero, PropertyFlag.Configurable);
            _prototypeDescriptor = new PropertyDescriptor(prototype, PropertyFlag.AllForbidden);
        }

        protected internal override JsValue Call(JsValue thisObject, JsValue[] arguments)
        {
            Throw.TypeError(_realm, "Illegal constructor");
            return JsValue.Undefined;
        }

        public override ObjectInstance Construct(JsValue[] arguments, JsValue newTarget)
        {
            Throw.TypeError(_realm, "Illegal constructor");
            return null!;
        }

        public override string ToString() => "function MediaQueryList() { [native code] }";
    }
}
