namespace Jint.Runtime.Modules;

/// <summary>
/// A module loader that knows a base URL for code without one of its own, and that can change between two imports.
/// </summary>
internal interface IModuleReferrerSource
{
    /// <summary>What a specifier is resolved against now, for a script, or code of the host, at <paramref name="location"/>.</summary>
    string? ReferrerOf(string? location);
}
