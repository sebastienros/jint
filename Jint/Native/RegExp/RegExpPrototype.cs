#pragma warning disable CA1859 // Use concrete types when possible for improved performance -- most of prototype methods return JsValue

using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Jint.Native.Number;
using Jint.Native.Object;
using Jint.Native.String;
using Jint.Native.Symbol;
using Jint.Pooling;
using Jint.Runtime;
using Jint.Runtime.Descriptors;
using Jint.Runtime.Interop;
using Jint.Runtime.RegExp;
using Jint.Runtime.RegExp.GregsEx;

namespace Jint.Native.RegExp;

[JsObject(UseShape = true)]
internal sealed partial class RegExpPrototype : Prototype
{
    private const int ConstraintCheckInterval = Engine.ConstraintCheckInterval;

    private static readonly JsString PropertyExec = new("exec");
    private static readonly JsString PropertyIndex = new("index");
    private static readonly JsString PropertySticky = new("sticky");
    private static readonly JsString PropertyGlobal = new("global");
    internal static readonly JsString PropertySource = new("source");
    private static readonly JsString DefaultSource = new("(?:)");
    internal static readonly JsString PropertyFlags = new("flags");
    private static readonly JsString PropertyGroups = new("groups");
    private static readonly JsString PropertyIgnoreCase = new("ignoreCase");
    private static readonly JsString PropertyMultiline = new("multiline");
    private static readonly JsString PropertyDotAll = new("dotAll");
    private static readonly JsString PropertyUnicode = new("unicode");
    private static readonly JsString PropertyUnicodeSets = new("unicodeSets");

    // The names of the data properties RegExpBuiltinExec adds to its result, hashed once (see DefineResultProperty).
    private static readonly Key KeyIndex = "index";
    private static readonly Key KeyInput = "input";
    private static readonly Key KeyGroups = "groups";
    private static readonly Key KeyIndices = "indices";

    [JsProperty(Name = "constructor", Flags = PropertyFlag.Configurable | PropertyFlag.Writable)]
    private readonly RegExpConstructor _constructor;

    // exec is a per-realm instance slot (not a [JsFunction]): HasDefaultExec compares the current exec
    // value against this function to detect user replacement, so it must be a ClrFunction wrapping
    // _defaultExec with a stable per-realm identity — which the shape's instance slot provides (a generated
    // dispatcher would be a different Function subtype and break the check).
    [JsProperty(Name = "exec", Flags = PropertyFlag.Configurable | PropertyFlag.Writable)]
    private readonly ClrFunction _execFunction;

    private readonly JsCallDelegate _defaultExec;

    internal RegExpPrototype(
        Engine engine,
        Realm realm,
        RegExpConstructor constructor,
        ObjectPrototype objectPrototype) : base(engine, realm)
    {
        _defaultExec = Exec;
        _execFunction = new ClrFunction(engine, "exec", _defaultExec, 1, PropertyFlag.Configurable);
        _constructor = constructor;
        _prototype = objectPrototype;
    }

    protected override void Initialize()
    {
        CreateProperties_Generated();
        CreateSymbols_Generated();
        _builtInPropertiesVersion = _propertiesVersion;
    }

    // The own-property version this prototype had once its built-in properties were installed. Every
    // redefinition of an own property — an accessor's getter replaced, an accessor turned into a data
    // property, a property deleted — goes through SetOwnProperty or RemoveOwnProperty and moves the
    // version, so while the two still match, every flag accessor is the built-in one.
    private uint _builtInPropertiesVersion;

    /// <summary>
    /// Whether <c>flags</c> and the eight flag accessors it reads (hasIndices, global, ignoreCase,
    /// multiline, dotAll, unicode, unicodeSets, sticky) are still this prototype's built-in accessors,
    /// so reading <c>flags</c> off an instance with no own properties is unobservable.
    /// </summary>
    internal bool HasDefaultFlagAccessors => _propertiesVersion == _builtInPropertiesVersion;

    /// <summary>
    /// <c>ToString(Get(rx, "flags"))</c>, without running the accessors when that is unobservable: an
    /// instance with no own properties whose prototype still carries the built-in accessors would answer
    /// with its own flags in canonical order, which is exactly <see cref="JsRegExp.CanonicalFlags"/>.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static string GetFlagsString(ObjectInstance rx)
    {
        if (rx is JsRegExp { Properties: null } r && r.Prototype is RegExpPrototype { HasDefaultFlagAccessors: true })
        {
            return r.CanonicalFlags;
        }

        return TypeConverter.ToString(rx.Get(PropertyFlags));
    }

    // Spec: each prototype getter, when called on RegExp.prototype itself (not a JsRegExp instance),
    // returns undefined (or a default for source). Cannot use cast typing on thisObject — that would
    // raise TypeError before the proto-check runs.

    [JsAccessor("dotAll")]
    private JsValue DotAllGet(JsValue thisObject)
    {
        if (ReferenceEquals(thisObject, this)) return Undefined;
        var r = thisObject as JsRegExp;
        if (r is null) Throw.TypeError(_realm, "RegExp.prototype.dotAll getter called on non-RegExp object");
        return r.DotAll;
    }

    [JsAccessor("global")]
    private JsValue GlobalGet(JsValue thisObject)
    {
        if (ReferenceEquals(thisObject, this)) return Undefined;
        var r = thisObject as JsRegExp;
        if (r is null) Throw.TypeError(_realm, "RegExp.prototype.global getter called on non-RegExp object");
        return r.Global;
    }

    [JsAccessor("hasIndices")]
    private JsValue HasIndicesGet(JsValue thisObject)
    {
        if (ReferenceEquals(thisObject, this)) return Undefined;
        var r = thisObject as JsRegExp;
        if (r is null) Throw.TypeError(_realm, "RegExp.prototype.hasIndices getter called on non-RegExp object");
        return r.Indices;
    }

    [JsAccessor("ignoreCase")]
    private JsValue IgnoreCaseGet(JsValue thisObject)
    {
        if (ReferenceEquals(thisObject, this)) return Undefined;
        var r = thisObject as JsRegExp;
        if (r is null) Throw.TypeError(_realm, "RegExp.prototype.ignoreCase getter called on non-RegExp object");
        return r.IgnoreCase;
    }

    [JsAccessor("multiline")]
    private JsValue MultilineGet(JsValue thisObject)
    {
        if (ReferenceEquals(thisObject, this)) return Undefined;
        var r = thisObject as JsRegExp;
        if (r is null) Throw.TypeError(_realm, "RegExp.prototype.multiline getter called on non-RegExp object");
        return r.Multiline;
    }

    [JsAccessor("sticky")]
    private JsValue StickyGet(JsValue thisObject)
    {
        if (ReferenceEquals(thisObject, this)) return Undefined;
        var r = thisObject as JsRegExp;
        if (r is null) Throw.TypeError(_realm, "RegExp.prototype.sticky getter called on non-RegExp object");
        return r.Sticky;
    }

    [JsAccessor("unicode")]
    private JsValue UnicodeGet(JsValue thisObject)
    {
        if (ReferenceEquals(thisObject, this)) return Undefined;
        var r = thisObject as JsRegExp;
        if (r is null) Throw.TypeError(_realm, "RegExp.prototype.unicode getter called on non-RegExp object");
        return r.Unicode;
    }

    [JsAccessor("unicodeSets")]
    private JsValue UnicodeSetsGet(JsValue thisObject)
    {
        if (ReferenceEquals(thisObject, this)) return Undefined;
        var r = thisObject as JsRegExp;
        if (r is null) Throw.TypeError(_realm, "RegExp.prototype.unicodeSets getter called on non-RegExp object");
        return r.UnicodeSets;
    }

    [JsAccessor("flags")]
    private JsValue FlagsGet(JsValue thisObject) => Flags(thisObject);

    [JsAccessor("source")]
    private JsValue SourceGet(JsValue thisObject) => Source(thisObject);

    /// <summary>
    /// https://tc39.es/ecma262/#sec-get-regexp.prototype.source
    /// </summary>
    private JsValue Source(JsValue thisObject)
    {
        if (ReferenceEquals(thisObject, this))
        {
            return DefaultSource;
        }

        var r = thisObject as JsRegExp;
        if (r is null)
        {
            Throw.TypeError(_realm, "RegExp.prototype.source getter called on non-RegExp object");
        }

        if (string.IsNullOrEmpty(r.Source))
        {
            return JsRegExp.regExpForMatchingAllCharacters;
        }

        return r.Source;
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-regexp.prototype-@@replace
    /// </summary>
    [JsSymbolFunction("Replace", Length = 2, Flags = global::Jint.Runtime.Descriptors.PropertyFlag.Configurable | global::Jint.Runtime.Descriptors.PropertyFlag.Writable)]
    private JsValue Replace(JsValue thisObject, JsValue stringArg, JsValue replaceValue)
    {
        var rx = AssertThisIsObjectInstance(thisObject, "RegExp.prototype.replace");
        var s = TypeConverter.ToString(stringArg);
        var lengthS = s.Length;
        var functionalReplace = replaceValue is ICallable;

        // we need heavier logic if we have named captures
        var mayHaveNamedCaptures = false;
        if (!functionalReplace)
        {
            var value = TypeConverter.ToString(replaceValue);
            replaceValue = value;
            mayHaveNamedCaptures = value.Contains('$');
        }

        var flags = GetFlagsString(rx);
        var global = flags.Contains('g');

        var fullUnicode = false;

        if (global)
        {
            fullUnicode = flags.Contains('u') || flags.Contains('v');
            SetLastIndex(rx, 0);
        }

        // Step 9 above is the only lastIndex write this algorithm performs of its own accord; everything
        // else is left to RegExpBuiltinExec. In particular there is no write *after* the matching is
        // done: for a global regexp the exec that ends the loop has already reset lastIndex to +0, and a
        // non-global one is not supposed to have its lastIndex touched at all (so a -0 stays -0, and a
        // replacer function that assigns lastIndex keeps what it assigned).

        // The two fused fast paths below collapse the whole RegExpExec loop (steps 11-12) into a single
        // engine-level scan, so they may only run where that substitution is unobservable. Two things
        // make it observable, both of them inside RegExpBuiltinExec:
        //   - step 2 reads and coerces lastIndex *before* step 3 reads the flags and step 8 reads the
        //     matcher, so a lastIndex holding an object runs user code from inside the match, and that
        //     code may replace the very pattern being matched (RegExp.prototype.compile);
        //   - a sticky regexp starts matching at lastIndex (step 12.b) and writes the result back.
        // Neither is reproducible in a fused scan, so both send the call down the generic path below.
        // Reading lastIndex here is free of side effects in turn: it is a non-configurable data property
        // of every RegExp instance, so it can never have become an accessor.
        // https://tc39.es/ecma262/#sec-regexpbuiltinexec
        var canFuseExecLoop = rx is JsRegExp fusable
                              && !fusable.Sticky
                              && (global || fusable.GetLastIndex() is JsNumber);

        // Custom engine fast path for simple string replacement (no $-substitutions, no function)
        if (canFuseExecLoop
            && !functionalReplace
            && !mayHaveNamedCaptures
            && rx is JsRegExp { HasDefaultRegExpExec: true, UsesDotNetEngine: false } customRei)
        {
            var customEngine = customRei.Matcher!;
            var replStr = TypeConverter.ToString(replaceValue);
            var loopTimeout = GetCustomEngineTimeout(customRei);

            // A global replace takes its matches from the matcher a batch at a time, as split does: one entry
            // into the executor per batch, and one search budget and one timeout interval shared by the batch's
            // matches, where a search per match paid each of them again. FindRanges only ever searches forward,
            // which is what this lane needs: canFuseExecLoop has already sent a sticky regexp down the generic
            // path, the only kind whose search is anchored at lastIndex. A batch ends after an empty match, so
            // moving on from it is the loop's own rule: AdvanceStringIndex, by code point under u and v.
            // https://tc39.es/ecma262/#sec-regexp.prototype-@@replace
            Span<RegexMatchRange> ranges = stackalloc RegexMatchRange[32];
            int found;
            if (global)
            {
                found = FindRangesWithTimeout(customRei, customEngine, s, 0, ranges, loopTimeout);
            }
            else
            {
                // A non-global replace stops at its first match, so there is no second search to batch with it.
                found = TryMatchRangeWithTimeout(customRei, customEngine, s, 0, out var firstIndex, out var firstLength, loopTimeout) ? 1 : 0;
                ranges[0] = new RegexMatchRange(firstIndex, firstLength);
            }

            if (found == 0)
            {
                // Nothing matched: the result is the subject, which needs no copy and, found first, no builder.
                return s;
            }

            // The builder is made only now that there is a match to put in it, and is sized from the subject: one of up
            // to StackBuilderLength chars gets that much stack, as a replace over it always did, and a longer one a
            // pooled array as long as the subject itself. That holds the whole result unless the replacement is longer
            // than what it replaces, when it grows by doubling; starting from 256 chars meant a grow-and-copy at every
            // doubling up to the subject's length. Making it before the first search would rent that array for a long
            // subject with nothing to replace, which is the usual outcome of a global replace used as a filter.
            var sb = s.Length <= StackBuilderLength
                ? new ValueStringBuilder(stackalloc char[StackBuilderLength])
                : new ValueStringBuilder(s.Length);

            int lastPos = 0;
            int lastMatchIndex = 0;
            int searchStart = 0;
            int count = 0;
            while (true)
            {
                for (var i = 0; i < found; i++)
                {
                    if (count > 0 && count % ConstraintCheckInterval == 0)
                    {
                        _engine.Constraints.Check();
                    }

                    var matchIndex = ranges[i].Index;
                    var matchLength = ranges[i].Length;
                    sb.Append(s.AsSpan(lastPos, matchIndex - lastPos));
                    sb.Append(replStr);

                    lastMatchIndex = matchIndex;
                    lastPos = matchIndex + matchLength;
                    searchStart = matchLength == 0
                        ? (int) AdvanceStringIndex(s, (ulong) matchIndex, fullUnicode)
                        : lastPos;
                    count++;
                }

                if (!global || searchStart > s.Length)
                {
                    break;
                }

                found = FindRangesWithTimeout(customRei, customEngine, s, searchStart, ranges, loopTimeout);
                if (found == 0)
                {
                    break;
                }
            }

            // The statics report the last match only: lastPos is where it ended.
            RecordLegacyRange(customRei, customEngine, s, lastMatchIndex, lastPos - lastMatchIndex);

            sb.Append(s.AsSpan(lastPos));
            return sb.ToString();
        }

        // Fused lane for a replacer function or a $-template on the ECMAScript matcher. It keeps the
        // specification's order - every match is found (steps 11-12) before any replacement is computed
        // (step 14), so a replacer observes the same RegExp and legacy statics it would on the generic path -
        // but reads capture spans straight off the matcher instead of building and re-reading a result
        // array per match, and accumulates the output in one builder rather than one concatenation per match.
        if (canFuseExecLoop
            && rx is JsRegExp { HasDefaultRegExpExec: true, UsesDotNetEngine: false } fusedRei)
        {
            return FusedReplace(fusedRei, stringArg, s, global, fullUnicode, functionalReplace, replaceValue);
        }

        // check if we can access fast path (only for .NET Regex engine)
        if (canFuseExecLoop
            && !fullUnicode
            && !mayHaveNamedCaptures
            && rx is JsRegExp { HasDefaultRegExpExec: true, UsesDotNetEngine: true } rei
)
        {
            var count = global ? int.MaxValue : 1;

            string result;
            if (functionalReplace)
            {
                string Evaluator(Match match)
                {
                    var actualGroupCount = GetActualRegexGroupCount(rei, match);

                    ObjectInstance? groups = null;
                    // Pre-initialize groups with unique names in order
                    for (var i = 1; i < actualGroupCount; i++)
                    {
                        var groupName = GetRegexGroupName(rei, i);
                        if (!string.IsNullOrWhiteSpace(groupName))
                        {
                            groups ??= OrdinaryObjectCreate(_engine, null);
                            if (!groups.HasOwnProperty(groupName))
                            {
                                groups.CreateDataPropertyOrThrow(groupName, Undefined);
                            }
                        }
                    }

                    // matched + captures + position + string + optional groups object; the array is freshly
                    // allocated and exactly JsValue[], so writes can skip the covariant store type check.
                    var replacerArgs = new JsValue[actualGroupCount + 2 + (groups is not null ? 1 : 0)];
                    var argIndex = 0;
                    Arguments.WriteNoTypeCheck(replacerArgs, argIndex++, match.Value);

                    for (var i = 1; i < actualGroupCount; i++)
                    {
                        var capture = match.Groups[i];
                        Arguments.WriteNoTypeCheck(replacerArgs, argIndex++, capture.Success ? capture.Value : Undefined);

                        var groupName = GetRegexGroupName(rei, i);
                        if (!string.IsNullOrWhiteSpace(groupName) && capture.Success)
                        {
                            groups!.CreateDataPropertyOrThrow(groupName, (JsString) capture.Value);
                        }
                    }

                    Arguments.WriteNoTypeCheck(replacerArgs, argIndex++, match.Index);
                    Arguments.WriteNoTypeCheck(replacerArgs, argIndex++, s);
                    if (groups is not null)
                    {
                        Arguments.WriteNoTypeCheck(replacerArgs, argIndex, groups);
                    }

                    return CallFunctionalReplace(replaceValue, replacerArgs);
                }

                result = rei.HostRegex!.Replace(s, Evaluator, count);
            }
            else if (global && _engine.ObservesNativeSteps)
            {
                result = ReplaceLiteralInterruptibly(rei.HostRegex!, s, TypeConverter.ToString(replaceValue));
            }
            else
            {
                result = rei.HostRegex!.Replace(s, TypeConverter.ToString(replaceValue), count);
            }

            return result;
        }

        var results = new List<ObjectInstance>();

        var matchCount = 0;
        while (true)
        {
            if (++matchCount % ConstraintCheckInterval == 0)
            {
                _engine.Constraints.Check();
            }

            var result = RegExpExec(rx, s, _realm);
            if (result.IsNull())
            {
                break;
            }

            results.Add((ObjectInstance) result);
            if (!global)
            {
                break;
            }

            var matchStr = TypeConverter.ToString(result.Get(0));
            if (matchStr == "")
            {
                var thisIndex = TypeConverter.ToLength(rx.Get(JsRegExp.PropertyLastIndex));
                var nextIndex = AdvanceStringIndex(s, thisIndex, fullUnicode);
                rx.Set(JsRegExp.PropertyLastIndex, nextIndex);
            }
        }

        var accumulatedResult = "";
        var nextSourcePosition = 0;

        // Step 14.k: a capture keeps undefined rather than becoming "", which a replacer function observes;
        // GetSubstitution reads an undefined capture as the empty string itself.
        var captures = new List<JsValue>();
        for (var i = 0; i < results.Count; i++)
        {
            if (i > 0 && i % ConstraintCheckInterval == 0)
            {
                _engine.Constraints.Check();
            }

            var result = results[i];
            var nCaptures = NumberOfCaptures(result);
            var matched = TypeConverter.ToString(result.Get(0));
            var matchLength = matched.Length;
            // Step 14.e: clamp the reported index between 0 and lengthS. The clamp is what establishes
            // GetSubstitution's "position <= stringLength" assertion, so it has to happen while the value
            // is still a double: narrowing first loses the magnitude, and an out-of-range double-to-int
            // conversion saturates on .NET but is unspecified on .NET Framework, where it yields
            // int.MinValue and would turn a far-right index into 0.
            var reportedIndex = TypeConverter.ToInteger(result.Get(PropertyIndex));
            var position = (int) System.Math.Max(System.Math.Min(reportedIndex, lengthS), 0);
            ulong n = 1;

            captures.Clear();
            while (n <= nCaptures)
            {
                if (n % ConstraintCheckInterval == 0)
                {
                    _engine.Constraints.Check();
                }

                var capN = result.Get(n);
                captures.Add(!capN.IsUndefined() ? TypeConverter.ToString(capN) : Undefined);
                n++;
            }

            var namedCaptures = result.Get(PropertyGroups);
            string replacement;
            if (functionalReplace)
            {
                // matched + captures + position + string + optional named captures; the array is freshly
                // allocated and exactly JsValue[], so writes can skip the covariant store type check.
                var hasNamedCaptures = !namedCaptures.IsUndefined();
                var replacerArgs = new JsValue[captures.Count + 3 + (hasNamedCaptures ? 1 : 0)];
                var argIndex = 0;
                Arguments.WriteNoTypeCheck(replacerArgs, argIndex++, matched);
                foreach (var capture in captures)
                {
                    Arguments.WriteNoTypeCheck(replacerArgs, argIndex++, capture);
                }

                Arguments.WriteNoTypeCheck(replacerArgs, argIndex++, position);
                Arguments.WriteNoTypeCheck(replacerArgs, argIndex++, s);
                if (hasNamedCaptures)
                {
                    Arguments.WriteNoTypeCheck(replacerArgs, argIndex, namedCaptures);
                }

                replacement = CallFunctionalReplace(replaceValue, replacerArgs);
            }
            else
            {
                if (!namedCaptures.IsUndefined())
                {
                    namedCaptures = TypeConverter.ToObject(_realm, namedCaptures);
                }

                var captureStrings = new string[captures.Count];
                for (var c = 0; c < captureStrings.Length; c++)
                {
                    captureStrings[c] = captures[c].IsUndefined() ? "" : ((JsString) captures[c]).ToString();
                }

                replacement = GetSubstitution(_realm, matched, s, position, captureStrings, namedCaptures, TypeConverter.ToString(replaceValue));
            }

            if (position >= nextSourcePosition)
            {
                // Checked before the concatenation, so an over-long result is refused rather than
                // built: every match appends both the preserved slice and its replacement, and a
                // replacement pattern can be arbitrarily larger than the match it stands in for.
                JsString.ThrowIfLengthExceeded(
                    _realm,
                    (long) accumulatedResult.Length + (position - nextSourcePosition) + replacement.Length);

#pragma warning disable CA1845
                accumulatedResult = accumulatedResult +
                                    s.Substring(nextSourcePosition, position - nextSourcePosition) +
                                    replacement;
#pragma warning restore CA1845

                nextSourcePosition = position + matchLength;
            }
        }

        if (nextSourcePosition >= lengthS)
        {
            return accumulatedResult;
        }

        JsString.ThrowIfLengthExceeded(_realm, (long) accumulatedResult.Length + (lengthS - nextSourcePosition));

#pragma warning disable CA1845
        return accumulatedResult + s.Substring(nextSourcePosition);
#pragma warning restore CA1845
    }

    // The (index, length) pairs FusedReplace collects, kept between calls so a replace over a handful of matches
    // does not regrow a list from empty every time. A call takes the buffer and leaves null behind, because a
    // replacer is script and can run a replace of its own: that one finds the field empty and uses an array
    // of its own, and whichever finishes last leaves its array here. A buffer that grew past MaxRetainedSpans
    // is dropped instead, so one huge replace does not pin its storage for the life of the realm; a call that
    // throws drops its buffer too, and the next one simply allocates.
    private int[]? _spansBuffer;
    private const int InitialSpans = 64;
    private const int MaxRetainedSpans = 4096;

    // The longest subject whose replace result starts on the stack; a longer one starts in a pooled array of its length.
    private const int StackBuilderLength = 256;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int[] GrowSpans(int[] spans, int used, int extra)
    {
        var needed = checked(used + extra);
        var grown = new int[(int) System.Math.Max(needed, System.Math.Min(2L * spans.Length, 0x7FFFFFC7L))];
        System.Array.Copy(spans, grown, used);
        return grown;
    }

    private string FusedReplace(JsRegExp rei, JsValue stringArg, string s, bool global, bool fullUnicode, bool functionalReplace, JsValue replaceValue)
    {
        var matcher = rei.Matcher!;
        var groupCount = matcher.CaptureCount;
        var groups = new RegexCapture[groupCount];
        var stride = 2 * groupCount;

        // Steps 11-12: collect every match as flat (index, length) pairs per group; -1 marks a group that did
        // not participate.
        var spans = _spansBuffer ?? new int[InitialSpans];
        _spansBuffer = null;
        var spanCount = 0;
        var searchStart = 0;
        var matchCount = 0;
        var loopTimeout = GetCustomEngineTimeout(rei);
        while (searchStart <= s.Length)
        {
            if (++matchCount % ConstraintCheckInterval == 0)
            {
                _engine.Constraints.Check();
            }

            if (!TryMatchWithTimeout(rei, matcher, s, searchStart, groups, loopTimeout))
            {
                break;
            }

            if (spanCount + stride > spans.Length)
            {
                spans = GrowSpans(spans, spanCount, stride);
            }

            foreach (var group in groups)
            {
                spans[spanCount++] = group.Participated ? group.Index : -1;
                spans[spanCount++] = group.Length;
            }

            if (!global)
            {
                break;
            }

            searchStart = groups[0].Length == 0
                ? (int) AdvanceStringIndex(s, (ulong) groups[0].Index, fullUnicode)
                : groups[0].Index + groups[0].Length;
        }

        var matches = spanCount / stride;
        if (matches == 0)
        {
            ReturnSpans(spans);
            return s;
        }

        var legacyStatics = LegacyStaticsTarget(rei);
        if (legacyStatics is not null)
        {
            RecordLegacySpans(legacyStatics, matcher, s, spans, (matches - 1) * stride);
        }

        var template = functionalReplace ? null : TypeConverter.ToString(replaceValue);

        // A replacer is handed one subject string for the whole call: the caller's own where it is a JsString and nothing
        // derived from one, which script cannot tell from any other holding the same text.
        var input = Undefined;
        if (functionalReplace)
        {
            input = stringArg.GetType() == typeof(JsString) ? stringArg : JsString.Create(s);
        }

        // Without a groups object and with at most one capture the arguments fit in registers, so a callback the register
        // lane serves is called without an array. Every other gets a new array per match, which it or a host may keep.
        var invoker = default(CallbackInvoker);
        var fromRegisters = functionalReplace
                            && groupCount <= 2
                            && !matcher.HasGroupNames
                            && CallbackInvoker.TryCreateForRegisters(_engine, (ICallable) replaceValue, groupCount + 2, input, out invoker);

        // Sized from the subject, as the plain-string lane's builder is (see Replace). A replacer that throws leaves a
        // rented array to the garbage collector, as it does the spans buffer; the next call rents again.
        var sb = s.Length <= StackBuilderLength
            ? new ValueStringBuilder(stackalloc char[StackBuilderLength])
            : new ValueStringBuilder(s.Length);
        var nextSourcePosition = 0;
        var captureValues = new JsValue[groupCount - 1];
        var captureStrings = functionalReplace ? null : new string[groupCount - 1];
        for (var m = 0; m < matches; m++)
        {
            if (m > 0 && m % ConstraintCheckInterval == 0)
            {
                _engine.Constraints.Check();
            }

            var offset = m * stride;
            var position = spans[offset];
            var matchLength = spans[offset + 1];

            string replacement;
            if (fromRegisters)
            {
                replacement = ReplaceFromRegisters(in invoker, s, spans, offset, groupCount);
            }
            else
            {
                var matched = s.Substring(position, matchLength);
                for (var g = 1; g < groupCount; g++)
                {
                    var index = spans[offset + 2 * g];
                    var value = index < 0 ? null : s.Substring(index, spans[offset + 2 * g + 1]);
                    captureValues[g - 1] = value is null ? Undefined : value;
                    if (captureStrings is not null)
                    {
                        captureStrings[g - 1] = value ?? "";
                    }
                }

                var namedCaptures = matcher.HasGroupNames ? CreateGroupsObject(_engine, matcher, captureValues) : null;

                if (functionalReplace)
                {
                    var replacerArgs = new JsValue[groupCount + 2 + (namedCaptures is not null ? 1 : 0)];
                    var argIndex = 0;
                    Arguments.WriteNoTypeCheck(replacerArgs, argIndex++, matched);
                    foreach (var capture in captureValues)
                    {
                        Arguments.WriteNoTypeCheck(replacerArgs, argIndex++, capture);
                    }

                    Arguments.WriteNoTypeCheck(replacerArgs, argIndex++, position);
                    Arguments.WriteNoTypeCheck(replacerArgs, argIndex++, input);
                    if (namedCaptures is not null)
                    {
                        Arguments.WriteNoTypeCheck(replacerArgs, argIndex, namedCaptures);
                    }

                    replacement = CallFunctionalReplace(replaceValue, replacerArgs);
                }
                else
                {
                    replacement = GetSubstitution(_realm, matched, s, position, captureStrings!, (JsValue?) namedCaptures ?? Undefined, template!);
                }
            }

            // Checked before appending, as the generic path does, so an over-long result is refused rather than built.
            JsString.ThrowIfLengthExceeded(_realm, (long) sb.Length + (position - nextSourcePosition) + replacement.Length);
            sb.Append(s.AsSpan(nextSourcePosition, position - nextSourcePosition));
            sb.Append(replacement);
            nextSourcePosition = position + matchLength;
        }

        ReturnSpans(spans);

        JsString.ThrowIfLengthExceeded(_realm, (long) sb.Length + (s.Length - nextSourcePosition));
        sb.Append(s.AsSpan(nextSourcePosition));
        return sb.ToString();
    }

    /// <summary>
    /// One replacer call for a match with no groups object and at most one capture, whose arguments — the matched text,
    /// the capture, the position and the subject — are handed over in registers
    /// (https://tc39.es/ecma262/#sec-regexp.prototype-@@replace). An argument past the callee's parameters is not built:
    /// the register lane takes no callee with an arguments object, a rest or default parameter or an eval that can reach
    /// them, so nothing could read it.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static string ReplaceFromRegisters(in CallbackInvoker invoker, string s, int[] spans, int offset, int groupCount)
    {
        var parameterCount = invoker.ParameterSlotCount;
        var position = spans[offset];
        var matched = parameterCount > 0 ? (JsValue) s.Substring(position, spans[offset + 1]) : Undefined;

        JsValue result;
        if (groupCount == 1)
        {
            var index = parameterCount > 1 ? JsNumber.Create(position) : Undefined;
            result = invoker.Call(Undefined, matched, index);
        }
        else
        {
            var capture = Undefined;
            if (parameterCount > 1 && spans[offset + 2] >= 0)
            {
                capture = s.Substring(spans[offset + 2], spans[offset + 3]);
            }

            var index = parameterCount > 2 ? JsNumber.Create(position) : Undefined;
            result = invoker.Call(Undefined, matched, capture, index);
        }

        return TypeConverter.ToString(result);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void ReturnSpans(int[] spans)
    {
        if (spans.Length <= MaxRetainedSpans)
        {
            _spansBuffer = spans;
        }
    }

    /// <summary>
    /// The <c>groups</c> object of one match: every name once, in source order, holding the value of whichever
    /// group of that name participated (duplicate names are disjoint, so at most one did), or undefined.
    /// https://tc39.es/ecma262/#sec-regexpbuiltinexec steps 33-34
    /// </summary>
    private static ObjectInstance CreateGroupsObject(Engine engine, JintRegExpEngine matcher, JsValue[] captureValues)
    {
        var groups = OrdinaryObjectCreate(engine, null);
        for (var g = 1; g <= captureValues.Length; g++)
        {
            var name = matcher.GetGroupName(g);
            if (name is null)
            {
                continue;
            }

            var value = captureValues[g - 1];
            if (!groups.HasOwnProperty(name))
            {
                groups.CreateDataPropertyOrThrow(name, value);
            }
            else if (!value.IsUndefined())
            {
                groups.CreateDataPropertyOrThrow(name, value);
            }
        }

        return groups;
    }

    /// <summary>
    /// The <c>%RegExp%</c> whose legacy static properties a successful match of <paramref name="r"/> updates, or
    /// <see langword="null"/> when it updates none. This is the hook the RegExp Legacy Features proposal adds to the end
    /// of RegExpBuiltinExec (https://github.com/tc39/proposal-regexp-legacy-features): when the current realm - that of
    /// the <c>exec</c> function that runs RegExpBuiltinExec, see <see cref="ExecRealm"/> - is the regexp's own, a regexp
    /// that <c>RegExp</c> itself allocated updates that realm's statics, and one a subclass allocated invalidates them
    /// (every static but <c>input</c> then throws a <c>TypeError</c> until the next update); a regexp of another realm
    /// touches neither. <paramref name="thisRealm"/> is that current realm.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static RegExpConstructor? LegacyStaticsTarget(JsRegExp r, Realm thisRealm)
    {
        var owner = r.LegacyConstructor;
        if (!ReferenceEquals(owner._realm, thisRealm))
        {
            return null;
        }

        return r.LegacyFeaturesEnabled ? owner : InvalidateLegacyStatics(owner);
    }

    /// <summary>
    /// <see cref="LegacyStaticsTarget(JsRegExp, Realm)"/> for a lane that has found the regexp's <c>exec</c> to be the
    /// built-in one, so the current realm is <see cref="ExecRealm"/>. The common case - a regexp <c>RegExp</c> itself
    /// allocated, still on the <c>RegExp.prototype</c> of that realm - is that regexp's prototype being its owner's, which
    /// settles both the realm and the flag without finding the exec's realm.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static RegExpConstructor? LegacyStaticsTarget(JsRegExp r)
    {
        var owner = r.LegacyConstructor;
        if (r.LegacyFeaturesEnabled && ReferenceEquals(r._prototype, owner.PrototypeObject))
        {
            return owner;
        }

        return LegacyStaticsTargetOfAnotherPrototype(r);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static RegExpConstructor? LegacyStaticsTargetOfAnotherPrototype(JsRegExp r) => LegacyStaticsTarget(r, ExecRealm(r));

    /// <summary>
    /// The current realm of the RegExpBuiltinExec a lane stands in for: the realm of the <c>exec</c> function that
    /// RegExpExec calls (https://tc39.es/ecma262/#sec-regexpexec step 5) when it is the built-in one, because calling a
    /// function makes its realm the current one (https://tc39.es/ecma262/#sec-built-in-function-objects-call-thisargument-argumentslist). That
    /// built-in is the one the regexp's own prototype carries, which is where <see cref="JsRegExp.HasDefaultRegExpExec"/>
    /// looks; it is not the realm of the method that called RegExpExec, which can be another realm's
    /// (<c>RegExp.prototype.test.call(otherRealmRegExp, s)</c> runs the other realm's <c>exec</c>).
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Realm ExecRealm(JsRegExp r)
        => r._prototype is RegExpPrototype prototype ? prototype._realm : r.Engine.Realm;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static RegExpConstructor? InvalidateLegacyStatics(RegExpConstructor constructor)
    {
        constructor.InvalidateLegacyProperties();
        return null;
    }

    /// <summary>
    /// Records the last match of a lane that asked its matcher for a range only: <paramref name="index"/> and
    /// <paramref name="length"/> are all it knows of the match. A pattern without captures needs nothing more; one
    /// with captures is recorded as the search that finds it, which the statics run if one of them is read.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void RecordLegacyRange(JsRegExp r, JintRegExpEngine matcher, string s, int index, int length)
    {
        var constructor = LegacyStaticsTarget(r);
        if (constructor is null)
        {
            return;
        }

        if (matcher.CaptureCount == 1)
        {
            constructor.SetLegacyMatch(s, index, length, groupCount: 1);
        }
        else
        {
            constructor.SetLegacyPending(s, r, matcher, index, find: false);
        }
    }

    /// <summary>
    /// Records the last match of a lane that did not learn where it was, or what its captures are, as the search
    /// that finds it: the statics run that search from <paramref name="searchStart"/> if one of them is read.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void RecordLegacyPending(JsRegExp r, JintRegExpEngine matcher, string s, int searchStart, bool find)
    {
        LegacyStaticsTarget(r)?.SetLegacyPending(s, r, matcher, searchStart, find);
    }

    /// <summary>
    /// Runs again the search a lane recorded with <see cref="RecordLegacyPending"/>, writing the spans of its groups,
    /// under the same timeout. The matcher is a pure function of the pattern, the subject and where the search starts, so
    /// this finds the match the lane found.
    /// </summary>
    internal static bool ReplayLegacyMatch(JsRegExp r, JintRegExpEngine matcher, string s, int searchStart, bool find, RegexCapture[] groups)
    {
        return find
            ? TryFindWithTimeout(r, matcher, s, searchStart, groups)
            : TryMatchWithTimeout(r, matcher, s, searchStart, groups);
    }

    /// <summary>
    /// The legacy RegExp static properties (RegExp Legacy Features proposal, not Annex B) after the match whose
    /// (index, length) pairs start at <paramref name="offset"/> in <paramref name="spans"/>, where an index below
    /// zero marks a group that took no part. Records the spans only; the values are cut out when read.
    /// </summary>
    private static void RecordLegacySpans(RegExpConstructor constructor, JintRegExpEngine matcher, string s, int[] spans, int offset)
    {
        var groupCount = matcher.CaptureCount;
        constructor.SetLegacyMatch(s, spans[offset], spans[offset + 1], groupCount);
        for (var group = 1; group < groupCount && group <= 9; group++)
        {
            constructor.SetLegacyParen(group - 1, spans[offset + 2 * group], spans[offset + 2 * group + 1]);
        }

        if (groupCount > 10)
        {
            // lastParen is the last capture, which is not among the nine whose spans were just kept.
            constructor.SetLegacyLastCapture(spans[offset + 2 * (groupCount - 1)], spans[offset + 2 * (groupCount - 1) + 1]);
        }
    }

    private string CallFunctionalReplace(JsValue replacer, JsCallArguments replacerArgs)
    {
        var result = ((ICallable) replacer).Call(Undefined, replacerArgs);
        _engine.CheckAmortizedConstraintsAfterNativeStep();
        return TypeConverter.ToString(result);
    }

    /// <summary>
    /// <see cref="Regex.Replace(string, string)"/> with a constraint check between matches. An evaluator is the
    /// only way in between them, and it costs the <see cref="System.Text.RegularExpressions.Match"/> the literal
    /// overload avoids, so only an engine with something to observe comes here.
    /// </summary>
    private string ReplaceLiteralInterruptibly(Regex regex, string s, string replacement)
        => regex.Replace(s, _ =>
        {
            _engine.CheckAmortizedConstraintsAfterNativeStep();
            return replacement;
        });

    /// <summary>
    /// https://tc39.es/ecma262/#sec-getsubstitution
    /// </summary>
    /// <remarks>
    /// A single replacement pattern can expand without bound — <c>"$&amp;$&amp;$&amp;…"</c> repeats the
    /// match once per token — so the result is bounded by <see cref="JsString.MaxLength"/> twice
    /// over: once up front from <see cref="MinimumSubstitutionLength"/>, so a pathological expansion
    /// is refused before a character is copied, and then before every append that can contribute more
    /// than one character, which is the exact enforcement. All three callers are instance methods on
    /// a prototype, which is why the realm is a parameter rather than something this method has to
    /// reach for.
    /// </remarks>
    internal static string GetSubstitution(
        Realm realm,
        string matched,
        string str,
        int position,
        string[] captures,
        JsValue namedCaptures,
        string replacement)
    {
        // If there is no pattern, replace the pattern as is.
        if (!replacement.Contains('$'))
        {
            return replacement;
        }

        JsString.ThrowIfLengthExceeded(realm, MinimumSubstitutionLength(matched, str, position, captures, namedCaptures, replacement));

        // Patterns
        // $$	Inserts a "$".
        // $&	Inserts the matched substring.
        // $`	Inserts the portion of the string that precedes the matched substring.
        // $'	Inserts the portion of the string that follows the matched substring.
        // $n or $nn	Where n or nn are decimal digits, inserts the nth parenthesized submatch string, provided the first argument was a RegExp object.
        using var sb = new ValueStringBuilder(stackalloc char[128]);

        // Only the appends below that can contribute more than one character are checked. Every other
        // branch emits at most as many characters as it consumes from `replacement`, whose own length
        // is already bounded by JsString.MaxLength, so the per-character path stays guard-free.
        for (var i = 0; i < replacement.Length; i++)
        {
            char c = replacement[i];
            if (c == '$' && i < replacement.Length - 1)
            {
                c = replacement[++i];
                switch (c)
                {
                    case '$':
                        sb.Append('$');
                        break;
                    case '&':
                        JsString.ThrowIfLengthExceeded(realm, (long) sb.Length + matched.Length);
                        sb.Append(matched);
                        break;
                    case '`':
                        JsString.ThrowIfLengthExceeded(realm, (long) sb.Length + position);
                        sb.Append(str.AsSpan(0, position));
                        break;
                    case '\'':
                        // Step 5.e: tailPos is position + the length of matched, and the replacement is
                        // the substring of str from min(tailPos, stringLength) -- so a match running to
                        // or past the end contributes nothing. tailPos can only exceed stringLength when
                        // @@replace ran against an object whose "exec" is not the intrinsic one and which
                        // reported a matched string longer than what is left of str; the sum is taken as
                        // a long so a pair of near-int.MaxValue lengths cannot wrap into a negative index.
                        var tailPos = (int) System.Math.Min((long) position + matched.Length, str.Length);
                        JsString.ThrowIfLengthExceeded(realm, (long) sb.Length + (str.Length - tailPos));
                        sb.Append(str.AsSpan(tailPos));
                        break;
                    case '<':
                        var gtPos = replacement.IndexOf('>', i + 1);
                        if (gtPos == -1 || namedCaptures.IsUndefined())
                        {
                            sb.Append('$');
                            sb.Append(c);
                        }
                        else
                        {
                            var startIndex = i + 1;
                            var groupName = replacement.Substring(startIndex, gtPos - startIndex);
                            var capture = namedCaptures.Get(groupName);
                            if (!capture.IsUndefined())
                            {
                                var captureText = TypeConverter.ToString(capture);
                                JsString.ThrowIfLengthExceeded(realm, (long) sb.Length + captureText.Length);
                                sb.Append(captureText);
                            }

                            i = gtPos;
                        }
                        break;
                    default:
                        {
                            if (char.IsDigit(c))
                            {
                                int matchNumber1 = c - '0';

                                // The match number can be one or two digits long.
                                int matchNumber2 = 0;
                                if (i < replacement.Length - 1 && char.IsDigit(replacement[i + 1]))
                                {
                                    matchNumber2 = matchNumber1 * 10 + (replacement[i + 1] - '0');
                                }

                                // Try the two digit capture first.
                                if (matchNumber2 > 0 && matchNumber2 <= captures.Length)
                                {
                                    // Two digit capture replacement.
                                    var capture = TypeConverter.ToString(captures[matchNumber2 - 1]);
                                    JsString.ThrowIfLengthExceeded(realm, (long) sb.Length + capture.Length);
                                    sb.Append(capture);
                                    i++;
                                }
                                else if (matchNumber1 > 0 && matchNumber1 <= captures.Length)
                                {
                                    // Single digit capture replacement.
                                    var capture = TypeConverter.ToString(captures[matchNumber1 - 1]);
                                    JsString.ThrowIfLengthExceeded(realm, (long) sb.Length + capture.Length);
                                    sb.Append(capture);
                                }
                                else
                                {
                                    // Capture does not exist.
                                    sb.Append('$');
                                    i--;
                                }
                            }
                            else
                            {
                                // Unknown replacement pattern.
                                sb.Append('$');
                                sb.Append(c);
                            }

                            break;
                        }
                }
            }
            else
            {
                sb.Append(c);
            }
        }

        return sb.ToString();
    }

    /// <summary>
    /// An exact lower bound on what <see cref="GetSubstitution"/> is about to produce, computed
    /// without copying a character.
    /// </summary>
    /// <remarks>
    /// Only the tokens whose contribution is knowable without running user code are counted; every
    /// other character counts as zero. The result therefore can never exceed the real one and can
    /// never produce a spurious <c>RangeError</c> — it exists so a pathological expansion
    /// (<c>"$&amp;$&amp;$&amp;…"</c> against a large match, the shape issue #3011 reported) is refused
    /// while the builder is still empty, instead of after it has grown to the gigabyte it is going to
    /// discard. The one token deliberately skipped is <c>$&lt;name&gt;</c>, whose capture is resolved
    /// through a <c>Get</c> that can run user code and must not run twice; the per-append checks in
    /// <see cref="GetSubstitution"/> cover it. The loop mirrors that method's parse step for step,
    /// including how far each branch advances, because miscounting <em>upwards</em> is the only way
    /// this can be wrong.
    /// </remarks>
    private static long MinimumSubstitutionLength(
        string matched,
        string str,
        int position,
        string[] captures,
        JsValue namedCaptures,
        string replacement)
    {
        long length = 0;
        for (var i = 0; i < replacement.Length; i++)
        {
            if (replacement[i] != '$' || i >= replacement.Length - 1)
            {
                continue;
            }

            var c = replacement[++i];
            switch (c)
            {
                case '&':
                    length += matched.Length;
                    break;
                case '`':
                    length += position;
                    break;
                case '\'':
                    length += str.Length - (int) System.Math.Min((long) position + matched.Length, str.Length);
                    break;
                case '<':
                    var gtPos = replacement.IndexOf('>', i + 1);
                    if (gtPos != -1 && !namedCaptures.IsUndefined())
                    {
                        // The group name is consumed, exactly as above, so a "$&" spelled inside it
                        // is not counted as a token it never was.
                        i = gtPos;
                    }
                    break;
                default:
                    if (char.IsDigit(c))
                    {
                        var matchNumber1 = c - '0';

                        var matchNumber2 = 0;
                        if (i < replacement.Length - 1 && char.IsDigit(replacement[i + 1]))
                        {
                            matchNumber2 = matchNumber1 * 10 + (replacement[i + 1] - '0');
                        }

                        if (matchNumber2 > 0 && matchNumber2 <= captures.Length)
                        {
                            length += captures[matchNumber2 - 1].Length;
                            i++;
                        }
                        else if (matchNumber1 > 0 && matchNumber1 <= captures.Length)
                        {
                            length += captures[matchNumber1 - 1].Length;
                        }
                        else
                        {
                            // Capture does not exist: the digit is re-read as a literal, as above.
                            i--;
                        }
                    }
                    break;
            }
        }

        return length;
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-regexp.prototype-@@split
    /// </summary>
    [JsSymbolFunction("Split", Length = 2, Flags = global::Jint.Runtime.Descriptors.PropertyFlag.Configurable | global::Jint.Runtime.Descriptors.PropertyFlag.Writable)]
    private JsValue Split(JsValue thisObject, JsValue stringArg, JsValue limit)
    {
        var rx = AssertThisIsObjectInstance(thisObject, "RegExp.prototype.split");
        var s = TypeConverter.ToString(stringArg);

        // An unmodified RegExp has nothing in steps 4-10 that script can see, so it splits on its own matcher; an
        // empty subject is matched through RegExpExec on the splitter (step 15) and a limit that is an object may run
        // script between the steps, so those keep the specified order below.
        if (rx is JsRegExp own && s.Length != 0 && !limit.IsObject())
        {
            var split = SplitOnOwnMatcher(own, s, limit);
            if (split is not null)
            {
                return split;
            }
        }

        var c = SpeciesConstructor(rx, _realm.Intrinsics.RegExp);
        var flags = TypeConverter.ToJsString(rx.Get(PropertyFlags));
        var unicodeMatching = flags.Contains('u') || flags.Contains('v');
        var newFlags = flags.Contains('y') ? flags : new JsString(flags.ToString() + 'y');
        var splitter = Construct(c, [
            rx,
            newFlags
        ]);
        var lim = limit.IsUndefined() ? NumberConstructor.MaxSafeInteger : TypeConverter.ToUint32(limit);

        if (lim == 0)
        {
            return _realm.Intrinsics.Array.ArrayCreate(0);
        }

        if (s.Length == 0)
        {
            var a = _realm.Intrinsics.Array.ArrayCreate(0);
            var z = RegExpExec(splitter, s, _realm);
            if (!z.IsNull())
            {
                return a;
            }

            a.SetIndexValue(0, s, updateLength: true);
            return a;
        }

        if (splitter is JsRegExp { HasDefaultRegExpExec: true, UsesDotNetEngine: false } fused)
        {
            return SplitWithEngineMatcher(fused, s, unicodeMatching, lim);
        }

        if (!unicodeMatching && splitter is JsRegExp R && R.HasDefaultRegExpExec && R.UsesDotNetEngine)
        {
            // we can take faster path

            if (string.Equals(R.Source, JsRegExp.regExpForMatchingAllCharacters, StringComparison.Ordinal))
            {
                // if empty string, just a string split
                return StringPrototype.SplitWithStringSeparator(_engine, _realm, "", s, (uint) System.Math.Min(s.Length, lim));
            }

            // the result is a plain array per spec (no species for the result), so segments
            // accumulate in a pooled buffer and materialize at exact size
            var builder = new JsValueListBuilder(16);
            try
            {
                int lastIndex = 0;
                var matchCount = 0;

#if NET8_0_OR_GREATER
                // Kept in its own method: inlining it here grew RegExp.prototype.split enough to cost
                // the capture-carrying path ~5% (measured), even though that path never enters it.
                if (GetRegexGroupCount(R) == 1)
                {
                    return SplitWithoutCaptures(R, s, lim, ref builder);
                }
#endif

                for (var match = R.HostRegex!.Match(s, 0); match.Success; match = match.NextMatch())
                {
                    _engine.CheckAmortizedConstraintsAfterNativeStep();
                    if (++matchCount % ConstraintCheckInterval == 0)
                    {
                        _engine.Constraints.Check();
                    }

                    if (match.Length == 0 && (match.Index == 0 || match.Index == s.Length || match.Index == lastIndex))
                    {
                        continue;
                    }

                    builder.Add(s.Substring(lastIndex, match.Index - lastIndex));

                    if (builder.Length >= lim)
                    {
                        return _realm.Intrinsics.Array.ConstructFromBuilder(ref builder);
                    }

                    lastIndex = match.Index + match.Length;
                    var actualGroupCount = GetActualRegexGroupCount(R, match);
                    for (int i = 1; i < actualGroupCount; i++)
                    {
                        var group = match.Groups[i];
                        var item = Undefined;
                        if (group.Captures.Count > 0)
                        {
                            item = match.Groups[i].Value;
                        }

                        builder.Add(item);

                        if (builder.Length >= lim)
                        {
                            return _realm.Intrinsics.Array.ConstructFromBuilder(ref builder);
                        }
                    }
                }

                // Add the last part of the split
                builder.Add(s.Substring(lastIndex));

                return _realm.Intrinsics.Array.ConstructFromBuilder(ref builder);
            }
            finally
            {
                builder.Dispose();
            }
        }

        return SplitSlow(s, splitter, unicodeMatching, lim);
    }

    /// <summary>
    /// Steps 16-22 of https://tc39.es/ecma262/#sec-regexp.prototype-%symbol.split% for a non-empty subject once the
    /// splitter is known to be a script RegExp using the built-in <c>exec</c>.
    /// </summary>
    private JsValue SplitWithEngineMatcher(JsRegExp splitter, string s, bool unicodeMatching, long lim)
    {
        if (string.Equals(splitter.Source, JsRegExp.regExpForMatchingAllCharacters, StringComparison.Ordinal))
        {
            // The empty pattern matches between every pair of code units (or code points under u/v), which is
            // a split into single characters; there is nothing for a matcher to search for.
            if (unicodeMatching)
            {
                return SplitFused(splitter, s, unicodeMatching, lim);
            }

            // The splitter's last successful exec is the empty match at the position that pushed the last piece,
            // which is lim, or the last position of the subject when there is room for every piece.
            RecordLegacyRange(splitter, splitter.Matcher!, s, (int) System.Math.Min(lim, s.Length - 1), 0);
            return StringPrototype.SplitWithStringSeparator(_engine, _realm, "", s, (uint) System.Math.Min(s.Length, lim));
        }

        return SplitFused(splitter, s, unicodeMatching, lim);
    }

    /// <summary>
    /// <c>RegExp.prototype[@@split]</c> on a receiver that is a plain script RegExp, answered from the receiver's own
    /// matcher without the species lookup, the <c>flags</c> read and the splitter, or <see langword="null"/> where
    /// script could see the difference (the caller then runs the specified steps). Reached with a non-empty subject
    /// and a <paramref name="limit"/> that is not an object.
    /// https://tc39.es/ecma262/#sec-regexp.prototype-%symbol.split%
    /// <para>
    /// What makes each step that is skipped unobservable, by the step's number:
    /// </para>
    /// <list type="bullet">
    /// <item>4. <c>SpeciesConstructor(rx, %RegExp%)</c> is <c>Get(rx, "constructor")</c> and then
    /// <c>Get(C, @@species)</c>. <c>rx</c> has no own property (<see cref="ObjectInstance.Properties"/> is null and
    /// <c>lastIndex</c> is kept outside it; no own symbol), its prototype is this very RegExp.prototype, whose own
    /// <c>constructor</c> is a data property holding %RegExp% (<see cref="HasDefaultConstructorProperty"/>), and
    /// %RegExp%'s <c>@@species</c> is still the built-in getter that answers its receiver
    /// (<see cref="RegExpConstructor.HasDefaultSpecies"/>). So C is %RegExp% and no script ran.</item>
    /// <item>5. <c>Get(rx, "flags")</c> reaches RegExp.prototype's <c>flags</c> accessor, which reads the eight
    /// flag accessors; while all nine are the built-in ones (<see cref="HasDefaultFlagAccessors"/>) the answer is
    /// <see cref="JsRegExp.CanonicalFlags"/> and no script ran. This is what <see cref="GetFlagsString"/> does for
    /// <c>@@replace</c> and <c>@@match</c>.</item>
    /// <item>6-9. <c>unicodeMatching</c> is <see cref="JsRegExp.FullUnicode"/>. <c>newFlags</c> only adds <c>y</c>, which
    /// the sticky retry at each position <c>q</c> needs and the forward search of <see cref="SplitFused"/> replaces: it
    /// searches non-sticky whatever the matcher was compiled with, and neither <c>g</c>, <c>y</c> nor <c>d</c> changes
    /// the compiled program, so the receiver's matcher is the splitter's.</item>
    /// <item>10. <c>Construct(%RegExp%, «rx, newFlags»)</c> runs <c>IsRegExp(rx)</c>, which reads <c>rx[@@match]</c>:
    /// <c>rx</c> has no own symbol and RegExp.prototype holds <c>@@match</c> as a data property
    /// (<see cref="HasPlainMatchProperty"/>), a read of which runs no script. RegExpAlloc then reads %RegExp%'s
    /// non-writable, non-configurable <c>prototype</c>, and RegExpInitialize parses the pattern and flags the receiver
    /// already parsed into an object nothing else can reach.</item>
    /// <item>13. <c>ToUint32(limit)</c> runs script only for an object, which the caller has routed to the specified
    /// steps; a symbol or a BigInt throws its <c>TypeError</c> as before.</item>
    /// <item>15, 19. <c>RegExpExec(splitter, S)</c> looks up <c>exec</c> on a splitter that inherits it from
    /// RegExp.prototype, so the splitter's <c>exec</c> is this prototype's (<see cref="HasDefaultExec"/>), checked here
    /// after everything that could have changed it; the splitter's <c>lastIndex</c> writes are invisible. The
    /// receiver's own <c>exec</c> is never consulted, so one on the receiver only makes it leave this path.</item>
    /// </list>
    /// <para>
    /// <c>rx.lastIndex</c> is neither read nor written by <c>@@split</c>, so it is not touched here either. A
    /// receiver made by another script is split under the match timeout of the script that calls split, as a splitter
    /// built by the call would be (<see cref="RunsUnderActiveRegexTimeout"/>).
    /// </para>
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private JsValue? SplitOnOwnMatcher(JsRegExp rx, string s, JsValue limit)
    {
        if (!CanSplitOnOwnMatcher(rx) || !RunsUnderActiveRegexTimeout(rx))
        {
            return null;
        }

        var lim = limit.IsUndefined() ? NumberConstructor.MaxSafeInteger : TypeConverter.ToUint32(limit);
        if (lim == 0)
        {
            return _realm.Intrinsics.Array.ArrayCreate(0);
        }

        return SplitWithEngineMatcher(rx, s, rx.FullUnicode, lim);
    }

    /// <summary>
    /// Whether steps 4-10 of <c>@@split</c> on <paramref name="rx"/> can run no script and build a splitter that
    /// matches exactly as <paramref name="rx"/> does; see <see cref="SplitOnOwnMatcher"/> for the argument. Nothing is
    /// cached: the symbol-keyed properties and the values of data properties move no version, so each condition is
    /// read where it is asked.
    /// </summary>
    internal bool CanSplitOnOwnMatcher(JsRegExp rx)
    {
        return rx.Properties is null
               && rx._symbols is null
               && ReferenceEquals(rx.Prototype, this)
               && !rx.UsesDotNetEngine
               // The splitter step 10 builds is allocated by this realm's %RegExp% itself, so its matches update
               // that constructor's legacy statics; rx stands in for it only when its own would be the same ones.
               && rx.LegacyFeaturesEnabled
               && ReferenceEquals(rx.LegacyConstructor, _constructor)
               && HasDefaultFlagAccessors
               && HasDefaultConstructorProperty
               && _constructor.HasDefaultSpecies
               && HasPlainMatchProperty
               && HasDefaultExec;
    }

    /// <summary>
    /// Whether <c>RegExp.prototype.constructor</c> is still an own data property holding this realm's %RegExp%. The
    /// value of a data property can be written in place, which moves no version, so the descriptor is read.
    /// </summary>
    private bool HasDefaultConstructorProperty
    {
        get
        {
            var descriptor = GetOwnProperty(CommonProperties.Constructor);
            return !descriptor.IsAccessorDescriptor() && ReferenceEquals(UnwrapJsValue(descriptor), _constructor);
        }
    }

    /// <summary>
    /// Whether <c>RegExp.prototype[@@match]</c> is an own data property, which <c>IsRegExp</c> reads without
    /// running script; an accessor, or none (so that <c>Object.prototype</c> is asked next), is not.
    /// </summary>
    private bool HasPlainMatchProperty
    {
        get
        {
            var descriptor = GetOwnProperty(GlobalSymbolRegistry.Match);
            return !ReferenceEquals(descriptor, PropertyDescriptor.Undefined) && descriptor.IsDataDescriptor();
        }
    }

    /// <summary>
    /// Whether a splitter built now would match under the timeout <paramref name="rx"/> carries. A splitter takes the
    /// timeout of the script running when it is built (<c>RegExpConstructor.RegExpInitialize</c>), a receiver the one
    /// of the script that made it, and the two differ only when one script calls <c>split</c> on a RegExp another made
    /// under different parsing options; that call takes the specified steps, which build the splitter.
    /// </summary>
    private bool RunsUnderActiveRegexTimeout(JsRegExp rx)
    {
        var active = _engine.GetActiveParserOptions().OnRegExp?.Target as Engine.RegexConversionOptions;
        return ReferenceEquals(active, rx.ConversionOptions)
               || Engine.RegexConversionOptions.ResolveTimeout(active, _engine) == GetCustomEngineTimeout(rx);
    }

#if NET8_0_OR_GREATER
    /// <summary>
    /// Splits on a pattern that has no capture groups, which makes the caller's group loop dead code
    /// and leaves nothing in the scan needing a <see cref="Match"/> — only each match's index and
    /// length. <see cref="Regex.EnumerateMatches(ReadOnlySpan{char})"/> hands those back as a struct,
    /// so a split matching n times no longer allocates n (Match + Int32[] + Int32[][]) triples: .NET
    /// reuses its cached runmatch only when a scan FAILS, so on the Match/NextMatch path every
    /// successful match allocates a fresh one.
    /// </summary>
    private JsValue SplitWithoutCaptures(JsRegExp r, string s, long lim, ref JsValueListBuilder builder)
    {
        var lastIndex = 0;
        var matchCount = 0;

        foreach (var match in r.HostRegex!.EnumerateMatches(s))
        {
            _engine.CheckAmortizedConstraintsAfterNativeStep();
            if (++matchCount % ConstraintCheckInterval == 0)
            {
                _engine.Constraints.Check();
            }

            if (match.Length == 0 && (match.Index == 0 || match.Index == s.Length || match.Index == lastIndex))
            {
                continue;
            }

            builder.Add(s.Substring(lastIndex, match.Index - lastIndex));

            if (builder.Length >= lim)
            {
                return _realm.Intrinsics.Array.ConstructFromBuilder(ref builder);
            }

            lastIndex = match.Index + match.Length;
        }

        // Add the last part of the split
        builder.Add(s.Substring(lastIndex));
        return _realm.Intrinsics.Array.ConstructFromBuilder(ref builder);
    }
#endif

    /// <summary>
    /// Steps 19-25 of https://tc39.es/ecma262/#sec-regexp.prototype-%symbol.split% on the ECMAScript matcher. The
    /// specification retries a sticky match at every position q; a forward search from q finds the same leftmost
    /// match without the per-position calls, and the splitter is a fresh internal instance whose lastIndex nothing
    /// else can observe, so leaving it untouched is unobservable.
    /// </summary>
    private JsArray SplitFused(JsRegExp splitter, string s, bool unicodeMatching, long lim)
    {
        var matcher = splitter.Matcher!;
        if (matcher.CaptureCount == 1)
        {
            return SplitFusedWithoutCaptures(splitter, matcher, s, unicodeMatching, lim);
        }

        var groups = new RegexCapture[matcher.CaptureCount];
        var builder = new JsValueListBuilder(16);
        // Where the splitter's last successful exec matched (-1: it never did), which is what the legacy statics report.
        var foundIndex = -1;
        try
        {
            var size = s.Length;
            var p = 0;
            var q = 0;
            var matchCount = 0;
            var loopTimeout = GetCustomEngineTimeout(splitter);
            while (q < size)
            {
                if (++matchCount % ConstraintCheckInterval == 0)
                {
                    _engine.Constraints.Check();
                }

                if (!TryFindWithTimeout(splitter, matcher, s, q, groups, loopTimeout))
                {
                    break;
                }

                var matchStart = groups[0].Index;
                if (matchStart >= size)
                {
                    break;
                }

                foundIndex = matchStart;
                var e = System.Math.Min(matchStart + groups[0].Length, size);
                if (e == p)
                {
                    q = (int) AdvanceStringIndex(s, (ulong) matchStart, unicodeMatching);
                    continue;
                }

                builder.Add(s.Substring(p, matchStart - p));
                if (builder.Length >= lim)
                {
                    return _realm.Intrinsics.Array.ConstructFromBuilder(ref builder);
                }

                p = e;
                for (var i = 1; i < groups.Length; i++)
                {
                    var group = groups[i];
                    builder.Add(group.Participated ? s.Substring(group.Index, group.Length) : Undefined);
                    if (builder.Length >= lim)
                    {
                        return _realm.Intrinsics.Array.ConstructFromBuilder(ref builder);
                    }
                }

                q = p;
            }

            builder.Add(s.Substring(p));
            return _realm.Intrinsics.Array.ConstructFromBuilder(ref builder);
        }
        finally
        {
            builder.Dispose();
            if (foundIndex >= 0)
            {
                // The captures of that exec are found again if a static is read; the splitter searched forward from q.
                RecordLegacyPending(splitter, matcher, s, foundIndex, find: true);
            }
        }
    }

    /// <summary>
    /// <see cref="SplitFused"/> for a pattern without capture groups, which reads only match ranges and so takes them
    /// from the matcher a batch at a time. A batch's searches each start where the previous match ended, which is
    /// where this loop would search next after a non-empty match; a batch ends after an empty match, whose resume
    /// point is the loop's own rule.
    /// </summary>
    private JsArray SplitFusedWithoutCaptures(JsRegExp splitter, JintRegExpEngine matcher, string s, bool unicodeMatching, long lim)
    {
        Span<RegexMatchRange> ranges = stackalloc RegexMatchRange[32];
        var builder = new JsValueListBuilder(16);
        // The splitter's last successful exec (-1: it never matched), which is what the legacy statics report.
        var foundIndex = -1;
        var foundLength = 0;
        try
        {
            var size = s.Length;
            var p = 0;
            var q = 0;
            var matchCount = 0;
            var loopTimeout = GetCustomEngineTimeout(splitter);
            while (q < size)
            {
                var found = FindRangesWithTimeout(splitter, matcher, s, q, ranges, loopTimeout);
                if (found == 0)
                {
                    break;
                }

                for (var i = 0; i < found; i++)
                {
                    if (++matchCount % ConstraintCheckInterval == 0)
                    {
                        _engine.Constraints.Check();
                    }

                    var matchStart = ranges[i].Index;
                    if (matchStart >= size)
                    {
                        q = size;
                        break;
                    }

                    foundIndex = matchStart;
                    foundLength = ranges[i].Length;
                    var e = System.Math.Min(matchStart + ranges[i].Length, size);
                    if (e == p)
                    {
                        // Only an empty match at p, which is the batch's last.
                        q = (int) AdvanceStringIndex(s, (ulong) matchStart, unicodeMatching);
                        break;
                    }

                    builder.Add(s.Substring(p, matchStart - p));
                    if (builder.Length >= lim)
                    {
                        return _realm.Intrinsics.Array.ConstructFromBuilder(ref builder);
                    }

                    p = e;
                    q = p;
                }
            }

            builder.Add(s.Substring(p));
            return _realm.Intrinsics.Array.ConstructFromBuilder(ref builder);
        }
        finally
        {
            builder.Dispose();
            if (foundIndex >= 0)
            {
                RecordLegacyRange(splitter, matcher, s, foundIndex, foundLength);
            }
        }
    }

    private static int FindRangesWithTimeout(JsRegExp R, JintRegExpEngine engine, string s, int startIndex, Span<RegexMatchRange> ranges, TimeSpan resolvedTimeout)
    {
        var matcherTimeout = MatcherTimeout(resolvedTimeout);
        int count;
        try
        {
            count = engine.FindRanges(s, startIndex, matcherTimeout, ranges);
        }
        catch (OperationCanceledException)
        {
            throw new RegexMatchTimeoutException(s, R.Source ?? "", resolvedTimeout);
        }
        catch (RegExpResourceException e)
        {
            // V8 throws a RangeError when its backtracking stack is exhausted.
            Throw.RangeError(R.Engine.Realm, e.Message);
            return 0;
        }

        R.Engine.CheckAmortizedConstraintsAfterNativeStep();
        return count;
    }

    /// <summary>
    /// The captures of a match result: its length less one for the match itself, "max(resultLength - 1, 0)". A script's own
    /// <c>exec</c> can make the result, so this goes up to 2^53 - 2, and a loop over it has to check the constraints.
    /// </summary>
    private static ulong NumberOfCaptures(ObjectInstance result)
    {
        var length = result.LengthOfArrayLike();
        return length > 0 ? length - 1 : 0;
    }

    private JsArray SplitSlow(string s, ObjectInstance splitter, bool unicodeMatching, long lim)
    {
        var builder = new JsValueListBuilder(16);
        try
        {
            ulong previousStringIndex = 0;
            ulong currentIndex = 0;
            var iterations = 0;
            while (currentIndex < (ulong) s.Length)
            {
                if (++iterations % ConstraintCheckInterval == 0)
                {
                    _engine.Constraints.Check();
                }

                splitter.Set(JsRegExp.PropertyLastIndex, currentIndex, true);
                var z = RegExpExec(splitter, s, _realm);
                if (z.IsNull())
                {
                    currentIndex = AdvanceStringIndex(s, currentIndex, unicodeMatching);
                    continue;
                }

                var endIndex = TypeConverter.ToLength(splitter.Get(JsRegExp.PropertyLastIndex));
                endIndex = System.Math.Min(endIndex, (ulong) s.Length);
                if (endIndex == previousStringIndex)
                {
                    currentIndex = AdvanceStringIndex(s, currentIndex, unicodeMatching);
                    continue;
                }

                var t = s.Substring((int) previousStringIndex, (int) (currentIndex - previousStringIndex));
                builder.Add(t);
                if (builder.Length == lim)
                {
                    return _realm.Intrinsics.Array.ConstructFromBuilder(ref builder);
                }

                previousStringIndex = endIndex;
                var numberOfCaptures = NumberOfCaptures((ObjectInstance) z);
                ulong i = 1;
                while (i <= numberOfCaptures)
                {
                    if (i % ConstraintCheckInterval == 0)
                    {
                        _engine.Constraints.Check();
                    }

                    var nextCapture = z.Get(i);
                    builder.Add(nextCapture);
                    i++;
                    if (builder.Length == lim)
                    {
                        return _realm.Intrinsics.Array.ConstructFromBuilder(ref builder);
                    }
                }

                currentIndex = previousStringIndex;
            }

            builder.Add(s.Substring((int) previousStringIndex, s.Length - (int) previousStringIndex));
            return _realm.Intrinsics.Array.ConstructFromBuilder(ref builder);
        }
        finally
        {
            builder.Dispose();
        }
    }

    private JsValue Flags(JsValue thisObject)
    {
        var r = AssertThisIsObjectInstance(thisObject, "RegExp.prototype.flags");

        static string AddFlagIfPresent(JsValue o, JsValue p, char flag, string s)
        {
            return TypeConverter.ToBoolean(o.Get(p)) ? s + flag : s;
        }

        var result = AddFlagIfPresent(r, "hasIndices", 'd', "");
        result = AddFlagIfPresent(r, PropertyGlobal, 'g', result);
        result = AddFlagIfPresent(r, PropertyIgnoreCase, 'i', result);
        result = AddFlagIfPresent(r, PropertyMultiline, 'm', result);
        result = AddFlagIfPresent(r, PropertyDotAll, 's', result);
        result = AddFlagIfPresent(r, PropertyUnicode, 'u', result);
        result = AddFlagIfPresent(r, PropertyUnicodeSets, 'v', result);
        result = AddFlagIfPresent(r, PropertySticky, 'y', result);

        return result;
    }

    [JsFunction(Name = "toString")]
    private JsValue ToRegExpString(JsValue thisObject)
    {
        var r = AssertThisIsObjectInstance(thisObject, "RegExp.prototype.toString");

        var pattern = TypeConverter.ToString(r.Get(PropertySource));
        var flags = TypeConverter.ToString(r.Get(PropertyFlags));

        return "/" + pattern + "/" + flags;
    }

    [JsFunction(FastCall = true)]
    private JsValue Test(JsValue thisObject, JsValue stringArg)
    {
        var r = AssertThisIsObjectInstance(thisObject, "RegExp.prototype.test");
        var s = TypeConverter.ToString(stringArg);

        // ToLength(lastIndex) can invoke user code that recompiles the regexp. Only
        // numeric values let this fast path read the matcher before coercion.
        if (r is JsRegExp R && R.HasDefaultRegExpExec && R.GetLastIndex() is JsNumber numericLastIndex)
        {
            // Fast path for custom engine (allocation-free IsMatch)
            if (!R.UsesDotNetEngine)
            {
                var customEngine = R.Matcher!;
                if (!R.Sticky && !R.Global)
                {
                    if (!IsMatchWithTimeout(R, customEngine, s, 0))
                    {
                        return JsBoolean.False;
                    }

                    // The matcher was asked only whether there is a match, so that is all that is recorded: the statics
                    // search again from the start if one is read.
                    RecordLegacyPending(R, customEngine, s, 0, find: false);
                    return JsBoolean.True;
                }

                if (!TryGetSearchStart(R, s, numericLastIndex, out var lastIndex))
                {
                    return JsBoolean.False;
                }

                // For global/sticky, we need the match position to update lastIndex
                if (!TryMatchRangeWithTimeout(R, customEngine, s, lastIndex, out var matchIndex, out var matchLength)
                    || (R.Sticky && matchIndex != lastIndex))
                {
                    R.SetLastIndex(0);
                    return JsBoolean.False;
                }
                R.SetLastIndex(matchIndex + matchLength);
                RecordLegacyRange(R, customEngine, s, matchIndex, matchLength);
                return JsBoolean.True;
            }

            // Fast path for .NET Regex engine
            if (!R.FullUnicode)
            {
                if (!R.Sticky && !R.Global)
                {
                    // RegExpBuiltinExec step 10 zeroes the *local* lastIndex for a non-global,
                    // non-sticky regexp; the property itself is never written (which would raise a
                    // TypeError on a non-writable lastIndex, as exec does not).
                    var isMatch = R.HostRegex!.IsMatch(s);
                    _engine.CheckAmortizedConstraintsAfterNativeStep();
                    return isMatch;
                }

                if (!TryGetSearchStart(R, s, numericLastIndex, out var lastIndex))
                {
                    return JsBoolean.False;
                }

                var m = R.HostRegex!.Match(s, lastIndex);
                _engine.CheckAmortizedConstraintsAfterNativeStep();
                if (!m.Success || (R.Sticky && m.Index != lastIndex))
                {
                    R.SetLastIndex(0);
                    return JsBoolean.False;
                }
                R.SetLastIndex(m.Index + m.Length);
                return JsBoolean.True;
            }
        }

        var match = RegExpExec(r, s, _realm);
        return !match.IsNull();
    }

    /// <summary>
    /// <c>Get(O, "lastIndex")</c> for a receiver a lane has only typed as an object. A <see cref="JsRegExp"/> answers from
    /// its own slot (<see cref="JsRegExp.GetLastIndex"/>); anything else - a <c>Proxy</c>, or the plain object a script
    /// hands to <c>RegExp.prototype.test.call</c> - is the generic <c>[[Get]]</c> it always was, because only a regexp's
    /// <c>lastIndex</c> is known to be an own, non-configurable data property.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static JsValue GetLastIndex(ObjectInstance o)
        => o is JsRegExp regExp ? regExp.GetLastIndex() : o.Get(JsRegExp.PropertyLastIndex);

    /// <summary>
    /// <c>Set(O, "lastIndex", value, true)</c>, split as <see cref="GetLastIndex(ObjectInstance)"/> is.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void SetLastIndex(ObjectInstance o, JsValue value)
    {
        if (o is JsRegExp regExp)
        {
            regExp.SetLastIndex(value);
        }
        else
        {
            o.Set(JsRegExp.PropertyLastIndex, value, true);
        }
    }

    /// <summary>
    /// Reads the search start for a global or sticky regexp from its <c>lastIndex</c>, applying
    /// RegExpBuiltinExec step 15.a: a <c>lastIndex</c> strictly past the end of the subject resets the
    /// property and fails the match. <c>lastIndex == length</c> is a legal start (a zero-length match can
    /// still succeed there), and the comparison happens before the narrowing cast so a value above
    /// <see cref="int.MaxValue"/> cannot wrap into a valid position. The start is <see cref="GetInputStart"/>'s.
    /// https://tc39.es/ecma262/#sec-regexpbuiltinexec
    /// </summary>
    private static bool TryGetSearchStart(JsRegExp R, string s, JsNumber numericLastIndex, out int start)
    {
        var lastIndex = TypeConverter.ToLength(numericLastIndex);
        if (lastIndex > (ulong) s.Length)
        {
            R.SetLastIndex(0);
            start = 0;
            return false;
        }

        start = GetInputStart(s, (int) lastIndex, R.FullUnicode);
        return true;
    }

    /// <summary>
    /// The code unit index a match attempt from <paramref name="lastIndex"/> starts at. Under <c>u</c> and <c>v</c> the
    /// input is a list of code points, so a <c>lastIndex</c> between the two halves of a surrogate pair names the whole
    /// pair: the match starts, and reports its <c>index</c>, at the pair's first half.
    /// https://tc39.es/ecma262/#sec-regexpbuiltinexec
    /// </summary>
    private static int GetInputStart(string s, int lastIndex, bool fullUnicode)
        => fullUnicode
           && lastIndex > 0
           && lastIndex < s.Length
           && char.IsLowSurrogate(s[lastIndex])
           && char.IsHighSurrogate(s[lastIndex - 1])
            ? lastIndex - 1
            : lastIndex;

    /// <summary>
    /// https://tc39.es/ecma262/#sec-regexp.prototype-@@search
    /// </summary>
    [JsSymbolFunction("Search", Length = 1, Flags = global::Jint.Runtime.Descriptors.PropertyFlag.Configurable | global::Jint.Runtime.Descriptors.PropertyFlag.Writable)]
    private JsValue Search(JsValue thisObject, JsValue stringArg)
    {
        var rx = AssertThisIsObjectInstance(thisObject, "RegExp.prototype.search");

        var s = TypeConverter.ToString(stringArg);
        var previousLastIndex = GetLastIndex(rx);
        if (!SameValue(previousLastIndex, 0))
        {
            SetLastIndex(rx, 0);
        }

        // Global/sticky exec must perform its lastIndex writes, including throwing
        // when the property is non-writable.
        if (rx is JsRegExp { HasDefaultRegExpExec: true, UsesDotNetEngine: false, Global: false, Sticky: false } customR)
        {
            // RegExpExec would update the legacy statics on a match, so this lane does too: with only the match's
            // range when there are no groups, from its captures otherwise.
            var matcher = customR.Matcher!;
            bool found;
            int searchIndex;
            if (matcher.CaptureCount == 1)
            {
                found = TryMatchRangeWithTimeout(customR, matcher, s, 0, out searchIndex, out var searchLength);
                if (found)
                {
                    RecordLegacyRange(customR, matcher, s, searchIndex, searchLength);
                }
            }
            else
            {
                var groups = new RegexCapture[matcher.CaptureCount];
                found = TryMatchWithTimeout(customR, matcher, s, 0, groups);
                searchIndex = groups[0].Index;
                if (found)
                {
                    RecordLegacyCaptures(customR, ExecRealm(customR), s, groups);
                }
            }

            var currentLastIndex2 = customR.GetLastIndex();
            if (!SameValue(currentLastIndex2, previousLastIndex))
            {
                customR.SetLastIndex(previousLastIndex);
            }

            return found ? searchIndex : -1;
        }

        var result = RegExpExec(rx, s, _realm);
        var currentLastIndex = GetLastIndex(rx);
        if (!SameValue(currentLastIndex, previousLastIndex))
        {
            SetLastIndex(rx, previousLastIndex);
        }

        if (result.IsNull())
        {
            return -1;
        }

        return result.Get(PropertyIndex);
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-regexp.prototype-@@match
    /// </summary>
    [JsSymbolFunction("Match", Length = 1, Flags = global::Jint.Runtime.Descriptors.PropertyFlag.Configurable | global::Jint.Runtime.Descriptors.PropertyFlag.Writable)]
    private JsValue Match(JsValue thisObject, JsValue stringArg)
    {
        var rx = AssertThisIsObjectInstance(thisObject, "RegExp.prototype.match");

        var s = TypeConverter.ToString(stringArg);
        var flags = GetFlagsString(rx);
        var global = flags.Contains('g');
        if (!global)
        {
            return RegExpExec(rx, s, _realm);
        }

        var fullUnicode = flags.Contains('u') || flags.Contains('v');
        SetLastIndex(rx, JsNumber.PositiveZero);

        if (rx is JsRegExp rei && rei.HasDefaultRegExpExec && !rei.UsesDotNetEngine)
        {
            return MatchGlobalWithMatcher(rei, s, fullUnicode);
        }

        if (!fullUnicode
            && rx is JsRegExp { HasDefaultRegExpExec: true, UsesDotNetEngine: true } dotnetRei
)
        {
            // fast path (only for .NET Regex engine). One match at a time rather than Regex.Matches, whose
            // Count scans the whole subject before the first constraint check could run.
            var builder = new JsValueListBuilder(16);
            try
            {
                var expectedIndex = 0;
                for (var match = dotnetRei.HostRegex!.Match(s); match.Success; match = match.NextMatch())
                {
                    _engine.CheckAmortizedConstraintsAfterNativeStep();
                    if (builder.Length > 0 && builder.Length % ConstraintCheckInterval == 0)
                    {
                        _engine.Constraints.Check();
                    }

                    // a sticky match must start exactly where the previous one ended; an empty match
                    // advances by one (AdvanceStringIndex, never unicode here)
                    if (dotnetRei.Sticky && match.Index != expectedIndex)
                    {
                        break;
                    }

                    builder.Add(match.Value);
                    expectedIndex = match.Index + System.Math.Max(match.Length, 1);
                }

                return builder.Length == 0 ? Null : _realm.Intrinsics.Array.ConstructFromBuilder(ref builder);
            }
            finally
            {
                builder.Dispose();
            }
        }

        return MatchSlow(rx, s, fullUnicode);
    }

    /// <summary>
    /// The global lane of <see cref="Match"/> for a regexp on the ECMAScript matcher: it calls the matcher directly and
    /// builds no result array per match (saving 15-20 allocations a match), since a global match returns only the
    /// matched strings. A method of its own so that the batch buffer it keeps on the stack is not part of the frame of
    /// every call of <see cref="Match"/>, most of which never get here.
    /// </summary>
    private JsValue MatchGlobalWithMatcher(JsRegExp rei, string s, bool fullUnicode)
    {
        var matcher = rei.Matcher!;
        var builder = new JsValueListBuilder(16);
        try
        {
            int lastIndex = 0;
            int lastMatchIndex = 0;
            int lastMatchLength = 0;
            var loopTimeout = GetCustomEngineTimeout(rei);
            if (!rei.Sticky)
            {
                // The matches come from the matcher a batch at a time, as split's do: one entry into the executor per
                // batch, and one search budget and one timeout interval shared by the batch's matches, where a search
                // per match paid each of them again. A batch ends after an empty match, so moving on from it is the
                // loop's own rule: AdvanceStringIndex, by code point under u and v. A batch is a forward search, which
                // is why a sticky regexp does not take it: its search is anchored at lastIndex and the first position
                // where it does not match ends the loop, where a forward search would carry on past the gap.
                // https://tc39.es/ecma262/#sec-regexp.prototype-@@match
                Span<RegexMatchRange> ranges = stackalloc RegexMatchRange[32];
                while (lastIndex <= s.Length)
                {
                    var found = FindRangesWithTimeout(rei, matcher, s, lastIndex, ranges, loopTimeout);
                    if (found == 0)
                    {
                        break;
                    }

                    for (var i = 0; i < found; i++)
                    {
                        if (builder.Length > 0 && builder.Length % ConstraintCheckInterval == 0)
                        {
                            _engine.Constraints.Check();
                        }

                        var matchIndex = ranges[i].Index;
                        var matchLength = ranges[i].Length;
                        builder.Add(s.Substring(matchIndex, matchLength));
                        lastMatchIndex = matchIndex;
                        lastMatchLength = matchLength;
                        lastIndex = matchLength == 0
                            ? (int) AdvanceStringIndex(s, (ulong) matchIndex, fullUnicode)
                            : matchIndex + matchLength;
                    }
                }
            }
            else
            {
                while (lastIndex <= s.Length)
                {
                    if (builder.Length > 0 && builder.Length % ConstraintCheckInterval == 0)
                    {
                        _engine.Constraints.Check();
                    }

                    if (!TryMatchRangeWithTimeout(rei, matcher, s, lastIndex, out var matchIndex, out var matchLength, loopTimeout))
                    {
                        break;
                    }

                    builder.Add(s.Substring(matchIndex, matchLength));
                    lastMatchIndex = matchIndex;
                    lastMatchLength = matchLength;
                    lastIndex = matchLength == 0
                        ? (int) AdvanceStringIndex(s, (ulong) matchIndex, fullUnicode)
                        : matchIndex + matchLength;
                }
            }

            if (builder.Length == 0)
            {
                return Null;
            }

            // The statics report the last match only.
            RecordLegacyRange(rei, matcher, s, lastMatchIndex, lastMatchLength);
            return _realm.Intrinsics.Array.ConstructFromBuilder(ref builder);
        }
        finally
        {
            builder.Dispose();
        }
    }

    private JsValue MatchSlow(ObjectInstance rx, string s, bool fullUnicode)
    {
        var builder = new JsValueListBuilder(16);
        try
        {
            while (true)
            {
                if (builder.Length > 0 && builder.Length % ConstraintCheckInterval == 0)
                {
                    _engine.Constraints.Check();
                }

                var result = RegExpExec(rx, s, _realm);
                if (result.IsNull())
                {
                    return builder.Length == 0 ? Null : _realm.Intrinsics.Array.ConstructFromBuilder(ref builder);
                }

                var matchStr = TypeConverter.ToString(result.Get(JsString.NumberZeroString));
                builder.Add(matchStr);
                if (matchStr == "")
                {
                    var thisIndex = TypeConverter.ToLength(rx.Get(JsRegExp.PropertyLastIndex));
                    var nextIndex = AdvanceStringIndex(s, thisIndex, fullUnicode);
                    rx.Set(JsRegExp.PropertyLastIndex, nextIndex, true);
                }
            }
        }
        finally
        {
            builder.Dispose();
        }
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-regexp-prototype-matchall
    /// </summary>
    [JsSymbolFunction("MatchAll", Length = 1, Flags = global::Jint.Runtime.Descriptors.PropertyFlag.Configurable | global::Jint.Runtime.Descriptors.PropertyFlag.Writable)]
    private JsValue MatchAll(JsValue thisObject, JsValue stringArg)
    {
        var r = AssertThisIsObjectInstance(thisObject, "RegExp.prototype.matchAll");

        var s = TypeConverter.ToString(stringArg);
        var c = SpeciesConstructor(r, _realm.Intrinsics.RegExp);

        var flags = TypeConverter.ToJsString(r.Get(PropertyFlags));
        var matcher = Construct(c, [
            r,
            flags
        ]);

        var lastIndex = TypeConverter.ToLength(r.Get(JsRegExp.PropertyLastIndex));
        matcher.Set(JsRegExp.PropertyLastIndex, lastIndex, true);

        var global = flags.Contains('g');
        var fullUnicode = flags.Contains('u') || flags.Contains('v');

        return _realm.Intrinsics.RegExpStringIteratorPrototype.Construct(matcher, s, global, fullUnicode);
    }

    internal static ulong AdvanceStringIndex(string s, ulong index, bool unicode)
    {
        if (!unicode || index + 1 >= (ulong) s.Length)
        {
            return index + 1;
        }

        var first = s[(int) index];
        if (first < 0xD800 || first > 0xDBFF)
        {
            return index + 1;
        }

        var second = s[(int) (index + 1)];
        if (second < 0xDC00 || second > 0xDFFF)
        {
            return index + 1;
        }

        return index + 2;
    }

    internal static JsValue RegExpExec(ObjectInstance r, string s) => RegExpExec(r, s, r.Engine.Realm);

    /// <summary>
    /// https://tc39.es/ecma262/#sec-regexpexec, run by a built-in of <paramref name="thisRealm"/>. That is the current
    /// realm only for an <c>exec</c> that is not callable, where RegExpBuiltinExec runs in the caller's realm; a callable
    /// <c>exec</c> runs in its own, which for the built-in one is <see cref="ExecRealm"/> and for any other is its
    /// function's.
    /// </summary>
    internal static JsValue RegExpExec(ObjectInstance r, string s, Realm thisRealm)
    {
        var ri = r as JsRegExp;
        var defaultExec = ri is not null && ri.HasDefaultRegExpExec;

        if (!defaultExec && r.Get(PropertyExec) is ICallable callable)
        {
            var result = callable.Call(r, s);
            if (!result.IsNull() && !result.IsObject())
            {
                Throw.TypeError(r.Engine.Realm, "Method RegExp.prototype.exec called on incompatible receiver");
            }

            return result;
        }

        if (ri is null)
        {
            Throw.TypeError(r.Engine.Realm, "Method RegExp.prototype.exec called on incompatible receiver");
        }

        // The built-in exec is called, as RegExpExec step 5 has it, so its realm is the current one.
        return RegExpBuiltinExec(ri, s, defaultExec ? ExecRealm(ri) : thisRealm);
    }

    /// <summary>
    /// Whether <c>RegExp.prototype.exec</c> is still this realm's built-in implementation, which is what
    /// lets <see cref="RegExpExec(ObjectInstance, string)"/> and the fast paths skip the <c>Get(R, "exec")</c> of
    /// <see href="https://tc39.es/ecma262/#sec-regexpexec">RegExpExec</see> step 1.
    /// <para>
    /// The check reads the own descriptor rather than performing an ordinary <c>[[Get]]</c>: a script may
    /// have replaced <c>exec</c> with an accessor, and a <c>[[Get]]</c> here would call that accessor an
    /// extra time — with <c>RegExp.prototype</c> itself as the receiver rather than the regexp being
    /// matched, which is observable and simply wrong.
    /// </para>
    /// <para>
    /// The answer is a comparison of two fields while nothing has changed: the descriptor found the last time
    /// is kept with the own-property version it was found at, so only a change to the prototype's own
    /// properties sends the call back to the lookup.
    /// </para>
    /// </summary>
    internal bool HasDefaultExec
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get
        {
            // While the own-property version still matches the one the descriptor was confirmed against, it is
            // still the descriptor exec resolves to: replacing it, turning it into an accessor and deleting it
            // all go through SetOwnProperty, SetProperty or RemoveOwnProperty, which move the version. What
            // none of them touch is the value inside it, since an assignment or a defineProperty with a value
            // updates the descriptor in place, so the value is compared on every call.
            var descriptor = _execDescriptor;
            if (descriptor is not null
                && _propertiesVersion == _execDescriptorVersion
                && ReferenceEquals(descriptor._value, _execFunction))
            {
                return true;
            }

            return HasDefaultExecSlow();
        }
    }

    // The own descriptor of exec, and the own-property version at which it was last seen holding the built-in
    // function. Left null until the first query, and never set for a descriptor that is not a plain data one.
    private PropertyDescriptor? _execDescriptor;
    private uint _execDescriptorVersion;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private bool HasDefaultExecSlow()
    {
        var descriptor = GetOwnProperty(PropertyExec);
        var isDefault = !descriptor.IsAccessorDescriptor()
                        && UnwrapJsValue(descriptor) is ClrFunction functionInstance
                        && functionInstance._func == _defaultExec;

        if (isDefault && (descriptor._flags & PropertyFlag.CustomJsValue) == PropertyFlag.None)
        {
            _execDescriptor = descriptor;
            _execDescriptorVersion = _propertiesVersion;
        }

        return isDefault;
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-regexpbuiltinexec
    /// </summary>
    /// <remarks>
    /// Internal rather than private because the specification of a host API can name it directly:
    /// <c>URLPattern</c>'s match algorithm runs <c>RegExpBuiltinExec</c> on each component's regular expression,
    /// deliberately not <c>RegExpExec</c>, so a script that replaced <c>RegExp.prototype.exec</c> cannot observe
    /// or alter a <c>URLPattern</c> match.
    /// </remarks>
    internal static JsValue RegExpBuiltinExec(JsRegExp R, string s) => RegExpBuiltinExec(R, s, R.Engine.Realm);

    /// <summary>
    /// https://tc39.es/ecma262/#sec-regexpbuiltinexec, with <paramref name="thisRealm"/> as the current realm.
    /// </summary>
    internal static JsValue RegExpBuiltinExec(JsRegExp R, string s, Realm thisRealm)
    {
        var length = (ulong) s.Length;
        var lastIndex = TypeConverter.ToLength(R.GetLastIndex());

        var global = R.Global;
        var sticky = R.Sticky;
        if (!global && !sticky)
        {
            lastIndex = 0;
        }

        // Stateful expressions and match indices need the full result handling below.
        if (!global && !sticky && !R.Indices
            && string.Equals(R.Source, JsRegExp.regExpForMatchingAllCharacters, StringComparison.Ordinal))
        {
            return CreateEmptyPatternResult(R, s, thisRealm);
        }

        // Every pattern written in script runs on the ECMAScript matcher; only a host-supplied Regex reaches .NET.
        if (!R.UsesDotNetEngine)
        {
            return CustomEngineBuiltinExec(R, R.Matcher!, s, lastIndex, global, sticky, thisRealm);
        }

        var matcher = R.HostRegex!;
        var fullUnicode = R.FullUnicode;
        var hasIndices = R.Indices;

        if (!global && !sticky && !fullUnicode && !hasIndices)
        {
            // we can the non-stateful fast path which is the common case
            var m = matcher.Match(s, (int) lastIndex);
            R.Engine.CheckAmortizedConstraintsAfterNativeStep();
            if (!m.Success)
            {
                return Null;
            }

            return CreateReturnValueArray(R, m, s, fullUnicode: false, hasIndices: false, thisRealm);
        }

        // the stateful version
        Match match;

        if (lastIndex > length)
        {
            R.SetLastIndex(JsNumber.PositiveZero);
            return Null;
        }

        var inputStart = GetInputStart(s, (int) lastIndex, fullUnicode);
        var startAt = inputStart;
        var iterations = 0;
        while (true)
        {
            if (++iterations % ConstraintCheckInterval == 0)
            {
                R.Engine.Constraints.Check();
            }

            match = R.HostRegex!.Match(s, startAt);
            R.Engine.CheckAmortizedConstraintsAfterNativeStep();

            // The conversion of Unicode regex patterns to .NET Regex has some flaws:
            // when the pattern may match empty strings, the adapted Regex will return empty string matches
            // in the middle of surrogate pairs. As a best effort solution, we remove these fake positive matches.
            // (See also: https://github.com/sebastienros/esprima-dotnet/pull/364#issuecomment-1606045259)

            if (match.Success
                && fullUnicode
                && match.Length == 0
                && 0 < match.Index && match.Index < s.Length
                && char.IsHighSurrogate(s[match.Index - 1]) && char.IsLowSurrogate(s[match.Index]))
            {
                startAt++;
                continue;
            }

            break;
        }

        var success = match.Success && (!sticky || match.Index == inputStart);
        if (!success)
        {
            R.SetLastIndex(JsNumber.PositiveZero);
            return Null;
        }

        var e = match.Index + match.Length;

        // NOTE: Even in Unicode mode, we don't need to translate indices as .NET regexes always return code unit indices.

        if (global || sticky)
        {
            R.SetLastIndex(e);
        }

        return CreateReturnValueArray(R, match, s, fullUnicode, hasIndices, thisRealm);
    }

    /// <summary>
    /// The result of <c>RegExpBuiltinExec</c> for the empty pattern <c>(?:)</c> on a regexp that is neither global nor
    /// sticky, which needs no matcher: it matches the empty string at index 0, with no captures and no named groups.
    /// That is the array <see cref="CreateReturnValueArrayFromCustom"/> builds for it - <c>index</c>, <c>input</c> and
    /// <c>groups</c> (an own <c>undefined</c>) in that order, then the legacy statics -
    /// https://tc39.es/ecma262/#sec-regexpbuiltinexec steps 20-36 - without the matcher call or the capture span array.
    /// </summary>
    private static JsArray CreateEmptyPatternResult(JsRegExp R, string s, Realm thisRealm)
    {
        var engine = R.Engine;
        var array = engine.Realm.Intrinsics.Array.ArrayCreate(1);
        DefineResultProperty(array, KeyIndex, JsNumber.PositiveZero);
        DefineResultProperty(array, KeyInput, s);
        DefineResultProperty(array, KeyGroups, Undefined);
        array.SetIndexValue(0, JsString.Empty, updateLength: false);

        LegacyStaticsTarget(R, thisRealm)?.SetLegacyMatch(s, 0, 0, groupCount: 1);
        return array;
    }

    /// <summary>
    /// RegExpBuiltinExec implementation for the custom regex engine.
    /// </summary>
    private static JsValue CustomEngineBuiltinExec(JsRegExp R, JintRegExpEngine customEngine, string s, ulong lastIndex, bool global, bool sticky, Realm thisRealm)
    {
        var hasIndices = R.Indices;
        var length = (ulong) s.Length;

        if (lastIndex > length)
        {
            if (global || sticky)
            {
                R.SetLastIndex(JsNumber.PositiveZero);
            }

            return Null;
        }

        var inputStart = GetInputStart(s, (int) lastIndex, R.FullUnicode);
        var groups = new RegexCapture[customEngine.CaptureCount];
        var success = TryMatchWithTimeout(R, customEngine, s, inputStart, groups)
                      && (!sticky || groups[0].Index == inputStart);

        if (!success)
        {
            if (global || sticky)
            {
                R.SetLastIndex(JsNumber.PositiveZero);
            }

            return Null;
        }

        var e = groups[0].Index + groups[0].Length;
        if (global || sticky)
        {
            R.SetLastIndex(e);
        }

        return CreateReturnValueArrayFromCustom(R, customEngine, groups, s, hasIndices, thisRealm);
    }

    /// <summary>
    /// Effective per-match timeout for a script regex: the value the pattern was compiled under,
    /// carried via <see cref="JsRegExp.ConversionOptions"/>, falling back to the engine's configured
    /// constraint where no conversion options were in force or where they chose no timeout — which is what
    /// a prepared script or module carries, having had no engine to resolve one against.
    /// </summary>
    private static TimeSpan GetCustomEngineTimeout(JsRegExp R) =>
        Engine.RegexConversionOptions.ResolveTimeout(R.ConversionOptions, R.Engine);

    /// <summary>
    /// Runs the matcher under the configured timeout, reporting only the match range, for the lanes that read the
    /// match position and nothing else: the matcher does no capture work and nothing is materialized. The deadline
    /// is enforced by elapsed-time checks inside the matcher rather than a thread-pool
    /// <see cref="System.Threading.CancellationTokenSource"/> timer, so the abort fires promptly even when the pool is saturated —
    /// mirroring how <see cref="Regex.Match(string,int)"/> enforces <see cref="Regex.MatchTimeout"/>. Throws
    /// <see cref="RegexMatchTimeoutException"/> when the timeout elapses.
    /// </summary>
    private static bool TryMatchRangeWithTimeout(JsRegExp R, JintRegExpEngine engine, string s, int startIndex, out int index, out int length, TimeSpan? resolvedTimeout = null)
    {
        // A loop resolves the timeout once and passes it; Options are frozen, so it cannot change between searches.
        var timeout = resolvedTimeout ?? GetCustomEngineTimeout(R);
        // Kept as an inline expression, not a call to MatcherTimeout: the JIT sets the inline budget of this method, and with it
        // whether CountRun, CompleteSimpleMatch and TryChargeFast are inlined into the search below, from the method's own IL
        // size (ten times it), and a few bytes less left four of them as calls on every match of a global search.
        TimeSpan? matcherTimeout = timeout.TotalMilliseconds <= 0 || timeout == Timeout.InfiniteTimeSpan ? null : timeout;
        bool found;
        try
        {
            found = engine.TryMatchRange(s, startIndex, matcherTimeout, out index, out length);
        }
        catch (OperationCanceledException)
        {
            throw new RegexMatchTimeoutException(s, R.Source ?? "", timeout);
        }
        catch (RegExpResourceException e)
        {
            // V8 throws a RangeError when its backtracking stack is exhausted.
            index = length = 0;
            Throw.RangeError(R.Engine.Realm, e.Message);
            return false;
        }

        R.Engine.CheckAmortizedConstraintsAfterNativeStep();
        return found;
    }

    /// <summary>
    /// Capture-writing counterpart of <see cref="TryMatchRangeWithTimeout"/>: group spans, no strings.
    /// </summary>
    private static bool TryMatchWithTimeout(JsRegExp R, JintRegExpEngine engine, string s, int startIndex, RegexCapture[] groups, TimeSpan? resolvedTimeout = null)
    {
        // A loop resolves the timeout once and passes it; Options are frozen, so it cannot change between searches.
        var timeout = resolvedTimeout ?? GetCustomEngineTimeout(R);
        var matcherTimeout = MatcherTimeout(timeout);
        bool found;
        try
        {
            found = engine.TryMatch(s, startIndex, matcherTimeout, groups);
        }
        catch (OperationCanceledException)
        {
            throw new RegexMatchTimeoutException(s, R.Source ?? "", timeout);
        }
        catch (RegExpResourceException e)
        {
            // V8 throws a RangeError when its backtracking stack is exhausted.
            Throw.RangeError(R.Engine.Realm, e.Message);
            return false;
        }

        R.Engine.CheckAmortizedConstraintsAfterNativeStep();
        return found;
    }

    /// <summary>
    /// Non-sticky search counterpart of <see cref="TryMatchWithTimeout"/>.
    /// </summary>
    private static bool TryFindWithTimeout(JsRegExp R, JintRegExpEngine engine, string s, int startIndex, RegexCapture[] groups, TimeSpan? resolvedTimeout = null)
    {
        // A loop resolves the timeout once and passes it; Options are frozen, so it cannot change between searches.
        var timeout = resolvedTimeout ?? GetCustomEngineTimeout(R);
        var matcherTimeout = MatcherTimeout(timeout);
        bool found;
        try
        {
            found = engine.TryFind(s, startIndex, matcherTimeout, groups);
        }
        catch (OperationCanceledException)
        {
            throw new RegexMatchTimeoutException(s, R.Source ?? "", timeout);
        }
        catch (RegExpResourceException e)
        {
            // V8 throws a RangeError when its backtracking stack is exhausted.
            Throw.RangeError(R.Engine.Realm, e.Message);
            return false;
        }

        R.Engine.CheckAmortizedConstraintsAfterNativeStep();
        return found;
    }

    /// <summary>
    /// IsMatch counterpart of <see cref="TryMatchRangeWithTimeout"/>.
    /// </summary>
    private static bool IsMatchWithTimeout(JsRegExp R, JintRegExpEngine engine, string s, int startIndex)
    {
        var timeout = GetCustomEngineTimeout(R);
        var matcherTimeout = MatcherTimeout(timeout);
        bool found;
        try
        {
            found = engine.IsMatch(s, startIndex, matcherTimeout);
        }
        catch (OperationCanceledException)
        {
            throw new RegexMatchTimeoutException(s, R.Source ?? "", timeout);
        }
        catch (RegExpResourceException e)
        {
            // V8 throws a RangeError when its backtracking stack is exhausted.
            Throw.RangeError(R.Engine.Realm, e.Message);
            return false;
        }

        R.Engine.CheckAmortizedConstraintsAfterNativeStep();
        return found;
    }

    /// <summary>
    /// The configured timeout as the matcher takes it: null for none. A non-positive interval (what
    /// <see cref="Regex.InfiniteMatchTimeout"/> and a normalized timeout use to say untimed) must not reach the
    /// matcher as a timeout, or the negative interval would put the deadline in the past and every match would report
    /// one at once. The matcher starts the interval at its first clock read, so a search that ends within its first
    /// stride of work reads no clock, and it enforces the interval inline rather than on a timer, so the abort fires
    /// promptly even when the thread pool is saturated.
    /// </summary>
    private static TimeSpan? MatcherTimeout(TimeSpan timeout) => timeout.Ticks <= 0 ? null : timeout;

    /// <summary>
    /// Adds <c>index</c>, <c>input</c>, <c>groups</c> or <c>indices</c> to the result array of a match, as
    /// <c>CreateDataPropertyOrThrow(A, name, value)</c> does in
    /// https://tc39.es/ecma262/#sec-regexpbuiltinexec steps 22-36 and
    /// https://tc39.es/ecma262/#sec-makematchindicesindexpairarray: a writable, enumerable, configurable data property.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <paramref name="array"/> was created a few lines earlier by the caller, so it is extensible, has never been
    /// handed to script and holds none of these names - the checks <see cref="ObjectInstance.DefineOwnProperty"/> runs
    /// can only answer "yes". Going through it cost two descriptors per property (the one
    /// <c>CreateDataProperty</c> builds to describe the define and the one it stores) plus the lookup that proves the
    /// name is absent; this stores the one descriptor that is kept. Do not use it for an array that has been seen by
    /// script, or in order to overwrite a name: it replaces whatever is there without asking.
    /// </para>
    /// <para>
    /// An array has no hidden-class shape to fall out of (<c>ShapeMode</c> belongs to <see cref="JsObject"/>), so the
    /// raw store costs a result array nothing the define did not: its named members live in the same property
    /// dictionary, as the same descriptors, in the same order, and <c>m.index</c> is read by the same lane as before.
    /// The change flag the array's own <c>[[DefineOwnProperty]]</c> raises for a named property is one nothing reads.
    /// </para>
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void DefineResultProperty(JsArray array, Key name, JsValue value)
    {
        array.SetProperty(name, new PropertyDescriptor(value, PropertyFlag.ConfigurableEnumerableWritable));
    }

    /// <summary>
    /// Build the JS result array from a custom engine match result.
    /// </summary>
    /// <summary>
    /// Steps 20-36 of https://tc39.es/ecma262/#sec-regexpbuiltinexec over the matcher's capture spans.
    /// </summary>
    private static JsArray CreateReturnValueArrayFromCustom(
        JsRegExp rei,
        JintRegExpEngine matcher,
        RegexCapture[] groups,
        string s,
        bool hasIndices,
        Realm thisRealm)
    {
        var engine = rei.Engine;
        var actualGroupCount = groups.Length;
        var array = engine.Realm.Intrinsics.Array.ArrayCreate((ulong) actualGroupCount);
        DefineResultProperty(array, KeyIndex, groups[0].Index);
        DefineResultProperty(array, KeyInput, s);

        ObjectInstance? jsGroups = null;
        List<string?>? groupNames = null;
        var indices = hasIndices ? new List<JsNumber[]?>(actualGroupCount) : null;

        var hasAnyGroupName = matcher.HasGroupNames;
        if (hasAnyGroupName || hasIndices)
        {
            // Pre-initialize the groups object, so every name is present (undefined when its group did not
            // participate) in the order the names first appear.
            for (var i = 1; i < actualGroupCount; i++)
            {
                var groupName = matcher.GetGroupName(i);
                if (groupName is not null)
                {
                    jsGroups ??= OrdinaryObjectCreate(engine, null);
                    if (!jsGroups.HasOwnProperty(groupName))
                    {
                        jsGroups.CreateDataPropertyOrThrow(groupName, Undefined);
                    }
                }

                if (hasIndices)
                {
                    groupNames ??= [];
                    groupNames.Add(groupName);
                }
            }
        }

        for (var i = 0; i < actualGroupCount; i++)
        {
            var capture = groups[i];
            // A slice of the subject rather than a copy, as the .NET lane does: a match spanning most of a large
            // subject would otherwise copy the subject on every exec.
            JsValue capturedValue = capture.Participated ? JsString.CreateSliced(s, capture.Index, capture.Length) : Undefined;

            if (hasIndices)
            {
                indices!.Add(capture.Participated
                    ? [JsNumber.Create(capture.Index), JsNumber.Create(capture.Index + capture.Length)]
                    : null);
            }

            if (i > 0 && capture.Participated && matcher.GetGroupName(i) is { } name)
            {
                jsGroups!.CreateDataPropertyOrThrow(name, capturedValue);
            }

            array.SetIndexValue((uint) i, capturedValue, updateLength: false);
        }

        DefineResultProperty(array, KeyGroups, jsGroups ?? Undefined);

        if (hasIndices)
        {
            var indicesArray = MakeMatchIndicesIndexPairArray(engine, s, indices!, groupNames, hasAnyGroupName);
            DefineResultProperty(array, KeyIndices, indicesArray);
        }

        RecordLegacyCaptures(rei, thisRealm, s, groups);
        return array;
    }

    /// <summary>
    /// The legacy RegExp static properties (RegExp Legacy Features proposal, not Annex B) after a successful match of
    /// <paramref name="r"/> with <paramref name="thisRealm"/> as the current realm: <paramref name="groups"/>[0] is the match,
    /// the rest its captures.
    /// </summary>
    private static void RecordLegacyCaptures(JsRegExp r, Realm thisRealm, string s, RegexCapture[] groups)
    {
        var constructor = LegacyStaticsTarget(r, thisRealm);
        if (constructor is null)
        {
            return;
        }

        var groupCount = groups.Length;
        // Only the spans are recorded: every value, lastMatch/leftContext/rightContext and $1-$9 alike, is cut out of
        // the subject by the read that wants it.
        constructor.SetLegacyMatch(s, groups[0].Index, groups[0].Length, groupCount);
        for (var group = 1; group < groupCount && group <= 9; group++)
        {
            var capture = groups[group];
            constructor.SetLegacyParen(group - 1, capture.Participated ? capture.Index : -1, capture.Length);
        }

        if (groupCount > 10)
        {
            // lastParen is the last capture, which is not among the nine whose spans were just kept.
            var last = groups[groupCount - 1];
            constructor.SetLegacyLastCapture(last.Participated ? last.Index : -1, last.Length);
        }
    }

    private static JsArray CreateReturnValueArray(
        JsRegExp rei,
        Match match,
        string s,
        bool fullUnicode,
        bool hasIndices,
        Realm thisRealm)
    {
        var engine = rei.Engine;
        var actualGroupCount = GetActualRegexGroupCount(rei, match);
        var array = engine.Realm.Intrinsics.Array.ArrayCreate((ulong) actualGroupCount);
        DefineResultProperty(array, KeyIndex, match.Index);
        DefineResultProperty(array, KeyInput, s);

        ObjectInstance? groups = null;
        List<string?>? groupNames = null;
        var indices = hasIndices ? new List<JsNumber[]?>(actualGroupCount) : null;

        // Pre-initialize groups object with all unique names in source order.
        // This ensures correct property ordering and that duplicate names don't
        // overwrite a successful capture with undefined from a non-participating group.
        var hasAnyGroupName = false;
        for (uint i = 1; i < actualGroupCount; i++)
        {
            var groupName = GetRegexGroupName(rei, (int) i);
            if (!string.IsNullOrWhiteSpace(groupName))
            {
                hasAnyGroupName = true;
                groups ??= OrdinaryObjectCreate(engine, null);
                if (!groups.HasOwnProperty(groupName))
                {
                    groups.CreateDataPropertyOrThrow(groupName, Undefined);
                }
            }

            if (hasIndices)
            {
                groupNames ??= [];
                groupNames.Add(groupName);
            }
        }

        for (uint i = 0; i < actualGroupCount; i++)
        {
            var capture = match.Groups[(int) i];
            var capturedValue = Undefined;
            if (capture?.Success == true)
            {
                // Capture.Value would copy the captured span out of the subject. CreateSliced lets
                // its retention policy decide: a capture covering most of a large subject becomes a
                // zero-copy view, while short captures still copy so they cannot pin the subject.
                capturedValue = JsString.CreateSliced(s, capture.Index, capture.Length);
            }

            if (hasIndices)
            {
                if (capture?.Success == true)
                {
                    indices!.Add([JsNumber.Create(capture.Index), JsNumber.Create(capture.Index + capture.Length)]);
                }
                else
                {
                    indices!.Add(null);
                }
            }

            if (i > 0)
            {
                var groupName = GetRegexGroupName(rei, (int) i);
                if (!string.IsNullOrWhiteSpace(groupName) && capture?.Success == true)
                {
                    groups!.CreateDataPropertyOrThrow(groupName, capturedValue);
                }
            }

            array.SetIndexValue(i, capturedValue, updateLength: false);
        }

        DefineResultProperty(array, KeyGroups, groups ?? Undefined);

        if (hasIndices)
        {
            var indicesArray = MakeMatchIndicesIndexPairArray(engine, s, indices!, groupNames, hasAnyGroupName);
            DefineResultProperty(array, KeyIndices, indicesArray);
        }

        // Update the legacy RegExp static properties (RegExp Legacy Features proposal, not Annex B)
        RecordLegacyMatch(rei, thisRealm, match, s, actualGroupCount);

        return array;
    }

    /// <summary>
    /// Updates the RegExp legacy static properties after a successful match. These come from the TC39
    /// "RegExp Legacy Features" proposal (https://github.com/tc39/proposal-regexp-legacy-features),
    /// not from ECMA-262 Annex B.
    /// </summary>
    private static void RecordLegacyMatch(JsRegExp r, Realm thisRealm, Match match, string s, int actualGroupCount)
    {
        var constructor = LegacyStaticsTarget(r, thisRealm);
        if (constructor is null)
        {
            return;
        }

        constructor.SetLegacyMatch(s, match.Index, match.Length, actualGroupCount);

        // $1-$9: the spans only, cut out of the subject when read.
        for (var group = 1; group < actualGroupCount && group <= 9; group++)
        {
            var capture = match.Groups[group];
            constructor.SetLegacyParen(group - 1, capture.Success ? capture.Index : -1, capture.Length);
        }

        if (actualGroupCount > 10)
        {
            // lastParen is the last capture, which is not among the nine whose spans were just kept.
            var last = match.Groups[actualGroupCount - 1];
            constructor.SetLegacyLastCapture(last.Success ? last.Index : -1, last.Length);
        }
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-makematchindicesindexpairarray
    /// </summary>
    private static JsArray MakeMatchIndicesIndexPairArray(
        Engine engine,
        string s,
        List<JsNumber[]?> indices,
        List<string?>? groupNames,
        bool hasGroups)
    {
        var n = indices.Count;
        var a = engine.Realm.Intrinsics.Array.Construct((uint) n);
        ObjectInstance? groups = null;
        if (hasGroups)
        {
            groups = OrdinaryObjectCreate(engine, null);

            // Pre-initialize all unique group names with undefined for correct property ordering
            foreach (var name in groupNames!)
            {
                if (!string.IsNullOrWhiteSpace(name) && !groups.HasOwnProperty(name))
                {
                    groups.CreateDataPropertyOrThrow(name, Undefined);
                }
            }
        }

        DefineResultProperty(a, KeyGroups, groups ?? Undefined);
        for (var i = 0; i < n; ++i)
        {
            var matchIndices = indices[i];

            var matchIndexPair = matchIndices is not null
                ? GetMatchIndexPair(engine, s, matchIndices)
                : Undefined;

            a.Push(matchIndexPair);
            if (i > 0 && !string.IsNullOrWhiteSpace(groupNames?[i - 1]))
            {
                // For duplicate group names, only update if this group actually matched
                if (matchIndices is not null)
                {
                    groups!.CreateDataPropertyOrThrow(groupNames![i - 1], matchIndexPair);
                }
            }
        }
        return a;
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-getmatchindexpair
    /// </summary>
    private static JsValue GetMatchIndexPair(Engine engine, string s, JsNumber[] match)
    {
        return engine.Realm.Intrinsics.Array.CreateArrayFromList(match);
    }

    // The helpers below describe a host-supplied Regex (the only kind that reaches the .NET lanes), whose groups
    // are described by the Regex itself.
    private static int GetActualRegexGroupCount(JsRegExp rei, Match match) => match.Groups.Count;

    /// <summary>
    /// The group count of a .NET-engine regex, without needing a <see cref="Match"/> to ask. A result
    /// of 1 means group 0 (the whole match) only, i.e. the pattern has no capture groups.
    /// </summary>
    private static int GetRegexGroupCount(JsRegExp rei) => rei.HostRegex!.GetGroupNumbers().Length;

    private static string? GetRegexGroupName(JsRegExp rei, int index)
    {
        if (index == 0)
        {
            return null;
        }

        var regex = rei.HostRegex!;
        var groupNameFromNumber = regex.GroupNameFromNumber(index);
        if (string.Equals(groupNameFromNumber, index.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal))
        {
            // regex defaults to index as group name when it's not a named group
            return null;
        }

        return groupNameFromNumber;
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-regexp.prototype.compile
    /// B.2.5.1
    /// </summary>
    [JsFunction]
    private JsValue Compile(JsValue thisObject, JsValue pattern, JsValue flags)
    {
        // 1. Let O be the this value.
        // 2. Perform ? RequireInternalSlot(O, [[RegExpMatcher]]).
        var r = thisObject as JsRegExp;
        if (r is null)
        {
            Throw.TypeError(_realm, "Method RegExp.prototype.compile called on incompatible receiver");
            return default!;
        }

        // 3. The RegExp Legacy Features proposal (https://github.com/tc39/proposal-regexp-legacy-features, the changes to
        // RegExp.prototype.compile): if the current realm is not O.[[Realm]], or O.[[LegacyFeaturesEnabled]] is false,
        // throw a TypeError. That rejects an instance a subclass allocated and an instance of another realm, by the two
        // slots RegExpAlloc set rather than by what its prototype happens to be now.
        if (!ReferenceEquals(r.LegacyConstructor._realm, _realm) || !r.LegacyFeaturesEnabled)
        {
            Throw.TypeError(_realm, "RegExp.prototype.compile cannot be used on RegExp subclass or cross-realm instances");
            return default!;
        }

        JsValue p;
        JsValue f;
        if (pattern is JsRegExp regExpPattern)
        {
            if (!flags.IsUndefined())
            {
                Throw.TypeError(_realm, "Cannot supply flags when constructing one RegExp from another");
            }
            p = regExpPattern.Source;
            f = regExpPattern.Flags;
        }
        else
        {
            p = pattern;
            f = flags;
        }

        // RegExpInitialize updates source/flags first, then sets lastIndex = 0.
        // For compile, we use Set(O, "lastIndex", +0𝔽, true) which throws TypeError
        // if lastIndex is non-writable (source/flags are already updated at that point).
        return _constructor.RegExpInitialize(r, p, f, throwOnLastIndex: true);
    }

    // Not [JsFunction] — registered manually in AddRegExpAccessors so HasDefaultExec's
    // ClrFunction-identity check (RegExpPrototype.cs HasDefaultExec) keeps working.
    private JsValue Exec(JsValue thisObject, JsCallArguments arguments)
    {
        var r = thisObject as JsRegExp;
        if (r is null)
        {
            Throw.TypeError(_engine.Realm, "Method RegExp.prototype.exec called on incompatible receiver");
        }

        var s = TypeConverter.ToString(arguments.At(0));
        return RegExpBuiltinExec(r, s, _realm);
    }
}
