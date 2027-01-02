#nullable enable

using System.Reflection;
using System.Runtime.CompilerServices;
using NUnit.Framework.Interfaces;
using NUnit.Framework.Internal;

namespace Jint.Tests;

/// <summary>
/// Runs a whole test project with <c>Options.Compilation</c> on, without a change to its tests. An engine whose host sets
/// the option keeps what the host set.
/// </summary>
/// <remarks>
/// <para>
/// The environment variable <c>JINT_COMPILATION</c> asks for it: <c>always</c> compiles each function at its first call, so
/// that the tests run compiled code, and <c>hot</c> compiles after the usual number of calls. Jint itself reads only
/// AppContext switches, once, so a module initializer sets them before the first use of a type of Jint.
/// </para>
/// <para>
/// <c>JINT_COMPILED_FUNCTIONS</c> is the number of functions that the run has to compile. Without it, a fault that keeps
/// everything with the interpreter would look like a good run.
/// </para>
/// </remarks>
public static class CompilationSwitch
{
    private static readonly string? _mode = Environment.GetEnvironmentVariable("JINT_COMPILATION");

    /// <summary>Whether the tests of this process run with the option on.</summary>
    public static bool IsOn => _mode is "always" or "hot";

    [ModuleInitializer]
    internal static void SetSwitchesBeforeAnyJintTypeIsTouched()
    {
        if (_mode is not (null or "" or "always" or "hot"))
        {
            throw new InvalidOperationException("JINT_COMPILATION is 'always', 'hot' or not set.");
        }

        if (IsOn)
        {
            AppContext.SetSwitch("Jint.Testing.CompilesByDefault", true);
            AppContext.SetSwitch("Jint.Testing.CompilesAtFirstCall", _mode == "always");

            // The switches do not name the compiler, because then trimming could not remove it. The setter does.
#pragma warning disable JINT0002
            new Options().Compilation.Enabled = true;
#pragma warning restore JINT0002
        }
    }

    /// <summary>The functions compiled so far. Read by name, because not every test project sees the internals of Jint.</summary>
    internal static int CompiledFunctions => (int) typeof(Engine).Assembly
        .GetType("Jint.Runtime.Compilation.ScriptCompiler", throwOnError: true)!
        .GetProperty("CompiledFunctions", BindingFlags.Static | BindingFlags.NonPublic)!
        .GetValue(null)!;
}

/// <summary>
/// Skips a test, or a fixture, in a run with <see cref="CompilationSwitch"/> on, because it checks how the interpreter does
/// something and not what a script gives.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
internal sealed class InterpreterOnlyAttribute(string reason) : NUnitAttribute, IApplyToTest
{
    public void ApplyToTest(Test test)
    {
        if (CompilationSwitch.IsOn && test.RunState != RunState.NotRunnable)
        {
            test.RunState = RunState.Ignored;
            test.Properties.Set(PropertyNames.SkipReason, "Interpreter only: " + reason);
        }
    }
}
