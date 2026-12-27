using Jint.Runtime.Descriptors;

namespace Jint.Native.Object;

/// <summary>
/// What the Web IDL legacy platform objects (https://webidl.spec.whatwg.org/#js-legacy-platform-objects) of this engine
/// and of its browser have in common. They derive from different classes, so it cannot be a base class.
/// </summary>
internal static class LegacyPlatformObject
{
    /// <summary>
    /// https://webidl.spec.whatwg.org/#legacy-platform-object-defineownproperty, steps 1.1 and 2.2.2.1: what a define gives
    /// to the property setter of the interface. The attributes of the descriptor are dropped, and a descriptor that is not
    /// a data descriptor is refused.
    /// </summary>
    /// <param name="desc">The descriptor of the define.</param>
    /// <param name="value">The value for the setter, <c>undefined</c> when the descriptor has only <c>writable</c>.</param>
    internal static bool TryGetSetterValue(PropertyDescriptor desc, out JsValue value)
    {
        if (!desc.IsDataDescriptor())
        {
            value = JsValue.Undefined;
            return false;
        }

        value = desc.Value ?? JsValue.Undefined;
        return true;
    }
}
