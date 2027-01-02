using System.Runtime.CompilerServices;
using Jint.Collections;
using Jint.Native.AsyncGenerator;
using Jint.Native.Generator;
using Jint.Runtime.CallStack;
using Jint.Runtime.Environments;
using Environment = Jint.Runtime.Environments.Environment;

namespace Jint.Runtime;

internal sealed class ExecutionContextStack
{
    private readonly RefStack<ExecutionContext> _stack;

    // Null only while the engine is being built, when no call is running.
    internal JintCallStack? _callStack;

    public ExecutionContextStack(int capacity)
    {
        _stack = new RefStack<ExecutionContext>(capacity);
    }

    public int Count
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => _stack._size;
    }

    /// <summary>
    /// The context at <paramref name="index"/>, counted from the outermost one.
    /// </summary>
    public ref readonly ExecutionContext this[int index] => ref _stack._array[index];

    public void ReplaceTopLexicalEnvironment(Environment newEnv)
    {
        var array = _stack._array;
        var size = _stack._size;
        ref var executionContext = ref array[size - 1];
        // In-place single-field write instead of rebuilding the whole 10-field struct; the
        // instance lives in a mutable array slot, so casting away the field's readonly is safe.
        Unsafe.AsRef(in executionContext.LexicalEnvironment) = newEnv;
    }

    public void ReplaceTopVariableEnvironment(Environment newEnv)
    {
        var array = _stack._array;
        var size = _stack._size;
        ref var executionContext = ref array[size - 1];
        Unsafe.AsRef(in executionContext.VariableEnvironment) = newEnv;
    }

    public void ReplaceTopPrivateEnvironment(PrivateEnvironment? newEnv)
    {
        var array = _stack._array;
        var size = _stack._size;
        ref var executionContext = ref array[size - 1];
        executionContext = executionContext.UpdatePrivateEnvironment(newEnv);
    }

    public bool ReplaceTopStrict(bool strict)
    {
        var array = _stack._array;
        var size = _stack._size;
        ref var executionContext = ref array[size - 1];
        // In-place single-field write instead of rebuilding the whole struct; the instance lives
        // in a mutable array slot, so casting away the field's readonly is safe. Used for the one
        // case where strictness changes without pushing a new context (a class body evaluated in
        // the enclosing context); returns the previous value so the caller can restore it.
        var previous = executionContext.Strict;
        // MA0168 (net472/netstandard2.0 only): the older Unsafe.AsRef(in T) overload flags this
        // intentional in-place write of a readonly field on the deliberately mutable ExecutionContext.
#pragma warning disable MA0168
        Unsafe.AsRef(in executionContext.Strict) = strict;
#pragma warning restore MA0168
        return previous;
    }

    public ref readonly ExecutionContext ReplaceTopGenerator(GeneratorInstance newEnv)
    {
        var array = _stack._array;
        var size = _stack._size;
        ref var executionContext = ref array[size - 1];
        executionContext = executionContext.UpdateGenerator(newEnv);
        return ref executionContext;
    }

    public ref readonly ExecutionContext ReplaceTopAsyncGenerator(AsyncGeneratorInstance newEnv)
    {
        var array = _stack._array;
        var size = _stack._size;
        ref var executionContext = ref array[size - 1];
        executionContext = executionContext.UpdateAsyncGenerator(newEnv);
        return ref executionContext;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ref readonly ExecutionContext Peek() => ref _stack.Peek();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ref readonly ExecutionContext Peek(int fromTop) => ref _stack.Peek(fromTop);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Push(in ExecutionContext context)
    {
        context.WriteTo(ref _stack.Push());
        RememberCalls();
    }

    /// <summary>
    /// Notes in the top context how many calls were running when it began (<see cref="ExecutionContext.Calls"/>).
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void RememberCalls()
    {
        // MA0168: see ReplaceTopStrict.
#pragma warning disable MA0168
        Unsafe.AsRef(in _stack._array[_stack._size - 1].Calls) = _callStack?.Count ?? 0;
#pragma warning restore MA0168
    }

    /// <summary>
    /// Adds the context of a call, written straight to its place. When <paramref name="environment"/> is not the
    /// function's own, the caller adds <see cref="RememberCalls"/>.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void PushFunction(Native.Function.Function function, Environment environment, bool strict)
        => ExecutionContext.Write(
            ref _stack.Push(),
            function._scriptOrModule,
            lexicalEnvironment: environment,
            variableEnvironment: environment,
            function._privateEnvironment,
            function._realm,
            function,
            generator: null,
            parserOptions: null,
            asyncFunction: null,
            asyncGenerator: null,
            strict);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Pop() => _stack.Pop();

    /// <summary>
    /// Lets go of what the contexts that were popped refer to.
    /// </summary>
    public void ClearUnused() => _stack.ClearUnused();

    public IScriptOrModule? GetActiveScriptOrModule()
    {
        var array = _stack._array;
        var size = _stack._size;
        for (var i = size - 1; i > -1; --i)
        {
            ref readonly var context = ref array[i];
            if (context.ScriptOrModule is not null)
            {
                return context.ScriptOrModule;
            }
        }

        return null;
    }

    public ParserOptions? GetActiveParserOptions()
    {
        var array = _stack._array;
        var size = _stack._size;
        for (var i = size - 1; i > -1; --i)
        {
            ref readonly var context = ref array[i];
            if (context.ParserOptions is not null)
            {
                return context.ParserOptions;
            }
        }

        return null;
    }

}
