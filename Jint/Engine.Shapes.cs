using System.Runtime.CompilerServices;
using Jint.Native;
using Jint.Native.Object;

namespace Jint;

public partial class Engine
{
    // Per-prototype hidden-class state, keyed weakly so a prototype's shapes are released with it. The
    // table is only consulted on a cold path (an object-literal site building its shape for the first
    // time, a new prototype, or a host layout that has not been resolved against this engine yet),
    // because the resulting leaf shape is cached on the AST node / in the per-prototype layout memo.
    private ConditionalWeakTable<ObjectInstance, ShapeRoot>? _shapeRoots;

    // Bounds how many NEW transition nodes host-driven object construction (JsObject.Create /
    // JsObject.CreateFromEntries) may intern over this engine's lifetime. A transition tree is pinned by
    // its prototype, which for Object.prototype means the engine's lifetime, so a host that feeds
    // wildly varying key sets — document field names, user-defined columns — must not be able to grow
    // it without bound. Reused transitions (the whole point: identically laid-out items share a shape)
    // cost nothing, so only genuinely new layouts consume the budget. Once exhausted, host construction
    // keeps working but produces ordinary dictionary-mode objects.
    //
    // Note this is the ONLY bound on the layout path: JsObjectLayout caps a single layout at
    // Shape.MaxShapeProperties, but resolving a layout goes through Shape.AddRange (as object literals do)
    // and not through the guards of Shape.TryAdd. Shape.MaxTreeSize lists what bounds which add.
    internal const int HostShapeTransitionBudget = 16 * 1024;
    private int _hostShapeTransitions;

    // Bounds how many new shapes object literals, and the writes that start to fill {} (TryEnsureFirstShape), may intern
    // over this engine's lifetime: a host that evaluates one program text after the other must not grow the tree
    // without bound. Literals of plain data and literals with
    // functions have a budget of this size each, apart from that of the host, and a full tree does not refuse them, so
    // that the data of a program does not take the shapes of its factories. The other way round it can: the shapes of
    // literals count for Shape.MaxTreeSize, so literals that spend a whole budget on one prototype fill its tree, and
    // data that adds one property at a time gets no new shape there.
    internal const int LiteralShapeBudget = 16 * 1024;
    private int _plainLiteralShapes;
    private int _functionLiteralShapes;

    internal Shape GetEmptyShape(ObjectInstance prototype) => GetShapeRoot(prototype).Empty;

    private ShapeRoot GetShapeRoot(ObjectInstance prototype)
    {
        _shapeRoots ??= new ConditionalWeakTable<ObjectInstance, ShapeRoot>();
        return _shapeRoots.GetValue(prototype, static _ => new ShapeRoot());
    }

    /// <summary>
    /// True while host-driven construction may still intern new hidden-class transitions; see
    /// <see cref="HostShapeTransitionBudget"/>. Callers that grow a shape incrementally check this once
    /// per object and then charge each newly interned transition with
    /// <see cref="ChargeHostShapeTransition"/>; an object already under construction is allowed to
    /// finish shaped (the overshoot is bounded by <see cref="Shape.MaxShapeProperties"/>).
    /// </summary>
    internal bool HostShapeBudgetAvailable => _hostShapeTransitions < HostShapeTransitionBudget;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void ChargeHostShapeTransition() => _hostShapeTransitions++;

    /// <summary>
    /// The shape for an object literal whose names are <paramref name="keys"/>, or <c>null</c> when it does not exist and
    /// the <see cref="LiteralShapeBudget"/> of its kind is spent. The budget is checked once per layout, so the last one
    /// may exceed it by the names of one literal.
    /// </summary>
    internal Shape? TryGetLiteralShape(ObjectInstance prototype, Key[] keys, bool hasFunctions)
    {
        var root = GetEmptyShape(prototype);
        ref var spent = ref (hasFunctions ? ref _functionLiteralShapes : ref _plainLiteralShapes);
        if (spent >= LiteralShapeBudget)
        {
            return root.FindRange(keys);
        }

        var shape = root.AddRange(keys, out var created);
        spent += created;
        return shape;
    }

    /// <summary>
    /// Whether an object that a write with the fixed name <paramref name="name"/> starts to fill can have a shape. The
    /// name comes from the program text, as those of a literal do, so a new shape is charged to the same budget. It does
    /// not count for <see cref="Shape.MaxFanout"/>: a program has many such writes, and they would take the room that
    /// objects with names from data share. A full tree has no shapes for the next properties, so it gets no new one here.
    /// </summary>
    internal bool TryEnsureFirstShape(ObjectInstance prototype, Key name)
    {
        var root = GetEmptyShape(prototype);
        return root.TryGetChild(in name, out _)
               || root.TreeSize < Shape.MaxTreeSize && TryGetLiteralShape(prototype, [name], hasFunctions: false) is not null;
    }

    /// <summary>
    /// Resolves a host-declared <see cref="JsObjectLayout"/> to the interned leaf <see cref="Shape"/> for
    /// <paramref name="prototype"/> in this engine, memoizing the result so every later call with the same
    /// layout is two weak-table probes — the prototype's <see cref="ShapeRoot"/>, then that root's layout
    /// memo — and nothing else. Returns <c>null</c> when the layout is not memoized yet and the
    /// engine's host transition budget cannot cover it, in which case the caller builds an ordinary
    /// dictionary-mode object instead.
    /// <para>
    /// Resolution is necessarily per engine: the empty root shape is interned per (engine, prototype) and
    /// the whole transition tree hangs off it, so one process-shared layout maps to a different
    /// <see cref="Shape"/> in every engine that uses it.
    /// </para>
    /// </summary>
    internal Shape? TryGetLayoutShape(ObjectInstance prototype, JsObjectLayout layout)
    {
        var root = GetShapeRoot(prototype);
        if (root.TryGetLayoutShape(layout, out var memoized))
        {
            return memoized;
        }

        var count = layout.Count;
        if (_hostShapeTransitions + count > HostShapeTransitionBudget)
        {
            return null;
        }

        // Conservatively charge the whole layout rather than only the transitions the build actually
        // interns: a layout that shares a prefix with an existing one is over-charged, which only makes
        // the bound stricter, and it keeps the memo miss a single pass.
        _hostShapeTransitions += count;
        return root.GetOrBuildLayoutShape(layout);
    }

    /// <summary>
    /// The hidden-class state anchored to one prototype: its empty root shape (from which the whole
    /// transition tree grows) plus the memo of host layouts already resolved against that root.
    /// <para>
    /// Lifetime: this object is the value of a <see cref="ConditionalWeakTable{TKey,TValue}"/> keyed by the
    /// prototype, so a dropped prototype takes its root, its transition tree and its layout memo with it.
    /// The memo is itself weakly keyed by <see cref="JsObjectLayout"/>, so a dropped layout releases its
    /// entry; and a <see cref="Shape"/> references only its parent chain and its key strings — never a
    /// prototype, an engine or a layout — so a memo entry pins nothing beyond the layout it describes.
    /// </para>
    /// </summary>
    private sealed class ShapeRoot
    {
        internal readonly Shape Empty = new Shape();

        private ConditionalWeakTable<JsObjectLayout, Shape>? _layoutShapes;
        private ConditionalWeakTable<JsObjectLayout, Shape>.CreateValueCallback? _build;

        internal bool TryGetLayoutShape(JsObjectLayout layout, out Shape? shape)
        {
            var table = _layoutShapes;
            if (table is null)
            {
                shape = null;
                return false;
            }

            return table.TryGetValue(layout, out shape);
        }

        internal Shape GetOrBuildLayoutShape(JsObjectLayout layout)
        {
            var table = _layoutShapes ??= new ConditionalWeakTable<JsObjectLayout, Shape>();
            // Memoize the callback so the common (hit) path allocates nothing and the miss path allocates
            // one delegate per prototype rather than one per call.
            return table.GetValue(layout, _build ??= BuildLayoutShape);
        }

        private Shape BuildLayoutShape(JsObjectLayout layout)
        {
            return Empty.AddRange(layout.Keys, out _);
        }
    }
}
