using System;
using System.Runtime.CompilerServices;
using Jint.Native;
using Jint.Runtime.Environments;
using Environment = Jint.Runtime.Environments.Environment;

namespace Jint.Runtime;

/// <summary>
/// https://tc39.es/ecma262/#sec-reference-record-specification-type
/// </summary>
public sealed class Reference
{
    internal static readonly JsValue Unresolvable = new JsString("[[Unresolvable]]");

    private JsValue _base;
    private JsValue _referencedName;
    internal bool _strict;
    private JsValue? _thisValue;

    internal Reference(JsValue baseValue, JsValue referencedName, bool strict, JsValue? thisValue = null)
    {
        _base = baseValue;
        _referencedName = referencedName;
        _strict = strict;
        _thisValue = thisValue;
    }

    /// <summary>
    /// The value or Environment Record which holds the binding. A [[Base]] of unresolvable indicates that the binding could not be resolved.
    /// </summary>
    /// <remarks>
    /// When the binding could not be resolved this property holds an internal sentinel standing for that state — a
    /// <see cref="JsString"/> reading <c>[[Unresolvable]]</c> — and not <see cref="JsValue.Undefined"/>, so a host
    /// handing this value to script (from <see cref="Interop.IReferenceResolver.TryUnresolvableReference"/>, for
    /// instance) leaks it there. Use <see cref="IsUnresolvableReference"/> to test for the state.
    /// </remarks>
    public JsValue Base
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => _base;
    }

    /// <summary>
    /// The value or Environment Record which holds the binding. A [[Base]] of unresolvable indicates that the binding could not be resolved.
    /// </summary>
    public JsValue ReferencedName
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => _referencedName;
    }

    /// <summary>
    /// true if the Reference Record originated in strict mode code, false otherwise.
    /// </summary>
    public bool Strict
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => _strict;
    }

    public bool HasPrimitiveBase
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => (_base._type & InternalTypes.Primitive) != InternalTypes.Empty;
    }

    public bool IsUnresolvableReference
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => ReferenceEquals(_base, Unresolvable);
    }

    public bool IsSuperReference => _thisValue is not null;

    // https://tc39.es/ecma262/#sec-ispropertyreference
    // Returns true if base is not unresolvable and not an Environment Record
    public bool IsPropertyReference
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => !ReferenceEquals(_base, Unresolvable) && (_base._type & InternalTypes.ObjectEnvironmentRecord) == InternalTypes.Empty;
    }

    public JsValue ThisValue
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => IsSuperReference ? _thisValue! : Base;
    }

    public bool IsPrivateReference
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => _referencedName._type == InternalTypes.PrivateName;
    }

    internal Reference Reassign(JsValue baseValue, JsValue name, bool strict, JsValue? thisValue)
    {
        _base = baseValue;
        _referencedName = name;
        _strict = strict;
        _thisValue = thisValue;

        return this;
    }

    /// <summary>
    /// Whether <see cref="Release"/> has run since the last <see cref="Reassign"/>.
    /// </summary>
    internal bool IsReleased => _base is null;

    /// <summary>
    /// Lets go of what a pooled instance last named. It names nothing until <see cref="Reassign"/>.
    /// </summary>
    internal void Release()
    {
        _base = null!;
        _referencedName = null!;
        _thisValue = null;
    }

    internal void AssertValid(Realm realm)
    {
        if (_strict
            && (_base._type & InternalTypes.ObjectEnvironmentRecord) != InternalTypes.Empty
            && (CommonProperties.Eval.Equals(_referencedName) || CommonProperties.Arguments.Equals(_referencedName)))
        {
            Throw.SyntaxError(realm, "Unexpected eval or arguments in strict mode");
        }
    }

    internal void InitializeReferencedBinding(JsValue value, DisposeHint hint)
    {
        ((Environment) _base).InitializeBinding(TypeConverter.ToString(_referencedName), value, hint);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void EvaluateAndCachePropertyKey()
    {
        // hot path: strings are already valid property keys (ToPropertyKey is a no-op for strings)
        if (_referencedName.IsString())
        {
            return;
        }

        EvaluateAndCachePropertyKeySlow();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void EvaluateAndCachePropertyKeySlow()
    {
        if (_referencedName.IsInteger() && _base.IsIntegerIndexedArray)
        {
            return;
        }

        // Preserve the original JsValue when the base is a non-string-keyed CLR generic
        // dictionary (e.g. Dictionary<TestModel, string>). ToPropertyKey would coerce
        // the key to "[object Object]" via ToPrimitive→string, making it impossible
        // for ObjectWrapper to resolve the underlying CLR key.
        if (!_referencedName.IsSymbol()
            && _base is Interop.ObjectWrapper wrapper
            && wrapper._typeDescriptor.IsNonStringKeyedGenericDictionary)
        {
            return;
        }

        _referencedName = Runtime.TypeConverter.ToPropertyKey(_referencedName);
    }
}

internal enum DisposeHint
{
    Normal,
    Sync,
    Async,
}
