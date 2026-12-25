using Jint.Native.Object;

namespace Jint.Browser.Dom;

/// <summary>
/// A native view of one node (<c>childNodes</c>, <c>children</c>, <c>attributes</c>, <c>classList</c>) that can
/// carry its own script wrapper, so the engine's wrapper table need not.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why it exists.</b> A view's wrapper is cached by the view's identity, and the view is kept per node, so a
/// page that reads one of these on most of the nodes it touches paid a
/// <see cref="System.Runtime.CompilerServices.ConditionalWeakTable{TKey,TValue}"/> entry for the view and another
/// for its wrapper. Each entry is a GC dependent handle, which every collection has to scan, and a page that
/// renders on every navigation creates and drops them in bulk.
/// </para>
/// <para>
/// <b>The slot is only used when the engine owns its nodes.</b> A wrapper holds the engine and its realm, so
/// <see cref="DomRealm.CanUseNodeHostSlots"/> gates it exactly as it gates <c>Node._browserWrapper</c>: a
/// standalone <see cref="DomBindings"/> keeps the wrapper in its own table, where a host-retained native node
/// can never keep a disposed engine alive through it. The <b>view</b> itself holds no engine and lives on the
/// node unconditionally (<see cref="DomNodeViews"/>). <see cref="DomRealm"/> is the only reader and writer, and
/// it checks that the wrapper belongs to its own engine before returning one, so a wrapper from another
/// engine is never handed back.
/// </para>
/// </remarks>
internal interface IDomWrapperSlot
{
    /// <summary>The wrapper an engine that owns this view's node stored, or null.</summary>
    ObjectInstance? Wrapper { get; set; }
}
