#nullable enable

using System.Reflection;
using System.Runtime.CompilerServices;

namespace Jint.Tests;

/// <summary>
/// Asserts that an assembly reaches the Jint assemblies it uses only through their public API.
/// </summary>
internal static class InternalAccess
{
    /// <summary>
    /// Fails when a Jint assembly that <paramref name="consumer" /> refers to names it in an
    /// <see cref="InternalsVisibleToAttribute" />.
    /// </summary>
    public static void ShouldHaveNone(Assembly consumer)
    {
        var name = consumer.GetName().Name;
        var used = consumer.GetReferencedAssemblies()
            .Where(x => x.Name!.StartsWith("Jint", StringComparison.OrdinalIgnoreCase))
            .Select(Assembly.Load)
            .ToList();

        // Without this, a consumer that refers to nothing would pass.
        used.Should().NotBeEmpty();

        var granting = used
            .Where(x => x.GetCustomAttributes<InternalsVisibleToAttribute>()
                .Any(grant => string.Equals(new AssemblyName(grant.AssemblyName).Name, name, StringComparison.OrdinalIgnoreCase)))
            .Select(x => x.GetName().Name);

        granting.Should().BeEmpty($"'{name}' has to work with what a third party can reach");
    }
}
