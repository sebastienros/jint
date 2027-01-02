using Jint.Runtime.Descriptors;

namespace Jint.Native.Object;

/// <summary>
/// Raw own-property write helpers that bypass the ECMAScript <c>[[Set]]</c> / <c>[[DefineOwnProperty]]</c>
/// pipeline. They are intended for building up an object the host fully controls — populating a freshly
/// created object, or installing members on a host-provided global — and are not a general substitute for
/// <see cref="ObjectInstance.Set(JsValue,JsValue,JsValue)"/> or
/// <see cref="ObjectInstance.DefineOwnProperty"/>. See the individual members for what is skipped.
/// <para>
/// For building a <em>new</em> plain object out of host data, prefer
/// <see cref="JsObject.Create(Engine, JsObjectLayout, ReadOnlySpan{JsValue})"/> or
/// <see cref="JsObject.CreateFromEntries(Engine, ReadOnlySpan{KeyValuePair{string, JsValue}})"/> over
/// populating a fresh <see cref="JsObject"/> through these helpers: those build directly into the
/// hidden-class representation instead of deoptimizing out of it.
/// </para>
/// <para>
/// The write reaches a property wherever the object keeps it, such as the <c>name</c>, <c>length</c> and
/// <c>prototype</c> of a function. Two kinds of object are exceptions:
/// </para>
/// <list type="bullet">
/// <item><description>The <c>length</c> of an array stays an array length. The write takes the value and the
/// writability, drops the elements past the new end, and raises a <c>RangeError</c> for any other value. An
/// element past the end makes the array longer, also when its <c>length</c> is not writable.</description></item>
/// <item><description>An object whose properties come from somewhere else, such as a wrapped CLR object, the
/// characters of a string or a host type that overrides <see cref="ObjectInstance.GetOwnProperty(JsValue)"/>, goes on
/// answering from there, whatever is written under such a name.</description></item>
/// </list>
/// </summary>
public partial class ObjectInstance
{
    /// <summary>
    /// Stores <paramref name="value"/> as an own property named <paramref name="name"/>, replacing any own
    /// property of that name and validating nothing.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The write always lands as an <em>own</em> property on the receiver and therefore <em>shadows</em>
    /// anything of that name inherited from the prototype chain; no inherited setter is invoked. If the
    /// member is — or later becomes — prototype-resident, this silently creates a shadow rather than
    /// updating the inherited member, and a data descriptor can end up shadowing an inherited accessor.
    /// (<c>Error.prototype.stack</c> is a concrete example of a member that lives on the prototype as an
    /// accessor.)
    /// </para>
    /// <para>
    /// No <c>[[DefineOwnProperty]]</c> validation runs — extensibility, the configurable/writable flags of
    /// an existing property, and the data/accessor compatibility rules are all ignored, so the call always
    /// succeeds and can never raise a <c>TypeError</c>. That is what <em>Unchecked</em> names.
    /// </para>
    /// <para>
    /// Storing a raw <see cref="PropertyDescriptor"/> under a string key deoptimizes an ordinary hidden-shape
    /// receiver. An object returned by <see cref="JsObjectShape.Instantiate(Engine)"/> keeps its shared layout
    /// for an existing slot or a new non-index-like string key, storing the latter in its hybrid side
    /// dictionary. Prefer this for setup-time writes only; for steady-state mutation of an existing property
    /// use <see cref="ObjectInstance.Set(JsValue,JsValue,JsValue)"/>, which stores through the existing
    /// descriptor and leaves the receiver's layout intact.
    /// </para>
    /// </remarks>
    public void DefineOwnPropertyUnchecked(string name, PropertyDescriptor value)
    {
        // A plain object keeps every property in its storage, so it needs no JsString to ask for a field.
        if (this is JsObject)
        {
            SetProperty(name, value);
        }
        else
        {
            DefineOwnPropertyUnchecked(JsString.Create(name), value);
        }
    }

    /// <summary>
    /// Stores <paramref name="value"/> as an own property keyed by <paramref name="property"/>, replacing
    /// any own property of that name and validating nothing.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The write always lands as an <em>own</em> property on the receiver and therefore <em>shadows</em>
    /// anything of that name inherited from the prototype chain; no inherited setter is invoked. If the
    /// member is — or later becomes — prototype-resident, this silently creates a shadow rather than
    /// updating the inherited member, and a data descriptor can end up shadowing an inherited accessor.
    /// (<c>Error.prototype.stack</c> is a concrete example of a member that lives on the prototype as an
    /// accessor.)
    /// </para>
    /// <para>
    /// No <c>[[DefineOwnProperty]]</c> validation runs — extensibility, the configurable/writable flags of
    /// an existing property, and the data/accessor compatibility rules are all ignored, so the call always
    /// succeeds and can never raise a <c>TypeError</c>. That is what <em>Unchecked</em> names.
    /// </para>
    /// <para>
    /// Storing a raw <see cref="PropertyDescriptor"/> under a string key deoptimizes an ordinary hidden-shape
    /// receiver. An object returned by <see cref="JsObjectShape.Instantiate(Engine)"/> keeps its shared layout
    /// for an existing slot or a new non-index-like string key; a symbol key is orthogonal to either layout.
    /// Prefer this for setup-time writes only; for steady-state mutation of an existing property use
    /// <see cref="ObjectInstance.Set(JsValue,JsValue,JsValue)"/>, which stores through the existing
    /// descriptor and leaves the receiver's layout intact.
    /// </para>
    /// </remarks>
    public void DefineOwnPropertyUnchecked(JsValue property, PropertyDescriptor value)
    {
        // As SetProperty does, and for the same reason: a pending Initialize() must not replace what is stored here.
        EnsureInitialized();
        if (!TrySetFieldProperty(property, value))
        {
            SetProperty(property, value);
        }
    }

    /// <summary>
    /// Stores <paramref name="desc"/> when this object keeps <paramref name="property"/> in a field and not in the property
    /// storage, and returns whether it did. An override raises <see cref="_propertiesVersion"/> when an inline cache can
    /// depend on the field. An object that only has to prepare for the store, or to notice it, does so and returns
    /// <see langword="false"/>.
    /// </summary>
    private protected virtual bool TrySetFieldProperty(JsValue property, PropertyDescriptor desc) => false;

    /// <summary>
    /// Stores <paramref name="value"/> as a configurable, enumerable, writable own data property named
    /// <paramref name="name"/>, replacing any own property of that name and validating nothing.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The write always lands as an <em>own</em> property on the receiver and therefore <em>shadows</em>
    /// anything of that name inherited from the prototype chain; no inherited setter is invoked. If the
    /// member is — or later becomes — prototype-resident, this silently creates a shadow rather than
    /// updating the inherited member, and the data property written here can end up shadowing an inherited
    /// accessor. (<c>Error.prototype.stack</c> is a concrete example of a member that lives on the prototype
    /// as an accessor.)
    /// </para>
    /// <para>
    /// No <c>[[DefineOwnProperty]]</c> validation runs — extensibility, the configurable/writable flags of
    /// an existing property, and the data/accessor compatibility rules are all ignored, so the call always
    /// succeeds and can never raise a <c>TypeError</c>. That is what <em>Unchecked</em> names.
    /// </para>
    /// <para>
    /// It stores a raw <see cref="PropertyDescriptor"/>, which deoptimizes an ordinary hidden-shape receiver.
    /// An object returned by <see cref="JsObjectShape.Instantiate(Engine)"/> keeps its shared layout for an
    /// existing slot or a new non-index-like string key. Prefer this for setup-time writes only; for
    /// steady-state mutation of an existing property use
    /// <see cref="ObjectInstance.Set(JsValue,JsValue,JsValue)"/>, which stores through the existing descriptor
    /// and leaves the receiver's layout intact.
    /// </para>
    /// <para>
    /// A loop of these calls is therefore not the way to project a batch of host records into script: each
    /// object gets a descriptor per property and a property dictionary, and the script reading the batch
    /// never keeps a monomorphic inline cache. Use
    /// <see cref="JsObject.Create(Engine, JsObjectLayout, ReadOnlySpan{JsValue})"/> when the property names
    /// are known up front, or
    /// <see cref="JsObject.CreateFromEntries(Engine, ReadOnlySpan{KeyValuePair{string, JsValue}})"/> when
    /// they are only known at runtime; both build straight into the shaped representation, so objects
    /// sharing a layout share one hidden class.
    /// </para>
    /// </remarks>
    public void DefineOwnDataPropertyUnchecked(string name, JsValue value)
    {
        DefineOwnPropertyUnchecked(name, new PropertyDescriptor(value, PropertyFlag.ConfigurableEnumerableWritable));
    }
}
