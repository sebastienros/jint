#if NET8_0_OR_GREATER
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;

namespace Jint.Runtime;

/// <summary>
/// The one question to ask before building .NET code at run time.
/// </summary>
internal static class DynamicCode
{
    /// <summary>
    /// Whether the runtime compiles such code to machine code. Under Native AOT it cannot, and where it only interprets it, as
    /// Mono can, a built delegate is slower than reflection.
    /// </summary>
    /// <remarks>
    /// A Native AOT build takes this for <see langword="false"/> and drops what only runs after it, but it looks at one method at
    /// a time. So ask in the method that leads to the builder and its caches, and not in one that the builder calls.
    /// </remarks>
    [FeatureGuard(typeof(RequiresDynamicCodeAttribute))]
    [UnconditionalSuppressMessage("AOT", "IL4000", Justification = "False whenever IsDynamicCodeSupported is. The analyzer does not follow the &&.")]
    internal static bool CanCompile => RuntimeFeature.IsDynamicCodeSupported && RuntimeFeature.IsDynamicCodeCompiled;
}
#endif
