using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Jint.Collections;
using Jint.Extensions;
using Jint.Native.Function;
using Jint.Native.Object;
using Jint.Native.Symbol;
using Jint.Runtime;
using Jint.Runtime.Descriptors;
using Jint.Runtime.Interop;
using Jint.Runtime.RegExp;

namespace Jint.Native.RegExp;

[JsObject]
public sealed partial class RegExpConstructor : Constructor
{
    private static readonly JsString _functionName = new JsString("RegExp");

    // RegExp legacy static properties ($1-$9, lastMatch, lastParen, leftContext, rightContext, input).
    // These are NOT Annex B — they come from the TC39 "RegExp Legacy Features" proposal
    // (https://github.com/tc39/proposal-regexp-legacy-features); ECMA-262's B.2.4 is the
    // Date.prototype additions.
    //
    // A successful match records the subject, the position of the match, the number of captures and the
    // (index, length) span of each of the first nine and of the last, which is all a read of any of these needs:
    // every value is cut out of the subject when it is first read, and nothing is cut out for a match whose
    // statics are never read. Strings are immutable, so a value cut out later is the one that would have been cut
    // out then. The span array is this constructor's own and the next match overwrites it whole (count and spans
    // together), so no read can see two matches mixed and nothing outlives the match that wrote it; the cut-out
    // values are memoized per match so a second read of $1 is as cheap as it always was.
    //
    // A lane that never learns a match's captures records the search that finds it instead (SetLegacyPending): the
    // regexp, its matcher, the subject and where to search from. test() asks its matcher only whether there is a
    // match, and a global match or a plain-string replace asks it only for ranges, so recording the captures would
    // cost every call a search no script may ever want the result of. The first read of a static runs that search
    // (ResolveLegacyMatch) and fills in what a lane that had the captures would have recorded. A matcher is a pure
    // function of its pattern, the subject and where the search starts, so the match it finds is the one the lane found.
    //
    // input is not part of that: it is written by every match and by the input/$_ setter, and the setter leaves
    // the rest of the last match alone.
    //
    // A match by an instance a subclass allocated invalidates all of this (InvalidateLegacyProperties): the proposal
    // sets the slots to empty, and a read of an empty slot throws a TypeError. input is a slot of its own in that:
    // assigning to it makes it readable again while the others stay unreadable until the next successful match.
    // The subject of the last match, which is what input reads; a script's assignment to input is kept beside it
    // (null: none since the last match) so that a match stores one reference, not two.
    private string _legacyContextInput = "";
    private string? _legacyInputAssigned;
    private int _legacyMatchIndex;
    private int _legacyMatchEnd;

    private const int LegacyParenCapacity = 9;
    private const int LegacyLastParenBit = 1 << LegacyParenCapacity;
    private const int LegacyMatchInvalid = 1;
    private const int LegacyInputInvalid = 2;

    private readonly int[] _legacyParenSpans = new int[2 * LegacyParenCapacity];
    private readonly string?[] _legacyParens = new string?[LegacyParenCapacity];
    private string? _legacyLastParenValue;
    // The captures of the last match, group 0 not counted: lastParen is the last of them, and $1-$9 the first nine.
    private int _legacyCaptureCount;
    // The span of the last capture, kept only when there are more than nine (otherwise it is _legacyParenSpans' last).
    private int _legacyLastCaptureIndex;
    private int _legacyLastCaptureLength;
    // Bit i: _legacyParens[i] holds the memoized value of $(i + 1). LegacyLastParenBit: _legacyLastParenValue does.
    private int _legacyMaterialized;
    // LegacyMatchInvalid: the slots a match sets other than input are empty. LegacyInputInvalid: input is.
    private int _legacyInvalid;

    // The search a lane recorded in place of the match's captures, until the first read runs it. Null: nothing pending.
    private JsRegExp? _legacyPendingRegExp;
    private JintRegExpEngine? _legacyPendingMatcher;
    private int _legacyPendingStart;
    private bool _legacyPendingFind;

    /// <summary>
    /// Records a successful match of <paramref name="input"/> at <paramref name="matchIndex"/> in the statics.
    /// <paramref name="groupCount"/> counts group 0 as well; the spans of the captures follow through
    /// <see cref="SetLegacyParen"/>, one call for each of the first nine, and through
    /// <see cref="SetLegacyLastCapture"/> when there are more than nine, before anything reads.
    /// </summary>
    internal void SetLegacyMatch(string input, int matchIndex, int matchLength, int groupCount)
    {
        // A reference store into this long-lived object is a write barrier; the same subject again (a loop over one
        // string) needs none.
        if (!ReferenceEquals(_legacyContextInput, input))
        {
            _legacyContextInput = input;
        }

        _legacyInputAssigned = null;
        _legacyMatchIndex = matchIndex;
        _legacyMatchEnd = matchIndex + matchLength;
        _legacyCaptureCount = System.Math.Max(groupCount - 1, 0);
        _legacyInvalid = 0;
        if (_legacyPendingRegExp is not null)
        {
            _legacyPendingRegExp = null;
            _legacyPendingMatcher = null;
        }

        if (_legacyMaterialized != 0)
        {
            ForgetMaterializedParens();
        }
    }

    /// <summary>
    /// Records a successful match of <paramref name="input"/> as the search that finds it: <paramref name="matcher"/>
    /// of <paramref name="regExp"/>, started at <paramref name="searchStart"/> (a forward search even for a sticky
    /// matcher when <paramref name="find"/>, otherwise in the matcher's own mode). Nothing else about the match is
    /// known until a static is read.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void SetLegacyPending(string input, JsRegExp regExp, JintRegExpEngine matcher, int searchStart, bool find)
    {
        // Each reference is stored only when it changes: a loop over one regexp and one subject stores none.
        if (!ReferenceEquals(_legacyContextInput, input))
        {
            _legacyContextInput = input;
        }

        _legacyInputAssigned = null;
        if (!ReferenceEquals(_legacyPendingRegExp, regExp))
        {
            _legacyPendingRegExp = regExp;
        }

        if (!ReferenceEquals(_legacyPendingMatcher, matcher))
        {
            _legacyPendingMatcher = matcher;
        }

        _legacyPendingStart = searchStart;
        _legacyPendingFind = find;
        _legacyInvalid = 0;
        if (_legacyMaterialized != 0)
        {
            ForgetMaterializedParens();
        }
    }

    /// <summary>
    /// Records the span of capture <c>slot + 1</c> of the match <see cref="SetLegacyMatch"/> began; an
    /// <paramref name="index"/> below zero says the group took no part in the match.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void SetLegacyParen(int slot, int index, int length)
    {
        var spans = _legacyParenSpans;
        spans[2 * slot] = index;
        spans[2 * slot + 1] = length;
    }

    /// <summary>
    /// Records the span of the last capture of a match with more than nine, which <c>lastParen</c> still reports;
    /// an <paramref name="index"/> below zero says that group took no part in the match.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void SetLegacyLastCapture(int index, int length)
    {
        _legacyLastCaptureIndex = index;
        _legacyLastCaptureLength = length;
    }

    /// <summary>
    /// InvalidateLegacyRegExpStaticProperties: every static is empty, so a read throws a <c>TypeError</c> until the next
    /// successful match sets them again. Assigning <c>input</c> makes that one readable on its own.
    /// </summary>
    internal void InvalidateLegacyProperties()
    {
        _legacyInvalid = LegacyMatchInvalid | LegacyInputInvalid;
        _legacyInputAssigned = null;
        _legacyContextInput = "";
        _legacyMatchIndex = 0;
        _legacyMatchEnd = 0;
        _legacyCaptureCount = 0;
        _legacyPendingRegExp = null;
        _legacyPendingMatcher = null;
        ForgetMaterializedParens();
    }

    private void ThrowIfLegacyInvalid(int mask)
    {
        if ((_legacyInvalid & mask) != 0)
        {
            ThrowLegacyInvalid();
        }
    }

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private void ThrowLegacyInvalid()
    {
        Throw.TypeError(_realm, "The legacy RegExp static properties are not available until the next successful match: the last one was made by an instance of a RegExp subclass, or could not be read back");
    }

    private void EnsureLegacyMatch()
    {
        if (_legacyPendingRegExp is not null)
        {
            ResolveLegacyMatch();
        }
    }

    /// <summary>
    /// Runs the search <see cref="SetLegacyPending"/> recorded and fills in the match, as the lane would have if it had
    /// had the captures. The pending search is cleared first and the match is unreadable until the search answers, so a
    /// search that throws (a regex timeout) leaves the statics throwing a <c>TypeError</c> - as after an invalidation, with
    /// <c>input</c> still readable - rather than describing a match nobody found, or pending for ever.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private void ResolveLegacyMatch()
    {
        var regExp = _legacyPendingRegExp!;
        var matcher = _legacyPendingMatcher!;
        _legacyPendingRegExp = null;
        _legacyPendingMatcher = null;
        _legacyInvalid |= LegacyMatchInvalid;

        var groups = new Jint.Runtime.RegExp.GregsEx.RegexCapture[matcher.CaptureCount];
        if (!RegExpPrototype.ReplayLegacyMatch(regExp, matcher, _legacyContextInput, _legacyPendingStart, _legacyPendingFind, groups))
        {
            // The recorded search found a match, so its replay cannot miss; if it ever did, the spans held are an
            // earlier match's, and this read must not cut them out of the new input.
            ThrowLegacyInvalid();
        }

        _legacyMatchIndex = groups[0].Index;
        _legacyMatchEnd = groups[0].Index + groups[0].Length;
        var count = groups.Length - 1;
        _legacyCaptureCount = count;
        for (var slot = 0; slot < count && slot < LegacyParenCapacity; slot++)
        {
            var capture = groups[slot + 1];
            SetLegacyParen(slot, capture.Participated ? capture.Index : -1, capture.Length);
        }

        if (count > LegacyParenCapacity)
        {
            var last = groups[count];
            SetLegacyLastCapture(last.Participated ? last.Index : -1, last.Length);
        }

        _legacyInvalid &= ~LegacyMatchInvalid;
    }

    private string GetLegacyLastMatch()
    {
        EnsureLegacyMatch();
        return _legacyContextInput.Length > 0 ? _legacyContextInput.Substring(_legacyMatchIndex, _legacyMatchEnd - _legacyMatchIndex) : "";
    }

    private string GetLegacyLeftContext()
    {
        EnsureLegacyMatch();
        return _legacyContextInput.Length > 0 ? _legacyContextInput.Substring(0, _legacyMatchIndex) : "";
    }

    private string GetLegacyRightContext()
    {
        EnsureLegacyMatch();
        return _legacyContextInput.Length > 0 ? _legacyContextInput.Substring(_legacyMatchEnd) : "";
    }

    /// <summary>
    /// <c>RegExp.$1</c>..<c>RegExp.$9</c> for <paramref name="slot"/> 0..8: the capture's text, or the empty string
    /// for a group that took no part in the last match and for one the last match did not have.
    /// </summary>
    private string GetLegacyParen(int slot)
    {
        EnsureLegacyMatch();
        if ((uint) slot >= (uint) _legacyCaptureCount)
        {
            return "";
        }

        if ((_legacyMaterialized & (1 << slot)) == 0)
        {
            MaterializeLegacyParen(slot);
        }

        return _legacyParens[slot]!;
    }

    /// <summary>
    /// <c>RegExp.lastParen</c>: the last capture of the last match, whether or not it took part (then it is the
    /// empty string), and the empty string for a match with no captures. UpdateLegacyRegExpStaticProperties step 9
    /// of https://github.com/tc39/proposal-regexp-legacy-features.
    /// </summary>
    private string GetLegacyLastParen()
    {
        EnsureLegacyMatch();
        var count = _legacyCaptureCount;
        if (count <= LegacyParenCapacity)
        {
            // The last capture is one of the nine whose spans were kept (and none at all for a count of zero).
            return count == 0 ? "" : GetLegacyParen(count - 1);
        }

        if ((_legacyMaterialized & LegacyLastParenBit) == 0)
        {
            _legacyLastParenValue = _legacyLastCaptureIndex < 0
                ? ""
                : _legacyContextInput.Substring(_legacyLastCaptureIndex, _legacyLastCaptureLength);
            _legacyMaterialized |= LegacyLastParenBit;
        }

        return _legacyLastParenValue!;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void MaterializeLegacyParen(int slot)
    {
        var index = _legacyParenSpans[2 * slot];
        _legacyParens[slot] = index < 0 ? "" : _legacyContextInput.Substring(index, _legacyParenSpans[2 * slot + 1]);
        _legacyMaterialized |= 1 << slot;
    }

    private void ForgetMaterializedParens()
    {
        System.Array.Clear(_legacyParens, 0, _legacyParens.Length);
        _legacyLastParenValue = null;
        _legacyMaterialized = 0;
    }

    /// <summary>
    /// Returns the legacy statics above to their initial (empty) state. Every successful match writes them,
    /// so without this a later evaluation reading <c>RegExp.$1</c> or <c>RegExp.input</c> would see the
    /// previous evaluation's subject text.
    /// </summary>
    internal void ResetLegacyProperties()
    {
        _legacyInputAssigned = null;
        _legacyContextInput = "";
        _legacyMatchIndex = 0;
        _legacyMatchEnd = 0;
        _legacyCaptureCount = 0;
        _legacyInvalid = 0;
        _legacyPendingRegExp = null;
        _legacyPendingMatcher = null;
        ForgetMaterializedParens();
    }

    internal RegExpConstructor(
        Engine engine,
        Realm realm,
        FunctionPrototype functionPrototype,
        ObjectPrototype objectPrototype)
        : base(engine, realm, _functionName)
    {
        _prototype = functionPrototype;
        PrototypeObject = new RegExpPrototype(engine, realm, this, objectPrototype);
        _length = new PropertyDescriptor(2, PropertyFlag.Configurable);
        _prototypeDescriptor = new PropertyDescriptor(PrototypeObject, PropertyFlag.AllForbidden);
    }

    internal RegExpPrototype PrototypeObject { get; }

    protected override void Initialize()
    {
        CreateProperties_Generated();
        CreateSymbols_Generated();
        _builtInSpecies = _symbols![GlobalSymbolRegistry.Species];
        AddLegacyAccessors();
    }

    [JsSymbolAccessor("Species")]
    private static JsValue Species(JsValue thisObject) => thisObject;

    // The @@species descriptor Initialize installed. A script cannot change which getter it holds in place: giving
    // the accessor another getter, turning it into a data property and deleting it all store a different
    // descriptor object (or remove the entry), so while this very instance is what the constructor holds, the
    // getter is the built-in one that answers its receiver.
    private PropertyDescriptor? _builtInSpecies;

    /// <summary>
    /// Whether <c>RegExp[@@species]</c> is still the built-in accessor, which answers its receiver, so that
    /// <see cref="ObjectInstance.SpeciesConstructor"/> asked about a constructor of <c>RegExp</c> answers
    /// <c>RegExp</c> without running script. Symbol-keyed properties move no version, so this reads the descriptor.
    /// </summary>
    internal bool HasDefaultSpecies
    {
        get
        {
            EnsureInitialized();
            return _symbols is { } symbols
                   && symbols.TryGetValue(GlobalSymbolRegistry.Species, out var descriptor)
                   && ReferenceEquals(descriptor, _builtInSpecies);
        }
    }

    // Legacy static accessors (RegExp Legacy Features proposal). Kept hand-rolled rather than
    // [JsAccessor] because the accessor function names are non-identifier strings like
    // "$&" / "$_" / "$1" / "$`" — when the source generator names the underlying function "get $&",
    // `Function.prototype.toString` returns text that fails test262's native-function-syntax matcher.
    // Building the accessors here with empty-named ClrFunctions preserves the pre-source-gen behaviour.
    private void AddLegacyAccessors()
    {
        const PropertyFlag LengthFlags = PropertyFlag.Configurable;

        JsValue LegacyGetter(Func<RegExpConstructor, string> getter, JsValue thisObj)
        {
            if (!ReferenceEquals(thisObj, this))
            {
                Throw.TypeError(_realm, "Getter called on non-RegExp constructor");
            }

            ThrowIfLegacyInvalid(LegacyMatchInvalid);
            return getter(this);
        }

        GetSetPropertyDescriptor CreateLegacyReadOnlyAccessor(Func<RegExpConstructor, string> getter)
        {
            return new GetSetPropertyDescriptor(
                get: ClrFunction.CreateBuiltIn(Engine, _realm, "", (thisObj, _) => LegacyGetter(getter, thisObj), 0, LengthFlags),
                set: Undefined,
                flags: PropertyFlag.Configurable);
        }

        // input/$_ — readable and writable
        var inputGetter = ClrFunction.CreateBuiltIn(Engine, _realm, "get input", (thisObj, _) =>
        {
            if (!ReferenceEquals(thisObj, this)) Throw.TypeError(_realm, "Getter called on non-RegExp constructor");
            ThrowIfLegacyInvalid(LegacyInputInvalid);
            return (JsValue) (_legacyInputAssigned ?? _legacyContextInput);
        }, 0, LengthFlags);
        var inputSetter = ClrFunction.CreateBuiltIn(Engine, _realm, "set input", (thisObj, args) =>
        {
            if (!ReferenceEquals(thisObj, this)) Throw.TypeError(_realm, "Setter called on non-RegExp constructor");
            _legacyInputAssigned = TypeConverter.ToString(args.At(0));
            _legacyInvalid &= ~LegacyInputInvalid;
            return Undefined;
        }, 1, LengthFlags);
        var inputAccessor = new GetSetPropertyDescriptor(get: inputGetter, set: inputSetter, flags: PropertyFlag.Configurable);

        // $1-$9 — readable, [[Set]]: undefined per the RegExp Legacy Features proposal
        GetSetPropertyDescriptor CreateParenAccessor(int index)
        {
            var i = index;
            return new GetSetPropertyDescriptor(
                get: ClrFunction.CreateBuiltIn(Engine, _realm, "", (thisObj, _) =>
                {
                    if (!ReferenceEquals(thisObj, this)) Throw.TypeError(_realm, "Getter called on non-RegExp constructor");
                    ThrowIfLegacyInvalid(LegacyMatchInvalid);
                    return (JsValue) GetLegacyParen(i);
                }, 0, LengthFlags),
                set: Undefined,
                flags: PropertyFlag.Configurable);
        }

        SetProperty("input", inputAccessor);
        SetProperty("$_", inputAccessor);
        SetProperty("lastMatch", CreateLegacyReadOnlyAccessor(static c => c.GetLegacyLastMatch()));
        SetProperty("$&", CreateLegacyReadOnlyAccessor(static c => c.GetLegacyLastMatch()));
        SetProperty("lastParen", CreateLegacyReadOnlyAccessor(static c => c.GetLegacyLastParen()));
        SetProperty("$+", CreateLegacyReadOnlyAccessor(static c => c.GetLegacyLastParen()));
        SetProperty("leftContext", CreateLegacyReadOnlyAccessor(static c => c.GetLegacyLeftContext()));
        SetProperty("$`", CreateLegacyReadOnlyAccessor(static c => c.GetLegacyLeftContext()));
        SetProperty("rightContext", CreateLegacyReadOnlyAccessor(static c => c.GetLegacyRightContext()));
        SetProperty("$'", CreateLegacyReadOnlyAccessor(static c => c.GetLegacyRightContext()));
        SetProperty("$1", CreateParenAccessor(0));
        SetProperty("$2", CreateParenAccessor(1));
        SetProperty("$3", CreateParenAccessor(2));
        SetProperty("$4", CreateParenAccessor(3));
        SetProperty("$5", CreateParenAccessor(4));
        SetProperty("$6", CreateParenAccessor(5));
        SetProperty("$7", CreateParenAccessor(6));
        SetProperty("$8", CreateParenAccessor(7));
        SetProperty("$9", CreateParenAccessor(8));
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-regexp.escape
    /// </summary>
    [JsFunction]
    private JsString Escape(JsValue thisObject, JsValue s)
    {
        // 1. If S is not a String, throw a TypeError exception.
        if (!s.IsString())
        {
            Throw.TypeError(_realm, "RegExp.escape requires a string argument");
            return null!;
        }

        var str = s.ToString();

        // 2. Let escaped be the empty String.
        // 3. Let cpList be StringToCodePoints(S).
        // 4. For each code point c in cpList, do
        if (string.IsNullOrEmpty(str))
        {
            return JsString.Empty;
        }

        var sb = new ValueStringBuilder(stackalloc char[64]);
        var isFirst = true;

        // Iterate by code points (handling surrogate pairs)
        for (var i = 0; i < str.Length; i++)
        {
            var c = str[i];
            int codePoint;

            // Handle surrogate pairs
            if (char.IsHighSurrogate(c) && i + 1 < str.Length && char.IsLowSurrogate(str[i + 1]))
            {
                codePoint = char.ConvertToUtf32(c, str[i + 1]);
                i++; // Skip the low surrogate
            }
            else
            {
                codePoint = c;
            }

            // a. If escaped is the empty String, and c is matched by DecimalDigit or AsciiLetter, then
            if (isFirst && IsDecimalDigitOrAsciiLetter(codePoint))
            {
                // Escape as \xHH (lowercase hex)
                sb.Append('\\');
                sb.Append('x');
                sb.Append(ToHexDigit((codePoint >> 4) & 0xF));
                sb.Append(ToHexDigit(codePoint & 0xF));
            }
            else
            {
                // b. Set escaped to the string-concatenation of escaped and EncodeForRegExpEscape(c).
                EncodeForRegExpEscape(ref sb, codePoint);
            }

            isFirst = false;
        }

        return new JsString(sb.ToString());
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-encodeforregexpescape
    /// </summary>
    private static void EncodeForRegExpEscape(ref ValueStringBuilder sb, int codePoint)
    {
        // 1. If c is matched by SyntaxCharacter or c is U+002F (SOLIDUS), then
        //    a. Return the string-concatenation of 0x005C (REVERSE SOLIDUS) and UTF16EncodeCodePoint(c).
        if (IsSyntaxCharacterOrSolidus(codePoint))
        {
            sb.Append('\\');
            sb.Append((char) codePoint);
            return;
        }

        // 2. If c is the code point listed in some cell of the "Code Point" column of Table 64, then
        //    a. Return the string-concatenation of 0x005C (REVERSE SOLIDUS) and the ControlEscape.
        switch (codePoint)
        {
            case 0x09: // TAB
                sb.Append('\\');
                sb.Append('t');
                return;
            case 0x0A: // LF
                sb.Append('\\');
                sb.Append('n');
                return;
            case 0x0B: // VT
                sb.Append('\\');
                sb.Append('v');
                return;
            case 0x0C: // FF
                sb.Append('\\');
                sb.Append('f');
                return;
            case 0x0D: // CR
                sb.Append('\\');
                sb.Append('r');
                return;
        }

        // 3-5. If c is in otherPunctuators, WhiteSpace, LineTerminator, or surrogate, escape it
        if (ShouldEscape(codePoint))
        {
            if (codePoint <= 0xFF)
            {
                // \xHH format (2-digit lowercase hex)
                sb.Append('\\');
                sb.Append('x');
                sb.Append(ToHexDigit((codePoint >> 4) & 0xF));
                sb.Append(ToHexDigit(codePoint & 0xF));
            }
            else if (codePoint <= 0xFFFF)
            {
                // \uHHHH format (4-digit lowercase hex)
                sb.Append('\\');
                sb.Append('u');
                sb.Append(ToHexDigit((codePoint >> 12) & 0xF));
                sb.Append(ToHexDigit((codePoint >> 8) & 0xF));
                sb.Append(ToHexDigit((codePoint >> 4) & 0xF));
                sb.Append(ToHexDigit(codePoint & 0xF));
            }
            else
            {
                // Supplementary code point: encode as two \uHHHH escapes
                var highSurrogate = (char) (0xD800 + ((codePoint - 0x10000) >> 10));
                var lowSurrogate = (char) (0xDC00 + ((codePoint - 0x10000) & 0x3FF));

                sb.Append('\\');
                sb.Append('u');
                sb.Append(ToHexDigit((highSurrogate >> 12) & 0xF));
                sb.Append(ToHexDigit((highSurrogate >> 8) & 0xF));
                sb.Append(ToHexDigit((highSurrogate >> 4) & 0xF));
                sb.Append(ToHexDigit(highSurrogate & 0xF));

                sb.Append('\\');
                sb.Append('u');
                sb.Append(ToHexDigit((lowSurrogate >> 12) & 0xF));
                sb.Append(ToHexDigit((lowSurrogate >> 8) & 0xF));
                sb.Append(ToHexDigit((lowSurrogate >> 4) & 0xF));
                sb.Append(ToHexDigit(lowSurrogate & 0xF));
            }
            return;
        }

        // 6. Return UTF16EncodeCodePoint(c).
        if (codePoint <= 0xFFFF)
        {
            sb.Append((char) codePoint);
        }
        else
        {
            // Supplementary code point: encode as surrogate pair
            sb.Append((char) (0xD800 + ((codePoint - 0x10000) >> 10)));
            sb.Append((char) (0xDC00 + ((codePoint - 0x10000) & 0x3FF)));
        }
    }

    private static bool IsDecimalDigitOrAsciiLetter(int c)
    {
        return (c >= '0' && c <= '9') || (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z');
    }

    private static bool IsSyntaxCharacterOrSolidus(int c)
    {
        // SyntaxCharacter: . * + ? ^ $ | ( ) [ ] { } \
        // Plus SOLIDUS: /
        return c switch
        {
            '.' or '*' or '+' or '?' or '^' or '$' or '|' or '(' or ')' or '[' or ']' or '{' or '}' or '\\' or '/' => true,
            _ => false
        };
    }

    private static bool ShouldEscape(int c)
    {
        // OtherPunctuators: ,-=<>#&!%:;@~'`"
        if (IsOtherPunctuator(c))
        {
            return true;
        }

        // WhiteSpace (excluding TAB, VT, FF which are handled as control escapes)
        if (IsWhiteSpace(c))
        {
            return true;
        }

        // LineTerminator (excluding LF, CR which are handled as control escapes)
        if (IsLineTerminator(c))
        {
            return true;
        }

        // Leading surrogate (0xD800-0xDBFF) or trailing surrogate (0xDC00-0xDFFF)
        if (c >= 0xD800 && c <= 0xDFFF)
        {
            return true;
        }

        return false;
    }

    private static bool IsOtherPunctuator(int c)
    {
        // ,-=<>#&!%:;@~'`"
        return c switch
        {
            ',' or '-' or '=' or '<' or '>' or '#' or '&' or '!' or '%' or ':' or ';' or '@' or '~' or '\'' or '`' or '"' => true,
            _ => false
        };
    }

    // TAB, VT, FF, LF and CR are already spelled as control escapes above and reach neither of these; the
    // rest of both productions comes from the one definition in Character, so a supplementary code point
    // — which is in neither — is out of range for it rather than missing from a list.
    private static bool IsWhiteSpace(int c) => c <= 0xFFFF && ((char) c).IsJsWhiteSpaceExceptLineTerminator();

    private static bool IsLineTerminator(int c) => c <= 0xFFFF && ((char) c).IsJsLineTerminator();

    private static char ToHexDigit(int value)
    {
        return (char) (value < 10 ? '0' + value : 'a' + (value - 10));
    }

    protected internal override JsValue Call(JsValue thisObject, JsCallArguments arguments)
    {
        // NewTarget is undefined in a call, which Construct has to tell from new RegExp: only a call can return its argument.
        return Construct(arguments, Undefined);
    }

    public ObjectInstance Construct(JsCallArguments arguments)
    {
        return Construct(arguments, this);
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-regexp-pattern-flags
    /// </summary>
    public override ObjectInstance Construct(JsCallArguments arguments, JsValue newTarget)
    {
        var pattern = arguments.At(0);
        var flags = arguments.At(1);

        var patternIsRegExp = pattern.IsRegExp();
        if (newTarget.IsUndefined())
        {
            newTarget = this;
            if (patternIsRegExp && flags.IsUndefined())
            {
                var patternConstructor = pattern.Get(CommonProperties.Constructor);
                if (ReferenceEquals(newTarget, patternConstructor))
                {
                    return (ObjectInstance) pattern;
                }
            }
        }

        JsValue p;
        JsValue f;
        if (pattern is JsRegExp regExpInstance)
        {
            p = regExpInstance.Source;
            f = flags.IsUndefined() ? regExpInstance.Flags : flags;
        }
        else if (patternIsRegExp)
        {
            p = pattern.Get(RegExpPrototype.PropertySource);
            f = flags.IsUndefined() ? pattern.Get(RegExpPrototype.PropertyFlags) : flags;
        }
        else
        {
            p = pattern;
            f = flags;
        }

        var r = RegExpAlloc(newTarget);
        return RegExpInitialize(r, p, f);
    }

    internal JsRegExp RegExpInitialize(JsRegExp r, JsValue pattern, JsValue flags, bool throwOnLastIndex = false)
    {
        // This method is called when a RegExp object is created at run-time, e.g.,
        // `new RegExp("abc", "i")`, `RegExp("abc", "i")`, `/x/.compile("abc", "i")`, `"x".match("abc")`, etc.

        var p = pattern.IsUndefined() ? "" : TypeConverter.ToString(pattern);
        if (string.IsNullOrEmpty(p))
        {
            p = JsRegExp.regExpForMatchingAllCharacters;
        }

        var f = flags.IsUndefined() ? "" : TypeConverter.ToString(flags);

        // The match timeout comes off the one conversion-options instance Jint binds its OnRegExp handler to,
        // which resolved an explicit ScriptParsingOptions/ModuleParsingOptions RegexTimeout against
        // Options.Constraints.RegexTimeout when the active script or module was parsed (sebastienros/jint#3431).
        // A null instance - parser options that did not come from Jint's handler, or a preparation, which has no
        // engine to resolve a timeout against (sebastienros/jint#3442) - leaves it on the engine's constraint,
        // which RegExpPrototype.GetCustomEngineTimeout reads at match time. Compiling runs under the same budget.
        var conversionOptions = _engine.GetActiveParserOptions().OnRegExp?.Target as Engine.RegexConversionOptions;

        // Compiling is also what validates: the flags and the pattern's early errors are both the matcher's
        // to report, so a pattern is parsed once rather than once by Acornima and again here.
        r.Matcher = RegExpParseCache.GetOrCompile(_realm, p, f, Engine.RegexConversionOptions.ResolveTimeout(conversionOptions, _engine));

        // A previously host-supplied Regex is re-initialized from a JavaScript pattern here (compile), so it stops
        // being a host regex only now. Everything above can throw or run script (ToString on the pattern or the
        // flags, an invalid pattern, a compile that outran its budget), and RegExpInitialize assigns nothing to the
        // object until the last of those has passed (https://tc39.es/ecma262/#sec-regexpinitialize), so an abrupt
        // completion must leave a host Regex still matching, and script run above must still see it as one.
        r.HostRegex = null;
        r.ConversionOptions = conversionOptions;

        // The pattern may contain characters that are not valid in a regexp literal ('/' and new line characters),
        // so such cases needs to be escaped.
        r.Source = EscapeRegExpSource(p);
        r.Flags = f;

        if (throwOnLastIndex)
        {
            // B.2.5.1: Use Set(O, "lastIndex", +0𝔽, true) which throws TypeError if non-writable.
            // Source/flags are already updated at this point per spec.
            r.Set(JsRegExp.PropertyLastIndex, 0, true);
        }
        else
        {
            RegExpInitialize(r);
        }

        return r;
    }

    private static string EscapeRegExpSource(string source)
    {
        StringBuilder? sb = null;
        var inClass = false;
        var chunkStart = 0;
        for (var i = 0; i < source.Length; i++)
        {
            var ch = source[i];
            switch (ch)
            {
                case '[':
                    inClass = true;
                    break;
                case ']' when inClass:
                    inClass = false;
                    break;
                case '\\':
                    if (++i >= source.Length)
                    {
                        break;
                    }
                    ch = source[i];
                    // Backslash is omitted when a new line character follows.
                    if (ch is '\n' or '\r' or '\u2028' or '\u2029')
                    {
                        (sb ??= new()).Append(source, chunkStart, (i - 1) - chunkStart);
                        goto AppendEscapedNewLine;
                    }
                    break;
                case '/' when !inClass:
                    (sb ??= new()).Append(source, chunkStart, i - chunkStart);
                    sb.Append('\\').Append(ch);
                    chunkStart = i + 1;
                    break;
                case '\n':
                case '\r':
                case '\u2028':
                case '\u2029':
                    (sb ??= new()).Append(source, chunkStart, i - chunkStart);
AppendEscapedNewLine:
                    sb.Append(ch switch
                    {
                        '\n' => @"\n",
                        '\r' => @"\r",
                        '\u2028' => @"\u2028",
                        _ => @"\u2029"
                    });
                    chunkStart = i + 1;
                    break;
            }
        }

        if (sb is not null)
        {
            sb.Append(source, chunkStart, source.Length - chunkStart);
            source = sb.ToString();
        }

        return source;
    }

    /// <summary>
    /// Compiles a JavaScript pattern, throwing the <c>SyntaxError</c> the specification requires for invalid
    /// flags or an early error in the pattern.
    /// https://tc39.es/ecma262/#sec-regexpinitialize
    /// </summary>
    internal static JintRegExpEngine Compile(Realm realm, string pattern, string flags, TimeSpan timeout)
    {
        var regExpFlags = ParseFlags(flags);
        if (regExpFlags is not null)
        {
            try
            {
                return JintRegExpEngine.Compile(pattern, regExpFlags.Value, timeout);
            }
            catch (RegExpSyntaxException ex)
            {
                ThrowSyntaxError(realm, pattern, flags, ex.Message);
            }
        }

        ThrowSyntaxError(realm, pattern, flags, $"Invalid regular expression flags '{flags}'");
        return null!;
    }

    [DoesNotReturn]
    private static void ThrowSyntaxError(Realm realm, string pattern, string flags, string fallbackMessage)
    {
        // The matcher's diagnostics are structured codes rather than prose, so the message comes from
        // Acornima's validator, which reads the same grammar; it is only consulted on this failure path.
        Throw.SyntaxError(realm, RegExpValidator.GetSyntaxError(pattern, flags) ?? fallbackMessage);
    }

    /// <summary>
    /// Parses a flags string per https://tc39.es/ecma262/#sec-regexpinitialize step 5: only <c>dgimsuvy</c>,
    /// none repeated, and not both <c>u</c> and <c>v</c>. Returns null when the string is invalid.
    /// </summary>
    internal static RegExpFlags? ParseFlags(string flags)
    {
        var result = RegExpFlags.None;
        foreach (var c in flags)
        {
            var flag = c switch
            {
                'd' => RegExpFlags.Indices,
                'g' => RegExpFlags.Global,
                'i' => RegExpFlags.IgnoreCase,
                'm' => RegExpFlags.Multiline,
                's' => RegExpFlags.DotAll,
                'u' => RegExpFlags.Unicode,
                'v' => RegExpFlags.UnicodeSets,
                'y' => RegExpFlags.Sticky,
                _ => RegExpFlags.None,
            };

            if (flag == RegExpFlags.None || (result & flag) != RegExpFlags.None)
            {
                return null;
            }

            result |= flag;
        }

        const RegExpFlags UnicodeModes = RegExpFlags.Unicode | RegExpFlags.UnicodeSets;
        return (result & UnicodeModes) == UnicodeModes ? null : result;
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-regexpcreate
    /// RegExpCreate(P, F) - creates a new RegExp without calling IsRegExp on the pattern.
    /// Used by String.prototype.match/matchAll/search per spec.
    /// </summary>
    internal JsRegExp RegExpCreate(JsValue pattern, JsValue flags)
    {
        var r = RegExpAlloc(this);
        return RegExpInitialize(r, pattern, flags);
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-regexpalloc
    /// The object is not reachable from script until the <c>RegExpInitialize</c> that follows it, and the only
    /// script that can run in between (reading <c>newTarget.prototype</c>) runs before the object exists. So
    /// <paramref name="matcher"/> is the one the caller already holds, or <see langword="null"/> when the
    /// initialization compiles it; no matcher is made up for an object nothing can match against yet.
    /// </summary>
    private JsRegExp RegExpAlloc(JsValue newTarget, JintRegExpEngine? matcher = null)
    {
        // RegExpAlloc of the RegExp Legacy Features proposal: the instance remembers the realm of the constructor that
        // allocated it, and keeps the legacy features only when that constructor is %RegExp% itself rather than a
        // subclass (or any other newTarget).
        if (ReferenceEquals(newTarget, this))
        {
            return new JsRegExp(_engine, this, matcher)
            {
                _prototype = PrototypeObject
            };
        }

        // The factory is handed the realm of this constructor, whose %RegExp% is this.
        var r = OrdinaryCreateFromConstructor(
            newTarget,
            static intrinsics => intrinsics.RegExp.PrototypeObject,
            static (Engine engine, Realm realm, JintRegExpEngine? initial) => new JsRegExp(engine, realm.Intrinsics.RegExp, initial),
            matcher);
        r.LegacyFeaturesEnabled = false;
        return r;
    }

    internal JsRegExp Construct(JintRegExpEngine matcher, Engine.RegexConversionOptions? conversionOptions, string source, string flags)
    {
        // This method is called to create a JsRegExp object from a regexp literal, e.g., `/abc/i`.

        var r = RegExpAlloc(this, matcher);
        r.ConversionOptions = conversionOptions;

        // Source is already a valid, properly escaped JS regexp pattern.
        r.Source = source;
        r.Flags = flags;

        RegExpInitialize(r);
        return r;
    }

    /// <summary>
    /// Creates a <c>RegExp</c> from a host-supplied .NET <see cref="Regex"/>, as
    /// <see cref="Options.InteropOptions.RegexConversion"/> directs.
    /// </summary>
    public JsRegExp Construct(Regex regExp, string source = "?[native regex]", string flags = "")
    {
        if (_engine.Options.Interop.RegexConversion == RegexConversionMode.EcmaScript)
        {
            return ConstructFromHostRegexAsEcmaScript(regExp);
        }

        var r = RegExpAlloc(this);

        // The host's own .NET pattern keeps .NET semantics: the prototype lanes route a host regex to the
        // .NET engine and read its capture-group metadata off the Regex.
        r.HostRegex = regExp;

        // We shouldn't return the .NET pattern as if it were a JS pattern since that would be
        // incorrect and misleading, so the source is a deliberately invalid pattern giving a hint about the
        // situation. RegexConversionMode.EcmaScript is the opt-in that reads the pattern as ECMAScript instead.
        r.Source = source;
        r.Flags = flags;

        RegExpInitialize(r);

        return r;
    }

    private JsRegExp ConstructFromHostRegexAsEcmaScript(Regex regExp)
    {
        // ECMAScript only narrows .NET's own syntax toward JavaScript's, and Compiled and CultureInvariant only say how
        // .NET runs the pattern, so all three translate to nothing.
        const RegexOptions Translatable = RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.Singleline
                                          | RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.ECMAScript;
        var options = regExp.Options;
        if ((options & ~Translatable) != RegexOptions.None)
        {
            Throw.SyntaxError(_realm, $"The .NET regex option(s) '{options & ~Translatable}' have no ECMAScript equivalent");
        }

        var flags = string.Concat(
            (options & RegexOptions.IgnoreCase) != RegexOptions.None ? "i" : "",
            (options & RegexOptions.Multiline) != RegexOptions.None ? "m" : "",
            (options & RegexOptions.Singleline) != RegexOptions.None ? "s" : "");

        var pattern = regExp.ToString();
        var r = RegExpAlloc(this);
        // The host chose a match timeout for this Regex; it keeps applying, to compiling it and to every match.
        if (regExp.MatchTimeout != Regex.InfiniteMatchTimeout)
        {
            r.ConversionOptions = new Engine.RegexConversionOptions(Options.ConstraintOptions.NormalizeRegexTimeout(regExp.MatchTimeout));
        }

        r.Matcher = RegExpParseCache.GetOrCompile(_realm, pattern, flags, Engine.RegexConversionOptions.ResolveTimeout(r.ConversionOptions, _engine));
        r.Source = EscapeRegExpSource(pattern.Length == 0 ? JsRegExp.regExpForMatchingAllCharacters : pattern);
        r.Flags = flags;
        RegExpInitialize(r);
        return r;
    }

    private static void RegExpInitialize(JsRegExp r)
    {
        r.SetOwnProperty(JsRegExp.PropertyLastIndex, new PropertyDescriptor(0, PropertyFlag.OnlyWritable));
    }
}
