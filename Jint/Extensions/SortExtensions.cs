using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Jint.Native;
using Jint.Native.Function;
using Jint.Native.Object;
using Jint.Runtime;
using Jint.Runtime.Descriptors;
using Jint.Runtime.Interpreter;

namespace Jint;

internal static class SortExtensions
{
    /// <summary>
    /// What a comparison function of a script says about two values: the steps that
    /// https://tc39.es/ecma262/#sec-comparearrayelements and https://tc39.es/ecma262/#sec-comparetypedarrayelements share.
    /// The sign alone counts, so a fraction orders as a whole number does, and NaN is +0.
    /// </summary>
    /// <param name="compare">The comparison function.</param>
    /// <param name="arguments">A <see cref="JsValue"/> array of two that the caller keeps for all its comparisons.</param>
    /// <param name="x">The first value.</param>
    /// <param name="y">The second value.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int CompareWithFunction(ICallable compare, JsValue[] arguments, JsValue x, JsValue y)
    {
        // The array is an exact JsValue[2]; bypass the per-comparison covariance check
        // (stelem.ref -> CastHelpers.StelemRef) a plain store pays because JsValue is not sealed.
        Arguments.WriteNoTypeCheck(arguments, 0, x);
        Arguments.WriteNoTypeCheck(arguments, 1, y);

        var result = TypeConverter.ToNumber(compare.Call(JsValue.Undefined, arguments));
        if (result < 0)
        {
            return -1;
        }

        return result > 0 ? 1 : 0;
    }

    /// <summary>
    /// The order that <paramref name="compare"/> asks for, when it returns the difference of its parameters, or of
    /// a property of them, and nothing can tell whether it is called. <see cref="ParameterDifference.None"/> when it has to
    /// be called.
    /// </summary>
    internal static ParameterDifference GetDirectOrder(Engine engine, ICallable compare, int count)
    {
        // a function that CallFromRegisters cannot run, such as a class constructor, does something else when it is called
        if (compare is not ScriptFunction function
            || !engine.MayLeaveOutScriptCalls(count)
            || function.GetRegisterCallState() is not { } state)
        {
            return ParameterDifference.None;
        }

        // a resolver of the host can ask to see each read of a property
        var difference = function._functionDefinition!.GetParameterDifference(state);
        return difference.Property is not null && engine._resolverWatchesObjectBase ? ParameterDifference.None : difference;
    }

    /// <summary>
    /// Orders the items by <paramref name="difference"/> without a call, when each operand is a Number, none is NaN, and
    /// reading them runs no code. The result is what <see cref="StableOrder{T}"/> gives with the function: the difference of
    /// two Numbers is 0 or NaN only when they are equal, and equal ones stay in the order they had.
    /// </summary>
    /// <returns>The ordered items, or <see langword="null"/> when one of them needs the function.</returns>
    internal static JsValue[]? TryOrderByDifference(ICollection<JsValue> source, ParameterDifference difference)
    {
        var items = new JsValue[source.Count];
        source.CopyTo(items, 0);

        // No constraint check in here: with a limit there are at most Engine.MaxElementsWithoutCalls items.
        var keys = new double[items.Length];
        if (!(difference.Property is null ? TryReadNumbers(items, keys) : TryReadProperties(items, difference.Property, keys)))
        {
            return null;
        }

        var indices = new int[items.Length];
        for (var i = 0; i < indices.Length; i++)
        {
            indices[i] = i;
        }

        System.Array.Sort(keys, indices);
        if (difference.Descending)
        {
            System.Array.Reverse(keys);
            System.Array.Reverse(indices);
        }

        // The sort is not stable, so the items of each run of equal keys go back to their order. 0 equals -0 here.
        for (var start = 0; start < keys.Length;)
        {
            var end = start + 1;
            while (end < keys.Length && keys[end] == keys[start])
            {
                end++;
            }

            if (end - start > 1)
            {
                System.Array.Sort(indices, start, end - start);
            }

            start = end;
        }

        var ordered = new JsValue[items.Length];
        for (var i = 0; i < ordered.Length; i++)
        {
            ordered[i] = items[indices[i]];
        }

        return ordered;
    }

    private static bool TryReadNumbers(JsValue[] items, double[] keys)
    {
        for (var i = 0; i < items.Length; i++)
        {
            if (items[i] is not JsNumber number || double.IsNaN(number._value))
            {
                return false;
            }

            keys[i] = number._value;
        }

        return true;
    }

    /// <summary>
    /// Reads an own data property of each item. Only of a <see cref="JsObject"/>, which no host can derive from: every other
    /// object may answer a read in its own way.
    /// </summary>
    private static bool TryReadProperties(JsValue[] items, string property, double[] keys)
    {
        Key key = property;
        Shape? shape = null;
        var slot = 0;
        for (var i = 0; i < items.Length; i++)
        {
            if (items[i] is not JsObject item)
            {
                return false;
            }

            JsValue? value = null;
            if ((item._type & InternalTypes.ShapeMode) != InternalTypes.Empty)
            {
                if (!ReferenceEquals(item.ShapeOf, shape))
                {
                    shape = item.ShapeOf;
                    if (!shape.TryGetSlot(in key, out slot))
                    {
                        return false;
                    }
                }

                // a slot that is not computed yet holds no Number, so its factory does not run here
                value = item.GetSlot(slot);
            }
            else if (item._properties is { } properties
                     && properties.TryGetValue(key, out var descriptor)
                     && (descriptor._flags & (PropertyFlag.CustomJsValue | PropertyFlag.NonData)) == PropertyFlag.None)
            {
                value = descriptor._value;
            }

            if (value is not JsNumber number || double.IsNaN(number._value))
            {
                return false;
            }

            keys[i] = number._value;
        }

        return true;
    }

    /// <summary>
    /// Orders a sequence with the supplied comparer, stably, and terminating for any comparer at all.
    /// </summary>
    /// <remarks>
    /// Deliberately not <c>Enumerable.Order</c> or <c>Enumerable.OrderBy</c>, on any target framework. A
    /// JavaScript comparison function is free to be inconsistent -- <c>function (x, y) { return -1; }</c> is
    /// legal, and https://tc39.es/ecma262/#sec-sortcompare leaves the resulting order implementation-defined
    /// while still requiring the sort to finish -- and neither BCL sort finishes. .NET Framework's LINQ sorts
    /// with a plain quicksort that has neither a recursion-depth limit nor a fallback, so it spins forever.
    /// .NET Core's introsort detects the inconsistency and throws <see cref="ArgumentException"/>, which is not
    /// a <c>JavaScriptException</c>, so it escapes the script's own try/catch and the engine entry point.
    ///
    /// A merge sort is stable, always O(n log n), and terminates for any comparer whatsoever, which is the
    /// behaviour the three script-visible sorts need. Being unconditional, it is also what makes them produce
    /// one identical order on every target framework.
    /// </remarks>
    internal static T[] StableOrder<T>(this IEnumerable<T> source, IComparer<T>? comparer)
    {
        // Copy rather than sort in place; the sources here are live views over the array being sorted.
        var items = source.ToArray();
        if (items.Length > 1)
        {
            MergeSort(items, new T[items.Length], 0, items.Length, comparer ?? Comparer<T>.Default);
        }

        return items;
    }

    private static void MergeSort<T>(T[] items, T[] buffer, int start, int end, IComparer<T> comparer)
    {
        if (end - start <= 1)
        {
            return;
        }

        var middle = start + ((end - start) >> 1);
        MergeSort(items, buffer, start, middle, comparer);
        MergeSort(items, buffer, middle, end, comparer);

        if (comparer.Compare(items[middle - 1], items[middle]) <= 0)
        {
            // Already in order, so the merge would only copy the range back onto itself.
            return;
        }

        int left = start, right = middle, index = start;
        while (left < middle && right < end)
        {
            // Taking the left element on a tie is what makes the sort stable.
            buffer[index++] = comparer.Compare(items[left], items[right]) <= 0 ? items[left++] : items[right++];
        }

        while (left < middle)
        {
            buffer[index++] = items[left++];
        }

        while (right < end)
        {
            buffer[index++] = items[right++];
        }

        System.Array.Copy(buffer, start, items, start, end - start);
    }
}
