using System.Reflection;

namespace Jint.Runtime.Interop.Reflection;

internal sealed class PropertyAccessor : CompilableMemberAccessor
{
    private readonly PropertyInfo _propertyInfo;

    public PropertyAccessor(
        PropertyInfo propertyInfo,
        PropertyInfo? indexerToTry = null)
        : base(propertyInfo, propertyInfo.PropertyType, indexerToTry)
    {
        _propertyInfo = propertyInfo;
    }

    public override bool Readable => _propertyInfo.CanRead;

    public override bool Writable => _propertyInfo.CanWrite;

    protected override object? ReflectionGetValue(Engine engine, object target)
    {
        return HostException.GetValue(engine, _propertyInfo, target);
    }

    protected override void ReflectionSetValue(Engine engine, object target, object? value)
    {
        HostException.SetValue(engine, _propertyInfo, target, value);
    }
}
