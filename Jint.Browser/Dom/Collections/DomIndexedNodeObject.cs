using Jint.HtmlParser;
using Jint.Native;
using Jint.Native.Object;
using Jint.Runtime;
using Jint.Runtime.Descriptors;

namespace Jint.Browser.Dom.Collections;

/// <summary>
/// The wrapper for a node whose interface also supports indexed or named properties: <c>form[0]</c>,
/// <c>form.username</c>, <c>select[0]</c>.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why it is a node wrapper with a projection rather than a collection.</b> A node's wrapper is what the
/// engine's tree-dispatch lane keys on, and the wrapper cache keeps exactly one per node, so a form cannot be
/// an <c>ArrayLikeObject</c> without ceasing to be an <c>EventTarget</c> the dispatcher can walk. The
/// projection therefore rides on top: three overrides, kept consistent by construction because all three read
/// the same generated <see cref="DomCollectionAccessor"/> at the same instant.
/// </para>
/// <para>
/// <b>Every read asks the projection first.</b> A control or an option that appears moves no version of the
/// engine, so the constructor declares <see cref="PropertyAccessSemantics.Ordinary"/>: the member caches then
/// probe this object before they answer an inherited member, and refuse it as a link of a cached prototype
/// chain. For a select the probe is a look at the key. For a form it is a lookup in the names of its controls
/// (<see cref="DomFormControlsCollection.Matching"/>); only a name found there walks the tree the form is in.
/// The elements are read-only and configurable, which is what Web IDL gives a supported index with no setter,
/// so an assignment to <c>form[0]</c> is refused by <c>[[Set]]</c> without this class overriding it.
/// </para>
/// <para>
/// <b>The coherence obligation is the one <c>Jint/Native/Object/AGENTS.md</c> states.</b> A name
/// <see cref="GetOwnProperty"/> answers has to be a name <see cref="GetOwnPropertyKeys"/> lists, or
/// <c>hasOwnProperty</c> and <c>Object.getOwnPropertyNames</c> disagree about the same object. Both read
/// <c>SupportedNames</c>, so the only way to break it is to give the accessor a named getter whose supported
/// names do not include what it answers.
/// </para>
/// </remarks>
internal sealed class DomIndexedNodeObject : DomNodeObject
{
    private readonly DomCollectionAccessor _accessor;

    internal DomIndexedNodeObject(DomRealm realm, DomInterfaceDefinition definition, Node node, DomCollectionAccessor accessor)
        : base(realm, definition, node)
    {
        _accessor = accessor;

        // The base class states its flags itself, for the plain nodes, whose own properties the engine stores.
        SetPropertyAccessSemantics(PropertyAccessSemantics.Ordinary);
    }

    public override PropertyDescriptor GetOwnProperty(JsValue property)
    {
        if (TryProject(property, out var value, out var enumerable))
        {
            // https://webidl.spec.whatwg.org/#legacy-platform-object-getownproperty - a supported index or
            // name is { writable: false, configurable: true }, and the enumerability is the interface's.
            var flags = enumerable ? PropertyFlag.NonWritable : PropertyFlag.OnlyConfigurable;
            return value is DomCollectionBase
                ? new FreshListDescriptor(value, flags)
                : new PropertyDescriptor(value, flags);
        }

        return base.GetOwnProperty(property);
    }

    protected internal override OwnPropertyProbe ProbeOwnProperty(JsValue property)
    {
        if (TryProject(property, out _, out var enumerable))
        {
            return enumerable ? OwnPropertyProbe.Enumerable : OwnPropertyProbe.NonEnumerable;
        }

        return base.ProbeOwnProperty(property);
    }

    public override List<JsValue> GetOwnPropertyKeys(Types types = Types.Empty | Types.String | Types.Symbol)
    {
        var keys = base.GetOwnPropertyKeys(types);

        if ((types & Types.String) == Types.Empty)
        {
            return keys;
        }

        // https://tc39.es/ecma262/#sec-ordinaryownpropertykeys - the integer-index keys come first and in
        // ascending order, so they are inserted ahead of everything the base listed rather than appended.
        var length = _accessor.Length(DomRealm, DomTarget);
        var indices = new List<JsValue>((int) System.Math.Min(length, int.MaxValue));
        for (var i = 0u; i < length; i++)
        {
            if ((i & 255) == 0) DomRealm.Engine.Constraints.Check();
            indices.Add(JsString.Create(i));
        }

        foreach (var name in _accessor.SupportedNames(DomRealm, DomTarget))
        {
            // A name the object already carries - an expando, or an inherited member shadowed by one - is the
            // base list's, and listing it twice would make Object.getOwnPropertyNames report a duplicate.
            if (!IsArrayIndex(name, out _) && !keys.Contains(JsString.Create(name)))
            {
                indices.Add(JsString.Create(name));
            }
        }

        foreach (var key in keys)
        {
            if (!key.IsString() || !IsArrayIndex(key.ToString(), out var index) || index >= length)
            {
                indices.Add(key);
            }
        }
        return indices;
    }

    /// <summary>
    /// The one place the projection is read, so the three overrides above can never disagree about it. A
    /// supported index or name is answered before a property the object really has. For an index that is the order
    /// of Web IDL. For a name it is not: there an own property comes first, so a control that is added after
    /// <c>form.late = 1</c> would stay hidden (https://webidl.spec.whatwg.org/#dfn-named-property-visibility).
    /// </summary>
    private bool TryProject(JsValue property, out JsValue value, out bool enumerable)
    {
        value = JsValue.Undefined;
        enumerable = true;

        if (!property.IsString())
        {
            return false;
        }

        var key = property.ToString();

        if (IsArrayIndex(key, out var index))
        {
            return _accessor.TryGetIndex(DomRealm, DomTarget, index, out value);
        }

        if (!_accessor.HasNamedGetter)
        {
            return false;
        }

        enumerable = _accessor.AreNamesEnumerable;
        return _accessor.TryGetNamed(DomRealm, DomTarget, key, out value);
    }

    /// <summary>
    /// https://webidl.spec.whatwg.org/#dfn-supported-property-indices - an index is ECMAScript's array
    /// index: a canonical numeric string below 2^32-1. Anything else is a <em>name</em>, which is what keeps
    /// <c>form['01']</c> and <c>form['-1']</c> out of the indexed half.
    /// </summary>
    private static bool IsArrayIndex(string key, out uint index)
    {
        index = 0;

        if (key.Length == 0 || key.Length > 10 || (key.Length > 1 && key[0] == '0'))
        {
            return false;
        }

        ulong value = 0;
        for (var i = 0; i < key.Length; i++)
        {
            var digit = key[i];
            if (digit < '0' || digit > '9')
            {
                return false;
            }

            value = (value * 10) + (uint) (digit - '0');
        }

        if (value >= uint.MaxValue)
        {
            return false;
        }

        index = (uint) value;
        return true;
    }

    /// <summary>
    /// The list of the controls that share a name. The named getter of a form answers a new one on each read
    /// (https://html.spec.whatwg.org/multipage/forms.html#dom-form-nameditem), and
    /// <see cref="PropertyFlag.CustomJsValue"/> tells the host-contract verifier that two reads may differ.
    /// </summary>
    private sealed class FreshListDescriptor(JsValue list, PropertyFlag flags)
        : PropertyDescriptor(list, flags | PropertyFlag.CustomJsValue)
    {
        protected internal override JsValue? CustomValue
        {
            get => _value;
            set => _value = value;
        }
    }
}
