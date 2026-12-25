using static Jint.HtmlParser.Css.Selectors.CompiledSelector;

namespace Jint.HtmlParser.Css.Selectors;

internal enum SelectorSubjectKeyKind : byte
{
    Id,
    Class,
    Type,
    Attribute
}

/// <summary>
/// An id, class or type name, or failing those an attribute name, every element matched by one selector branch
/// must carry. Names compare ASCII case-insensitively in quirks mode, for HTML type selectors and for attribute
/// names on HTML elements in HTML documents, so an index built from these keys must look them up
/// case-insensitively; it is then a superset filter and the matcher stays authoritative. An attribute key names the
/// attribute's local name, whatever namespace the selector allows, so the index looks up every attribute.
/// </summary>
internal readonly record struct SelectorSubjectKey(SelectorSubjectKeyKind Kind, string Name);

internal static class SelectorSubjectKeys
{
    /// <summary>
    /// Adds one key per branch and returns <see langword="true"/>, or returns <see langword="false"/> when any
    /// branch has no key, in which case the selector must be tried on every element.
    /// </summary>
    // :is() inside :is() inside a subject is rare; past this depth the selector is simply tried everywhere.
    private const int MaximumDepth = 4;

    internal static bool TryCollect(CompiledSelector selector, List<SelectorSubjectKey> keys)
        => TryCollect(selector, keys, 0, attributes: true);

    private static bool TryCollect(CompiledSelector selector, List<SelectorSubjectKey> keys, int depth, bool attributes)
    {
        var start = keys.Count;
        foreach (var branch in selector.Branches)
        {
            if (branch.LeadingCombinator is null && branch.Compounds.Count != 0
                && TryKeysOf(branch.Compounds[^1], keys, depth, attributes))
                continue;
            keys.RemoveRange(start, keys.Count - start);
            return false;
        }
        return true;
    }

    // Selectors 4 §3.1: every simple selector of the subject compound must hold for the subject. Its own id, class
    // or type name is one key. Without one, an :is() or :where() argument list whose every branch is keyed gives a
    // union: the subject matches one of those branches, so it carries one of their keys. CSS Nesting §4: & is
    // :is(<parent list>), and is keyed the same way, which is what lets a nested rule such as `.card { &:hover {} }`
    // be bucketed under .card rather than tried on every element. Like Blink's RuleSet, a :not() gives no key.
    // Selectors 4 §6: an attribute selector of the subject compound requires the attribute, whatever its operator,
    // which keys a rule that has no name of its own - [hidden], [dir="rtl" i], [popover] - on elements carrying the
    // attribute rather than on every element. It is the last resort, so a rule keyed today keeps its bucket, and
    // only the subject asks for it: an ancestor filter records ancestors' ids, classes and types, never attributes.
    private static bool TryKeysOf(Compound compound, List<SelectorSubjectKey> keys, int depth, bool attributes)
    {
        string? id = null;
        string? className = null;
        string? attribute = null;
        CompiledSelector? logical = null;
        foreach (var predicate in compound.Predicates)
        {
            switch (predicate.Kind)
            {
                case PredicateKind.Id:
                    id ??= predicate.Name;
                    break;
                case PredicateKind.Class:
                    className ??= predicate.Name;
                    break;
                case PredicateKind.Attribute when predicate.Name is { Length: > 0 }:
                    attribute ??= predicate.Name;
                    break;
                case PredicateKind.Is:
                case PredicateKind.Where:
                    logical ??= predicate.Arguments;
                    break;
                // A pseudo-element's compound names its originating element, which is what an index looks up
                // for the pseudo-element's own style too.
                case PredicateKind.PseudoElement:
                case PredicateKind.WebkitUnknownPseudoElement:
                    break;
                // These match an element other than the one the compound's own names describe.
                case PredicateKind.Picker:
                case PredicateKind.Slotted:
                case PredicateKind.Host:
                case PredicateKind.HostContext:
                    return false;
            }
        }
        if (id is not null) keys.Add(new(SelectorSubjectKeyKind.Id, id));
        else if (className is not null) keys.Add(new(SelectorSubjectKeyKind.Class, className));
        else if (compound.TypeName is { } type) keys.Add(new(SelectorSubjectKeyKind.Type, type));
        else if (logical is not null && depth < MaximumDepth && TryCollect(logical, keys, depth + 1, attributes)) return true;
        else if (attributes && attribute is not null) keys.Add(new(SelectorSubjectKeyKind.Attribute, attribute));
        else return false;
        return true;
    }

    /// <summary>
    /// For each branch, a key an ancestor of the subject must carry for each compound that has to match an ancestor
    /// (Selectors 4 §16: a compound reached through a descendant or child combinator, from the subject or from a
    /// sibling of it or of an ancestor, matches a strict ancestor of the subject). Returns <see langword="false"/>
    /// when some branch requires no ancestor key, or uses a combinator or form this cannot reason about, in which
    /// case no ancestor can rule the selector out.
    /// </summary>
    internal static bool TryCollectAncestorKeys(CompiledSelector selector, List<List<SelectorSubjectKey>> branches)
    {
        if (selector.ContainsNesting) return false;
        foreach (var branch in selector.Branches)
        {
            if (branch.LeadingCombinator is not null || branch.Compounds.Count == 0) return false;
            var keys = new List<SelectorSubjectKey>();
            var compounds = branch.CompoundArray;
            for (var part = compounds.Length - 1; part > 0; part--)
            {
                var combinator = branch.CombinatorArray[part - 1];
                if (combinator == Combinator.Column) return false;
                if (combinator is Combinator.Descendant or Combinator.Child && AncestorKeyOf(compounds[part - 1]) is { } key) keys.Add(key);
            }

            if (keys.Count == 0) return false;
            branches.Add(keys);
        }

        return branches.Count != 0;
    }

    /// <summary>Whether every branch's subject is a pseudo-element, which never matches an element itself.</summary>
    internal static bool AllSubjectsArePseudoElements(CompiledSelector selector)
    {
        foreach (var branch in selector.Branches)
        {
            if (branch.Compounds.Count == 0 || !HasPseudoElement(branch.CompoundArray[^1])) return false;
        }

        return selector.Branches.Count != 0;
    }

    /// <summary>Whether no branch's subject is a pseudo-element, so the selector never matches one.</summary>
    internal static bool NoSubjectIsAPseudoElement(CompiledSelector selector)
    {
        foreach (var branch in selector.Branches)
        {
            if (branch.Compounds.Count == 0 || HasPseudoElement(branch.CompoundArray[^1])) return false;
        }

        return !selector.ContainsNesting;
    }

    private static bool HasPseudoElement(Compound compound)
    {
        foreach (var predicate in compound.Predicates)
        {
            if (predicate.Kind is PredicateKind.PseudoElement or PredicateKind.WebkitUnknownPseudoElement) return true;
        }

        return false;
    }

    /// <summary>
    /// The one key an element matching <paramref name="compound"/> must carry, or <see langword="null"/>: a union of
    /// :is() alternatives says the element carries one of them, which no single key can require.
    /// </summary>
    internal static SelectorSubjectKey? AncestorKeyOf(Compound compound)
    {
        var keys = new List<SelectorSubjectKey>(1);
        return TryKeysOf(compound, keys, MaximumDepth, attributes: false) && keys.Count == 1 ? keys[0] : null;
    }
}
