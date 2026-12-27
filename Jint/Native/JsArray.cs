using System.Diagnostics;
using Jint.Native.Array;

namespace Jint.Native;

[DebuggerTypeProxy(typeof(JsArrayDebugView))]
[DebuggerDisplay("Count = {Length}")]
public sealed class JsArray : ArrayInstance
{
    /// <summary>
    /// Creates a new array instance with defaults.
    /// </summary>
    /// <param name="engine">The engine that this array is bound to.</param>
    /// <param name="capacity">The initial size of underlying data structure, if you know you're going to add N items, provide N.</param>
    /// <param name="length">Sets the length of the array.</param>
    public JsArray(Engine engine, uint capacity = 0, uint length = 0) : base(engine, capacity, length)
    {
    }

    /// <summary>
    /// Possibility to construct valid array fast.
    /// The array will be owned and modified by Jint afterwards.
    /// </summary>
    /// <remarks>
    /// Do not pass the arguments of a host function: Jint uses that array again for other calls.
    /// <see cref="ArrayConstructor.ConstructFast(JsValue[])"/> copies them.
    /// </remarks>
    public JsArray(Engine engine, JsValue[] items) : base(engine, items)
    {
    }

    /// <summary>
    /// Creates an array belonging to <paramref name="constructor"/>'s realm rather than to whichever
    /// realm happens to be running. Built-ins that create a result array use this so a cross-realm call
    /// returns an array inheriting from the callee's <c>Array.prototype</c>.
    /// </summary>
    internal JsArray(ArrayConstructor constructor, uint capacity = 0, uint length = 0)
        : base(constructor.Engine, capacity, length, constructor)
    {
    }

    /// <inheritdoc cref="JsArray(ArrayConstructor, uint, uint)"/>
    internal JsArray(ArrayConstructor constructor, JsValue[] items) : base(constructor.Engine, items, constructor)
    {
    }

    public uint Length => GetLength();

    private sealed class JsArrayDebugView
    {
        private readonly JsArray _array;

        public JsArrayDebugView(JsArray array)
        {
            _array = array;
        }

        [DebuggerBrowsable(DebuggerBrowsableState.RootHidden)]
        public JsValue[] Values
        {
            get
            {
                var values = new JsValue[_array.GetLength()];
                var i = 0;
                foreach (var value in _array)
                {
                    values[i++] = value;
                }
                return values;
            }
        }
    }
}
