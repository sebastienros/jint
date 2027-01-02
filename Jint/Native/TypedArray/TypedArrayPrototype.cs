using Jint.Runtime;
using Jint.Runtime.Descriptors;

namespace Jint.Native.TypedArray;

/// <summary>
/// https://tc39.es/ecma262/#sec-properties-of-typedarray-prototype-objects
/// </summary>
[JsObject(UseShape = true)]
internal sealed partial class TypedArrayPrototype : ConcreteTypedArrayPrototype
{
    [JsProperty(Name = "constructor", Flags = PropertyFlag.NonEnumerable)]
    private readonly TypedArrayConstructor _constructor;

    [JsProperty(Name = "BYTES_PER_ELEMENT", Flags = PropertyFlag.AllForbidden)]
    private readonly JsNumber _bytesPerElement;

    internal TypedArrayPrototype(
        Engine engine,
        Realm realm,
        IntrinsicTypedArrayPrototype objectPrototype,
        TypedArrayConstructor constructor,
        TypedArrayElementType type) : base(engine, realm)
    {
        _prototype = objectPrototype;
        _constructor = constructor;
        _bytesPerElement = JsNumber.Create(type.GetElementSize());
    }

    protected override void Initialize() => CreateProperties_Generated();
}
