using Jint.Native.Object;
using Jint.Runtime;
using Jint.Runtime.Descriptors;

namespace Jint.Native.Error;

/// <summary>
/// The prototype of a <c>NativeError</c> constructor
/// (https://tc39.es/ecma262/#sec-properties-of-the-nativeerror-prototype-objects), of <c>AggregateError</c>
/// (https://tc39.es/ecma262/#sec-properties-of-the-aggregate-error-prototype-objects) and of <c>SuppressedError</c>: an
/// ordinary object with these three properties. It inherits the others, such as <c>toString</c>, from
/// <see cref="ErrorPrototype"/>.
/// </summary>
[JsObject(UseShape = true)]
internal sealed partial class NativeErrorPrototype : Prototype
{
    [JsProperty(Name = "constructor", Flags = PropertyFlag.NonEnumerable)]
    private readonly Constructor _constructor;

    [JsProperty(Name = "message", Flags = PropertyFlag.NonEnumerable)]
    private static readonly JsString MessageDefault = JsString.Empty;

    [JsProperty(Name = "name", Flags = PropertyFlag.NonEnumerable)]
    private readonly JsString _name;

    internal NativeErrorPrototype(
        Engine engine,
        Realm realm,
        Constructor constructor,
        ObjectInstance errorPrototype,
        JsString name)
        : base(engine, realm)
    {
        _constructor = constructor;
        _name = name;
        _prototype = errorPrototype;
    }

    protected override void Initialize() => CreateProperties_Generated();
}
