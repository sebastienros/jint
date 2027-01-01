using System.Diagnostics;
using System.Runtime.CompilerServices;
using Jint.Runtime.Interpreter;

namespace Jint.Runtime.Environments;

/// <summary>
/// The names of a scope whose bindings are in slots, and what those bindings are when the scope is entered. Belongs to
/// the code and no engine, so engines that run one prepared script may share it. Every environment made from it has the
/// same <see cref="Environment._slotNames"/> array, by which a read site recognises the next one
/// (<see cref="SlotLocationCache"/>).
/// </summary>
internal sealed class SlotLayout
{
    private readonly Binding[] _templates;

    internal SlotLayout(Key[] names, Binding[] templates)
    {
        Names = names;
        _templates = templates;
    }

    /// <summary>
    /// The layout of a scope's lexical declarations, or null when they declare no name.
    /// </summary>
    internal static SlotLayout? Build(List<ScopedDeclaration> declarations, bool isGlobal)
    {
        var count = 0;
        foreach (var declaration in declarations)
        {
            count += declaration.BoundNames.Length;
        }

        if (count == 0)
        {
            return null;
        }

        DeclarationCacheBuilder.BuildSlots(declarations, count, isGlobal, out var names, out var templates);
        return new SlotLayout(names, templates);
    }

    /// <summary>
    /// The layout of the lexical declaration in the head of a loop, or null when it declares no name, as <c>const {}</c>.
    /// </summary>
    internal static SlotLayout? ForLoopHead(VariableDeclaration declaration)
    {
        var names = new List<Key>();
        declaration.GetBoundNames(names);
        if (names.Count == 0)
        {
            return null;
        }

        // const, using and await using all create immutable bindings
        var template = Binding.ForLexicalDeclaration(isConstant: declaration.Kind != VariableDeclarationKind.Let, isGlobal: false);
        var templates = new Binding[names.Count];
        templates.AsSpan().Fill(template);
        return new SlotLayout(names.ToArray(), templates);
    }

    internal static SlotLayout ForGlobalName(Key name, bool isConstant)
        => new([name], [Binding.ForLexicalDeclaration(isConstant, isGlobal: true)]);

    internal Key[] Names { get; }

    internal Binding[] CreateSlots() => (Binding[]) _templates.Clone();

    /// <summary>
    /// A layout of its own for a scope that holds these names and then those of <paramref name="other"/>.
    /// </summary>
    internal SlotLayout Append(SlotLayout other) => new([.. Names, .. other.Names], [.. _templates, .. other._templates]);

    /// <summary>
    /// A new environment of this layout, with every binding as it is when the scope is entered.
    /// </summary>
    internal DeclarativeEnvironment CreateEnvironment(Engine engine, Environment outer) => CreateEnvironment(engine, outer, CreateSlots());

    private DeclarativeEnvironment CreateEnvironment(Engine engine, Environment? outer, Binding[] slots)
    {
        var environment = JintEnvironment.NewDeclarativeEnvironment(engine, outer);
        environment._slotNames = Names;
        environment._slots = slots;
        return environment;
    }

    /// <summary>
    /// A new environment beside <paramref name="source"/>, which has this layout, with the values of its bindings: steps
    /// 1.b to 1.e of CreatePerIterationEnvironment (https://tc39.es/ecma262/#sec-createperiterationenvironment).
    /// </summary>
    internal DeclarativeEnvironment CopyEnvironment(DeclarativeEnvironment source)
    {
        Debug.Assert(ReferenceEquals(source._slotNames, Names));

        var values = source._slots!;
        var slots = new Binding[values.Length];
        for (var i = 0; i < slots.Length; i++)
        {
            ref var value = ref values[i];
            if (value.OwnsString)
            {
                // Two bindings hold the string from here on, so neither may extend it in place.
                DeclarativeEnvironment.ReadSlotSlow(ref value);
            }

            slots[i] = value;
        }

        return CreateEnvironment(source._engine, source._outerEnv, slots);
    }

    /// <summary>
    /// Puts the bindings of <paramref name="environment"/>, which has this layout, back to what they are when the scope is
    /// entered: all, or those from <paramref name="first"/> on. Hand-rolled for few names, which most scopes have: the JIT
    /// can unroll the loop, and there is no span to make.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void Reset(DeclarativeEnvironment environment, int first = 0)
    {
        Debug.Assert(ReferenceEquals(environment._slotNames, Names));

        var slots = environment._slots!;
        var templates = _templates;
        var length = slots.Length;
        if (length == templates.Length && length - first <= 4)
        {
            for (var i = first; i < length; i++)
            {
                slots[i] = templates[i];
            }
        }
        else
        {
            templates.AsSpan(first).CopyTo(slots.AsSpan(first));
        }
    }
}
