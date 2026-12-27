using System.Diagnostics.CodeAnalysis;
using System.Threading;
using Jint.Native;
using Jint.Native.Function;
using Jint.Native.Object;

namespace Jint.Runtime.Environments;

internal static class JintEnvironment
{
    internal static bool TryGetIdentifierEnvironmentWithBinding(
        Environment env,
        Environment.BindingName name,
        [NotNullWhen(true)] out Environment? record)
    {
        record = env;

        if (env._outerEnv is null)
        {
            return env.HasBinding(name);
        }

        while (record is not null)
        {
            // Skip the virtual HasBinding call on FunctionEnvironments that have no own bindings
            // (zero-arg, zero-var closures like `function () { ... }`). The body's identifier reads
            // resolve outward; the empty callee env contributes nothing.
            if (record is FunctionEnvironment fenv
                && fenv._slots is null
                && fenv._dictionary is null
                && record._outerEnv is not null)
            {
                record = record._outerEnv;
                continue;
            }

            if (record.HasBinding(name))
            {
                return true;
            }

            record = record._outerEnv;
        }

        return false;
    }

    internal static bool TryGetIdentifierEnvironmentWithBindingValue(
        Environment env,
        Environment.BindingName name,
        bool strict,
        [NotNullWhen(true)] out Environment? record,
        [NotNullWhen(true)] out JsValue? value)
    {
        record = env;
        value = default;

        if (env._outerEnv is null)
        {
            return ((GlobalEnvironment) env).TryGetBinding(name, strict, out value);
        }

        while (record is not null)
        {
            // See sibling method above; skip empty FunctionEnvironments outright.
            if (record is FunctionEnvironment fenv
                && fenv._slots is null
                && fenv._dictionary is null
                && record._outerEnv is not null)
            {
                record = record._outerEnv;
                continue;
            }

            if (record.TryGetBinding(name, strict, out value))
            {
                return true;
            }

            record = record._outerEnv;
        }

        return false;
    }

    /// <summary>
    /// <see cref="TryGetIdentifierEnvironmentWithBindingValue"/> for the <c>+=</c> lane's own read of its left operand,
    /// in the same shape, one virtual call per environment: a binding that owns its string is read without ending its
    /// ownership (<see cref="Environment.TryGetBindingForAppend"/>), so the lane may extend the string in place.
    /// <paramref name="canOwnStrings"/> says whether the environment found is one whose bindings can own a string: a
    /// function, block, catch or eval environment, never the global, a module or an object environment. The global
    /// environment is called directly rather than through the virtual.
    /// </summary>
    internal static bool TryGetIdentifierEnvironmentWithBindingValueForAppend(
        Environment env,
        Environment.BindingName name,
        bool strict,
        [NotNullWhen(true)] out Environment? record,
        out JsValue? value,
        out bool ownsString,
        out bool canOwnStrings)
    {
        record = env;

        if (env._outerEnv is null)
        {
            ownsString = false;
            canOwnStrings = false;
            return ((GlobalEnvironment) env).TryGetBinding(name, strict, out value);
        }

        while (record is not null)
        {
            // The global environment ends every walk from a running context, and never owns a string: a direct call
            // into its TryGetBinding, where the virtual TryGetBindingForAppend would make two. A type test rather than
            // an _outerEnv test, because the global's declarative record and a debugger scope have no outer either.
            if (record is GlobalEnvironment global)
            {
                ownsString = false;
                canOwnStrings = false;
                return global.TryGetBinding(name, strict, out value);
            }

            // See TryGetIdentifierEnvironmentWithBinding; skip empty FunctionEnvironments outright.
            if (record is FunctionEnvironment fenv
                && fenv._slots is null
                && fenv._dictionary is null
                && record._outerEnv is not null)
            {
                record = record._outerEnv;
                continue;
            }

            if (record.TryGetBindingForAppend(name, strict, out value, out ownsString, out canOwnStrings))
            {
                return true;
            }

            record = record._outerEnv;
        }

        value = default;
        ownsString = false;
        canOwnStrings = false;
        return false;
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-newdeclarativeenvironment
    /// </summary>
    internal static DeclarativeEnvironment NewDeclarativeEnvironment(Engine engine, Environment? outer, bool catchEnvironment = false)
    {
        return new DeclarativeEnvironment(engine, catchEnvironment)
        {
            _outerEnv = outer
        };
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-newfunctionenvironment
    /// </summary>
    internal static FunctionEnvironment NewFunctionEnvironment(Engine engine, Function f, JsValue newTarget, Interpreter.JintFunctionDefinition.State state)
    {

        // Direct-recursive functions use a small bounded pool so each simultaneously live frame rents a
        // distinct env (with its fixed-slot array attached) instead of allocating per call. The single
        // cached env below cannot serve recursion — only the topmost frame would ever be reusable.
        if (state is { EnvironmentMayEscape: false, IsDirectRecursive: true })
        {
            return NewRecursiveFunctionEnvironment(engine, f, newTarget, state);
        }

        FunctionEnvironment env;

        // Reuse the cached FunctionEnvironment when the function's bindings cannot escape the call
        // (no closure capture, not a generator/async). Re-bind to the new function/target/outer env
        // and reset transient state. Slot storage is handled below. The env cache lives on the function
        // instance (per-engine by construction), not on the shared State, so a prepared script reused
        // across engines never keeps a foreign engine alive (issue #2560) — which also makes the old
        // engine-identity check and Interlocked handshake unnecessary on the env side.
        //
        // Important invariant for downstream callers: any env that an inner closure could resolve
        // bindings from (i.e. a closure-target env) must not be pool-eligible — JintIdentifierExpression's
        // slot-binding cache caches resolve-env references and trusts that they remain stable for
        // the lifetime of the function instance that captured them. If the EnvironmentMayEscape gate
        // is widened beyond closure-targets, that cache must be revisited.
        // f with a non-null State is always a ScriptFunction (the only caller is
        // Function.PrepareForOrdinaryCall, invoked from ScriptFunction's call/construct paths).
        // Only plain calls (newTarget undefined) rent: the construct path never returns its env to the
        // cache, so renting there would just drain it and starve the next call's reuse.
        if (state is { EnvironmentMayEscape: false, IsDirectRecursive: false }
            && newTarget.IsUndefined())
        {
            if ((ScriptFunction) f is { _envReuse: { } envReuse } scriptFunction)
            {
                scriptFunction._envReuse = null;
                env = (FunctionEnvironment) envReuse;
                env.Reset(f, newTarget, f._environment);

                if (env._slots is not null)
                {
                    // Parked by the second or a later call of this instance, with its cleared slot array still
                    // attached. Same function, so the slot names and the length already match.
                    return env;
                }

                // The second call: it takes an array below and keeps it. Not in debug mode, where the debugger lists
                // the environments a paused closure can reach and would show a parked one's names without values.
                env._keepsSlots = !engine._isDebugMode;
            }
            else if (f._functionDefinition!.IsDynamic
                && Interlocked.Exchange(ref state._dynamicCachedEnv, null) is { } dynamicEnv
                && ReferenceEquals(dynamicEnv._engine, engine))
            {
                // one-shot Function-constructor instances share a definition-level environment;
                // see State._dynamicCachedEnv for why this is exempt from the no-envs-on-State rule
                env = dynamicEnv;
                env.Reset(f, newTarget, f._environment);
            }
            else
            {
                env = new FunctionEnvironment(engine, f, newTarget)
                {
                    _outerEnv = f._environment,
                };
            }
        }
        else
        {
            env = new FunctionEnvironment(engine, f, newTarget)
            {
                _outerEnv = f._environment,
            };
        }

        if (state is { UseFixedSlots: true })
        {
            env._slotNames = state.SlotNames;
            // Try to reuse the slots that the first call of an instance sharing this State returned
            // (cleared arrays hold no engine references, so cross-engine sharing is safe; thread-safe).
            // Direct-recursive functions never reach here (handled by NewRecursiveFunctionEnvironment), and
            // neither does an instance that already keeps an array of its own.
            var cached = Interlocked.Exchange(ref state._cachedSlots, null);
            env._slots = cached ?? new Binding[state.SlotNames!.Length];
        }

        return env;
    }

    private static FunctionEnvironment NewRecursiveFunctionEnvironment(
        Engine engine,
        Function f,
        JsValue newTarget,
        Interpreter.JintFunctionDefinition.State state)
    {
        // Only plain calls rent — see the sibling comment in NewFunctionEnvironment (construct never returns).
        var pooled = newTarget.IsUndefined()
            ? ((RecursiveEnvPool?) ((ScriptFunction) f)._envReuse)?.TryRent()
            : null;
        if (pooled is not null)
        {
            // The env still carries its cleared fixed-slot Binding[] (and dictionary capacity) from when
            // it was pooled; Reset re-binds this/newTarget/outer and clears the dictionary in place. Same
            // function means the slot names and slot-array length already match.
            pooled.Reset(f, newTarget, f._environment);
            return pooled;
        }

        // Pool empty.
        var env = new FunctionEnvironment(engine, f, newTarget)
        {
            _outerEnv = f._environment,
        };

        if (state.UseFixedSlots)
        {
            env._slotNames = state.SlotNames;
            env._slots = new Binding[state.SlotNames!.Length];
        }

        return env;
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-newglobalenvironment
    /// </summary>
    internal static GlobalEnvironment NewGlobalEnvironment(Engine engine, ObjectInstance objectInstance, JsValue thisValue)
    {
        return new GlobalEnvironment(engine, objectInstance)
        {
            _outerEnv = null
        };
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-newobjectenvironment
    /// </summary>
    internal static ObjectEnvironment NewObjectEnvironment(Engine engine, ObjectInstance objectInstance, Environment outer, bool provideThis, bool withEnvironment = false)
    {
        if (withEnvironment)
        {
            // Any with-environment, not only a `with` statement's: an HTML event handler content attribute's
            // scope is built from them too, and its bare-name calls must take the with object as `this`.
            engine._hasWithEnvironment = true;
        }

        return new ObjectEnvironment(engine, objectInstance, provideThis, withEnvironment)
        {
            _outerEnv = outer
        };
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-newprivateenvironment
    /// </summary>
    internal static PrivateEnvironment NewPrivateEnvironment(Engine engine, PrivateEnvironment? outerPriv)
    {
        return new PrivateEnvironment(outerPriv);
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-newmoduleenvironment
    /// </summary>
    internal static ModuleEnvironment NewModuleEnvironment(Engine engine, Environment outer)
    {
        return new ModuleEnvironment(engine)
        {
            _outerEnv = outer
        };
    }
}
