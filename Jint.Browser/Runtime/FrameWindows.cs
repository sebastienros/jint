using Jint.HtmlParser;
using Jint.Browser.Dom;
using Jint.Browser.Events;
using Jint.Native.Object;
using Jint.Native;
using Jint.Runtime.Descriptors;
using Jint.Runtime.Interop;
using Jint.Runtime;
using Jint.WebApi.Url.Parsing;
using Jint.WebApi;

namespace Jint.Browser.Runtime;

/// <summary>Installs each child document's global and resolves its parent and indexed frame windows.</summary>
/// <remarks>
/// https://html.spec.whatwg.org/multipage/webappapis.html#realms-settings-objects-global-objects —
/// each document has independent intrinsics and global bindings in the page's engine. WindowProxy
/// identity across navigation and cross-origin access remain unsupported; every exposed child window is gated by
/// its actual frozen origin rather than by its URL.
/// </remarks>
internal static class FrameWindows
{
    /// <summary>
    /// The window of <paramref name="frame"/>, built on first use, or <see langword="null"/> when the frame
    /// has no document to be the window of.
    /// </summary>
    internal static JsValue For(PageRuntime runtime, Element frame)
    {
        if (DomBrowsingContext.OfFrame(frame) is null) runtime.Parser?.LoadWaitingFrames();
        if (DomBrowsingContext.OfFrame(frame)?.Active is not { } document
            || frame.OwnerDocument is not { } owner
            || !DomDocumentState.Of(owner).Origin.IsSameOrigin(DomDocumentState.Of(document).Origin))
        {
            return JsValue.Null;
        }

        return ForDocument(runtime, document);
    }

    /// <summary>
    /// Whether <paramref name="document"/> has a frame at <paramref name="index"/>, in tree order, and its window, which is
    /// <see langword="undefined"/> for a frame that shows script none.
    /// </summary>
    /// <remarks>
    /// https://html.spec.whatwg.org/multipage/nav-history-apis.html#the-window-object — the indexed
    /// properties of a <c>Window</c> are its document's child browsing contexts in tree order, which is what
    /// <c>frames[0]</c> reads. It is computed per access rather than installed, so a frame the parse has not
    /// reached yet appears the moment it does; installing them would be a snapshot of whichever moment the
    /// installer ran.
    /// </remarks>
    internal static bool TryGetAt(PageRuntime runtime, Document document, int index, out JsValue window)
    {
        window = JsValue.Undefined;
        foreach (var frame in Frames(runtime, document))
        {
            if (index-- != 0) continue;
            var found = For(runtime, frame);
            if (!found.IsNull()) window = found;
            return true;
        }
        return false;
    }

    /// <summary>
    /// The first frame of <paramref name="document"/>, in tree order, whose window has the name, or <see langword="null"/>. The
    /// one lookup for the names of a window and for the target of a link, a form and <c>open()</c>.
    /// </summary>
    internal static Element? Find(PageRuntime runtime, DomRealm realm, Document document, string name)
    {
        runtime.Parser?.LoadWaitingFrames(document, name);
        return PageRuntime.IsFullyActive(runtime.Engine, document) ? DomBrowsingContext.FindFrame(realm, document, name) : null;
    }

    /// <summary>The document's child browsing contexts, in native tree order.</summary>
    internal static int Count(PageRuntime runtime, Document? document)
    {
        if (document is null) return 0;
        var count = 0;
        foreach (var unused in Frames(runtime, document)) count++;
        return count;
    }

    // https://html.spec.whatwg.org/multipage/document-sequences.html#document-tree-child-navigables: a document without a
    // navigable has none, although the frames in it are still there.
    private static IEnumerable<Element> Frames(PageRuntime runtime, Document document)
    {
        runtime.Parser?.LoadWaitingFrames();
        if (!PageRuntime.IsFullyActive(runtime.Engine, document)) yield break;
        foreach (var element in NodeTraversal.DescendantElements(document, CancellationToken.None))
        {
            if (DomFrameMembers.IsFrame(element) &&
                DomBrowsingContext.OfFrame(element)?.Active is not null)
                yield return element;
        }
    }

    internal static DomRealm DocumentRealm(PageRuntime runtime, Document document)
    {
        if (runtime.Dom.TryGetDocumentRealm(document, out var existing))
        {
            return existing!;
        }
        var engine = runtime.Engine;
        var realm = engine._host.CreateRealm();
        realm._isFullyActive = () => PageRuntime.IsFullyActive(engine, document);
        WebApiRegistration.InstallInRealm(engine, realm);
        DomBindings.Install(engine, realm);
        BrowserEventRealm.Install(engine, realm);
        var dom = DomRealm.Of(engine, realm);
        realm.ModuleLoader = runtime.Modules?.ForDocument(() => DomDocumentState.BaseUri(document,
            engine.Constraints.Check, dom.CancellationToken));
        // Last, because the next call answers with the realm that is recorded here, also when a limit stops this one.
        dom.AssociateWindowDocument(document);
        return dom;
    }

    // https://html.spec.whatwg.org/multipage/webappapis.html#realms-settings-objects-global-objects
    // A child script can arrive before its frame's ContentDocument is published. The document's context
    // already identifies its parent; installation must not depend on an element lookup succeeding yet.
    internal static ObjectInstance ForDocument(PageRuntime runtime, Document document)
    {
        if (ReferenceEquals(document, runtime.Document))
        {
            return runtime.Engine._mainRealm.GlobalObject;
        }

        var dom = DocumentRealm(runtime, document);
        var realm = dom.OwningRealm;
        var window = realm.GlobalObject;
        if (dom.WindowTarget is not null)
        {
            return window;
        }

        using var scope = new RealmScope(runtime.Engine, realm);
        dom.ReadyState = DomDocumentState.Of(document).ReadyState;
        WindowInstaller.InstallFrame(runtime, dom, document);
        Own(window, "window", window);
        Own(window, "self", window);
        Own(window, "frames", window);
        Own(window, "document", dom.WrapNodeValue(document));
        // The three are null in a window that has no navigable: its frame was removed or shows another document.
        // https://html.spec.whatwg.org/multipage/nav-history-apis.html#window-navigable
        Accessor("top", () => Active() is null ? JsValue.Null : runtime.Engine._mainRealm.GlobalObject, PropertyFlag.OnlyEnumerable);
        Accessor("parent", () => Active() is { } context ? ForDocument(runtime, context.Parent!.Active!) : JsValue.Null);
        Accessor("frameElement", () => Active() is { } context ? runtime.Dom.WrapNodeValue(context.FrameElement) : JsValue.Null);
        Accessor("length", () => JsNumber.Create(Count(runtime, document)));
        // https://html.spec.whatwg.org/multipage/nav-history-apis.html#dom-name
        Accessor("name", () => JsString.Create(Active()?.Name ?? ""), write: value =>
        {
            var name = TypeConverter.ToString(value);
            if (Active() is { } context) context.Name = name;
        });
        Own(window, "origin", JsString.Create(DomDocumentMetadata.Origin(document)));
        var location = Location(runtime, realm, document);
        window.DefineOwnPropertyUnchecked("location", new GetSetPropertyDescriptor(
            ClrFunction.CreateBuiltIn(runtime.Engine, realm, "get location", (_, _) => location, 0),
            ClrFunction.CreateBuiltIn(runtime.Engine, realm, "set location", (_, args) =>
            {
                location.Set("href", args.At(0), throwOnError: true);
                return JsValue.Undefined;
            }, 1), PropertyFlag.OnlyEnumerable));
        return window;

        DomBrowsingContext? Active()
            => PageRuntime.IsFullyActive(runtime.Engine, document) ? DomBrowsingContext.Of(document) : null;

        void Accessor(string name, Func<JsValue> read, PropertyFlag flags = PropertyFlag.Configurable | PropertyFlag.Enumerable,
            Action<JsValue>? write = null)
            => window.DefineOwnPropertyUnchecked(name, new GetSetPropertyDescriptor(
                ClrFunction.CreateBuiltIn(runtime.Engine, realm, "get " + name, (_, _) => read(), 0),
                write is null ? null : ClrFunction.CreateBuiltIn(runtime.Engine, realm, "set " + name, (_, args) =>
                {
                    write(args.At(0));
                    return JsValue.Undefined;
                }, 1), flags));
    }

    internal static Element? ElementOf(Document document)
        => DomBrowsingContext.Of(document)?.FrameElement;

    internal static bool CanRunScripts(PageRuntime runtime, Document document)
    {
        // Cross-origin WindowProxy access control and sandboxed globals are separate capabilities.
        // Do not expose the parent's raw global through a child which cannot normally reach it.
        if (runtime.Document is not { } principal)
        {
            return false;
        }
        var origin = DomDocumentState.Of(principal).Origin;
        for (var current = document; !ReferenceEquals(DomBrowsingContext.Of(current), DomBrowsingContext.Of(principal));)
        {
            if (!origin.IsSameOrigin(DomDocumentState.Of(current).Origin))
            {
                return false;
            }
            if (DomDocumentState.Of(current).ScriptsBlockedBySandbox)
            {
                return false;
            }
            if (DomBrowsingContext.Of(current)?.Parent?.Active is not { } parent)
            {
                return false;
            }
            current = parent;
        }
        return true;
    }

    private static void Own(ObjectInstance window, string name, JsValue value)
        => window.DefineOwnPropertyUnchecked(name, new PropertyDescriptor(value, PropertyFlag.OnlyEnumerable));

    /// <summary>
    /// A frame's <c>location</c>, backed by its document and the existing frame loader.
    /// </summary>
    /// <remarks>Child session history and stable WindowProxy identity remain unsupported.</remarks>
    private static JsObject Location(PageRuntime runtime, Realm realm, Document document)
    {
        var engine = runtime.Engine;
        var location = new JsObject(engine);
        var href = DomDocumentState.Of(document).Url ?? "";

        // `href` is the URL as the document carries it, never re-serialized: a document's URL is what it was
        // opened with, and a round trip through the parser would answer a normalized string for a frame that
        // was never navigated anywhere.
        Component(engine, realm, location, "href", href, null, Navigate);

        Component(engine, realm, location, "protocol", href, static url => url.SerializeProtocol());
        Component(engine, realm, location, "host", href, static url => url.SerializeHostAndPort());
        Component(engine, realm, location, "hostname", href, static url => url.SerializeHost());
        Component(engine, realm, location, "port", href, static url => url.SerializePort());
        Component(engine, realm, location, "pathname", href, static url => url.SerializePath());
        Component(engine, realm, location, "search", href, static url => url.SerializeSearch());
        Component(engine, realm, location, "hash", href, static url => url.SerializeHash());
        Component(engine, realm, location, "origin", href, static url => url.SerializeOrigin());

        foreach (var name in new[] { "assign", "replace" })
        {
            location.DefineOwnPropertyUnchecked(name, new PropertyDescriptor(
                ClrFunction.CreateBuiltIn(engine, realm, name, (_, args) =>
                {
                    Navigate(TypeConverter.ToString(args.At(0)));
                    return JsValue.Undefined;
                }, 1), PropertyFlag.OnlyEnumerable));
        }
        location.DefineOwnPropertyUnchecked("reload", new PropertyDescriptor(
            ClrFunction.CreateBuiltIn(engine, realm, "reload", (_, _) =>
            {
                Navigate(href);
                return JsValue.Undefined;
            }, 0), PropertyFlag.OnlyEnumerable));

        location.DefineOwnPropertyUnchecked(
            "toString",
            new PropertyDescriptor(
                ClrFunction.CreateBuiltIn(engine, realm, "toString", (_, _) => JsString.Create(href), 0),
                PropertyFlag.OnlyEnumerable));

        return location;

        void Navigate(string value)
        {
            var url = PageUrl.Resolve(value, DomDocumentState.BaseUri(document, engine.Constraints.Check,
                runtime.Dom.CancellationToken));
            if (url is null)
                Throw.SyntaxError(realm, "The child frame's navigation URL cannot be parsed.");
            runtime.Parser!.NavigateFrame(document, url!);
        }
    }

    /// <summary>
    /// One component of this document's Location. A cross-document navigation creates a new global;
    /// a retained old Location still describes its original document.
    /// </summary>
    private static void Component(Engine engine, Realm realm, ObjectInstance location, string name, string href,
        Func<UrlRecord, string>? read, Action<string>? write = null)
    {
        // `href` is the URL as the document carries it, never re-serialized: a document's URL is what it was
        // opened with, and a round trip through the parser would answer a normalized string for a frame that
        // was never navigated anywhere. Every other component is parsed, and answers the empty string for a
        // URL the parser refuses — which is what `about:blank` is, and the same answer
        // `LocationInstaller.Read` gives the page's own location.
        var url = read is null ? null : UrlParser.Parse(href);
        var value = read is null ? href : url is null ? "" : read(url);
        var component = JsString.Create(value);

        location.DefineOwnPropertyUnchecked(
            name,
            new GetSetPropertyDescriptor(
                ClrFunction.CreateBuiltIn(engine, realm, "get " + name, (_, _) => component, 0),
                ClrFunction.CreateBuiltIn(engine, realm, "set " + name, (_, args) =>
                {
                    if (write is not null)
                    {
                        write(TypeConverter.ToString(args.At(0)));
                        return JsValue.Undefined;
                    }
                    // Loud, for the reason the class remarks give: a silent no-op turns a document that
                    // navigates a frame into a document that hangs.
                    Throw.TypeError(
                        realm,
                        "Failed to set the '" + name + "' property on 'Location': a child frame's location "
                        + "component setters are not supported; assign href instead.");
                    return JsValue.Undefined;
                }, 1),
                PropertyFlag.Configurable | PropertyFlag.Enumerable));
    }
}
