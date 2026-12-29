using System.Numerics;

namespace Jint.HtmlParser.Css.Selectors;

// Selectors Level 4, §3 and §17: https://drafts.csswg.org/selectors/#structure
internal sealed class CompiledSelector
{
    internal CompiledSelector(IReadOnlyList<Complex> branches, SelectorSpecificity maximumSpecificity, bool containsNesting = false)
    {
        Branches = BranchArray = AsArray(branches);
        MaximumSpecificity = maximumSpecificity;
        ContainsNesting = containsNesting;
    }

    internal IReadOnlyList<Complex> Branches { get; }
    // The same items as Branches. Hot matching loops index the array: through IReadOnlyList,
    // every element read is an interface dispatch, which native AOT cannot devirtualize.
    internal Complex[] BranchArray { get; }
    internal SelectorSpecificity MaximumSpecificity { get; }
    internal bool ContainsNesting { get; }

    // SelectorMatcher's validation outcome, per control-facts availability: the program is immutable,
    // so a selector matched against every element of a cascade is walked for support only once.
    // A racing write can lose a bit, which only repeats a validation.
    internal byte ValidatedImplemented;

    // SelectorMatcher's direct-matcher classification, computed once from the immutable program.
    // A racing write recomputes the same value.
    internal byte DirectMatchShape;

    // SelectorMatcher's originating-element programs for ::before and ::after, indexed by
    // SelectorPseudoElement and derived once from the immutable program (null entry: no such branch).
    internal CompiledSelector?[]? OriginatingPrograms;

    internal static IReadOnlyList<T> Freeze<T>(List<T> values) => values.Count == 0 ? [] : values.ToArray();

    private static T[] AsArray<T>(IReadOnlyList<T> values) => values as T[] ?? [.. values];

    internal enum Combinator { Descendant, Child, NextSibling, SubsequentSibling, Column }
    internal enum NamespaceMode { Any, None, Exact }
    internal enum AttributeOperator { Presence, Exact, Includes, DashMatch, Prefix, Suffix, Substring }
    internal enum PredicateKind
    {
        Id, Class, Attribute, PseudoElement, WebkitUnknownPseudoElement,
        Is, Where, Not, Has, NthChild, NthLastChild, NthOfType, NthLastOfType,
        NthCol, NthLastCol, Lang, Dir, Host, HostContext, Slotted, Picker,
        Scope, Root, Empty, FirstChild, LastChild, OnlyChild, FirstOfType, LastOfType,
        OnlyOfType, AnyLink, Link, Visited, Checked, Unchecked, Indeterminate,
        Default, Enabled, Disabled, Required, Optional, Valid, Invalid, UserValid,
        UserInvalid, InRange, OutOfRange, ReadOnly, ReadWrite, PlaceholderShown, Open, Closed, Hover,
        Active, Focus, FocusWithin, FocusVisible, Target, Autofill, PopoverOpen
    }

    internal sealed class Complex
    {
        internal Complex(IReadOnlyList<Compound> compounds, IReadOnlyList<Combinator> combinators,
            Combinator? leadingCombinator, CssSourceSpan span, SelectorSpecificity specificity)
        {
            Compounds = CompoundArray = AsArray(compounds);
            Combinators = CombinatorArray = AsArray(combinators);
            LeadingCombinator = leadingCombinator;
            Span = span;
            Specificity = specificity;
        }

        internal IReadOnlyList<Compound> Compounds { get; }
        internal IReadOnlyList<Combinator> Combinators { get; }
        internal Compound[] CompoundArray { get; }
        internal Combinator[] CombinatorArray { get; }
        internal Combinator? LeadingCombinator { get; }
        internal CssSourceSpan Span { get; }
        internal SelectorSpecificity Specificity { get; }
    }

    internal sealed class Compound
    {
        // SelectorMatcher.Direct: 0 until classified, then whether this compound alone can be matched by the
        // allocation-free matcher (used for :has() candidates).
        internal byte DirectShape;

        internal Compound(NamespaceMode namespaceMode, string? namespaceUri, string? typeName,
            bool explicitType, IReadOnlyList<Predicate> predicates, CssSourceSpan span)
        {
            NamespaceMode = namespaceMode;
            NamespaceUri = namespaceUri;
            TypeName = typeName;
            HasExplicitType = explicitType;
            Predicates = PredicateArray = AsArray(predicates);
            Span = span;
        }

        internal NamespaceMode NamespaceMode { get; }
        internal string? NamespaceUri { get; }
        internal string? TypeName { get; } // null is universal.
        internal bool HasExplicitType { get; }
        internal IReadOnlyList<Predicate> Predicates { get; }
        internal Predicate[] PredicateArray { get; }
        internal CssSourceSpan Span { get; }
    }

    internal sealed class Predicate
    {
        internal Predicate(PredicateKind kind, CssSourceSpan span, string? name = null,
            NamespaceMode namespaceMode = NamespaceMode.Any, string? namespaceUri = null,
            AttributeOperator attributeOperator = AttributeOperator.Presence, string? value = null,
            char modifier = '\0', CompiledSelector? arguments = null,
            BigInteger a = default, BigInteger b = default,
            IReadOnlyList<string>? textArguments = null, bool nestingReference = false)
        {
            Kind = kind;
            Span = span;
            Name = name;
            NamespaceMode = namespaceMode;
            NamespaceUri = namespaceUri;
            Operator = attributeOperator;
            Value = value;
            Modifier = modifier;
            Arguments = arguments;
            A = a;
            B = b;
            TextArguments = textArguments;
            IsNestingReference = nestingReference;
        }

        internal PredicateKind Kind { get; }
        internal CssSourceSpan Span { get; }
        internal string? Name { get; }
        internal NamespaceMode NamespaceMode { get; }
        internal string? NamespaceUri { get; }
        internal AttributeOperator Operator { get; }
        internal string? Value { get; }
        internal char Modifier { get; }
        internal CompiledSelector? Arguments { get; }
        internal BigInteger A { get; }
        internal BigInteger B { get; }
        internal IReadOnlyList<string>? TextArguments { get; }
        internal bool IsNestingReference { get; }
    }
}
