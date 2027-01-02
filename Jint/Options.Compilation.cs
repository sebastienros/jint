using System.Diagnostics.CodeAnalysis;
using System.Threading;
using Jint.Runtime;
using Jint.Runtime.Compilation;

namespace Jint;

public sealed partial class Options
{
    /// <summary>
    /// Compiling functions that run often to .NET code. Off by default.
    /// </summary>
    /// <remarks>
    /// This is a preview area, declared to the compiler as <c>JINT0002</c>; see <see cref="JintDiagnosticIds"/>.
    /// </remarks>
    [Experimental(JintDiagnosticIds.PreviewDiagnostic)]
    public CompilationOptions Compilation => Group(ref _compilation, ref _readOnly);

    private CompilationOptions? _compilation;

    /// <summary>
    /// Configuration for compiling functions that run often to .NET code.
    /// </summary>
    /// <remarks>
    /// This type is in a preview area, declared to the compiler as <c>JINT0002</c>; see
    /// <see cref="JintDiagnosticIds"/> for how a host acknowledges it. It may change in any release.
    /// </remarks>
    [Experimental(JintDiagnosticIds.PreviewDiagnostic)]
    public sealed partial class CompilationOptions
    {
        // Only the setter names the compiler, so trimming removes it from a host that never turns it on. The setter asks
        // DynamicCode as well, so a Native AOT application never has it.
        private static Func<Engine, int?, ScriptCompiler?>? _installed;

        private bool? _enabled;

        /// <summary>
        /// Whether the engine compiles functions that run often to .NET code, defaults to <see langword="false"/>.
        /// </summary>
        /// <remarks>
        /// <para>
        /// Scripts give the same results with it, and the limits of the engine end them at the same places. Compiling takes
        /// time and memory once for each function, and engines that run the same prepared script share the code. The memory
        /// limit of the engine does not count it.
        /// </para>
        /// <para>
        /// The interpreter runs everything that is not compiled. That is all code of an engine with the debugger, code
        /// coverage or operator overloading, and of a process where .NET cannot compile at run time. In a Native AOT
        /// application, setting this does nothing.
        /// </para>
        /// <para>
        /// A host can see these differences:
        /// </para>
        /// <list type="bullet">
        /// <item><description>
        /// A time limit includes the time that compiling takes, which is longest for the first function of a
        /// process. A script that comes close to its limit without this option can exceed it.
        /// </description></item>
        /// <item><description>
        /// Code that it evaluates through <c>Engine.Debugger</c> while a compiled function runs does not see the parameters and
        /// variables of that function. Turn on <c>Options.Debugger.Enabled</c> to have them, which also turns compiling off.
        /// </description></item>
        /// <item><description>
        /// The error for a string that grows too long in a compiled <c>+</c> is always located at that operator, where the
        /// interpreter can name an earlier place in the same expression.
        /// </description></item>
        /// <item><description>
        /// When a built-in throws after its callback has returned, the column in the stack trace, and for some errors the
        /// location, can name another part of that callback.
        /// </description></item>
        /// <item><description>
        /// A profile that takes samples shows the time of a compiled calculation at the line of the last call before it.
        /// </description></item>
        /// </list>
        /// </remarks>
        public bool Enabled
        {
            get => _enabled ?? _isDefault;
            set
            {
                ThrowIfReadOnly();
                if (value && DynamicCode.CanCompile)
                {
                    Volatile.Write(ref _installed, ScriptCompiler.Create);
                }

                _enabled = value;
            }
        }

        /// <summary>The calls after which a function is compiled, or null for the default.</summary>
        internal int? CallThreshold { get; set { ThrowIfReadOnly(); field = value; } }

        // For the test projects, which run their suites with compiled code. The switch does not name the compiler, so it
        // has an effect only after something in the process has set Enabled.
        private static readonly bool _isDefault = AppContext.TryGetSwitch("Jint.Testing.CompilesByDefault", out var isDefault) && isDefault;

        internal ScriptCompiler? CreateCompiler(Engine engine)
            => Enabled ? Volatile.Read(ref _installed)?.Invoke(engine, CallThreshold) : null;

        internal CompilationOptions Clone() => (CompilationOptions) MemberwiseClone();
    }
}
