using Jint.HtmlParser;
using Jint.Browser.Dom;
using Jint.Native;
using Jint.Native.Object;
using Jint.Native.Symbol;
using Jint.Runtime;
using Jint.Runtime.Descriptors;

namespace Jint.Browser.Runtime;

/// <summary>
/// HTML's <b>named access on the Window object</b>: the object that makes <c>&lt;div id=x&gt;</c> and
/// <c>&lt;iframe name=x&gt;</c> reach script as <c>x</c>.
/// <para>
/// https://html.spec.whatwg.org/multipage/nav-history-apis.html#named-access-on-the-window-object
/// </para>
/// </summary>
/// <remarks>
/// <para>
/// <b>It is a link in the prototype chain, not a property of the global object</b> — which is both what WebIDL
/// says (the <i>named properties object</i> is the interface prototype object's <c>[[Prototype]]</c>) and the
/// only place it can go without costing anything. The chain here is
/// <c>window → Window.prototype → WindowProperties → EventTarget.prototype → Object.prototype</c>, so a name
/// the global object owns, and a member <c>Window.prototype</c> declares, are both found before this object is
/// asked at all. What reaches it is a <b>miss</b>: an identifier that resolved nowhere else, which is exactly
/// where HTML puts the lookup.
/// </para>
/// <para>
/// <b>Nothing about an ordinary global read changes, and that is checked rather than assumed.</b> The
/// global-identifier inline cache admits only a descriptor the global object owns —
/// <c>JintIdentifierExpression.TryRememberGlobalBinding</c> re-probes the global's own storage and declines a
/// name resolved from its prototype chain, because a prototype mutation bumps no global version — so a name
/// answered here is never cached and never displaces one that is.
/// </para>
/// <para>
/// <b>The indexed properties are answered here too</b>, which is the one place this object is not WebIDL's:
/// HTML puts <c>window[0]</c> on the <c>WindowProxy</c>, above the named properties, and there is no
/// <c>WindowProxy</c> here to put it on. The observable difference is small and stated rather than hidden —
/// a key that is an array index is answered before any element is looked at, so an element with
/// <c>id="0"</c> is shadowed by the first frame where HTML shadows it too. It is computed per access rather
/// than installed, so a frame the parse has not reached yet appears the moment it does.
/// </para>
/// <para>
/// <b>A name an object further up the chain owns is not visible here</b>, which is WebIDL's <i>named property
/// visibility algorithm</i>: <c>hasOwnProperty</c>, <c>toString</c> and <c>addEventListener</c> resolve on
/// <c>Object.prototype</c> and <c>EventTarget.prototype</c>, which sit <i>below</i> this object, so every bare
/// call to one used to reach the document first — and walked every element looking for a <c>name</c>
/// attribute. axe-core calls a bare <c>hasOwnProperty</c> about 140 000 times scanning a 3 000-element page,
/// which made that walk a quarter of the scan and the scan quadratic in the page (#4619). The check is the
/// specification's, so it is also what stops <c>&lt;div id=hasOwnProperty&gt;</c> shadowing the method.
/// </para>
/// <para>
/// <b>It answers names and lists none.</b> https://webidl.spec.whatwg.org/#named-properties-object leaves
/// <c>[[OwnPropertyKeys]]</c> ordinary, so <c>for..in</c> over the window and <c>Object.getOwnPropertyNames</c> of this
/// object do not walk the document. That is why it is not a <see cref="NamedPropertyObject"/>, whose names are always
/// listed. Nothing can be defined on it, deleted from it or put behind it, and it stays extensible.
/// </para>
/// <para>
/// <b>One divergence, about a name several elements answer to.</b> HTML collects every matching element in
/// tree order and answers with an <c>HTMLCollection</c> when there is more than one; this answers the first
/// it finds, preferring an <c>id</c> to a <c>name</c>. An <c>&lt;iframe name=x&gt;</c> used to be a second:
/// it answered the frame element where HTML answers the frame's <c>WindowProxy</c>, because a frame had no
/// window. It has one now (<c>Runtime/FrameWindows</c>), so the name answers it.
/// </para>
/// </remarks>
internal sealed class WindowNamedProperties : ObjectInstance
{
    private readonly PageRuntime _runtime;
    private readonly ObjectInstance _global;
    private readonly Document? _document;

    /// <param name="runtime">The page.</param>
    /// <param name="realm">The realm of the window whose prototype chain gets this object.</param>
    /// <param name="document">The document of a frame, or <see langword="null"/> for the one that the page shows.</param>
    internal WindowNamedProperties(PageRuntime runtime, Realm realm, Document? document = null) : base(runtime.Engine)
    {
        _runtime = runtime;
        _global = realm.GlobalObject;
        _document = document;

        // The field, because the property asks SetPrototypeOf, which refuses every other prototype.
        _prototype = realm.Intrinsics.EventTarget.PrototypeObject;
        DefineOwnPropertyUnchecked(GlobalSymbolRegistry.ToStringTag, new PropertyDescriptor("WindowProperties", PropertyFlag.OnlyConfigurable));
    }

    /// <summary>
    /// https://webidl.spec.whatwg.org/#named-properties-object-getownproperty. A name is writable although nothing can be
    /// written here: <c>window.x = 1</c> finds a writable property in its prototype chain and therefore creates one of the
    /// window, which every page depends on that assigns to a global named after one of its elements. <c>Window</c> is
    /// <c>[LegacyUnenumerableNamedProperties]</c>, so no name enumerates, and the index of a frame is no exception.
    /// </summary>
    public override PropertyDescriptor GetOwnProperty(JsValue property)
        => TryGetNamedValue(property, out var value)
            ? new PropertyDescriptor(value, PropertyFlag.NonEnumerable)
            : base.GetOwnProperty(property);

    /// <inheritdoc />
    protected internal override bool TryGetOwnPropertyValue(JsValue property, JsValue receiver, out JsValue value)
    {
        if (TryGetNamedValue(property, out value))
        {
            return true;
        }

        var descriptor = base.GetOwnProperty(property);
        if (ReferenceEquals(descriptor, PropertyDescriptor.Undefined))
        {
            return false;
        }

        value = UnwrapJsValue(descriptor, receiver);
        return true;
    }

    /// <summary>https://webidl.spec.whatwg.org/#named-properties-object-defineownproperty</summary>
    public override bool DefineOwnProperty(JsValue property, PropertyDescriptor desc) => false;

    /// <summary>https://webidl.spec.whatwg.org/#named-properties-object-delete</summary>
    public override bool Delete(JsValue property) => false;

    /// <summary>https://webidl.spec.whatwg.org/#named-properties-object-setprototypeof</summary>
    internal override bool SetPrototypeOf(JsValue value) => SetImmutablePrototype(value);

    /// <summary>https://webidl.spec.whatwg.org/#named-properties-object-preventextensions</summary>
    public override bool PreventExtensions() => false;

    private bool TryGetNamedValue(JsValue property, out JsValue value)
    {
        if (NamedProjection.TryGetName(property, out var name))
        {
            return TryGetNamedValue(name, out value);
        }

        value = JsValue.Undefined;
        return false;
    }

    /// <summary>The frame at an index, or what the document has for a name that nothing else in the chain owns.</summary>
    private bool TryGetNamedValue(string name, out JsValue value)
    {
        // The indexed properties first, because `frames[0]` is a lookup by the key "0" and a document may
        // also hold an element whose id is "0". HTML puts the indexed properties on the WindowProxy, above
        // the named ones, so index wins — and this is the only place a miss can be answered from here.
        if (Index(name) is { } index)
        {
            value = FrameWindows.At(_runtime, index, _document);
            return !value.IsUndefined();
        }

        if (name.Length != 0 && !IsOwnedFurtherUp(name) && (_document ?? _runtime.Document) is { } document)
        {
            if (DomDocumentReads.ById(_runtime.Dom, document, name) is { } byId)
            {
                value = _runtime.Dom.WrapNode(byId);
                return true;
            }

            foreach (var element in NamedElements(document, name))
            {
                if (!IsNamedAccessKind(element))
                {
                    continue;
                }

                // HTML answers a frame's WindowProxy for `<iframe name=x>` and the element for everything
                // else; a frame with no document has no window, and then the element is all there is.
                if (element is { NamespaceUri: Namespaces.Html, LocalName: "iframe" } && FrameWindows.For(_runtime, element) is { } window && !window.IsNull())
                {
                    value = window;
                    return true;
                }

                value = _runtime.Dom.WrapNode(element);
                return true;
            }
        }

        value = JsValue.Undefined;
        return false;
    }

    /// <summary>
    /// Whether an object above this one in the prototype chain owns <paramref name="name"/>, which makes the
    /// name invisible here.
    /// </summary>
    /// <remarks>
    /// <para>
    /// https://webidl.spec.whatwg.org/#dfn-named-property-visibility — run with the global object: an own
    /// property of the window hides P (step 3), and so does an own property of any prototype on its chain that
    /// is not a named properties object (step 4). That is the window, <c>Window.prototype</c>,
    /// <c>EventTarget.prototype</c> and <c>Object.prototype</c>, skipping this object itself.
    /// </para>
    /// <para>
    /// For an identifier read the first two have already been asked by the time this object is, so what saves
    /// the document walk is the last two; asking all four is what keeps a direct read of this object consistent
    /// with the identifier. Four own-property probes that run no getter, in place of a walk of every element. A
    /// page that adds a property to any of them hides an element of that name from then on, which is what the
    /// algorithm says too. Only a proxy that a page put into the chain runs script here, so no walk of the
    /// document may be under way.
    /// </para>
    /// </remarks>
    private bool IsOwnedFurtherUp(string name)
    {
        for (var holder = _global; holder is not null; holder = holder.Prototype)
        {
            if (holder is not WindowNamedProperties && holder.HasOwnProperty(name))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// The array index a property key is, or <see langword="null"/> when it is not one.
    /// </summary>
    /// <remarks>
    /// An array index in WebIDL's sense: the canonical decimal form of a number, so <c>"0"</c> is one and
    /// <c>"00"</c>, <c>"-1"</c>, <c>"1.0"</c> and <c>" 1"</c> are names. Getting that wrong the other way
    /// would make an element with <c>id="01"</c> unreachable.
    /// </remarks>
    private static int? Index(string name)
    {
        if (name.Length == 0 || name.Length > 9)
        {
            return null;
        }

        if (name.Length > 1 && name[0] == '0')
        {
            return null;
        }

        var index = 0;

        foreach (var c in name)
        {
            if (!char.IsAsciiDigit(c))
            {
                return null;
            }

            index = (index * 10) + (c - '0');
        }

        return index;
    }

    /// <summary>
    /// The element kinds whose <c>name</c> content attribute is a supported property name. An <c>id</c> is one
    /// for <b>every</b> element; a <c>name</c> is one only for these.
    /// </summary>
    private static bool IsNamedAccessKind(Element element)
        => element is { NamespaceUri: Namespaces.Html, LocalName: "a" or "area" or "embed" or "form" or "iframe" or "img" or "object" or "frame" or "frameset" };

    private IEnumerable<Element> NamedElements(Document document, string name)
    {
        var work = new DomReadWork(_runtime.Dom.NativeReadCheckpoint, _runtime.Dom.CancellationToken);
        work.Check();
        foreach (var element in NodeTraversal.DescendantElements(document, work.Check, work.Token))
            if (work.Equal(work.Attribute(element, "name"), name)) yield return element;
        work.Check();
    }
}
