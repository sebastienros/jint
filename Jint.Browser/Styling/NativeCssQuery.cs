using Jint.HtmlParser;
using Jint.HtmlParser.Css;
using Jint.HtmlParser.Css.Media;
using Jint.HtmlParser.Css.Model;
using Jint.HtmlParser.Css.Model.Syntax;
using Jint.HtmlParser.Css.Selectors;
using Jint.HtmlParser.Css.Values;
using Jint.HtmlParser.Css.Values.Properties;

namespace Jint.Browser.Styling;

internal enum NativeCssOrigin { UserAgent, User, Author }
internal enum NativeCssDisposition { Cascaded, Initial, Inherited, InvalidAtComputedValue }
internal sealed record NativeCssSheet(CssStyleSheet Sheet, NativeCssOrigin Origin, string? NamespaceUri = null);
internal sealed record NativeCssSource(CssStyleRule? Rule, CssDeclarationBlock Block,
    NativeCssOrigin Origin, SelectorSpecificity Specificity, long Order, bool Inline, NativeCssLayer? Layer = null,
    int EncapsulationDepth = 0, int ScopeProximity = int.MaxValue, ulong PropertyMask = ulong.MaxValue, RuleFlags Flags = RuleFlags.None);
internal sealed record NativeCssProperty(string Name, string Text, NativeCssSource? Source, NativeCssDisposition Disposition);

// CSS Cascade 5 §§6-7. One synchronous query, with text values and iterative inheritance.
internal sealed partial class NativeCssQuery
{
    private static readonly Dictionary<string, NativeCssProperty> InitialProperties = BuildInitialProperties();

    private static Dictionary<string, NativeCssProperty> BuildInitialProperties()
    {
        var map = new Dictionary<string, NativeCssProperty>(CssPropertyRegistry.Completed.Count, StringComparer.Ordinal);
        foreach (var entry in CssPropertyRegistry.Completed.Values)
        {
            if (entry.Longhands.Count == 0)
            {
                map[entry.Name] = new NativeCssProperty(entry.Name, entry.InitialValue, null, NativeCssDisposition.Initial);
            }
        }
        return map;
    }

    internal const string Invalidated = "The native CSS query was invalidated by mutation.";
    private readonly NativeCssQueryDiagnostics.QueryRecord? _diagnostics;
    internal NativeCssQueryDiagnostics.QueryRecord? Diagnostics => _diagnostics;
    private readonly Document _document;
    private readonly ulong _documentStamp;
    private readonly CssMutationStamp _resourceStamp;
    private readonly NativeCssStyleSheets.StampReader _resourceStampReader;
    private readonly Func<long>? _controlRevisionEpochReader;
    private readonly long _controlRevisionEpoch;
    private readonly CheckpointCounter? _checkpoints;

    internal sealed class CheckpointCounter
    {
        internal int Count { get; set; }
    }
    private readonly NativeCssSheet[] _sheets;
    private readonly CssStyleSheetRevisionSnapshot _sheetRevisions;
    private readonly Dictionary<Element, (CssDeclarationBlock Block, CssMutationStamp Stamp)> _inline = new();
    private long _inlineVerifiedEpoch = -1;
    private int _inlineVerifiedCount = -1;
    private readonly Dictionary<Element, State> _states = new();

    // States made of the rules that declare a property geometry reads (LayoutProperties), which is all a
    // layout pass asks of an element: the same winners for those properties, from a fraction of the rules.
    private readonly Dictionary<Element, State> _layoutStates = new();

    // States made of the rules that declare a custom property, which answer custom property reads (StateFor) until an
    // element has a full state, and the custom part of a coupled flex item's fingerprint (CustomSourcesOf). Allocated by
    // the first one, so a query that reads no custom property pays nothing for it.
    private Dictionary<Element, State>? _customStates;
    private readonly Dictionary<(Element Element, SelectorPseudoElement Pseudo), State> _pseudoStates = new();
    private readonly CssMediaEnvironment _media;
    private readonly SelectorEnvironment _selectors;
    private readonly CssValueWork _work;
    private readonly bool _readInlineAttributes;
    private Action? _readWitness;
    private bool _aborted;
    private List<(CssStyleRule Rule, NativeCssOrigin Origin, long Order, string? NamespaceUri, NativeCssLayer Layer)>? _rules;

    internal NativeCssQuery(Document document, IReadOnlyList<NativeCssSheet> sheets,
        IReadOnlyList<(Element Element, CssDeclarationBlock Block)> inline,
        CssMediaEnvironment media, in SelectorEnvironment selectors, CssValueWork work,
        bool readInlineAttributes = false, NativeCssQueryDiagnostics? diagnostics = null,
        CheckpointCounter? checkpoints = null, Func<long>? controlRevisionEpochReader = null)
    {
        _document = document;
        _documentStamp = document.MutationStamp;
        _resourceStampReader = NativeCssStyleSheets.OpenStamp(document);
        _resourceStamp = _resourceStampReader.Read();
        _controlRevisionEpochReader = controlRevisionEpochReader;
        _controlRevisionEpoch = controlRevisionEpochReader is not null ? controlRevisionEpochReader() : -1;
        _checkpoints = checkpoints;
        _media = media;
        _forcedColors = string.Equals(media.ForcedColors, "active", StringComparison.OrdinalIgnoreCase);
        _selectors = selectors;
        _work = work;
        _readInlineAttributes = readInlineAttributes;
        _sheets = new NativeCssSheet[sheets.Count];
        var roots = new CssStyleSheet[sheets.Count];
        for (var i = 0; i < sheets.Count; i++)
        {
            work.Charge(1);
            if (!Enum.IsDefined(sheets[i].Origin)) throw new ArgumentException("Invalid CSS origin.", nameof(sheets));
            _sheets[i] = sheets[i];
            roots[i] = sheets[i].Sheet;
            NativeCssParsing.PrepareImports(roots[i], work);
        }
        _sheetRevisions = CssStyleSheetRevisionSnapshot.Capture(roots, work);
        foreach (var item in inline)
        {
            work.Charge(1);
            if (!ReferenceEquals(item.Element.OwnerDocument, document))
                throw new ArgumentException("Inline style belongs to another document.", nameof(inline));
            _inline.Add(item.Element, (item.Block, item.Block.Stamp));
        }
        Verify();
        _diagnostics = diagnostics?.QueryStarted();
    }

    internal CssValueWork Work => _work;

    internal bool HasOnlyUserAgentSheet =>
        _sheets.Length == 1 && _sheets[0].Origin == NativeCssOrigin.UserAgent && _diagnostics is null;

    internal void AttachReadWitness(Action witness)
    {
        if (_readWitness is not null || _states.Count != 0)
            throw new InvalidOperationException("The read witness must be attached once before querying styles.");
        _readWitness = witness;
        Verify();
    }

    internal NativeCssProperty GetProperty(Element element, string name, ref SelectorMatchWork matching) =>
        GetNormalizedProperty(element, null, CssPropertyRegistry.NormalizeName(name, _work), ref matching);

    internal NativeCssProperty GetProperty(Element element, SelectorPseudoElement? pseudo, string name, ref SelectorMatchWork matching) =>
        GetNormalizedProperty(element, pseudo, CssPropertyRegistry.NormalizeName(name, _work), ref matching);

    internal NativeCssProperty GetNormalizedProperty(Element element, string name, ref SelectorMatchWork matching) =>
        GetNormalizedProperty(element, null, name, ref matching);

    internal NativeCssProperty GetNormalizedProperty(Element element, SelectorPseudoElement? pseudo, string name, ref SelectorMatchWork matching)
    {
        try
        {
            Verify();
            var before = _checkpoints?.Count ?? -1;
            var result = ReadProperty(element, pseudo, name, ref matching);
            if (before < 0 || before != _checkpoints!.Count)
            {
                matching.VerifyRead();
                Verify();
            }
            return result;
        }
        catch { _aborted = true; _states.Clear(); _layoutStates.Clear(); _customStates?.Clear(); _pseudoStates.Clear(); _ancestorFilters?.Clear(); throw; }
    }

    internal bool HasPropertyInput(Element element, string name, ref SelectorMatchWork matching) =>
        HasPropertyInput(element, null, name, ref matching);

    internal bool HasPropertyInput(Element element, SelectorPseudoElement? pseudo, string name, ref SelectorMatchWork matching)
    {
        var state = StateOf(element, pseudo, ref matching);
        if (state.Sources.Count == 0) return false;
        var mask = RuleIndex.PropertyMaskOf(name);
        if ((state.DeclaredMask & mask) != mask) return false;
        foreach (var source in state.Sources)
        {
            _work.Charge(1);
            if ((source.PropertyMask & mask) != mask) continue;
            if (source.Block.HasPropertyInput(name, _work)) return true;
        }
        return false;
    }

    // A pseudo-element's state sits first in the inheritance chain; its parent is the originating element
    // (CSS Pseudo-Elements 4 §4: ::before and ::after inherit from it like a first and last child would).
    private NativeCssProperty ReadProperty(Element element, SelectorPseudoElement? pseudo, string name, ref SelectorMatchWork matching)
    {
        var custom = name.StartsWith("--", StringComparison.Ordinal);
        var metadata = CssPropertyRegistry.Find(name);
        if (!custom && metadata is null) return new(name, "", null, NativeCssDisposition.Initial);
        if (metadata is { Longhands.Count: > 0 })
        {
            var entries = new CssDeclaration[metadata.Longhands.Count];
            for (var i = 0; i < entries.Length; i++)
            {
                _work.Charge(1);
                var property = GetProperty(element, pseudo, metadata.Longhands[i], ref matching);
                entries[i] = new(property.Name, property.Text, false, default);
            }
            return new(name, CssDeclarationBlock.ShorthandValue(entries, metadata, _work, computed: true), null,
                NativeCssDisposition.Cascaded);
        }
        if (name == "display")
        {
            if (pseudo is null)
            {
                if (((_states.TryGetValue(element, out var cachedState) || _layoutStates.TryGetValue(element, out cachedState))
                    && cachedState.Computed is not null
                    && cachedState.Computed.TryGetValue(name, out var cachedDisplay)))
                {
                    _diagnostics?.CacheHit(element, name);
                    return cachedDisplay;
                }

                WarmParents(element, ref matching);
            }
            else
            {
                GetNormalizedProperty(element, null, name, ref matching);
            }
        }
        var pending = _pending;
        var start = pending.Count;
        try
        {
            return ReadInherited(element, pseudo, name, custom, metadata, start, ref matching);
        }
        finally
        {
            if (pending.Count > start) pending.RemoveRange(start, pending.Count - start);
        }
    }

    private NativeCssProperty ReadInherited(Element element, SelectorPseudoElement? pseudo, string name, bool custom,
        CssPropertyMetadata? metadata, int start, ref SelectorMatchWork matching)
    {
        var pending = _pending;
        var current = element;
        var currentPseudo = pseudo;
        NativeCssProperty result;
        while (true)
        {
            _work.Charge(1);
            var state = currentPseudo is { } kind ? PseudoStateOf(current, kind, ref matching, verifyEntry: false) : StateFor(current, name, ref matching, verifyEntry: false);
            if (state.Computed is not null && state.Computed.TryGetValue(name, out result!))
            {
                _diagnostics?.CacheHit(current, name);
                break;
            }
            var candidate = Winner(state, name);
            var text = candidate?.Declaration.Value;
            var disposition = NativeCssDisposition.Cascaded;
            if (!custom && text is not null && (text.Contains("var(", StringComparison.Ordinal) || text.Contains("env(", StringComparison.OrdinalIgnoreCase)))
            {
                text = Substitute(current, currentPseudo, text, ref matching);
                // CSS Variables 1 §3.2: a pending shorthand expands only once its text is substituted.
                if (text is not null && candidate!.Declaration.PendingShorthand is { } shorthand)
                    text = CssDeclarationBlock.PendingLonghandValue(shorthand, name, text, _work);
                if (text is not null) text = CssLayoutValues.AcceptsText(name, text, _work, out var normalized) ? normalized : null;
                if (text is null) disposition = NativeCssDisposition.InvalidAtComputedValue;
            }
            var inherited = custom || metadata!.Inherited;
            var inherit = text is null ? inherited : !custom && (text == "inherit" || text == "unset" && inherited);
            if (inherit && (currentPseudo is not null ? current : InheritanceParent(current)) is { } parent)
            {
                pending.Add((state, candidate?.Source, disposition == NativeCssDisposition.InvalidAtComputedValue
                    ? disposition : NativeCssDisposition.Inherited));
                current = parent;
                currentPseudo = null;
                continue;
            }
            if (text is null || inherit || !custom && text is "initial" or "unset")
            {
                // Fast path: absent non-inherited property resolving to its initial value.
                // Skip allocating a NativeCssProperty and growing state.Computed when Winner()
                // already rejects absent properties in O(1) via DeclaredMask.
                if (candidate is null && !custom && !inherited && !_forcedColors && _diagnostics is null
                    && name != "display" && !(currentPseudo is not null && name == "content")
                    && !CssMotionShorthands.IsTimeList(name)
                    && pending.Count == start
                    && InitialProperties.TryGetValue(name, out var initial))
                {
                    return initial;
                }

                text = custom ? "" : metadata!.InitialValue;
                if (disposition != NativeCssDisposition.InvalidAtComputedValue) disposition = NativeCssDisposition.Initial;
            }
            if (name == "display") text = Display(state, text, ref matching);
            // CSS Generated Content 3 §1.1: on ::before and ::after, content: normal computes to none.
            else if (currentPseudo is not null && name == "content" && text == "normal") text = "none";
            else if (CssMotionShorthands.IsTimeList(name)) text = CssMotionShorthands.ComputedTimes(text, _work);
            result = candidate is null && disposition == NativeCssDisposition.Initial && !_forcedColors
                && InitialProperties.TryGetValue(name, out var cachedInitial) && ReferenceEquals(cachedInitial.Text, text)
                ? cachedInitial
                : new(name, text, candidate?.Source, disposition);
            if (_forcedColors) result = ForcedColors(state, result, ref matching);
            state.EnsureComputed().Add(name, result);
            _diagnostics?.ComputedPublished(current, name);
            break;
        }
        while (pending.Count > start)
        {
            var item = pending[^1];
            pending.RemoveAt(pending.Count - 1);
            _work.Charge(1);
            result = result with
            {
                Text = name == "display" ? Display(item.State, result.Text, ref matching) : result.Text,
                Source = item.Source,
                Disposition = item.Disposition
            };
            // An inheriting descendant takes its parent's computed value, forced or not, and is then forced itself.
            if (_forcedColors) result = ForcedColors(item.State, result, ref matching);
            item.State.EnsureComputed().Add(name, result);
            _diagnostics?.ComputedPublished(item.State.Element, name);
        }
        return result;
    }

    internal IReadOnlyList<CssStyleRule> MatchedRules(Element element, ref SelectorMatchWork matching) =>
        MatchedRules(element, null, ref matching);

    internal IReadOnlyList<CssStyleRule> MatchedRules(Element element, SelectorPseudoElement? pseudo, ref SelectorMatchWork matching)
    {
        var state = StateOf(element, pseudo, ref matching);
        Verify();
        return state.Matches.AsReadOnly();
    }

    internal IReadOnlyList<NativeCssProperty> Enumerate(Element element, ref SelectorMatchWork matching) =>
        Enumerate(element, null, ref matching);

    internal IReadOnlyList<NativeCssProperty> Enumerate(Element element, SelectorPseudoElement? pseudo, ref SelectorMatchWork matching)
    {
        var own = pseudo is { } kind ? PseudoStateOf(element, kind, ref matching) : StateOf(element, ref matching);
        if (own.Enumeration is { } cached) return cached;
        var names = new HashSet<string>(new Names(_work));
        foreach (var entry in CssPropertyRegistry.Completed.Values)
        {
            _work.Charge(1);
            if (entry.Longhands.Count == 0) names.Add(entry.Name);
        }
        foreach (var source in own.Sources)
            foreach (var name in source.Block.CustomPropertyNames(_work))
            {
                _work.Charge(1);
                names.Add(name);
            }
        for (Element? current = pseudo is null ? InheritanceParent(element) : element; current is not null; current = InheritanceParent(current))
        {
            _work.Charge(1);
            foreach (var source in StateOf(current, ref matching).Sources)
                foreach (var name in source.Block.CustomPropertyNames(_work))
                {
                    _work.Charge(1);
                    names.Add(name);
                }
        }
        var sorted = names.ToList();
        sorted.Sort((left, right) =>
        {
            _work.Charge(System.Math.Min(left.Length, right.Length));
            return string.CompareOrdinal(left, right);
        });
        var result = new List<NativeCssProperty>();
        foreach (var name in sorted)
        {
            _work.Charge(1);
            result.Add(GetProperty(element, pseudo, name, ref matching));
        }
        Verify();
        return own.Enumeration = result.AsReadOnly();
    }

    private State StateOf(Element element, ref SelectorMatchWork matching) => StateOf(element, null, ref matching);

    /// <summary>
    /// The state a read of <paramref name="name"/> needs: the element's full state when it has one, else for a property
    /// geometry reads its layout state — the rules that declare one of those properties — and for a custom property its
    /// custom state — the rules that declare a custom property — each of which answers its properties exactly as the
    /// full state does, since only a rule declaring a property can be a winner for it; else its full state. A var() in
    /// a layout value then substitutes without matching every rule against the element and its ancestors.
    /// </summary>
    private State StateFor(Element element, string name, ref SelectorMatchWork matching, bool verifyEntry = true)
        => _states.ContainsKey(element) ? StateOf(element, null, ref matching, verifyEntry: verifyEntry)
            : LayoutProperties.Contains(name) ? StateOf(element, null, ref matching, layout: true, verifyEntry: verifyEntry)
            : name.StartsWith("--", StringComparison.Ordinal) ? StateOf(element, null, ref matching, verifyEntry: verifyEntry, custom: true)
            : StateOf(element, null, ref matching, verifyEntry: verifyEntry);

    /// <summary>The longhands the flat layout and the visibility rules read, and what resolving their lengths reads.</summary>
    internal static readonly HashSet<string> LayoutProperties = new(StringComparer.Ordinal)
    {
        "display", "visibility", "position", "direction", "white-space", "white-space-collapse", "text-wrap-mode",
        "flex-basis", "flex-direction", "flex-grow", "flex-shrink", "flex-wrap", "align-items", "align-self",
        "width", "min-width", "max-width", "height", "min-height", "max-height",
        "inline-size", "min-inline-size", "max-inline-size", "block-size", "min-block-size", "max-block-size",
        "top", "right", "bottom", "left", "inset-block-start", "inset-block-end", "inset-inline-start", "inset-inline-end", "transform", "pointer-events",
        "overflow-x", "overflow-y", "overflow-inline", "overflow-block",
        "grid-template-columns", "grid-column-start", "grid-column-end", "column-gap", "font-size", "writing-mode",
        // Grid placement (Layout/GridPlacement): the shorthands are kept as authored, not expanded into the longhands.
        "grid-template-rows", "grid-auto-flow", "grid-row-start", "grid-row-end", "grid-row", "grid-column", "grid-area",
        "aspect-ratio",
        "padding-left", "padding-right", "border-left-width", "border-right-width", "border-left-style", "border-right-style",
        "box-sizing",
        "scroll-padding-top", "scroll-padding-bottom", "scroll-margin-top", "scroll-margin-bottom",
    };

    /// <summary>
    /// Whether any rule in the active plan or an inline style on <paramref name="element"/> may declare a
    /// non-inherited scroll-padding or scroll-margin offset. When <see langword="false"/>, all four resolve to 0.
    /// </summary>
    internal bool MayHaveScrollOffset(Element element)
    {
        PrepareRules();
        return _index!.HasScrollOffsets || HasInlineStyle(element, out _);
    }

    /// <summary>
    /// Whether a rule that may match <paramref name="element"/>, or its inline style, may declare its height, without
    /// matching a rule or reading its style. When <see langword="false"/>, its height is <c>auto</c>. A declaration
    /// counts whatever its value, <c>auto</c> too.
    /// </summary>
    internal bool MayHaveAuthoredHeight(Element element)
    {
        PrepareRules();
        if (HasInlineStyle(element, out var unread)
            && (unread is null ? RuleIndex.DeclaresHeight(_inline[element].Block) : MayDeclareHeight(unread)))
        {
            return true;
        }

        var candidates = _candidateBuffer ?? [];
        _candidateBuffer = null;
        _index!.CollectHeights(element, candidates, _seenCandidates!, ref _candidateGeneration, _work);
        var found = false;
        if (candidates.Count != 0)
        {
            var ancestors = AncestorsOf(element);
            foreach (var position in candidates)
            {
                if (Admits(position, pseudo: false, ancestors))
                {
                    found = true;
                    break;
                }
            }
        }

        _candidateBuffer = candidates;
        return found;
    }

    // Looks in the text of a style attribute for the names RuleIndex.DeclaresHeight knows, instead of parsing it. That
    // says yes too often, as for line-height, and always for a text with an escape, which can spell any name.
    private static bool MayDeclareHeight(string style) =>
        style.Contains("height", StringComparison.OrdinalIgnoreCase)
        || style.Contains("block-size", StringComparison.OrdinalIgnoreCase)
        || style.Contains("all", StringComparison.OrdinalIgnoreCase)
        || style.Contains('\\');

    /// <summary>
    /// Whether <paramref name="element"/> has an inline style; <paramref name="unread"/> is its text when this query has
    /// not read its declarations yet.
    /// </summary>
    private bool HasInlineStyle(Element element, out string? unread)
    {
        unread = null;
        if (_inline.ContainsKey(element))
        {
            return true;
        }

        if (_readInlineAttributes && element.AttributeCount > 0)
        {
            unread = element.GetAttribute("style");
        }

        return unread is not null;
    }

    // Whether the index lets the rule at a position be tried on an element with these ancestors. A scoped rule always
    // is: its scoping root is matched apart from its selector.
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    private bool Admits(int position, bool pseudo, in AncestorFilter ancestors) =>
        _scopeChains?.ContainsKey(_rules![position].Rule) == true || _index!.Admits(position, pseudo, ancestors);

    private State PseudoStateOf(Element element, SelectorPseudoElement pseudo, ref SelectorMatchWork matching, bool verifyEntry = true) =>
        StateOf(element, pseudo, ref matching, verifyEntry: verifyEntry);

    // A pseudo-element's state holds the rules whose subject is that pseudo-element of the element; it has
    // no style attribute of its own, so inline declarations never reach it.
    private State StateOf(Element element, SelectorPseudoElement? pseudo, ref SelectorMatchWork matching, bool layout = false, bool verifyEntry = true,
        bool custom = false)
    {
        if (verifyEntry) Verify();
        if (!ReferenceEquals(element.OwnerDocument, _document)) throw new ArgumentException("Element belongs to another document.");
        if (pseudo is { } kind ? _pseudoStates.TryGetValue((element, kind), out var cached)
            : custom ? _customStates is not null && _customStates.TryGetValue(element, out cached)
            : (layout ? _layoutStates : _states).TryGetValue(element, out cached))
            return cached;
        if (!verifyEntry) Verify();
        matching.Observe(element);

        // The first state an element has, of whichever kind, is the one that publishes: each element publishes once.
        var first = pseudo is null && !_states.ContainsKey(element) && !_layoutStates.ContainsKey(element)
            && (_customStates is null || !_customStates.ContainsKey(element));
        var state = new State(element, pseudo);
        PrepareRules();
        var depth = 0;
        for (var root = element.TreeShadowRoot; root is not null; root = root.Host.TreeShadowRoot)
        {
            _work.Charge(1);
            depth++;
        }
        // Matching may re-enter this query for another element; that call then allocates its own buffer.
        var candidates = _candidateBuffer ?? [];
        _candidateBuffer = null;
        _index!.Collect(element, candidates, _seenCandidates!, ref _candidateGeneration, _work);
        var ancestors = AncestorsOf(element);

        // A full state after a layout or custom state takes the rules those matched as they are: each rule is matched once.
        Dictionary<CssStyleRule, NativeCssSource>? matchedForLayout = null;
        var reuseLayout = false;
        var reuseCustom = false;
        if (!layout && !custom && pseudo is null)
        {
            if (_layoutStates.TryGetValue(element, out var partial))
            {
                reuseLayout = true;
                Reuse(partial, state, ref matchedForLayout);
            }

            if (_customStates is not null && _customStates.TryGetValue(element, out var customPartial))
            {
                reuseCustom = true;
                Reuse(customPartial, state, ref matchedForLayout);
            }
        }

        foreach (var position in candidates)
        {
            _work.Charge(1);
            var (rule, origin, order, namespaceUri, layer) = _rules![position];
            if (layout && !_index.DeclaresLayout(position) || custom && !_index.DeclaresCustom(position)) continue;
            if (matchedForLayout is not null && (reuseLayout && _index.DeclaresLayout(position) || reuseCustom && _index.DeclaresCustom(position)))
            {
                if (matchedForLayout.TryGetValue(rule, out var reused))
                {
                    state.Matches.Add(rule);
                    state.AddSource(reused);
                }

                continue;
            }

            if (!Admits(position, pseudo is not null, ancestors)) continue;
            if (namespaceUri is not null && element.NamespaceUri != namespaceUri) continue;
            var scope = (rule.ParentStyleSheet?.Attachment.OwnerNode ??
                rule.ParentStyleSheet?.EffectiveOwnerNode(_work))?.TreeShadowRoot;
            var hostRule = ReferenceEquals(scope?.Host, element);
            if (origin == NativeCssOrigin.Author && !hostRule && !ReferenceEquals(scope, element.TreeShadowRoot)) continue;
            _diagnostics?.RuleAttempted(element, rule);
            SelectorSpecificity specificity = default;
            var proximity = int.MaxValue;
            var matched = _scopeChains is not null && _scopeChains.TryGetValue(rule, out var chain)
                ? !hostRule && TryMatchScoped(element, pseudo, rule, chain, scope, ref matching, out specificity, out proximity)
                : pseudo is { } target
                    ? rule.TryMatchPseudoElement(element, target, out specificity, null, _selectors, ref matching, scope)
                    : rule.TryMatch(element, out specificity, null, _selectors, ref matching, scope);
            if (matched)
            {
                _diagnostics?.RuleMatched(element, rule);
                state.Matches.Add(rule);
                state.AddSource(new(rule, rule.Style, origin, specificity, order, false, layer, depth + (hostRule ? 1 : 0),
                    proximity, _index.PropertyMask(position), _index.FlagsOf(position)));
            }
        }
        _candidateBuffer = candidates;
        if (pseudo is { } owned)
        {
            matching.VerifyRead();
            Verify();
            _pseudoStates.Add((element, owned), state);
            return state;
        }
        if (_readInlineAttributes && !_inline.ContainsKey(element))
            for (uint i = 0; i < (uint) element.AttributeCount; i++)
            {
                _work.Charge(1);
                var attribute = element.GetAttributeAt(i)!;
                if (attribute.NamespaceUri is not null || !CssText.Equals(attribute.LocalName, "style", _work)) continue;
                var block = NativeCssStyleSheets.InlineOf(element, _work);
                Verify();
                _inline.Add(element, (block, block.Stamp));
                break;
            }
        if (_inline.TryGetValue(element, out var inline))
            state.AddSource(new(null, inline.Block, NativeCssOrigin.Author, default, _rules!.Count, true,
                EncapsulationDepth: depth, PropertyMask: RuleIndex.BlockPropertyMask(inline.Block)));
        matching.VerifyRead();
        Verify();
        if (custom)
        {
            (_customStates ??= []).Add(element, state);
        }
        else if (layout)
        {
            _layoutStates.Add(element, state);
        }
        else
        {
            _states.Add(element, state);
        }

        if (first) _diagnostics?.StatePublished(element);
        return state;
    }

    /// <summary>
    /// One source of an element's layout state — a rule that declares a property geometry reads and matched it, or the
    /// element's inline style — as its declaration block, that block's stamp, and what the cascade orders matches by that
    /// can differ from one match of the same rule to the next (<see cref="Compare"/>): the specificity of the selector
    /// that matched, the scope proximity, and the encapsulation depth. Origin, layer and order are the rule's own.
    /// </summary>
    internal readonly record struct LayoutSource(CssDeclarationBlock Block, CssMutationStamp Stamp, SelectorSpecificity Specificity,
        int ScopeProximity, int EncapsulationDepth);

    /// <summary>
    /// What <paramref name="element"/>'s layout state is made of, in cascade order: the rules that declare a property
    /// geometry reads and match it, and its inline style. Over one rule plan, an element whose sources are the same
    /// blocks at the same stamps, matched with the same specificity, proximity and depth, with the same parent, has
    /// every such property at the same value — the plan's rules and blocks outlive a query, and any change to a sheet or
    /// a rule changes the plan or a stamp — except where a value substitutes a custom property, which rules outside the
    /// layout state can declare (<see cref="CustomSourcesOf"/>, <see cref="SubstitutesVariables"/>). The state is the one
    /// the element's own layout reads use, built here only if this query has not built it yet.
    /// </summary>
    internal LayoutSource[] LayoutSourcesOf(Element element, ref SelectorMatchWork matching)
        => _states.TryGetValue(element, out var full)
            ? SourcesOf(full.Sources, RuleFlags.DeclaresLayout)
            : SourcesOf(StateOf(element, null, ref matching, layout: true).Sources, RuleFlags.None);

    /// <summary>Whether <paramref name="element"/>'s layout state is made of <paramref name="expected"/> (<see cref="LayoutSourcesOf"/>), without allocating.</summary>
    internal bool LayoutSourcesAre(Element element, LayoutSource[] expected, ref SelectorMatchWork matching)
        => _states.TryGetValue(element, out var full)
            ? SourcesAre(full.Sources, RuleFlags.DeclaresLayout, expected)
            : SourcesAre(StateOf(element, null, ref matching, layout: true).Sources, RuleFlags.None, expected);

    /// <summary>
    /// The rules that declare a custom property and match <paramref name="element"/>, and its inline style, as
    /// <see cref="LayoutSourcesOf"/> gives them: unchanged, with the same parent, the element's own custom properties have
    /// the values they had, so a <c>var()</c> in its layout values substitutes the same text. Matching only those rules
    /// is a pass over few candidates, built once per query and only for an item whose layout values substitute one.
    /// </summary>
    internal LayoutSource[] CustomSourcesOf(Element element, ref SelectorMatchWork matching)
        => _states.TryGetValue(element, out var full)
            ? SourcesOf(full.Sources, RuleFlags.DeclaresCustom)
            : SourcesOf(StateOf(element, null, ref matching, custom: true).Sources, RuleFlags.None);

    /// <summary>Whether <paramref name="element"/>'s custom property sources are <paramref name="expected"/> (<see cref="CustomSourcesOf"/>).</summary>
    internal bool CustomSourcesAre(Element element, LayoutSource[] expected, ref SelectorMatchWork matching)
        => _states.TryGetValue(element, out var full)
            ? SourcesAre(full.Sources, RuleFlags.DeclaresCustom, expected)
            : SourcesAre(StateOf(element, null, ref matching, custom: true).Sources, RuleFlags.None, expected);

    /// <summary>Whether any declaration of <paramref name="sources"/> substitutes a <c>var()</c> or an <c>env()</c>.</summary>
    internal bool SubstitutesVariables(LayoutSource[] sources)
    {
        foreach (var source in sources)
        {
            foreach (var declaration in source.Block.ResolveAll(_work))
            {
                if (Substitutes(declaration.Value) || declaration.PendingShorthand is { } pending && Substitutes(pending))
                {
                    return true;
                }
            }
        }

        return false;

        static bool Substitutes(string text)
            => text.Contains("var(", StringComparison.OrdinalIgnoreCase) || text.Contains("env(", StringComparison.OrdinalIgnoreCase);
    }

    // The sources of a state, or of a full state those a layout or custom state of the element would have had: its
    // inline style and the rules declaring what only (flags) — in the same order, since every state matches its rules in
    // candidate order and adds the inline style last — so an element whose full state was built first is not matched again.
    private LayoutSource[] SourcesOf(List<NativeCssSource> sources, RuleFlags only)
    {
        var count = 0;
        foreach (var source in sources)
        {
            if (Kept(source, only)) count++;
        }

        var result = new LayoutSource[count];
        var next = 0;
        foreach (var source in sources)
        {
            _work.Charge(1);
            if (Kept(source, only))
            {
                result[next++] = new(source.Block, source.Block.Stamp, source.Specificity, source.ScopeProximity, source.EncapsulationDepth);
            }
        }

        return result;
    }

    private bool SourcesAre(List<NativeCssSource> sources, RuleFlags only, LayoutSource[] expected)
    {
        var index = 0;
        foreach (var source in sources)
        {
            _work.Charge(1);
            if (!Kept(source, only))
            {
                continue;
            }

            if (index == expected.Length)
            {
                return false;
            }

            var known = expected[index++];
            if (!ReferenceEquals(source.Block, known.Block) || source.Block.Stamp != known.Stamp || source.Specificity.CompareTo(known.Specificity) != 0
                || source.ScopeProximity != known.ScopeProximity || source.EncapsulationDepth != known.EncapsulationDepth)
            {
                return false;
            }
        }

        return index == expected.Length;
    }

    private static bool Kept(NativeCssSource source, RuleFlags only) => only == RuleFlags.None || source.Inline || (source.Flags & only) != 0;

    // Takes into a full state what a partial one of the same element matched, and the values it computed: the same rules
    // decide them.
    private static void Reuse(State partial, State state, ref Dictionary<CssStyleRule, NativeCssSource>? matched)
    {
        matched ??= new(ReferenceEqualityComparer.Instance);
        foreach (var source in partial.Sources)
        {
            if (source.Rule is { } matchedRule) matched[matchedRule] = source;
        }

        if (partial.Computed is { Count: > 0 } partialComputed)
        {
            var targetComputed = state.EnsureComputed();
            foreach (var computed in partialComputed)
            {
                targetComputed[computed.Key] = computed.Value;
            }
        }
    }

    private Candidate? Winner(State state, string name)
    {
        if (state.Sources.Count == 0) return null;
        var mask = RuleIndex.PropertyMaskOf(name);
        if ((state.DeclaredMask & mask) != mask) return null;
        List<Candidate>? candidates = null;
        foreach (var source in state.Sources)
        {
            _work.Charge(1);
            if ((source.PropertyMask & mask) != mask) continue;
            if (source.Block.ResolveProperty(name, _work) is { } declaration) (candidates ??= []).Add(new(declaration, source));
        }
        if (candidates is null) return null;
        if (candidates.Count > 1) candidates.Sort((left, right) => { _work.Charge(1); return Compare(right, left); });
        var excludedOrigin = int.MaxValue;
        HashSet<CssDeclarationBlock>? excludedRules = null;
        List<NativeCssSource>? excludedLayers = null;
        foreach (var candidate in candidates)
        {
            _work.Charge(1);
            var origin = (int) candidate.Source.Origin;
            if (origin >= excludedOrigin || excludedRules?.Contains(candidate.Source.Block) == true || LayerExcluded(candidate.Source, excludedLayers)) continue;
            if (name.StartsWith("--", StringComparison.Ordinal)) return candidate;
            switch (candidate.Declaration.Value)
            {
                case "revert":
                    excludedOrigin = System.Math.Min(excludedOrigin, origin);
                    continue;
                case "revert-rule":
                    (excludedRules ??= []).Add(candidate.Source.Block);
                    continue;
                case "revert-layer":
                    (excludedLayers ??= []).Add(candidate.Source);
                    continue;
            }
            return candidate;
        }
        return null;
    }

    /// <summary>
    /// https://drafts.csswg.org/css-cascade-5/#cascade-sort between the declarations that won two different properties
    /// of one element: positive when <paramref name="left"/>'s wins. A browser expands a shorthand into its longhands,
    /// where the declarations compete; the catalog keeps some shorthands (<c>grid-area</c>, <c>grid-row</c>) as
    /// authored, so a reader that needs the expansion compares the winners instead. Within one block the later
    /// declaration wins.
    /// </summary>
    internal int CompareWinners(NativeCssProperty left, NativeCssProperty right)
    {
        Verify();
        if (left.Source is not { } leftSource || right.Source is not { } rightSource
            || leftSource.Block.ResolveProperty(left.Name, _work) is not { } leftDeclaration
            || rightSource.Block.ResolveProperty(right.Name, _work) is not { } rightDeclaration)
        {
            return (left.Source is not null).CompareTo(right.Source is not null);
        }

        var comparison = Compare(new(leftDeclaration, leftSource), new(rightDeclaration, rightSource));
        if (comparison != 0 || !ReferenceEquals(leftSource.Block, rightSource.Block))
        {
            return comparison;
        }

        // A block keeps one entry per property, where its winning declaration was.
        return Position(leftSource.Block, left.Name).CompareTo(Position(rightSource.Block, right.Name));

        int Position(CssDeclarationBlock block, string name)
        {
            for (var i = 0; i < block.Count; i++)
            {
                _work.Charge(1);
                if (string.Equals(block.GetPropertyName(i), name, StringComparison.Ordinal)) return i;
            }

            return -1;
        }
    }

    private static int Compare(Candidate left, Candidate right)
    {
        var a = left.Declaration.IsImportant ? 5 - (int) left.Source.Origin : (int) left.Source.Origin;
        var b = right.Declaration.IsImportant ? 5 - (int) right.Source.Origin : (int) right.Source.Origin;
        var comparison = a.CompareTo(b);
        if (comparison != 0) return comparison;
        var important = left.Declaration.IsImportant;
        comparison = left.Source.EncapsulationDepth.CompareTo(right.Source.EncapsulationDepth);
        if (comparison != 0) return important ? comparison : -comparison;
        comparison = left.Source.Inline.CompareTo(right.Source.Inline);
        if (comparison != 0) return comparison;
        comparison = (left.Source.Layer?.Rank ?? int.MaxValue).CompareTo(right.Source.Layer?.Rank ?? int.MaxValue);
        if (comparison != 0) return important ? -comparison : comparison;
        comparison = left.Source.Specificity.CompareTo(right.Source.Specificity);
        if (comparison != 0) return comparison;
        // CSS Cascade 6 §3.6 scope proximity: fewer hops wins, for important declarations too.
        comparison = right.Source.ScopeProximity.CompareTo(left.Source.ScopeProximity);
        return comparison != 0 ? comparison : left.Source.Order.CompareTo(right.Source.Order);
    }

    internal void Verify()
    {
        if (_aborted) throw new InvalidOperationException("The native CSS read context was aborted.");
        if (!InputsAreCurrent()) throw new InvalidOperationException(Invalidated);
        _readWitness?.Invoke();
    }

    // Lets a caller reuse a whole query between separate reads: false, never a throw, when anything
    // the query captured has moved. The caller owns the check of its own read witness.
    internal bool IsReusable() => !_aborted && InputsAreCurrent();

    private bool InputsAreCurrent()
    {
        var inlineCount = _inline.Count;
        _work.Charge(inlineCount);
        var current = _sheetRevisions.IsCurrent(_work);
        if (!current || _inline.Count != inlineCount || !_resourceStamp.CanReuse || _resourceStampReader.Read() != _resourceStamp ||
            _documentStamp == ulong.MaxValue || _document.MutationStamp != _documentStamp)
            return false;
        if (_selectors.ControlFactsFactory is { } factory)
        {
            if (!ReferenceEquals(_selectors.Document, _document) || _selectors.ControlFactsContext is null ||
                _selectors.ControlFactsRevision == ulong.MaxValue)
                return false;
            if (!(_controlRevisionEpochReader is not null && _controlRevisionEpochReader() == _controlRevisionEpoch)
                && factory.ReadRevision(_selectors.ControlFactsContext, _document) != _selectors.ControlFactsRevision)
                return false;
        }
        var epoch = CssMutationStamp.Epoch;
        if (epoch != long.MaxValue && epoch == _inlineVerifiedEpoch && inlineCount == _inlineVerifiedCount)
        {
            _work.Token.ThrowIfCancellationRequested();
            return true;
        }
        var compared = 0;
        foreach (var inline in _inline.Values)
        {
            if ((compared++ & 1023) == 0) _work.Token.ThrowIfCancellationRequested();
            if (!inline.Stamp.CanReuse || inline.Block.Stamp != inline.Stamp) return false;
        }
        _work.Token.ThrowIfCancellationRequested();
        _inlineVerifiedEpoch = epoch;
        _inlineVerifiedCount = inlineCount;
        return true;
    }

    internal Element? InheritanceParent(Element element)
    {
        _work.Charge(1);
        if (SlotAssignment.FindSlot(element, false, _work.Charge, _work.Token) is { } slot) return slot;
        return element.ParentNode switch
        {
            ShadowRoot root => root.Host,
            Element { AttachedShadowRoot: null } parent => parent,
            _ => null
        };
    }

    private sealed record Candidate(CssDeclaration Declaration, NativeCssSource Source);
    private sealed class State(Element element, SelectorPseudoElement? pseudo = null)
    {
        internal Element Element { get; } = element;
        internal SelectorPseudoElement? Pseudo { get; } = pseudo;
        internal IReadOnlyList<NativeCssProperty>? Enumeration;
        internal Dictionary<string, NativeCssProperty>? Computed;
        internal ulong DeclaredMask;
        internal List<CssStyleRule> Matches { get; } = [];
        internal List<NativeCssSource> Sources { get; } = [];

        internal Dictionary<string, NativeCssProperty> EnsureComputed() => Computed ??= new(StringComparer.Ordinal);
        internal void AddSource(NativeCssSource source)
        {
            Sources.Add(source);
            DeclaredMask |= source.PropertyMask;
        }
    }
    private sealed class Names(CssValueWork work) : IEqualityComparer<string>
    {
        public bool Equals(string? x, string? y) => ReferenceEquals(x, y) || x is not null && y is not null && CssText.Equals(x, y, work);
        public int GetHashCode(string value) => unchecked((int) CssText.Hash(value, work));
    }
}

