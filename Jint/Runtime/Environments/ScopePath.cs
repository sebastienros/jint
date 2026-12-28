using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace Jint.Runtime.Environments;

/// <summary>
/// The way from a read site to the environment a name was found in, when that is not the current one: the
/// environments passed, none of which owns the name, and the one at the end. A later chain is recognised in two ways.
/// <see cref="IsPinned"/> compares it with the remembered environments themselves, which costs a few reference
/// compares and inlines into the read. <see cref="Follow"/> compares <em>layouts</em>, so a fresh activation of the same
/// functions, whose environments are all new, still follows the path. It then remembers those environments, and the
/// rest of the activation is recognised by identity again.
/// </summary>
/// <remarks>
/// <para>
/// What makes a layout enough: the set of names of an environment is a function of its layout. A slot-backed
/// environment's layout is its <see cref="Environment._slotNames"/> array, which the function definition, block, loop,
/// catch clause or eval source that creates the environment owns, shares between all of them, and never writes after
/// building it. The layout of a function environment without slots is its function's definition, whose
/// FunctionDeclarationInstantiation (https://tc39.es/ecma262/#sec-functiondeclarationinstantiation) binds the same
/// names every time. A scope that needs more names, such as a loop that takes over the names of its body block, gets an
/// array of its own, so a layout is never extended in place.
/// </para>
/// <para>
/// An environment can gain a name later, for example from a sloppy direct eval. Such a name enters through
/// <see cref="DeclarativeEnvironment.AddBinding"/> and nowhere else, which keeps both comparisons true. It marks the
/// environment, so that it no longer counts as having its layout. And when a path has passed the environment, which the
/// path notes on it (<see cref="DeclarativeEnvironment._isOnScopePath"/>), it raises
/// <see cref="Engine._envBindingInjectionEpoch"/>, which ends every path. Deletions only take names away, so what a path
/// says about the environments it passes stays true.
/// </para>
/// <para>
/// An environment without a layout, such as the one of a <c>switch</c>, is recognised by identity alone. An object
/// environment (<c>with</c>) is never on a path: its names can change at any time, and asking for one can run a proxy
/// trap. Identity is compared for every link and not only for the first one, because a pooled environment is attached
/// under another outer one when it is used again.
/// </para>
/// <para>
/// The end is either a slot-backed environment, recognised by its layout, or the global environment, which has none and
/// is recognised by identity. What a script declares with <c>let</c>, <c>const</c> or <c>class</c> is not in the global
/// environment itself but in a <see cref="GlobalLexicalSegment"/> of it, so the environment that holds the name
/// (<see cref="Holder"/>) is remembered beside the end. Such a name stays where it is: it cannot be deleted, and nothing
/// can come before it in the global environment. Only a restored snapshot takes it away, which ends every path.
/// </para>
/// <para>
/// A path has as many links as there are scopes between, however many. Three are fields, because chains are one to three
/// deep in most code and <see cref="IsPinned"/> compares those inline. Code that a bundler has nested goes deeper: the
/// further links are in an array that only the path of such a site has.
/// </para>
/// <para>
/// A path belongs to one read site of one engine, which updates it in place, so a site allocates one at most. The
/// exception is a site that runs in the global environment itself, as the statements of a script do. It passes nothing,
/// so its path has no links and no end, and is the same for all sites that find their name in one segment: they share it
/// (<see cref="GlobalLexicalSegment.PathInGlobalCode"/>), and it is not updated for any of them. Like the environments
/// it names, a path is only used on the thread that runs the engine.
/// </para>
/// </remarks>
internal sealed class ScopePath
{
    private Environment _start;
    private Environment? _next1;
    private Environment? _next2;
    private Environment? _next3;

    // The links after _next3, up to the first null.
    private Environment?[]? _further;

    // Null for the path of a site in the global environment itself: that has no outer environment, so the comparison of
    // IsPinned holds for it as it is.
    private Environment? _end;
    private Environment _holder;
    private int _injectionEpoch;

    private ScopePath(Environment start, Environment? end, Environment holder)
    {
        _start = start;
        _end = end;
        _holder = holder;
    }

    /// <summary>
    /// The environment that holds the name on the chain that was remembered last: the one at its end, or a
    /// <see cref="GlobalLexicalSegment"/> of the global environment at its end.
    /// </summary>
    internal Environment Holder => _holder;

    /// <summary>
    /// The path of a site that runs in <paramref name="global"/> itself and finds its name in <paramref name="segment"/>.
    /// </summary>
    internal static ScopePath ForGlobalCode(GlobalEnvironment global, GlobalLexicalSegment segment)
    {
        Debug.Assert(global._outerEnv is null);
        return new ScopePath(global, end: null, segment) { _injectionEpoch = global._engine._envBindingInjectionEpoch };
    }

    /// <summary>
    /// Makes the path of <see cref="ForGlobalCode"/> count again after <see cref="Engine._envBindingInjectionEpoch"/> has
    /// ended every path. The caller has just found the name in the same segment again.
    /// </summary>
    internal void RenewForGlobalCode(Engine engine)
    {
        Debug.Assert(_end is null, "a path with links has to be remembered again");
        _injectionEpoch = engine._envBindingInjectionEpoch;
    }

    /// <summary>
    /// Remembers the chain from <paramref name="start"/> to <paramref name="end"/> in <paramref name="path"/>, which is
    /// created when the site has none of its own. The caller has just resolved the name from <paramref name="start"/> and
    /// found it in <paramref name="end"/>, so no environment in between owns it; <paramref name="holder"/> is
    /// <paramref name="end"/> or the segment of it that has the name. Returns false, and leaves the path as it is, when
    /// the chain passes an object environment.
    /// </summary>
    internal static bool TryRemember(ref ScopePath? path, Engine engine, Environment start, Environment end, Environment holder)
    {
        Environment? next1 = null, next2 = null, next3 = null;
        var further = 0;
        var current = start;
        for (var hops = 1; ; hops++)
        {
            if (current is ObjectEnvironment || current._outerEnv is not { } outer)
            {
                return false;
            }

            if (ReferenceEquals(outer, end))
            {
                break;
            }

            switch (hops)
            {
                case 1: next1 = outer; break;
                case 2: next2 = outer; break;
                case 3: next3 = outer; break;
                default: further++; break;
            }

            current = outer;
        }

        if (path is null || path._end is null)
        {
            // a path without an end is shared with other sites
            path = new ScopePath(start, end, holder);
        }

        path._start = start;
        path._next1 = next1;
        path._next2 = next2;
        path._next3 = next3;
        path._end = end;
        path._holder = holder;
        path._injectionEpoch = engine._envBindingInjectionEpoch;
        path.NotePassedEnvironments();
        if (further > 0 || path._further is not null)
        {
            path.RememberFurther(further);
        }

        return true;
    }

    /// <summary>
    /// Remembers the <paramref name="count"/> environments after the third link. An array that is long enough is used again,
    /// because the code of one eval source runs at different depths.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private void RememberFurther(int count)
    {
        var further = _further;
        if (further is null || further.Length < count)
        {
            _further = further = new Environment?[count];
        }

        var current = _next3;
        for (var i = 0; i < count; i++)
        {
            current = current!._outerEnv!;
            further[i] = current;
            Unsafe.As<DeclarativeEnvironment>(current)._isOnScopePath = true;
        }

        System.Array.Clear(further, count, further.Length - count);
    }

    /// <summary>
    /// Tells the environments between the site and the end that a path now relies on the names they do not have. Those after
    /// the third link are told where they are remembered.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void NotePassedEnvironments()
    {
        // An environment that is not an object environment and has an outer one is declarative.
        Unsafe.As<DeclarativeEnvironment>(_start)._isOnScopePath = true;
        if (_next1 is not null)
        {
            Unsafe.As<DeclarativeEnvironment>(_next1)._isOnScopePath = true;
            if (_next2 is not null)
            {
                Unsafe.As<DeclarativeEnvironment>(_next2)._isOnScopePath = true;
                if (_next3 is not null)
                {
                    Unsafe.As<DeclarativeEnvironment>(_next3)._isOnScopePath = true;
                }
            }
        }
    }

    /// <summary>
    /// Whether <paramref name="env"/> is the start of the remembered chain and every link of it is still in place, so that
    /// <see cref="Holder"/> holds the name. Answers for up to three scopes; a longer chain goes to <see cref="Follow"/>.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool IsPinned(Engine engine, Environment env)
    {
        if (!ReferenceEquals(env, _start) || engine._envBindingInjectionEpoch != _injectionEpoch)
        {
            return false;
        }

        // One remembered link per hop, compared with the current pointers. A null link means that the end comes next.
        var next = env._outerEnv;

        var next1 = _next1;
        if (next1 is null)
        {
            return ReferenceEquals(next, _end);
        }

        if (!ReferenceEquals(next, next1))
        {
            return false;
        }

        var next2 = _next2;
        if (next2 is null)
        {
            return ReferenceEquals(next1._outerEnv, _end);
        }

        // with a third link, the environment after the second one is that link and not the end
        return ReferenceEquals(next1._outerEnv, next2) && ReferenceEquals(next2._outerEnv, _end);
    }

    /// <summary>
    /// The environment that holds the name on the chain from <paramref name="env"/>, or null when that chain does not have
    /// the layouts of the remembered one. A chain that has them is remembered in its place.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal Environment? Follow(Engine engine, Environment env)
    {
        if (engine._envBindingInjectionEpoch != _injectionEpoch || !HasNamesOf(env, _start))
        {
            return null;
        }

        Environment? next1 = null, next2 = null, next3 = null;
        var current = env._outerEnv;
        if (_next1 is not null)
        {
            next1 = current;
            if (next1 is null || !HasNamesOf(next1, _next1))
            {
                return null;
            }

            current = next1._outerEnv;
            if (_next2 is not null)
            {
                next2 = current;
                if (next2 is null || !HasNamesOf(next2, _next2))
                {
                    return null;
                }

                current = next2._outerEnv;
                if (_next3 is not null)
                {
                    next3 = current;
                    if (next3 is null || !HasNamesOf(next3, _next3))
                    {
                        return null;
                    }

                    current = next3._outerEnv;
                    if (_further is not null)
                    {
                        current = FollowFurther(current);
                    }
                }
            }
        }

        if (current is null)
        {
            return null;
        }

        if (!ReferenceEquals(current, _end))
        {
            // The end holds the name in a slot, so a name injected beside its slots does not matter here.
            if (current._slotNames is not { } layout || !ReferenceEquals(layout, _end?._slotNames))
            {
                return null;
            }

            _end = current;
            _holder = current;
        }

        if (next3 is not null
            && ReferenceEquals(next3, _next3)
            && ReferenceEquals(next2, _next2)
            && ReferenceEquals(next1, _next1)
            && ReferenceEquals(env, _start))
        {
            // the same activation again, which IsPinned does not recognise at this length
            return _holder;
        }

        _start = env;
        if (next1 is not null)
        {
            _next1 = next1;
            _next2 = next2;
            _next3 = next3;
        }

        NotePassedEnvironments();
        return _holder;
    }

    /// <summary>
    /// The environment after the links that follow the third one, or null when the chain from <paramref name="current"/> does
    /// not have their layouts.
    /// </summary>
    /// <remarks>
    /// A link moves to the new environment as soon as that one is recognised, also when a later one is not: what a link says
    /// is that an environment lacks the name, and that is true for each on its own.
    /// </remarks>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private Environment? FollowFurther(Environment? current)
    {
        var further = _further!;
        for (var i = 0; i < further.Length && further[i] is { } link; i++)
        {
            if (!ReferenceEquals(current, link))
            {
                if (current is null || !HasNamesOf(current, link))
                {
                    return null;
                }

                further[i] = current;
                Unsafe.As<DeclarativeEnvironment>(current)._isOnScopePath = true;
            }

            current = current._outerEnv;
        }

        return current;
    }

    /// <summary>
    /// Whether <paramref name="current"/> has no name that <paramref name="remembered"/>, which does not own the site's
    /// name, lacked when it was remembered: it is the same environment, or an unmarked one of the same layout.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool HasNamesOf(Environment current, Environment remembered)
    {
        if (ReferenceEquals(current, remembered))
        {
            return true;
        }

        if (current._slotNames is { } layout)
        {
            // only a declarative environment has slots
            return ReferenceEquals(layout, remembered._slotNames)
                   && !Unsafe.As<DeclarativeEnvironment>(current)._hasInjectedBindings;
        }

        return IsSameFunctionWithoutSlots(current, remembered);
    }

    private static bool IsSameFunctionWithoutSlots(Environment current, Environment remembered)
    {
        return current is FunctionEnvironment { _hasInjectedBindings: false } function
               && remembered is FunctionEnvironment rememberedFunction
               && function._functionObject._functionDefinition is { } definition
               && ReferenceEquals(definition, rememberedFunction._functionObject._functionDefinition);
    }
}
