using System.Runtime.CompilerServices;
using Jint.HtmlParser;
using Jint.Native.Object;

namespace Jint.Browser.Dom.Collections;

/// <summary>A NodeList view over native identities. Its wrapper family is shared by live and static lists.</summary>
internal abstract class DomNodeList
{
    internal abstract int Length { get; }
    internal abstract Node this[int index] { get; }
    internal virtual int ReadLength(Action<int>? checkpoint, CancellationToken token) => Length;
    internal virtual Node? ReadItem(uint index, Action<int>? checkpoint, CancellationToken token)
        => index >= (uint) ReadLength(checkpoint, token) ? null : this[(int) index];
}

/// <summary>DOM §4.2.10's live child-node collection, associated with its actual node identity.</summary>
/// <remarks>
/// A node's list lives in that node's <see cref="DomNodeViews"/> and its cursor in the node's native rare data,
/// so neither is a table entry. Only an <see cref="Attr"/>, which is not a native node and has no rare data to
/// hang it on, keeps the table; its list is empty and read once in a blue moon.
/// </remarks>
internal sealed class DomChildNodeList : DomNodeList, IDomWrapperSlot
{
    private static readonly ConditionalWeakTable<object, DomChildNodeList> Lists = new();
    private readonly Node? _parent;
    private readonly ChildNodeCursor? _cursor;
    private ObjectInstance? _wrapper;

    private DomChildNodeList(object owner)
    {
        _parent = owner as Node;
        if (_parent is not null) _cursor = ChildNodeCursor.Of(_parent);
    }

    ObjectInstance? IDomWrapperSlot.Wrapper { get => _wrapper; set => _wrapper = value; }

    internal static DomChildNodeList Of(object owner)
        => owner is Node node
            ? DomNodeViews.Of(node).ChildNodes ??= new DomChildNodeList(node)
            : Lists.GetValue(owner, static value => new DomChildNodeList(value));

    internal override int Length => _parent?.ChildCount ?? 0;

    internal override Node this[int index]
        => ReadItem(unchecked((uint) index), null, default) ?? throw new ArgumentOutOfRangeException(nameof(index));

    internal override Node? ReadItem(uint index, Action<int>? checkpoint, CancellationToken token)
    {
        if (_parent is not null) return _cursor!.ReadItem(_parent, index, checkpoint, token);
        new DomReadWork(checkpoint, token).Check();
        return null;
    }
}
