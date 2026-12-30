using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace Jint.Runtime.Environments;

/// <summary>
/// Where a read or write site finds a slot-stored binding: the slot layout of the environment that holds it, the index
/// of the slot, and, when that is not the current environment, the <see cref="ScopePath"/> that leads there. Shared by
/// the identifier read and by every lane that reads or writes a slot without a <see cref="Reference"/>.
/// </summary>
/// <remarks>
/// <para>
/// The layout is the key, not an environment. Every call of a function, and every fresh iteration of a loop, makes an
/// environment with the same <see cref="Environment._slotNames"/> array, so a site that found its binding once finds it
/// in all of them. It remembers the environment too, only to be faster when the same activation comes back, for example
/// in a loop (<see cref="IsCurrent"/>). A hit cannot be a wrong one:
/// </para>
/// <list type="bullet">
/// <item>The index of a name is its position in the array, which nothing writes after it is built, and an environment's
/// slots are made from the same list. So two environments with one array have the same names in the same slots.</item>
/// <item>The environment is always one of the current scope chain: a remembered one counts only when it is the current
/// environment itself, or when the path has just found it on the chain. So it belongs to the running engine and to the
/// running activation.</item>
/// <item>The current environment is the innermost one, so nothing can shadow a name it holds. A name that a direct eval
/// or Annex B adds to it goes beside its slots, and a slot is always looked at first. What lies between the reader and
/// an outer environment is what <see cref="ScopePath"/> proves.</item>
/// </list>
/// <para>
/// The cache only says where the slot is. Whether the binding is initialized, mutable or a number is read from the slot
/// each time, so the temporal dead zone and the errors for a constant stay the business of the caller.
/// </para>
/// <para>
/// One site can run under different chains: a function body that several closures share, or one eval source that a
/// block with a shadowing declaration also evaluates. When neither the layout nor the path fits, the site resolves again
/// against the current chain. A site whose binding turns out not to be in a slot (a global, a binding in a dictionary or
/// of a <c>with</c> object) stops trying, so that it does not walk the chain on every evaluation.
/// </para>
/// <para>
/// What a script declares with <c>let</c>, <c>const</c> or <c>class</c> has a slot too, in a
/// <see cref="GlobalLexicalSegment"/>. The segment is not on the chain, the global environment is, so the path compares
/// the one and hands out the other. This also holds for a site that runs in the global environment itself, which
/// therefore uses a path where a site in a function uses <see cref="IsCurrent"/>.
/// </para>
/// <para>
/// Such a name is out of reach for a site inside a <c>with</c> statement. The place of a site in the source decides that,
/// so the site does not try again: it has no location, and each read is one walk of the chain
/// (<see cref="IsGlobalOutOfReach"/>).
/// </para>
/// </remarks>
internal struct SlotLocationCache
{
    // An environment with this layout holds the binding at _slotIndex. Null until the site has found a slot.
    private Key[]? _layout;

    // The environment of that layout which was the current one when the site last found its slot there, or null.
    // It keeps that activation and its values alive until the site finds its slot in a later one or resolves its name again.
    private DeclarativeEnvironment? _current;

    // How to reach an environment of that layout which is not the current one. Null while the site needed none.
    private ScopePath? _path;
    private int _slotIndex;
    private bool _disabled;
    private bool _isGlobalOutOfReach;

    /// <summary>
    /// Whether the site has found its binding in a slot before. A caller with another lane for bindings that have no
    /// slot asks this first, so that such a binding costs it one test.
    /// </summary>
    internal readonly bool HasLocation => _layout is not null;

    /// <summary>
    /// Whether the site has found its name in the global environment through the object of a <c>with</c> statement, which no
    /// <see cref="ScopePath"/> passes. Remembering where the global environment has the name cannot help such a site.
    /// </summary>
    internal readonly bool IsGlobalOutOfReach => _isGlobalOutOfReach;

    /// <summary>
    /// The slot of the binding in the environment that <see cref="FindPinned"/>, <see cref="Follow"/> or
    /// <see cref="TryResolve"/> has just returned.
    /// </summary>
    internal readonly int SlotIndex => _slotIndex;

    /// <summary>
    /// Resolves the slot location for <paramref name="name"/> against the current lexical environment, using and
    /// maintaining the cache. Returns false when the binding has no slot, or when only the full, materialized path may
    /// look for it.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryResolve(
        Engine engine,
        Environment env,
        Environment.BindingName name,
        out DeclarativeEnvironment slotEnv,
        out int slotIndex)
    {
        if (IsCurrent(env))
        {
            slotEnv = _current!;
            slotIndex = _slotIndex;
            return true;
        }

        DeclarativeEnvironment? holder;
        if (_layout is not null)
        {
            // Out of line only when neither the current environment nor the remembered chain has the binding. A closure
            // that reads an outer variable does so in every statement, so the remembered chain is worth its place here.
            holder = FindElsewhere(engine, env);
            if (holder is not null)
            {
                slotEnv = holder;
                slotIndex = _slotIndex;
                return true;
            }
        }
        else if (_disabled)
        {
            // Lanes ask again on every evaluation, so a site that can never have a slot must not pay a call.
            slotEnv = null!;
            slotIndex = -1;
            return false;
        }

        // The answer comes back as a value and not through the out parameters: a local whose address is passed to a call
        // stays on the stack in the lane this inlines into, on the hit path too.
        holder = ResolveOutOfLine(engine, env, name);
        slotEnv = holder!;
        slotIndex = _slotIndex;
        return holder is not null;
    }

    /// <summary>
    /// The environment that holds the binding when that is <paramref name="env"/> or the end of the chain remembered
    /// last, else null. Only for a site that <see cref="HasLocation"/>.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal DeclarativeEnvironment? FindPinned(Engine engine, Environment env)
    {
        if (IsCurrent(env))
        {
            return _current;
        }

        return FindElsewhere(engine, env);
    }

    /// <summary>
    /// Whether <paramref name="env"/> is the environment in which the site found its slot the last time: one load and one
    /// compare for a site that runs again in the same activation.
    /// </summary>
    /// <remarks>
    /// Branch on the answer, and then read the slot through <see cref="_current"/> and not through <paramref name="env"/>,
    /// which is the same object. The processor predicts the branch, so it reads the slot while the current environment is
    /// still being loaded through the execution context. Read through <paramref name="env"/>, the slot and everything
    /// computed from it wait for those loads, which made a loop over <c>if (i % 2 == 0)</c> 12% slower. A conditional
    /// expression that selects one of the two waits as well, because the JIT may compile it without a branch.
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private readonly bool IsCurrent(Environment env) => ReferenceEquals(env, _current);

    /// <summary>
    /// The part of <see cref="FindPinned"/> for a site that did not run in <paramref name="env"/> the last time.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private DeclarativeEnvironment? FindElsewhere(Engine engine, Environment env)
    {
        var path = _path;
        if (path is not null && path.IsPinned(engine, env))
        {
            return Unsafe.As<DeclarativeEnvironment>(path.Holder);
        }

        if (ReferenceEquals(env._slotNames, _layout))
        {
            // A new activation. Only a declarative environment has slots.
            var current = Unsafe.As<DeclarativeEnvironment>(env);
            _current = current;
            return current;
        }

        return null;
    }

    /// <summary>
    /// The environment that holds the binding at the end of a chain with the layouts of the remembered one, else null.
    /// Remembers the chain, so that <see cref="FindPinned"/> answers for the rest of the activation.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal readonly DeclarativeEnvironment? Follow(Engine engine, Environment env)
    {
        // A path of this cache leads to an environment with slots, and only a declarative environment has those.
        return Unsafe.As<DeclarativeEnvironment?>(_path?.Follow(engine, env));
    }

    /// <summary>
    /// Remembers that resolving the site's name from <paramref name="env"/> found it in <paramref name="holder"/> at
    /// <paramref name="slotIndex"/>, with no environment in between that owns it.
    /// </summary>
    internal void Remember(Engine engine, Environment env, DeclarativeEnvironment holder, int slotIndex)
        => Remember(engine, env, holder, holder, slotIndex);

    /// <summary>
    /// <see cref="Remember(Engine, Environment, DeclarativeEnvironment, int)"/> for a name that a script has declared in
    /// <paramref name="global"/>, which has it in <paramref name="segment"/>.
    /// </summary>
    internal void Remember(Engine engine, Environment env, GlobalEnvironment global, GlobalLexicalSegment segment, int slotIndex)
        => Remember(engine, env, end: global, segment, slotIndex);

    private void Remember(Engine engine, Environment env, Environment end, DeclarativeEnvironment holder, int slotIndex)
    {
        Debug.Assert(holder._slotNames is not null && (uint) slotIndex < (uint) holder._slotNames.Length);

        var layout = holder._slotNames;
        if (!ReferenceEquals(env, end))
        {
            if (!ScopePath.TryRemember(ref _path, engine, env, end, holder))
            {
                if (!ReferenceEquals(end, holder))
                {
                    GiveUpOnGlobal();
                    return;
                }

                if (!ReferenceEquals(_layout, layout))
                {
                    _path = null;
                }
            }

            _current = null;
        }
        else if (!ReferenceEquals(end, holder))
        {
            _path = Unsafe.As<GlobalLexicalSegment>(holder).PathInGlobalCode(Unsafe.As<GlobalEnvironment>(end));
            _current = null;
        }
        else
        {
            if (!ReferenceEquals(_layout, layout))
            {
                // The index is that of the new layout, so a path that ends at the old one must not be followed again.
                _path = null;
            }

            _current = holder;
        }

        _layout = layout;
        _slotIndex = slotIndex;
    }

    /// <summary>
    /// Leaves the site without a location, so that neither a read nor a lane looks for a slot before it walks the chain. One
    /// eval source can run inside a <c>with</c> statement and elsewhere: a site of it does not come back to the global
    /// environment, but it can still find a local of a function later, and remembers that.
    /// </summary>
    private void GiveUpOnGlobal()
    {
        _layout = null;
        _path = null;
        _current = null;
        _disabled = true;
        _isGlobalOutOfReach = true;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private DeclarativeEnvironment? ResolveOutOfLine(Engine engine, Environment env, Environment.BindingName name)
    {
        if (Follow(engine, env) is { } holder)
        {
            return holder;
        }

        return _disabled ? null : ResolveAndRemember(engine, env, name);
    }

    private DeclarativeEnvironment? ResolveAndRemember(Engine engine, Environment env, Environment.BindingName name)
    {
        // Ask only declarative environments, and the global one for what scripts have declared: that is pure (a slot scan
        // and a dictionary probe). Asking an object environment can be observed (proxy traps, Symbol.unscopables
        // getters), its object may shadow the name at any time, and a property of the global object never has a slot. So a
        // site that reaches one of those before its binding can never use this cache.
        for (var record = env; record is not null; record = record._outerEnv)
        {
            if (record is not DeclarativeEnvironment declarative)
            {
                if (record is GlobalEnvironment global && global._declarativeRecord.TryFind(name.Key, out var segment, out var slot))
                {
                    Remember(engine, env, global, segment, slot);
                    return _isGlobalOutOfReach ? null : segment;
                }

                break;
            }

            if (declarative.HasBinding(name.Key))
            {
                var index = declarative.FindSlotIndex(name.Key);
                if (index >= 0)
                {
                    Remember(engine, env, declarative, index);
                    return declarative;
                }

                // stored in the dictionary
                break;
            }
        }

        _disabled = true;
        return null;
    }
}
