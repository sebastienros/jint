using Jint.HtmlParser;
using Jint.Browser.Dom;
using Jint.Browser.Dom.Collections;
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
/// <c>WindowProxy</c> here to put it on. A read through the window cannot tell: the frame at an index comes before
/// everything else, and an index that no frame has goes on to the element with <c>id="0"</c>. A read of this object itself
/// can, because it answers a frame that has no name. It is computed per access rather than installed, so a frame the parse
/// has not reached yet appears the moment it does.
/// </para>
/// <para>
/// <b>A name an object further up the chain owns is not visible here</b>, which is WebIDL's <i>named property
/// visibility algorithm</i>: <c>hasOwnProperty</c>, <c>toString</c> and <c>addEventListener</c> resolve on
/// <c>Object.prototype</c> and <c>EventTarget.prototype</c>, which sit <i>below</i> this object, so every bare
/// call to one used to reach the document first — and walked every element looking for a <c>name</c>
/// attribute. axe-core calls a bare <c>hasOwnProperty</c> about 140 000 times scanning a 3 000-element page,
/// which made that walk a quarter of the scan and the scan quadratic in the page (#4619). The check is the part of the
/// specification's that browsers do, so it is also what stops <c>&lt;div id=hasOwnProperty&gt;</c> shadowing the method.
/// </para>
/// <para>
/// <b>It answers names and lists none.</b> https://webidl.spec.whatwg.org/#named-properties-object leaves
/// <c>[[OwnPropertyKeys]]</c> ordinary, so <c>for..in</c> over the window and <c>Object.getOwnPropertyNames</c> of this
/// object do not walk the document. That is why it is not a <see cref="NamedPropertyObject"/>, whose names are always
/// listed. Nothing can be defined on it, deleted from it or put behind it, and it stays extensible.
/// </para>
/// <para>
/// What a name answers, the window of a frame, an element or a collection, is in <see cref="DomWindowNames"/>.
/// </para>
/// </remarks>
internal sealed class WindowNamedProperties : ObjectInstance
{
    private readonly PageRuntime _runtime;
    private readonly DomRealm _dom;
    private readonly Document? _document;

    /// <param name="runtime">The page.</param>
    /// <param name="dom">The bindings of the realm whose window gets this object into its prototype chain.</param>
    /// <param name="document">The document of a frame, or <see langword="null"/> for the one that the page shows.</param>
    internal WindowNamedProperties(PageRuntime runtime, DomRealm dom, Document? document = null) : base(runtime.Engine)
    {
        var realm = dom.OwningRealm;
        _runtime = runtime;
        _dom = dom;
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

    /// <summary>The frame at an index, or what the document has for a name that no prototype of this object owns.</summary>
    private bool TryGetNamedValue(string name, out JsValue value)
    {
        value = JsValue.Undefined;
        if ((_document ?? _runtime.Document) is not { } document)
        {
            return false;
        }

        // The indexed properties first: HTML has them on the WindowProxy, above the names and everything that hides one.
        if (Index(name) is { } index && FrameWindows.TryGetAt(_runtime, document, index, out value))
        {
            return !value.IsUndefined();
        }

        return name.Length != 0 && !IsHidden(name) && DomWindowNames.TryGet(_dom, document, name, out value);
    }

    /// <summary>
    /// Whether a prototype of this object owns <paramref name="name"/>, which makes the name invisible here:
    /// <c>EventTarget.prototype</c> or <c>Object.prototype</c>.
    /// </summary>
    /// <remarks>
    /// https://webidl.spec.whatwg.org/#dfn-named-property-visibility also hides a name that the window or <c>Window.prototype</c>
    /// owns. Chrome, Firefox and Safari do not, and the web-platform test <c>prototype.html</c> asks for what they do. A read
    /// through the window finds that property first, so only a read of <c>Window.prototype</c> or of this object can tell. Each
    /// probe is of an own property and runs no getter. No prototype on the chain can be replaced, so no proxy gets into it.
    /// </remarks>
    private bool IsHidden(string name)
    {
        for (var holder = Prototype; holder is not null; holder = holder.Prototype)
        {
            if (holder.HasOwnProperty(name))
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
}
