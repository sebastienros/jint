using System.Runtime.CompilerServices;
using Jint.Collections;
using Jint.Native.AsyncFunction;
using Jint.Native.AsyncGenerator;
using Jint.Native.Function;
using Jint.Native.Generator;

namespace Jint.Runtime.Environments;

internal readonly struct ExecutionContext : IRefStackElement
{
    internal ExecutionContext(
        IScriptOrModule? scriptOrModule,
        Environment lexicalEnvironment,
        Environment variableEnvironment,
        PrivateEnvironment? privateEnvironment,
        Realm realm,
        GeneratorInstance? generator = null,
        Function? function = null,
        ParserOptions? parserOptions = null,
        AsyncFunctionInstance? asyncFunction = null,
        AsyncGeneratorInstance? asyncGenerator = null,
        bool strict = false,
        int calls = 0)
    {
        ScriptOrModule = scriptOrModule;
        LexicalEnvironment = lexicalEnvironment;
        VariableEnvironment = variableEnvironment;
        PrivateEnvironment = privateEnvironment;
        Realm = realm;
        Function = function;
        Generator = generator;
        ParserOptions = parserOptions;
        AsyncFunction = asyncFunction;
        AsyncGenerator = asyncGenerator;
        Strict = strict;
        Calls = calls;
    }

    public readonly IScriptOrModule? ScriptOrModule;
    public readonly Environment LexicalEnvironment;
    public readonly Environment VariableEnvironment;
    public readonly PrivateEnvironment? PrivateEnvironment;
    public readonly Realm Realm;
    public readonly Function? Function;
    public readonly GeneratorInstance? Generator;
    public readonly ParserOptions? ParserOptions;
    public readonly AsyncFunctionInstance? AsyncFunction;
    public readonly AsyncGeneratorInstance? AsyncGenerator;

    /// <summary>
    /// Whether the code running in this execution context is strict-mode code. Established once when
    /// the context is pushed (from the statically-known JintFunctionDefinition.Strict /
    /// script / module strictness) and popped for free with the context, replacing the former
    /// thread-static StrictModeScope push/pop. Because generator/async suspension saves and re-pushes
    /// the whole struct, this survives suspend/resume automatically.
    /// </summary>
    public readonly bool Strict;

    /// <summary>
    /// How many calls were on the call stack when this context began. <see cref="ExecutionContextStack"/> keeps it for a
    /// context that can share its environment with the one below; for the others it has no meaning, see
    /// <see cref="RunsInOwnEnvironment"/>.
    /// </summary>
    public readonly int Calls;

    /// <summary>
    /// Whether this is the context of a function that has an environment of its own, so that the calls it made can be told
    /// by their environment.
    /// </summary>
    public bool RunsInOwnEnvironment => Function is not null && !ReferenceEquals(VariableEnvironment, Function._environment);

    public bool IsVacant => Realm is null;

    /// <summary>
    /// Makes the context at <paramref name="target"/>, a place in the array of a stack, equal to this one.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void WriteTo(ref ExecutionContext target)
        => Write(ref target, ScriptOrModule, LexicalEnvironment, VariableEnvironment, PrivateEnvironment, Realm, Function, Generator, ParserOptions, AsyncFunction, AsyncGenerator, Strict);

    /// <summary>
    /// Writes every field of the context at <paramref name="target"/>, a place in the array of a stack.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void Write(
        ref ExecutionContext target,
        IScriptOrModule? scriptOrModule,
        Environment lexicalEnvironment,
        Environment variableEnvironment,
        PrivateEnvironment? privateEnvironment,
        Realm realm,
        Function? function,
        GeneratorInstance? generator,
        ParserOptions? parserOptions,
        AsyncFunctionInstance? asyncFunction,
        AsyncGeneratorInstance? asyncGenerator,
        bool strict)
    {
        ReferenceField.SetReadOnly(in target.ScriptOrModule, scriptOrModule);
        ReferenceField.SetReadOnly(in target.LexicalEnvironment, lexicalEnvironment);
        ReferenceField.SetReadOnly(in target.VariableEnvironment, variableEnvironment);
        ReferenceField.SetReadOnly(in target.PrivateEnvironment, privateEnvironment);
        ReferenceField.SetReadOnly(in target.Realm, realm);
        ReferenceField.SetReadOnly(in target.Function, function);
        ReferenceField.SetReadOnly(in target.Generator, generator);
        ReferenceField.SetReadOnly(in target.ParserOptions, parserOptions);
        ReferenceField.SetReadOnly(in target.AsyncFunction, asyncFunction);
        ReferenceField.SetReadOnly(in target.AsyncGenerator, asyncGenerator);
        // MA0168: see ExecutionContextStack.ReplaceTopStrict.
#pragma warning disable MA0168
        Unsafe.AsRef(in target.Strict) = strict;
#pragma warning restore MA0168
    }

    public bool Suspended => Generator?._generatorState == GeneratorState.SuspendedYield;

    public bool AsyncSuspended => AsyncFunction?._state == AsyncFunctionState.SuspendedAwait;

    /// <summary>
    /// Returns the active suspendable (Generator, AsyncFunction, or AsyncGenerator) if any. At most one of the
    /// three is set: a call and a module start a context with none, and the start of the generator, async function
    /// or async generator then sets its own (<c>ExecutionContextSuspendableTests</c>).
    /// </summary>
    public ISuspendable? Suspendable
    {
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
        get => (ISuspendable?) Generator ?? (ISuspendable?) AsyncFunction ?? (ISuspendable?) AsyncGenerator;
    }

    /// <summary>
    /// Whether the current execution context is suspended.
    /// True if either generator is suspended at yield or async function is suspended at await.
    /// </summary>
    public bool IsSuspended
    {
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
        get => Suspendable?.IsSuspended == true;
    }

    public ExecutionContext UpdateLexicalEnvironment(Environment lexicalEnvironment)
    {
        return new ExecutionContext(ScriptOrModule, lexicalEnvironment, VariableEnvironment, PrivateEnvironment, Realm, Generator, Function, ParserOptions, AsyncFunction, AsyncGenerator, Strict, Calls);
    }

    public ExecutionContext UpdateVariableEnvironment(Environment variableEnvironment)
    {
        return new ExecutionContext(ScriptOrModule, LexicalEnvironment, variableEnvironment, PrivateEnvironment, Realm, Generator, Function, ParserOptions, AsyncFunction, AsyncGenerator, Strict, Calls);
    }

    public ExecutionContext UpdatePrivateEnvironment(PrivateEnvironment? privateEnvironment)
    {
        return new ExecutionContext(ScriptOrModule, LexicalEnvironment, VariableEnvironment, privateEnvironment, Realm, Generator, Function, ParserOptions, AsyncFunction, AsyncGenerator, Strict, Calls);
    }

    public ExecutionContext UpdateStrict(bool strict)
    {
        return new ExecutionContext(ScriptOrModule, LexicalEnvironment, VariableEnvironment, PrivateEnvironment, Realm, Generator, Function, ParserOptions, AsyncFunction, AsyncGenerator, strict, Calls);
    }

    public ExecutionContext UpdateGenerator(GeneratorInstance generator)
    {
        return new ExecutionContext(ScriptOrModule, LexicalEnvironment, VariableEnvironment, PrivateEnvironment, Realm, generator, Function, ParserOptions, AsyncFunction, AsyncGenerator, Strict, Calls);
    }

    public ExecutionContext UpdateAsyncFunction(AsyncFunctionInstance asyncFunction)
    {
        return new ExecutionContext(ScriptOrModule, LexicalEnvironment, VariableEnvironment, PrivateEnvironment, Realm, Generator, Function, ParserOptions, asyncFunction, AsyncGenerator, Strict, Calls);
    }

    public ExecutionContext UpdateAsyncGenerator(AsyncGeneratorInstance asyncGenerator)
    {
        return new ExecutionContext(ScriptOrModule, LexicalEnvironment, VariableEnvironment, PrivateEnvironment, Realm, Generator, Function, ParserOptions, AsyncFunction, asyncGenerator, Strict, Calls);
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-getthisenvironment
    /// </summary>
    internal Environment GetThisEnvironment()
    {
        // The loop will always terminate because the list of environments always
        // ends with the global environment which has a this binding.
        var lex = LexicalEnvironment;
        while (true)
        {
            if (lex is not null)
            {
                if (lex.HasThisBinding())
                {
                    return lex;

                }

                lex = lex._outerEnv;
            }
        }
    }

    internal GeneratorKind GetGeneratorKind()
    {
        if (AsyncGenerator is not null)
        {
            return GeneratorKind.Async;
        }

        if (Generator is null)
        {
            return GeneratorKind.NonGenerator;
        }

        return GeneratorKind.Sync;
    }
}
