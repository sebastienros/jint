using System.Runtime.CompilerServices;
using System.Threading;
using Jint.Runtime.Interpreter;

namespace Jint.Runtime.Compilation;

/// <summary>
/// Counts the calls of functions, and has those that run often compiled. An engine has one only when
/// <c>Options.Compilation</c> is on and the engine can run compiled code.
/// </summary>
internal sealed class ScriptCompiler
{
    private const int DefaultCallThreshold = 200;

    private static readonly ScriptCompiler _default = new(
        AppContext.TryGetSwitch("Jint.Testing.CompilesAtFirstCall", out var atFirstCall) && atFirstCall ? 1 : DefaultCallThreshold);

    private static int _compiledFunctions;

    private readonly int _callThreshold;

    private ScriptCompiler(int callThreshold) => _callThreshold = callThreshold;

    /// <summary>The functions compiled in this process. Tests ask it whether they tested anything.</summary>
    internal static int CompiledFunctions => Volatile.Read(ref _compiledFunctions);

    /// <summary>
    /// The compiler for an engine, or null for one that always interprets: a debugger has to stop at each statement, coverage
    /// has to count it, and an operator of a host type is only found by the handlers.
    /// </summary>
    internal static ScriptCompiler? Create(Engine engine, int? callThreshold)
    {
        if (engine._isDebugMode
            || engine._coverage is not null
            || engine._operatorOverloadingAllowed)
        {
            return null;
        }

        return callThreshold is { } threshold ? new ScriptCompiler(threshold) : _default;
    }

    /// <summary>
    /// The compiled body of a function for a call, which this counts, or null when the interpreter has to run it.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal CompiledCodeState? GetCode(Engine engine, JintFunctionDefinition definition, JintFunctionDefinition.State state)
        => definition._compiledCode is null && definition._runCounter.IsDue()
            ? CountCalls(engine, definition, state)
            : definition._compiledCode;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private CompiledCodeState? CountCalls(Engine engine, JintFunctionDefinition definition, JintFunctionDefinition.State state)
    {
        // The script did not ask for any of this, so its memory limit does not count it.
        var limit = engine._memoryLimitConstraint;
        var segment = limit?.BeginSegment(state: null) ?? default;
        try
        {
            return CountCalls(definition, state);
        }
        finally
        {
            limit?.EndSegment(in segment);
        }
    }

    private CompiledCodeState? CountCalls(JintFunctionDefinition definition, JintFunctionDefinition.State state)
    {
        var shared = state.SharedRunCount ??= new SharedRunCount();
        var code = shared.Code;
        if (code is null)
        {
            if (!shared.Add(definition._runCounter.TakeRuns(), _callThreshold))
            {
                return null;
            }

            code = Compile(definition.Function, state);
            shared.Code = code;
        }

        if (ReferenceEquals(code, CompiledCode.Rejected))
        {
            definition._runCounter.Stop();
            return null;
        }

        return definition._compiledCode = new CompiledCodeState(code);
    }

    private static CompiledCode Compile(IFunction function, JintFunctionDefinition.State state)
    {
        var analysis = CompilationAnalysis.Analyze(function, state);
        if (analysis is null)
        {
            return CompiledCode.Rejected;
        }

        var code = ExpressionTreeWriter.Compile(function, analysis);
        Interlocked.Increment(ref _compiledFunctions);
        return code;
    }
}
