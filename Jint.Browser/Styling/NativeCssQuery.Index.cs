using Jint.HtmlParser;
using Jint.HtmlParser.Css.Model;
using Jint.HtmlParser.Css.Selectors;
using Jint.HtmlParser.Css.Values;

namespace Jint.Browser.Styling;

internal sealed partial class NativeCssQuery
{
    private RuleIndex? _index;
    private Dictionary<Element, AncestorFilter>? _ancestorFilters;
    private List<int>? _candidateBuffer;

    // The states an inheriting read passes on its way up to the value it inherits, for every read in flight: a
    // read that re-enters (a var() substitution, display's fix-up) works above the entries of the read it is in.
    private readonly List<(State State, NativeCssSource? Source, NativeCssDisposition Disposition)> _pending = [];
    private int[]? _seenCandidates;
    private int _candidateGeneration;

    /// <summary>
    /// Style rules bucketed by the id, class or type name their selector's subject must carry, as in
    /// LightPanda's StyleManager, or failing those by an attribute it must carry. It narrows which rules are tried
    /// on an element; the matcher still decides. Keys compare case-insensitively, a superset of quirks-mode, HTML
    /// type-name and HTML attribute-name matching, and an attribute key is looked up for every attribute whatever
    /// its namespace, so the filter can only admit extra rules, never drop one.
    /// </summary>
    private sealed class RuleIndex
    {
        private readonly RuleBuckets _all = new();

        // The rules that declare a height alone, so that asking for them walks past no other rule.
        private readonly RuleBuckets _heights = new();

        // Per rule: the hashes of the keys each branch needs among the subject's ancestors (null: none can rule it
        // out), and whether its subjects are all, or none, pseudo-elements.
        private readonly int[][]?[] _ancestorKeys;
        private readonly bool[] _pseudoOnly;
        private readonly bool[] _noPseudo;
        private readonly bool[] _declaresLayout;
        private readonly bool[] _affectsMeasurements;
        private readonly bool[] _declaresCustom;
        private readonly RuleFlags[] _flags;
        private readonly ulong[] _propertyMasks;
        private readonly bool _hasScrollOffsets;

        internal RuleIndex(List<(CssStyleRule Rule, NativeCssOrigin Origin, long Order, string? NamespaceUri, NativeCssLayer Layer)> rules,
            RuleFlags[] flags, ulong[] propertyMasks, CssValueWork work)
        {
            var keys = new List<SelectorSubjectKey>();
            var ancestors = new List<List<SelectorSubjectKey>>();
            _ancestorKeys = new int[][]?[rules.Count];
            _pseudoOnly = new bool[rules.Count];
            _noPseudo = new bool[rules.Count];
            _declaresLayout = new bool[rules.Count];
            _affectsMeasurements = new bool[rules.Count];
            _declaresCustom = new bool[rules.Count];
            _flags = flags;
            _propertyMasks = propertyMasks;
            var hasScrollOffsets = false;
            for (var i = 0; i < rules.Count; i++)
            {
                work.Charge(1);
                var selector = rules[i].Rule.Selector;
                _pseudoOnly[i] = SelectorSubjectKeys.AllSubjectsArePseudoElements(selector);
                _noPseudo[i] = SelectorSubjectKeys.NoSubjectIsAPseudoElement(selector);
                var ruleFlags = flags[i];
                _declaresLayout[i] = (ruleFlags & RuleFlags.DeclaresLayout) != 0;
                _affectsMeasurements[i] = (ruleFlags & RuleFlags.AffectsMeasurements) != 0;
                _declaresCustom[i] = (ruleFlags & RuleFlags.DeclaresCustom) != 0;
                hasScrollOffsets |= (ruleFlags & RuleFlags.DeclaresScrollOffset) != 0;

                ancestors.Clear();
                if (SelectorSubjectKeys.TryCollectAncestorKeys(selector, ancestors))
                {
                    var branches = new int[ancestors.Count][];
                    for (var b = 0; b < ancestors.Count; b++)
                    {
                        branches[b] = new int[ancestors[b].Count];
                        for (var k = 0; k < ancestors[b].Count; k++) branches[b][k] = Hash(ancestors[b][k].Name);
                    }

                    _ancestorKeys[i] = branches;
                }

                keys.Clear();
                var keyed = SelectorSubjectKeys.TryCollect(selector, keys);
                _all.Include(i, keyed ? keys : null, work);
                if ((ruleFlags & RuleFlags.DeclaresHeight) != 0) _heights.Include(i, keyed ? keys : null, work);
            }
            _hasScrollOffsets = hasScrollOffsets;
        }

        internal bool HasScrollOffsets => _hasScrollOffsets;

        /// <summary>Fills <paramref name="candidates"/> with rule positions that may match <paramref name="element"/>, ascending.</summary>
        internal void Collect(Element element, List<int> candidates, int[] seen, ref int generation, CssValueWork work) =>
            _all.Collect(element, candidates, seen, ref generation, work);

        /// <summary>As <see cref="Collect"/>, of the rules that declare a height alone.</summary>
        internal void CollectHeights(Element element, List<int> candidates, int[] seen, ref int generation, CssValueWork work) =>
            _heights.Collect(element, candidates, seen, ref generation, work);

        internal ulong PropertyMask(int position) => _propertyMasks[position];

        /// <summary>
        /// Whether the rule at <paramref name="position"/> can match an element — or, when <paramref name="pseudo"/>,
        /// one of its pseudo-elements — whose ancestors are <paramref name="ancestors"/>: a pseudo-element rule never
        /// matches the element itself and an
        /// element rule never a pseudo-element, and a rule needing an ancestor key the element's ancestors lack
        /// cannot match — the selector filter browsers run before matching. A superset, like the index.
        /// </summary>
        internal bool Admits(int position, bool pseudo, in AncestorFilter ancestors)
        {
            if (pseudo ? _noPseudo[position] : _pseudoOnly[position]) return false;
            if (_ancestorKeys[position] is not { } branches) return true;
            foreach (var branch in branches)
            {
                var all = true;
                foreach (var key in branch)
                {
                    if (!ancestors.MayContain(key))
                    {
                        all = false;
                        break;
                    }
                }

                if (all) return true;
            }

            return false;
        }

        /// <summary>What a rule's declarations tell the index, measurement dependencies and property Bloom mask.</summary>
        internal static RuleFlags InspectRule(CssStyleRule rule, out ulong propertyMask)
        {
            var flags = RuleFlags.None;
            ulong mask = 0;
            var style = rule.Style;
            for (var d = 0; d < style.Count; d++)
            {
                var property = style.GetPropertyName(d);
                mask = property == "all" ? ulong.MaxValue : mask | PropertyMaskOf(property);
                if (property is "scroll-padding-top" or "scroll-padding-bottom" or "scroll-margin-top" or "scroll-margin-bottom")
                {
                    flags |= RuleFlags.DeclaresLayout | RuleFlags.AffectsMeasurements | RuleFlags.DeclaresScrollOffset;
                }
                else if (LayoutProperties.Contains(property))
                {
                    flags |= RuleFlags.DeclaresLayout | RuleFlags.AffectsMeasurements;
                }
                else if (property.StartsWith("--", StringComparison.Ordinal))
                {
                    flags |= RuleFlags.AffectsMeasurements | RuleFlags.DeclaresCustom;
                }

                if (DeclaresHeight(property)) flags |= RuleFlags.DeclaresHeight;
            }

            propertyMask = mask;
            return flags;
        }

        /// <summary>
        /// Whether a declaration of <paramref name="property"/> can set a height, whatever its value. A block holds the
        /// longhands of a shorthand, also of one whose <c>var()</c> is not substituted yet.
        /// </summary>
        internal static bool DeclaresHeight(string property) => property is "height" or "block-size" or "all";

        internal static bool DeclaresHeight(CssDeclarationBlock block)
        {
            var count = block.Count;
            for (var d = 0; d < count; d++)
            {
                if (DeclaresHeight(block.GetPropertyName(d))) return true;
            }

            return false;
        }

        internal static ulong BlockPropertyMask(CssDeclarationBlock block)
        {
            ulong mask = 0;
            var count = block.Count;
            for (var d = 0; d < count; d++)
            {
                var property = block.GetPropertyName(d);
                if (property == "all") return ulong.MaxValue;
                mask |= PropertyMaskOf(property);
            }

            return mask;
        }

        // Exact ordinal 2-bit Bloom mask over normalized property names.
        internal static ulong PropertyMaskOf(string name)
        {
            var hash = 2166136261u;
            for (var i = 0; i < name.Length; i++)
            {
                hash = (hash ^ name[i]) * 16777619u;
            }
            return (1UL << (int) (hash & 63)) | (1UL << (int) ((hash >> 6) & 63));
        }

        /// <summary>Whether the rule at <paramref name="position"/> declares a property a layout state answers.</summary>
        internal bool DeclaresLayout(int position) => _declaresLayout[position];

        /// <summary>Whether the rule at <paramref name="position"/> declares a custom property.</summary>
        internal bool DeclaresCustom(int position) => _declaresCustom[position];

        /// <summary>What the rule at <paramref name="position"/> declares, as far as the index and the measurements care.</summary>
        internal RuleFlags FlagsOf(int position) => _flags[position];

        /// <summary>
        /// Whether the rule can change a measurement: it declares a property the layout reads, or a custom property,
        /// which a layout property's var() can substitute.
        /// </summary>
        internal bool AffectsMeasurements(int position) => _affectsMeasurements[position];

        /// <summary>Folds <paramref name="element"/>'s own keys — type, id and classes — into <paramref name="filter"/>.</summary>
        internal static void AddKeys(ref AncestorFilter filter, Element element)
        {
            filter.Add(Hash(element.LocalName));
            for (uint i = 0; i < (uint) element.AttributeCount; i++)
            {
                var attribute = element.GetAttributeAt(i)!;
                if (attribute.NamespaceUri is not null) continue;
                if (attribute.LocalName == "id")
                {
                    if (attribute.Value.Length != 0) filter.Add(Hash(attribute.Value));
                }
                else if (attribute.LocalName == "class")
                {
                    var span = attribute.Value.AsSpan();
                    var start = 0;
                    while (start < span.Length)
                    {
                        while (start < span.Length && IsAsciiWhitespace(span[start])) start++;
                        var end = start;
                        while (end < span.Length && !IsAsciiWhitespace(span[end])) end++;
                        if (end > start) filter.Add(Hash(span[start..end]));
                        start = end;
                    }
                }
            }
        }

        private static bool IsAsciiWhitespace(char c) => c is ' ' or '\t' or '\n' or '\f' or '\r';

        // Class matching is exact, or ASCII case-insensitive in quirks mode: folding ASCII only is a superset of both.
        private static int Hash(ReadOnlySpan<char> name)
        {
            var hash = 2166136261u;
            foreach (var c in name) hash = (hash ^ FoldAscii(c)) * 16777619u;
            return (int) hash;
        }

        private static bool EqualsIgnoringAsciiCase(ReadOnlySpan<char> left, string right)
        {
            if (left.Length != right.Length) return false;
            for (var i = 0; i < left.Length; i++)
                if (left[i] != right[i] && FoldAscii(left[i]) != FoldAscii(right[i])) return false;
            return true;
        }

        private static char FoldAscii(char c) => c is >= 'A' and <= 'Z' ? (char) (c | 0x20) : c;

        /// <summary>Rule positions by the keys of their subjects; a rule without a key is offered to every element.</summary>
        /// <remarks>A struct, so that every match of an element reaches the collections through the index alone.</remarks>
        private readonly struct RuleBuckets()
        {
            private readonly List<int> _universal = [];
            private readonly Dictionary<string, List<int>> _ids = new(StringComparer.OrdinalIgnoreCase);
            // Keyed by an ASCII-case-folded hash so a class token is looked up as a span, without a substring.
            private readonly Dictionary<int, ClassBucket> _classes = new();
            private readonly Dictionary<string, List<int>> _types = new(StringComparer.OrdinalIgnoreCase);
            // The UA sheet's [hidden], [dir] and [popover] rules, which would otherwise be tried on every element.
            private readonly Dictionary<string, List<int>> _attributes = new(StringComparer.OrdinalIgnoreCase);

            /// <summary>Files the rule at <paramref name="position"/> under <paramref name="keys"/>, or under none when they are <see langword="null"/>.</summary>
            internal void Include(int position, List<SelectorSubjectKey>? keys, CssValueWork work)
            {
                if (keys is null)
                {
                    _universal.Add(position);
                    return;
                }

                foreach (var key in keys)
                {
                    work.Charge(1);
                    List<int>? bucket;
                    if (key.Kind == SelectorSubjectKeyKind.Class) bucket = ClassBucketFor(key.Name);
                    else
                    {
                        var buckets = key.Kind switch
                        {
                            SelectorSubjectKeyKind.Id => _ids,
                            SelectorSubjectKeyKind.Attribute => _attributes,
                            _ => _types,
                        };
                        if (!buckets.TryGetValue(key.Name, out bucket)) buckets.Add(key.Name, bucket = []);
                    }
                    // A selector list may key one rule into the same bucket twice.
                    if (bucket.Count == 0 || bucket[^1] != position) bucket.Add(position);
                }
            }

            /// <summary>Fills <paramref name="candidates"/> with rule positions that may match <paramref name="element"/>, ascending.</summary>
            internal void Collect(Element element, List<int> candidates, int[] seen, ref int generation, CssValueWork work)
            {
                candidates.Clear();
                if (++generation == int.MaxValue)
                {
                    Array.Clear(seen);
                    generation = 1;
                }
                var sorted = true;
                Add(candidates, _universal, seen, generation, ref sorted, work);
                if (_types.Count != 0 && _types.TryGetValue(element.LocalName, out var typed)) Add(candidates, typed, seen, generation, ref sorted, work);
                if (_ids.Count != 0 || _classes.Count != 0 || _attributes.Count != 0)
                    for (uint i = 0; i < (uint) element.AttributeCount; i++)
                    {
                        work.Charge(1);
                        var attribute = element.GetAttributeAt(i)!;
                        // Selectors 4 §6: the matcher compares an attribute's local name with the selector's, ASCII
                        // case-insensitively on an HTML element in an HTML document and exactly elsewhere, in whatever
                        // namespace the selector allows; a case-insensitive lookup of every attribute admits all of those.
                        if (_attributes.Count != 0 && _attributes.TryGetValue(attribute.LocalName, out var attributed))
                            Add(candidates, attributed, seen, generation, ref sorted, work);
                        if (attribute.NamespaceUri is not null) continue;
                        if (attribute.LocalName == "id")
                        {
                            if (_ids.TryGetValue(attribute.Value, out var identified)) Add(candidates, identified, seen, generation, ref sorted, work);
                        }
                        else if (attribute.LocalName == "class" && _classes.Count != 0)
                            AddClasses(candidates, attribute.Value, seen, generation, ref sorted, work);
                    }
                if (!sorted) candidates.Sort();
            }

            // DOM §2.3 ordered set parser: class names are separated by ASCII whitespace.
            private void AddClasses(List<int> candidates, string value, int[] seen, int generation, ref bool sorted, CssValueWork work)
            {
                var span = value.AsSpan();
                var start = 0;
                while (start < span.Length)
                {
                    work.Charge(1);
                    while (start < span.Length && IsAsciiWhitespace(span[start])) start++;
                    var end = start;
                    while (end < span.Length && !IsAsciiWhitespace(span[end])) end++;
                    if (end > start)
                    {
                        var token = span[start..end];
                        if (_classes.TryGetValue(Hash(token), out var entry))
                            for (; entry is not null; entry = entry.Next)
                                if (EqualsIgnoringAsciiCase(token, entry.Name))
                                {
                                    Add(candidates, entry.Rules, seen, generation, ref sorted, work);
                                    break;
                                }
                    }
                    start = end;
                }
            }

            private static void Add(List<int> candidates, List<int> bucket, int[] seen, int generation, ref bool sorted, CssValueWork work)
            {
                foreach (var index in bucket)
                {
                    if (seen[index] == generation) continue;
                    seen[index] = generation;
                    if (candidates.Count != 0 && candidates[^1] > index) sorted = false;
                    candidates.Add(index);
                }
                work.Charge(1);
            }

            private List<int> ClassBucketFor(string name)
            {
                var hash = Hash(name);
                _classes.TryGetValue(hash, out var head);
                for (var entry = head; entry is not null; entry = entry.Next)
                    if (EqualsIgnoringAsciiCase(name, entry.Name)) return entry.Rules;
                var created = new ClassBucket(name, head);
                _classes[hash] = created;
                return created.Rules;
            }

            private sealed class ClassBucket(string name, ClassBucket? next)
            {
                internal string Name { get; } = name;
                internal List<int> Rules { get; } = [];
                internal ClassBucket? Next { get; } = next;
            }
        }
    }

    /// <summary>The ancestor filter of <paramref name="element"/>: its parent's, with the parent's own keys.</summary>
    private AncestorFilter AncestorsOf(Element element)
    {
        _ancestorFilters ??= new();
        if (_ancestorFilters.TryGetValue(element, out var known)) return known;

        // Climb to the nearest ancestor already known, or to the root, then fill the chain back down: a document
        // can nest deeper than a recursion's stack allows.
        var chain = new List<Element> { element };
        var filter = default(AncestorFilter);
        while (chain[^1].ParentNode is Element parent)
        {
            if (_ancestorFilters.TryGetValue(parent, out filter))
            {
                break;
            }

            chain.Add(parent);
        }

        for (var i = chain.Count - 1; i >= 0; i--)
        {
            if (chain[i].ParentNode is Element parent)
            {
                RuleIndex.AddKeys(ref filter, parent);
            }

            _ancestorFilters[chain[i]] = filter;
        }

        return filter;
    }

    /// <summary>
    /// A 256-bit Bloom filter of the ids, classes and type names of an element's ancestors: a key it lacks is
    /// certainly absent; one it has may be present.
    /// </summary>
    internal struct AncestorFilter
    {
        private ulong _a, _b, _c, _d;

        internal void Add(int hash)
        {
            Set(hash & 255);
            Set((hash >> 8) & 255);
        }

        internal readonly bool MayContain(int hash) => Has(hash & 255) && Has((hash >> 8) & 255);

        private void Set(int bit)
        {
            var mask = 1UL << (bit & 63);
            switch (bit >> 6)
            {
                case 0: _a |= mask; break;
                case 1: _b |= mask; break;
                case 2: _c |= mask; break;
                default: _d |= mask; break;
            }
        }

        private readonly bool Has(int bit)
        {
            var mask = 1UL << (bit & 63);
            return ((bit >> 6) switch { 0 => _a, 1 => _b, 2 => _c, _ => _d } & mask) != 0;
        }
    }
}
