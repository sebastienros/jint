using Jint.HtmlParser;
using Jint.Native;
using Jint.Native.Object;
using Jint.Runtime;
using Jint.Runtime.Descriptors;

namespace Jint.Browser.Dom.Collections;

/// <summary>
/// The wrapper for a node whose interface also supports indexed or named properties: <c>form[0]</c>,
/// <c>form.username</c>, <c>select[0]</c>, <c>document.login</c>.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why it is a node wrapper with a projection rather than a collection.</b> A node's wrapper is what the
/// engine's tree-dispatch lane keys on, and the wrapper cache keeps exactly one per node, so none of these can be
/// an <c>ArrayLikeObject</c> without ceasing to be an <c>EventTarget</c> the dispatcher can walk. The
/// projection therefore rides on top, as Web IDL's legacy platform object
/// (https://webidl.spec.whatwg.org/#js-legacy-platform-objects): one override for each of its internal methods, and
/// all of them read the same generated <see cref="DomCollectionAccessor"/>.
/// </para>
/// <para>
/// <b>The order is index, own property, name, prototype.</b> A form and a document are
/// <c>[LegacyOverrideBuiltIns]</c>, so their names come before the members they inherit. A property of their own comes
/// before both: a control that is added after <c>form.late = 1</c> stays hidden until <c>delete form.late</c>, and no
/// element hides <c>document.location</c>, which each document owns (<see cref="DomDocumentMembers.DefineLocation"/>). A
/// select has no names, and a document no indices.
/// </para>
/// <para>
/// <b>Every read of a form or a select asks this object first.</b> An element or an option that appears moves no version
/// of the engine, so the constructor declares <see cref="PropertyAccessSemantics.Ordinary"/>: the member caches then
/// probe this object before they answer an inherited member, and refuse it as a link of a cached prototype
/// chain. For a select the probe is a look at the key. For a form it is a lookup in the names that its
/// elements gave it (<see cref="HtmlSupportedNames"/>); only a name found there walks the tree.
/// </para>
/// <para>
/// <b>A read of a document asks only for what the caches do not know.</b> Scripts read its members all the time, so
/// <see cref="Document.NameSignal"/> moves the version of its wrapper when an element may give it a name, and until then
/// the caches keep the answer that a name is absent. A name that is there is asked for on every read, because nothing
/// signals that it is gone. When the document is the prototype of another object the same follows from
/// <see cref="InternalTypes.OwnValueHook"/>, which keeps an object out of every cached chain.
/// </para>
/// <para>
/// An index of a form is read-only and configurable, which is what Web IDL gives a supported index with no setter, so
/// <c>[[Set]]</c> refuses an assignment to <c>form[0]</c>. A select has the setter: <c>select[0] = option</c> replaces an
/// option, and the options collection of the select does the same (<see cref="DomSelectMembers.SetIndexed"/>).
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
        _type |= InternalTypes.OwnValueHook;
        if (node is not Document document || !TryFollowNames(document))
        {
            SetPropertyAccessSemantics(PropertyAccessSemantics.Ordinary);
        }
    }

    // A document has one signal, so a second engine that wraps it asks on every read.
    private bool TryFollowNames(Document document)
    {
        if (document.NameSignal is not null)
        {
            return false;
        }

        // Weak: a host retaining a document must not retain a disposed engine through its signal.
        var self = new WeakReference<DomIndexedNodeObject>(this);
        document.NameSignal = () =>
        {
            if (self.TryGetTarget(out var wrapper))
            {
                unchecked { wrapper._propertiesVersion++; }
            }
        };
        return true;
    }

    public override PropertyDescriptor GetOwnProperty(JsValue property)
    {
        if (TryProject(property, out var value, out var enumerable, out var own))
        {
            // https://webidl.spec.whatwg.org/#LegacyPlatformObjectGetOwnProperty, steps 1.2 and 2.1 - a supported index or
            // name is configurable, writable when the interface has a setter for it, and the enumerability is the
            // interface's. An interface with an indexed setter has no names here, so the setter decides for all it answers.
            var flags = _accessor.HasIndexedSetter ? PropertyFlag.ConfigurableEnumerableWritable
                : enumerable ? PropertyFlag.NonWritable : PropertyFlag.OnlyConfigurable;
            return new PropertyDescriptor(value, flags);
        }

        return own;
    }

    protected internal override bool TryGetOwnPropertyValue(JsValue property, JsValue receiver, out JsValue value)
    {
        if (TryProject(property, out value, out _, out var own))
        {
            return true;
        }

        if (ReferenceEquals(own, PropertyDescriptor.Undefined))
        {
            return false;
        }

        value = UnwrapJsValue(own, receiver);
        return true;
    }

    protected internal override OwnPropertyProbe ProbeOwnProperty(JsValue property)
    {
        if (!TryProject(property, out _, out var enumerable, out var own))
        {
            if (ReferenceEquals(own, PropertyDescriptor.Undefined))
            {
                return OwnPropertyProbe.Missing;
            }

            enumerable = own.Enumerable;
        }

        return enumerable ? OwnPropertyProbe.Enumerable : OwnPropertyProbe.NonEnumerable;
    }

    /// <summary>
    /// https://webidl.spec.whatwg.org/#legacy-platform-object-set. Step 1 is the indexed setter; no interface here has a
    /// named one. Step 2 ignores the names: an object that inherits from a form can have a property of its own called like
    /// a control, and <c>form.method = 'post'</c> reaches the attribute that a control called <c>method</c> hides. Without
    /// a setter the assignment ends in <see cref="DefineOwnProperty"/> of the receiver, which refuses it when that is the
    /// form itself.
    /// </summary>
    public override bool Set(JsValue property, JsValue value, JsValue receiver)
    {
        if (_accessor.HasIndexedSetter && ReferenceEquals(this, receiver) && TryGetIndex(property, out var index))
        {
            _accessor.SetIndexed(DomRealm, DomTarget, index, value);
            return true;
        }

        return TryGetName(property, out _)
            ? OrdinarySetWithOwnDescriptor(property, value, receiver, base.GetOwnProperty(property))
            : base.Set(property, value, receiver);
    }

    /// <summary>https://webidl.spec.whatwg.org/#legacy-platform-object-defineownproperty</summary>
    public override bool DefineOwnProperty(JsValue property, PropertyDescriptor desc)
    {
        // Step 1: an index takes a value through the indexed setter and nothing else, so it is never an ordinary property.
        if (TryGetIndex(property, out var index))
        {
            if (!_accessor.HasIndexedSetter || !LegacyPlatformObject.TryGetSetterValue(desc, out var value))
            {
                return false;
            }

            _accessor.SetIndexed(DomRealm, DomTarget, index, value);
            return true;
        }

        // Step 2.2.1. The interface is [LegacyOverrideBuiltIns], so an own property that hides the name does not help:
        // form.late = 2 is refused too once a control has the name, and the property keeps its value. Step 2 leaves out an
        // unforgeable property such as document.location, which is an ordinary one here.
        if (TryGetName(property, out var name)
            && !_accessor.IsUnforgeable(name)
            && _accessor.HasSupportedName(DomRealm, DomTarget, name))
        {
            return false;
        }

        return base.DefineOwnProperty(property, desc);
    }

    /// <summary>https://webidl.spec.whatwg.org/#legacy-platform-object-delete</summary>
    public override bool Delete(JsValue property)
    {
        // Step 1: a supported index stays, and there is nothing to delete at any other.
        if (TryGetIndex(property, out var index))
        {
            return !_accessor.TryGetIndex(DomRealm, DomTarget, index, out _);
        }

        // Step 2.1: a name that is visible stays, because the interface has no deleter.
        if (TryGetName(property, out var name)
            && !HasStoredProperty(property)
            && _accessor.HasSupportedName(DomRealm, DomTarget, name))
        {
            return false;
        }

        return base.Delete(property);
    }

    /// <summary>
    /// https://webidl.spec.whatwg.org/#legacy-platform-object-preventextensions: always refused, because a control or an
    /// option that is added later gives the object another property. <c>Object.freeze(form)</c> throws before it changes
    /// anything.
    /// </summary>
    public override bool PreventExtensions() => false;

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
            // Only a visible name is listed here. One that an own property hides is in the list of the base.
            var key = JsString.Create(name);
            if (!IsIndex(name, out _) && !HasStoredProperty(key))
            {
                indices.Add(key);
            }
        }

        indices.AddRange(keys);
        return indices;
    }

    /// <summary>
    /// The one place the projection is read, so the value and the probe above can never disagree about it. When it
    /// answers <see langword="false"/>, <paramref name="own"/> is the property the object really has, or
    /// <see cref="PropertyDescriptor.Undefined"/>.
    /// </summary>
    private bool TryProject(JsValue property, out JsValue value, out bool enumerable, out PropertyDescriptor own)
    {
        enumerable = true;
        if (TryGetIndex(property, out var index) && _accessor.TryGetIndex(DomRealm, DomTarget, index, out value))
        {
            own = PropertyDescriptor.Undefined;
            return true;
        }

        // https://webidl.spec.whatwg.org/#dfn-named-property-visibility, step 2: an own property hides the name. A form is
        // [LegacyOverrideBuiltIns], so step 3 ends the algorithm there and the prototypes are not asked.
        own = base.GetOwnProperty(property);
        if (ReferenceEquals(own, PropertyDescriptor.Undefined) && TryGetName(property, out var name))
        {
            enumerable = _accessor.AreNamesEnumerable;
            return _accessor.TryGetNamed(DomRealm, DomTarget, name, out value);
        }

        value = JsValue.Undefined;
        return false;
    }

    // GetOwnProperty of this class would ask the projection again.
    private bool HasStoredProperty(JsValue property)
        => !ReferenceEquals(base.GetOwnProperty(property), PropertyDescriptor.Undefined);

    private bool TryGetIndex(JsValue property, out uint index)
    {
        index = 0;
        return property.IsString() && IsIndex(property.ToString(), out index);
    }

    /// <summary>Whether <paramref name="property"/> is a key that the named getter of the interface can be asked for.</summary>
    private bool TryGetName(JsValue property, out string name)
    {
        name = "";
        if (!_accessor.HasNamedGetter || !property.IsString())
        {
            return false;
        }

        name = property.ToString();
        return !IsIndex(name, out _);
    }

    /// <summary>
    /// https://webidl.spec.whatwg.org/#dfn-supported-property-indices - an index is ECMAScript's array
    /// index: a canonical numeric string below 2^32-1. Anything else is a <em>name</em>, which is what keeps
    /// <c>form['01']</c> and <c>form['-1']</c> out of the indexed half. An interface without an indexed getter has
    /// only names.
    /// </summary>
    private bool IsIndex(string key, out uint index)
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

        if (value >= uint.MaxValue || !_accessor.HasIndexedGetter)
        {
            return false;
        }

        index = (uint) value;
        return true;
    }
}
