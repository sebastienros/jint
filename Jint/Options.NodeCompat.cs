using System.Runtime.CompilerServices;
using Jint.NodeCompat;
using Jint.Runtime;
using Jint.Runtime.Modules;

namespace Jint;

public sealed partial class Options
{
    /// <summary>
    /// Adds the <c>node:</c> builtin modules to the configured module loader, or null when the host never asked
    /// for them — which is the default, and the state in which nothing about module resolution changes at all.
    /// </summary>
    /// <remarks>
    /// Set by <see cref="NodeBuiltinModuleOptionsExtensions.UseNodeBuiltinModules"/> and read by
    /// <c>Options.Apply</c>, which is where the configured module loader is wrapped. Deliberately not a
    /// mutation of <see cref="Modules"/>'s loader: the host's <see cref="ModuleOptions.ModuleLoader"/> keeps
    /// reading back exactly what the host set — the same posture <c>WebApiFeatures</c> takes about the feature
    /// closure fetch brings with it — and the order of <c>UseNodeBuiltinModules</c> and
    /// <c>UseModules</c> stops mattering. A delegate, so that trimming removes the modules from an application
    /// that never asks for them.
    /// </remarks>
    private Func<IModuleLoader, IModuleLoader>? _addNodeBuiltinModules;

    /// <summary>
    /// The one door onto <see cref="_addNodeBuiltinModules"/>, so that <c>UseNodeBuiltinModules</c> refuses after
    /// the freeze exactly as an assignment does.
    /// </summary>
    /// <param name="configuration">The snapshot of what the host configured.</param>
    /// <param name="verb">
    /// Filled in by the compiler with the extension method the host actually called, so that the refusal names
    /// that rather than this private door.
    /// </param>
    internal void SetNodeBuiltinModules(NodeBuiltinModuleConfiguration configuration, [CallerMemberName] string? verb = null)
    {
        if (_readOnly)
        {
            Throw.OptionsReadOnlyCall("Options." + verb);
        }

        _addNodeBuiltinModules = loader => NodeBuiltinModuleLoader.Wrap(loader, configuration);
    }
}
