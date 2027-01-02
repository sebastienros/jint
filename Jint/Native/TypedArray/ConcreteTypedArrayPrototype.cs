using System.Runtime.CompilerServices;
using Jint.Native.Object;
using Jint.Runtime;

namespace Jint.Native.TypedArray;

/// <summary>
/// The prototype of one kind of typed array, such as <c>Float64Array.prototype</c>. It remembers whether its instances
/// inherit the <c>length</c> that the engine gave <c>%TypedArray%.prototype</c>.
/// </summary>
internal abstract class ConcreteTypedArrayPrototype : Prototype
{
    private IntrinsicTypedArrayPrototype? _lengthHolder;
    private uint _lengthHolderVersion;
    private uint _lengthVersion;
    private bool _inheritsOriginalLength;

    private protected ConcreteTypedArrayPrototype(Engine engine, Realm realm) : base(engine, realm)
    {
    }

    /// <summary>
    /// Whether a read of <c>length</c> that gets here ends in the original getter of <c>%TypedArray%.prototype</c>.
    /// The versions of both objects say when a property was added, replaced or removed. Setting the prototype moves no
    /// version, so the holder is compared as well.
    /// </summary>
    internal bool InheritsOriginalLength
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get
        {
            var holder = _lengthHolder;
            return holder is not null
                   && ReferenceEquals(_prototype, holder)
                   && _propertiesVersion == _lengthVersion
                   && holder._propertiesVersion == _lengthHolderVersion
                ? _inheritsOriginalLength
                : FindLength();
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private bool FindLength()
    {
        if (_prototype is not IntrinsicTypedArrayPrototype holder)
        {
            return false;
        }

        // The lookups come first: they initialize the objects, which moves the versions. "No" is remembered too.
        _inheritsOriginalLength = ProbeOwnPropertyChecked(CommonProperties.Length) == OwnPropertyProbe.Missing
                                  && holder.HasOriginalLength;
        _lengthHolder = holder;
        _lengthHolderVersion = holder._propertiesVersion;
        _lengthVersion = _propertiesVersion;
        return _inheritsOriginalLength;
    }
}
