using Jint.Native;

namespace Jint.Browser.Dom;

/// <summary>
/// Answers a collection interface's WebIDL indexed and named property getters using its generated contract.
/// </summary>
/// <remarks>
/// <para>
/// It exists so that there is exactly one collection wrapper class rather than twenty near-identical ones:
/// <see cref="Collections.DomCollectionObject"/> derives the whole property model from
/// <see cref="Length"/> and <see cref="TryGetIndex"/> through <c>ArrayLikeObject</c>, and reaches the named
/// half only for an interface whose accessor says it has one.
/// </para>
/// <para>
/// Every method takes the target and the realm rather than closing over them, because the accessor is shared
/// by every engine in the process for the same reason a <c>JsObjectShape</c> is.
/// </para>
/// </remarks>
internal abstract class DomCollectionAccessor
{
    /// <summary>
    /// The collection's current element count. Re-read on every operation, so a live view is live. The
    /// default is for an interface with a named getter and nothing indexed — <c>DOMStringMap</c>, <c>Document</c>.
    /// </summary>
    internal virtual uint Length(DomRealm realm, object target) => 0;

    /// <summary>
    /// Reads element <paramref name="index"/>. <see langword="false"/> means the collection has no own
    /// element there — the authoritative miss <c>ArrayLikeObject</c> requires.
    /// </summary>
    internal virtual bool TryGetIndex(DomRealm realm, object target, uint index, out JsValue value)
    {
        value = JsValue.Undefined;
        return false;
    }

    /// <summary>
    /// Whether this interface has an indexed property getter. Without one an index is a name like any other:
    /// <c>document[42]</c> finds <c>&lt;form name=42&gt;</c>. Only asked by <see cref="Collections.DomIndexedNodeObject"/>.
    /// </summary>
    internal virtual bool HasIndexedGetter => true;

    /// <summary>Whether this interface has an indexed property setter, which makes its indices writable.</summary>
    internal virtual bool HasIndexedSetter => false;

    /// <summary>
    /// Runs the indexed property setter, for an index the target has and for one it does not have yet. Only asked when
    /// <see cref="HasIndexedSetter"/>.
    /// </summary>
    internal virtual void SetIndexed(DomRealm realm, object target, uint index, JsValue value)
    {
    }

    /// <summary>Whether this interface has a named property getter at all.</summary>
    internal virtual bool HasNamedGetter => false;

    /// <summary>
    /// The names the named getter currently supports, in order. WebIDL calls these the
    /// <a href="https://webidl.spec.whatwg.org/#dfn-supported-property-names">supported property names</a>,
    /// and they are what <c>Object.keys</c> and <c>for..in</c> see beside the indices.
    /// </summary>
    internal virtual IReadOnlyList<string> SupportedNames(DomRealm realm, object target) => [];

    /// <summary>
    /// Whether <paramref name="name"/> is one of the supported property names, without materializing them.
    /// </summary>
    /// <remarks>
    /// It is the membership half of <see cref="SupportedNames"/> and answers exactly what a linear scan of
    /// that list would, which is what WebIDL's
    /// <a href="https://webidl.spec.whatwg.org/#dfn-named-property-visibility">named property visibility</a>
    /// check asks. It exists because that check is on the <b>read</b> path — <c>el.attributes.foo</c> asks it
    /// before the named getter runs — where building a list of every name in order to look at one of them is
    /// a list allocation and a walk of the whole collection for a question about a single member.
    /// </remarks>
    internal virtual bool HasSupportedName(DomRealm realm, object target, string name) => false;

    /// <summary>
    /// Whether <paramref name="name"/> is an
    /// <a href="https://webidl.spec.whatwg.org/#dfn-unforgeable-property-name">unforgeable property name</a>, which an element of
    /// that name takes nothing from. Only asked by <see cref="Collections.DomIndexedNodeObject"/>.
    /// </summary>
    internal virtual bool IsUnforgeable(string name) => false;

    /// <summary>
    /// Whether the supported property names enumerate. WebIDL's
    /// <a href="https://webidl.spec.whatwg.org/#LegacyUnenumerableNamedProperties">[LegacyUnenumerableNamedProperties]</a>
    /// answers <see langword="false"/>, and every named getter in the generated surface but those of
    /// <c>DOMStringMap</c> and <c>Document</c> carries it — <c>NamedNodeMap</c>, <c>HTMLCollection</c> and
    /// <c>HTMLFormElement</c> do in their own specifications. The names still exist for <c>in</c> and <c>hasOwnProperty</c>; they are simply not
    /// listed by <c>Object.keys</c> or <c>for..in</c>.
    /// </summary>
    internal virtual bool AreNamesEnumerable => true;

    /// <summary>Reads the named element. <see langword="false"/> is an authoritative miss.</summary>
    internal virtual bool TryGetNamed(DomRealm realm, object target, string name, out JsValue value)
    {
        value = JsValue.Undefined;
        return false;
    }

    /// <summary>Whether an assignment to a supported name is routed to <see cref="TrySetNamed"/>.</summary>
    internal virtual bool IsNameWritable => false;

    /// <summary>One <c>[[Set]]</c> of a named element. <see langword="false"/> refuses it.</summary>
    internal virtual bool TrySetNamed(DomRealm realm, object target, string name, JsValue value) => false;

    /// <summary>One <c>[[Delete]]</c> of a named element. <see langword="false"/> refuses it.</summary>
    internal virtual bool TryDeleteNamed(object target, string name) => false;
}
