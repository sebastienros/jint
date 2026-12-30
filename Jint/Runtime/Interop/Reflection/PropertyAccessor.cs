using System.Reflection;

namespace Jint.Runtime.Interop.Reflection;

internal sealed class PropertyAccessor : CompilableMemberAccessor
{
    private readonly PropertyInfo _propertyInfo;
    private readonly bool _writable;

    public PropertyAccessor(
        PropertyInfo propertyInfo,
        bool allowNonPublicSetter,
        PropertyInfo? indexerToTry = null)
        : base(propertyInfo, propertyInfo.PropertyType, indexerToTry)
    {
        _propertyInfo = propertyInfo;
        // not CanWrite, which is also true for a private, internal or protected setter
        _writable = propertyInfo.GetSetMethod(allowNonPublicSetter) is not null;
    }

    public override bool Readable => _propertyInfo.CanRead;

    public override bool Writable => _writable;

    protected override object? ReflectionGetValue(Engine engine, object target)
    {
        return HostException.Invoke(engine, _propertyInfo.GetMethod!, target, []);
    }

    protected override void ReflectionSetValue(Engine engine, object target, object? value)
    {
        HostException.Invoke(engine, _propertyInfo.SetMethod!, target, [value]);
    }
}
