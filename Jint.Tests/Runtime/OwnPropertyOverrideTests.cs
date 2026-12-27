#nullable enable

using System.Reflection;
using Jint.Native;
using Jint.Native.Object;

namespace Jint.Tests.Runtime;

/// <summary>
/// A type that overrides <see cref="ObjectInstance.GetOwnProperty"/> answers names that the engine does not store for it.
/// The member caches take the version of an object as proof that no name has joined or left it, so each such type owes
/// them one of the answers below.
/// </summary>
public class OwnPropertyOverrideTests
{
    /// <summary>
    /// A new override fails here until somebody has decided which answer it gives. A type that is missing from the list
    /// and gives none serves the member of a prototype for a name that the object has gained.
    /// </summary>
    [Test]
    public void EveryTypeThatAnswersNamesOfItsOwnIsClassified()
    {
        // The object sets InternalTypes.ExoticGet: nothing is cached for it, and a walk over the chain ends at it.
        string[] exotic =
        [
            "Jint.Native.Iterator.IteratorResult",
            "Jint.Native.JsArguments",
            "Jint.Native.JsError",
            "Jint.Native.JsProxy",
            "Jint.Native.JsTypedArray",
            "Jint.Runtime.Interop.ArrayLikeWrapper",
            "Jint.Runtime.Interop.NamespaceReference",
            "Jint.Runtime.Interop.ObjectWrapper",
            "Jint.Runtime.Modules.ModuleNamespace",
        ];

        // The object carries InternalTypes.OrdinaryGet: it is asked on every read, and is never cached in a chain.
        string[] askedOnEveryRead =
        [
            "Jint.Native.Object.ArrayLikeObject",
            "Jint.Native.Object.NamedPropertyObject",
#if NET8_0_OR_GREATER
            "Jint.WebApi.Storage.JsStorage",
#endif
        ];

        // The names are kept in fields, and SetOwnProperty and RemoveOwnProperty move the version for them.
        string[] movesItsVersion =
        [
            "Jint.Native.Function.Function",
            "Jint.Native.Function.Function+ObjectInstanceWithConstructor",
            "Jint.Native.JsRegExp",
        ];

        // The names it adds are there from the start and never leave: the characters and the length of a string, the
        // static members of a CLR type, isTrusted.
        string[] constant =
        [
            "Jint.Native.String.StringInstance",
            "Jint.Runtime.Interop.TypeReference",
#if NET8_0_OR_GREATER
            "Jint.WebApi.Events.JsEvent",
#endif
        ];

        // InternalTypes.Array: VersionWitnessesOwnProperty refuses the names of its elements.
        string[] array = ["Jint.Native.Array.ArrayInstance"];

        var overriders = typeof(Engine).Assembly.GetTypes()
            .Where(t => typeof(ObjectInstance).IsAssignableFrom(t) && t != typeof(ObjectInstance))
            .Where(t => t.GetMethod(
                nameof(ObjectInstance.GetOwnProperty),
                BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly,
                binder: null,
                [typeof(JsValue)],
                modifiers: null) is not null)
            .Select(t => t.FullName!)
            .OrderBy(n => n, StringComparer.Ordinal);

        overriders.Should().Equal(
            exotic.Concat(askedOnEveryRead).Concat(movesItsVersion).Concat(constant).Concat(array)
                .OrderBy(n => n, StringComparer.Ordinal));
    }
}
