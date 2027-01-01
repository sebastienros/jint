using System.Collections;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using Jint.Runtime;

namespace Jint.Collections;

/// <summary>
/// An element of a <see cref="RefStack{T}"/>.
/// </summary>
internal interface IRefStackElement
{
    /// <summary>
    /// Whether this is the default value, which no element on the stack is.
    /// </summary>
    bool IsVacant { get; }
}

/// <summary>
/// Stack for struct types. Popping only moves the top, so that pushing what was there before writes nothing.
/// </summary>
internal sealed class RefStack<T> : IEnumerable<T> where T : struct, IRefStackElement
{
    internal T[] _array;
    internal int _size;

    private const int DefaultCapacity = 2;

    public RefStack(int capacity = DefaultCapacity)
    {
        _array = new T[capacity];
        _size = 0;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ref readonly T Peek()
    {
        return ref _array[_size - 1];
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ref readonly T Peek(int fromTop)
    {
        var index = _size - 1 - fromTop;
        return ref _array[index];
    }

    public T this[int index] => _array[index];

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryPeek([NotNullWhen(true)] out T item)
    {
        if (_size > 0)
        {
            item = _array[_size - 1];
            return true;
        }

        item = default;
        return false;
    }

    /// <summary>
    /// Adds an element and returns its place, which may still hold what an earlier element left there. The caller
    /// writes every field, with <see cref="ReferenceField.Set{T}"/> where it can.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ref T Push()
    {
        if (_size == _array.Length)
        {
            EnsureCapacity(_size + 1);
        }

        return ref _array[_size++];
    }

    /// <summary>
    /// Takes the top element off and leaves its content in the array, for the next element at this depth to find.
    /// <see cref="ClearUnused"/> lets go of it.
    /// </summary>
    /// <exception cref="InvalidOperationException">Is thrown if the stack is empty.</exception>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Pop()
    {
        if (_size == 0)
        {
            Throw.InvalidOperationException("stack is empty");
        }

        _size--;
    }

    /// <summary>
    /// Clears what popped elements left above the top. It costs in proportion to how deep the stack was since the last
    /// time, because elements are added one after the other: the first vacant place ends what there is to clear.
    /// </summary>
    public void ClearUnused()
    {
        // One by one: after the call of a small function by the host there is one element, or none.
        var array = _array;
        for (var i = _size; (uint) i < (uint) array.Length && !array[i].IsVacant; i++)
        {
            array[i] = default;
        }
    }

    private void EnsureCapacity(int min)
    {
        var array = _array;
        if (array.Length < min)
        {
            var newCapacity = array.Length == 0
                ? DefaultCapacity
                : array.Length * 2;

            if (newCapacity < min)
            {
                newCapacity = min;
            }

            Resize(newCapacity);
        }
    }

    private void Resize(int value)
    {
        if (value != _array.Length)
        {
            if (value > 0)
            {
                var newItems = new T[value];
                if (_size > 0)
                {
                    Array.Copy(_array, 0, newItems, 0, _size);
                }

                _array = newItems;
            }
            else
            {
                _array = [];
            }
        }
    }

    public void Clear()
    {
        _size = 0;
        ClearUnused();
    }

    public Enumerator GetEnumerator()
    {
        return new Enumerator(this);
    }

    IEnumerator<T> IEnumerable<T>.GetEnumerator()
    {
        return GetEnumerator();
    }

    IEnumerator IEnumerable.GetEnumerator()
    {
        return GetEnumerator();
    }

    internal struct Enumerator : IEnumerator<T>
    {
        private readonly RefStack<T> _stack;
        private int _index;
        private T? _currentElement;

        internal Enumerator(RefStack<T> stack)
        {
            _stack = stack;
            _index = -2;
            _currentElement = default;
        }

        public void Dispose()
        {
            _index = -1;
        }

        public bool MoveNext()
        {
            bool returnValue;
            if (_index == -2)
            {
                // First call to enumerator.
                _index = _stack._size - 1;
                returnValue = (_index >= 0);
                if (returnValue)
                {
                    _currentElement = _stack._array[_index];
                }
                return returnValue;
            }

            if (_index == -1)
            {
                // End of enumeration.
                return false;
            }

            returnValue = (--_index >= 0);
            if (returnValue)
            {
                _currentElement = _stack._array[_index];
            }
            else
            {
                _currentElement = default;
            }
            return returnValue;
        }

        public T Current => (T) _currentElement!;

        object? IEnumerator.Current => Current;

        void IEnumerator.Reset()
        {
            _index = -2;
            _currentElement = default;
        }
    }
}
