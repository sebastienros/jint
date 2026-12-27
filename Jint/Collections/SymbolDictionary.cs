using Jint.Native;
using Jint.Native.Object;
using Jint.Runtime.Descriptors;

namespace Jint.Collections;

/// <summary>
/// The symbol-keyed properties of an object, and what else only few objects have: script sees neither of the fields
/// below. They are here because a field of <see cref="ObjectInstance"/> costs its bytes on every object of an engine.
/// </summary>
internal sealed class SymbolDictionary : DictionarySlim<JsSymbol, PropertyDescriptor>
{
    public SymbolDictionary()
    {
    }

    public SymbolDictionary(int capacity) : base(capacity)
    {
    }

    /// <summary>[[PrivateElements]] of an object that is no <see cref="JsObject"/>, which has a field for them.</summary>
    internal PrivateElement[]? PrivateElements;

    /// <summary>What each <see cref="InvertedWeakTable{TValue}"/> with this object as a key keeps for it.</summary>
    internal object? WeakEntries;

    /// <summary>
    /// What an object stores when its symbol properties are replaced as a whole: <paramref name="next"/>, with what
    /// script does not see taken over from <paramref name="replaced"/>. An intrinsic that fills in its properties on
    /// first use can be a key before that.
    /// </summary>
    internal static SymbolDictionary? Replace(SymbolDictionary? replaced, SymbolDictionary? next)
    {
        if (replaced is null or { PrivateElements: null, WeakEntries: null })
        {
            return next;
        }

        next ??= new SymbolDictionary();
        next.PrivateElements = replaced.PrivateElements;
        next.WeakEntries = replaced.WeakEntries;
        return next;
    }
}
