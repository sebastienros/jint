using Jint.Browser.Runtime;
using Jint.Native;
using Jint.Native.Object;

namespace Jint.Browser.Dom.Collections;

/// <summary>
/// What every DOM collection wrapper shares: the native DOM object, the realm, and the interface it was
/// given a prototype from.
/// </summary>
/// <remarks>
/// <para>
/// Deriving from <c>ArrayLikeObject</c> is what puts <c>list[i]</c>, <c>for..of</c>, spread,
/// <c>Array.from</c>, destructuring and the <c>Array.prototype</c> generics on the engine's
/// one-callback-per-element lane, with no <c>Reference</c>, no key object and no descriptor. The base class
/// derives <c>GetOwnProperty</c>, both key enumerations, the probe, <c>Set</c>, <c>Delete</c> and
/// <c>DefineOwnProperty</c> from <c>Length</c> and <c>TryGetIndex</c> and keeps them consistent.
/// </para>
/// <para>
/// <c>JSON.stringify</c> serializes the collection as a JSON array rather than as an object with numeric keys,
/// following <c>ArrayLikeObject</c>'s host convention. The WebIDL <c>length</c> attribute lives on the interface
/// prototype and is emitted with the other prototype accessors.
/// </para>
/// </remarks>
internal abstract class DomCollectionBase : ArrayLikeObject, IDomWrapper, INamedPropertySupport
{
    private protected DomCollectionBase(DomRealm realm, DomInterfaceDefinition definition, object target)
        : base(realm.Engine)
    {
        DomRealm = realm;
        Definition = definition;
        DomTarget = target;
        Prototype = realm.PrototypeOf(definition);
    }

    /// <inheritdoc />
    public object DomTarget { get; }

    /// <inheritdoc />
    public DomRealm DomRealm { get; }

    /// <summary>The interface whose prototype this wrapper was given.</summary>
    internal DomInterfaceDefinition Definition { get; }

    /// <summary>The WebIDL <c>length</c> attribute is supplied by the interface prototype.</summary>
    protected override bool OwnsLength => false;

    /// <summary>
    /// https://webidl.spec.whatwg.org/#legacy-platform-object-set, step 2: an assignment does not see the names. An object
    /// that inherits from a collection can have a property of its own called like one of them.
    /// </summary>
    protected override bool IgnoreNamedPropertiesInSet => true;

    /// <summary>
    /// https://webidl.spec.whatwg.org/#legacy-platform-object-preventextensions: always refused, because an item that is
    /// added later gives the object another property. It also stops <c>Object.freeze</c> before its defines, each of which
    /// an indexed setter would take for an assignment of <c>undefined</c>.
    /// </summary>
    public override bool PreventExtensions() => false;

    /// <summary>
    /// A name as a property: the named getter, behind the
    /// <a href="https://webidl.spec.whatwg.org/#dfn-named-property-visibility">named property visibility algorithm</a>.
    /// No interface served by this class is <c>[LegacyOverrideBuiltIns]</c>, so a member of the prototype chain hides a
    /// name. The operations, such as <c>namedItem</c>, do not come through here.
    /// </summary>
    protected override bool TryGetNamedValue(string name, out JsValue value)
    {
        if (!IsVisible(name))
        {
            value = JsValue.Undefined;
            return false;
        }

        return TryInvokeNamedGetter(name, out value);
    }

    /// <summary>The named getter of the interface. <see langword="false"/> when it does not support the name.</summary>
    private protected abstract bool TryInvokeNamedGetter(string name, out JsValue value);

    /// <summary>Whether <paramref name="name"/> is a supported property name, visible or not.</summary>
    private protected abstract bool HasSupportedName(string name);

    bool INamedPropertySupport.HasSupportedName(string name) => HasSupportedName(name);

    /// <summary>
    /// The names among <paramref name="supported"/> that are visible, for
    /// https://webidl.spec.whatwg.org/#legacy-platform-object-ownpropertykeys, step 3. The caller collects them first: this
    /// runs the traps of a proxy among the prototypes, and a trap can change the tree that a walk is in.
    /// </summary>
    private protected List<string> VisibleAmong(IReadOnlyList<string> supported)
    {
        var visible = new List<string>(supported.Count);
        foreach (var name in supported)
        {
            if (IsVisible(name))
            {
                visible.Add(name);
            }
        }

        return visible;
    }

    /// <summary>
    /// The visibility algorithm, except that without a proxy it answers true for a name that is not supported.
    /// </summary>
    /// <remarks>
    /// Step 1 asks whether the name is supported, which can be a walk over the tree, and every read of a member such as
    /// <c>item</c> gets here first. So the prototypes answer before it. Only a proxy among them can tell the order, and then
    /// it is the one of the algorithm.
    /// </remarks>
    private bool IsVisible(string name)
        => !IsHidden(name, askProxies: false, out var metProxy)
            && (!metProxy || HasSupportedName(name) && !IsHidden(name, askProxies: true, out _));

    /// <summary>Steps 2 and 5 of the visibility algorithm: an own property or one of a prototype hides the name.</summary>
    private bool IsHidden(string name, bool askProxies, out bool metProxy)
    {
        metProxy = false;
        JsValue key = name;

        // Read only the ordinary property bag. GetOwnProperty would call the named projection again.
        if (base.TryGetProperty(key, out _))
        {
            return true;
        }

        for (var prototype = Prototype; prototype is not null; prototype = prototype.Prototype)
        {
            if (!askProxies && JsProxy.TryAs(prototype, out _))
            {
                metProxy = true;
                return false;
            }

            // The algorithm skips a named properties object, such as the one behind Window.prototype, but keeps walking: a
            // property farther up the chain still hides the name. HasOwnProperty does not invoke an accessor's getter.
            if (prototype is not WindowNamedProperties && prototype.HasOwnProperty(key))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// The <c>length</c> accessor this interface's prototype was created with, so the engine can answer a
    /// <c>length</c> read from the collection's own count while nothing has redefined it.
    /// </summary>
    protected override ObjectInstance? PristineLengthGetter => DomRealm.PristineLengthGetterOf(Definition);

    /// <summary>
    /// <c>item(index)</c>, for the hand-written <c>HTMLCollection</c> shape, whose member bodies cannot name
    /// the receiver's element type. Every other collection's <c>item</c> is generated.
    /// </summary>
    internal Jint.Native.JsValue Item(uint index) => TryGetIndex(index, out var value) ? value : Jint.Native.JsValue.Null;

    /// <summary>
    /// <c>namedItem(name)</c>, for the same reason. <c>null</c> rather than <c>undefined</c> is what
    /// https://html.spec.whatwg.org/multipage/common-dom-interfaces.html#dom-htmlcollection-nameditem answers
    /// for a name the collection does not support.
    /// </summary>
    internal virtual Jint.Native.JsValue NamedItem(string name)
        => TryGetNamedValue(name, out var value) ? value : Jint.Native.JsValue.Null;

    public override string ToString() => "[object " + Definition.Name + "]";
}
