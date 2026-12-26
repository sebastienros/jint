#if NET462
// System.ValueTuple arrived in .NET Framework 4.7. The compiler takes these for the tuples of Jint's own code, and [Embedded] keeps
// them out of the sight of the assemblies that see Jint's internals, which run on a framework that has the real ones.
namespace System
{
    [Microsoft.CodeAnalysis.Embedded]
    [Runtime.InteropServices.StructLayout(Runtime.InteropServices.LayoutKind.Auto)]
    internal struct ValueTuple<T1, T2>(T1 item1, T2 item2)
    {
        public T1 Item1 = item1;
        public T2 Item2 = item2;
    }

    [Microsoft.CodeAnalysis.Embedded]
    [Runtime.InteropServices.StructLayout(Runtime.InteropServices.LayoutKind.Auto)]
    internal struct ValueTuple<T1, T2, T3>(T1 item1, T2 item2, T3 item3)
    {
        public T1 Item1 = item1;
        public T2 Item2 = item2;
        public T3 Item3 = item3;
    }
}

namespace System.Runtime.CompilerServices
{
    [Microsoft.CodeAnalysis.Embedded]
    [AttributeUsage(AttributeTargets.All)]
    internal sealed class TupleElementNamesAttribute(string?[] transformNames) : Attribute
    {
        public IList<string?> TransformNames => transformNames;
    }
}
#endif
