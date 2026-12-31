using System.Buffers;
using System.Text.RegularExpressions;
using Jint.Native.Object;
using Jint.Native.RegExp;
using Jint.Runtime;
using Jint.Runtime.Descriptors;
using Jint.Runtime.RegExp;

namespace Jint.Native;

public sealed class JsRegExp : ObjectInstance
{
    internal const string regExpForMatchingAllCharacters = "(?:)";
    internal static readonly JsString PropertyLastIndex = new("lastIndex");

    private string _flags = null!;

    private PropertyDescriptor _prototypeDescriptor = null!;

    // Determined lazily on the first match rather than at construction: a regexp literal caches its
    // adaptation on the AST node and skips RegExpConstructor entirely on every evaluation after the
    // first, so there is no construction-time hook that all of them pass through.
    private SubjectHazard _subjectHazard;
    private JintRegExpEngine? _fallbackEngine;

    // One-entry memo of the last subject probed for a trigger, so a match loop over one string
    // (`while (re.exec(s))`, @@match, @@replace) scans it once instead of once per match.
    private string? _lastProbedSubject;
    private bool _lastProbedSubjectHasTrigger;

    /// <summary>
    /// The non-ASCII code points that a case relation can connect to an ASCII one, and therefore the
    /// only subject characters over which .NET's IgnoreCase matching of an all-ASCII pattern can
    /// disagree with the specification's Canonicalize: U+0130 and U+0131 (dotted and dotless I),
    /// U+017F LATIN SMALL LETTER LONG S, and U+212A KELVIN SIGN. Which of the four any given target
    /// framework actually pairs with ASCII differs - .NET 7 and later pair U+212A with <c>k</c> and
    /// .NET Framework pairs none of them - so all four are listed and the set is a property of Unicode
    /// rather than of a framework version.
    /// </summary>
    internal static readonly SearchValues<char> CaseFoldingTriggers =
        SearchValues.Create("\u0130\u0131\u017F\u212A");

    /// <summary>
    /// The only character that .NET's <c>\b</c> and <c>\B</c> take for a word character under
    /// <see cref="RegexOptions.ECMAScript"/> and
    /// <see href="https://tc39.es/ecma262/#sec-wordcharacters">WordCharacters</see> doesn't.
    /// </summary>
    private const char WordBoundaryTrigger = '\u0130';

    /// <summary>What makes some subjects unsafe for a pattern that otherwise runs on the .NET engine.</summary>
    private enum SubjectHazard : byte
    {
        Undetermined,
        None,

        /// <summary>The pattern ignores case, and the subject has one of the <see cref="CaseFoldingTriggers"/>.</summary>
        CaseFolding,

        /// <summary>The pattern has a word boundary, and the subject has the <see cref="WordBoundaryTrigger"/>.</summary>
        WordBoundary,
    }

    public JsRegExp(Engine engine)
        : base(engine, ObjectClass.RegExp)
    {
        Source = regExpForMatchingAllCharacters;
    }

    public Regex Value { get; set; } = null!;
    public string Source { get; set; }

    /// <summary>
    /// Custom regex engine used when .NET Regex cannot handle the pattern.
    /// When set, this takes priority over <see cref="Value"/>.
    /// </summary>
    internal JintRegExpEngine? CustomEngine => ParseResult.ConversionResult as JintRegExpEngine;

    public string Flags
    {
        get => _flags;
        set
        {
            _flags = value;

            // Every construction and every compile() assigns Flags last, so this is the one place that
            // has to drop the lazily determined hazard along with the flags themselves.
            _subjectHazard = SubjectHazard.Undetermined;
            _fallbackEngine = null;
            _lastProbedSubject = null;

            // Reset all flags before parsing (needed for RegExp.prototype.compile re-initialization)
            DotAll = false;
            Global = false;
            Indices = false;
            IgnoreCase = false;
            Multiline = false;
            Sticky = false;
            Unicode = false;
            FullUnicode = false;
            UnicodeSets = false;
            foreach (var c in _flags)
            {
                switch (c)
                {
                    case 'd':
                        Indices = true;
                        break;
                    case 'i':
                        IgnoreCase = true;
                        break;
                    case 'm':
                        Multiline = true;
                        break;
                    case 'g':
                        Global = true;
                        break;
                    case 's':
                        DotAll = true;
                        break;
                    case 'y':
                        Sticky = true;
                        break;
                    case 'u':
                        Unicode = true;
                        FullUnicode = true;
                        break;
                    case 'v':
                        UnicodeSets = true;
                        FullUnicode = true; // v-flag implies unicode semantics
                        break;
                }
            }
        }
    }

    public RegExpParseResult ParseResult { get; set; }

    /// <summary>
    /// Whether this instance wraps a .NET <see cref="Regex"/> the host supplied directly (through
    /// <see cref="RegExp.RegExpConstructor.Construct(Regex, string, string)"/>, which the default interop
    /// converter routes every <see cref="Regex"/> through) instead of one adapted from a JavaScript
    /// pattern. Such an instance carries no <see cref="ParseResult"/>, so it always runs on the .NET
    /// engine and its capture-group metadata is read off <see cref="Value"/>.
    /// </summary>
    internal bool IsHostRegex { get; set; }

    public bool DotAll { get; private set; }
    public bool Global { get; private set; }
    public bool Indices { get; private set; }
    public bool IgnoreCase { get; private set; }
    public bool Multiline { get; private set; }
    public bool Sticky { get; private set; }
    /// <summary>Whether the 'u' flag was explicitly set (for the unicode accessor).</summary>
    public bool Unicode { get; private set; }
    /// <summary>Whether unicode semantics apply (true for both 'u' and 'v' flags).</summary>
    public bool FullUnicode { get; private set; }
    public bool UnicodeSets { get; private set; }

    internal bool HasDefaultRegExpExec => Properties == null && Prototype is RegExpPrototype { HasDefaultExec: true };

    /// <summary>
    /// Whether this match has to leave the .NET engine for the custom one, because this particular subject
    /// has a character over which .NET disagrees with the specification: one of the
    /// <see cref="CaseFoldingTriggers"/> for a pattern that ignores case, or the
    /// <see cref="WordBoundaryTrigger"/> for one with a word boundary. Everything else stays on .NET: the
    /// scan is the only cost a pattern with the hazard pays on a subject without a trigger, and it is
    /// memoized per subject instance so a match loop over one string pays it once.
    /// <para>
    /// A host-supplied <see cref="Regex"/> is exempt - it is the host's own .NET pattern, not one
    /// adapted from JavaScript, so its rules are the host's to decide. So is a Unicode-mode
    /// pattern, which never reaches the .NET engine at all.
    /// </para>
    /// </summary>
    internal bool NeedsCustomEngineFallback(string subject)
    {
        if (_subjectHazard == SubjectHazard.Undetermined)
        {
            _subjectHazard = DetermineSubjectHazard();
        }

        if (_subjectHazard == SubjectHazard.None)
        {
            return false;
        }

        if (!ReferenceEquals(subject, _lastProbedSubject))
        {
            _lastProbedSubject = subject;
            _lastProbedSubjectHasTrigger = _subjectHazard == SubjectHazard.WordBoundary
                ? subject.Contains(WordBoundaryTrigger)
                : subject.AsSpan().ContainsAny(CaseFoldingTriggers);
        }

        return _lastProbedSubjectHasTrigger;
    }

    private SubjectHazard DetermineSubjectHazard()
    {
        if (IsHostRegex || FullUnicode)
        {
            return SubjectHazard.None;
        }

        // First, because the triggers of case folding include the one of the word boundaries.
        if (IgnoreCase && RegExpConstructor.HasSubjectDependentCaseFoldingHazard(Source, _flags))
        {
            return SubjectHazard.CaseFolding;
        }

        return RegExpParseCache.HasWordBoundary(Value.ToString()) ? SubjectHazard.WordBoundary : SubjectHazard.None;
    }

    /// <summary>
    /// The custom-engine compilation of this pattern, built on the first subject that needs it and
    /// reused afterwards. Never reached unless <see cref="NeedsCustomEngineFallback"/> said so, so a
    /// pattern whose subjects never carry a trigger never pays the compilation.
    /// </summary>
    internal JintRegExpEngine GetFallbackEngine(TimeSpan timeout)
        => _fallbackEngine ??= RegExpConstructor.TryCompileWithCustomEngine(Engine.Realm, Source, _flags, timeout);

    /// <summary>Whether this regex uses the .NET Regex engine (not the custom engine).</summary>
    internal bool UsesDotNetEngine => IsHostRegex || ParseResult.ConversionResult is Regex;

    public override PropertyDescriptor GetOwnProperty(JsValue property)
    {
        if (PropertyLastIndex.Equals(property))
        {
            return _prototypeDescriptor ?? PropertyDescriptor.Undefined;
        }

        return base.GetOwnProperty(property);
    }

    protected internal override void SetOwnProperty(JsValue property, PropertyDescriptor desc)
    {
        if (PropertyLastIndex.Equals(property))
        {
            // The slot is own-property storage that the base store's version bump never sees, as in
            // Function.SetOwnProperty. It is created once per regexp and then written in place ([[Set]] of a writable
            // property), so matching does not come here.
            _prototypeDescriptor = desc;
            unchecked { _propertiesVersion++; }
            return;
        }

        base.SetOwnProperty(property, desc);
    }

    public override void RemoveOwnProperty(JsValue property)
    {
        if (PropertyLastIndex.Equals(property))
        {
            // RegExpAlloc makes the slot non-configurable, so only one that was created on a regexp of the host,
            // new JsRegExp(engine), can be deleted.
            _prototypeDescriptor = null!;
            unchecked { _propertiesVersion++; }
            return;
        }

        base.RemoveOwnProperty(property);
    }

    public override IEnumerable<KeyValuePair<JsValue, PropertyDescriptor>> GetOwnProperties()
    {
        if (_prototypeDescriptor != null)
        {
            yield return new KeyValuePair<JsValue, PropertyDescriptor>(PropertyLastIndex, _prototypeDescriptor);
        }

        foreach (var entry in base.GetOwnProperties())
        {
            yield return entry;
        }
    }

    public override List<JsValue> GetOwnPropertyKeys(Types types = Types.String | Types.Symbol)
    {
        var keys = base.GetOwnPropertyKeys(types);

        // https://tc39.es/ecma262/#sec-ordinaryownpropertykeys: RegExpAlloc creates lastIndex before any key a script adds, so
        // it comes after the integer indices and before the other string keys, and it is a string key like any other
        if (_prototypeDescriptor != null && (types & Types.String) != Types.Empty)
        {
            keys.Insert(CountLeadingArrayIndexKeys(keys), PropertyLastIndex);
        }

        return keys;
    }
}
