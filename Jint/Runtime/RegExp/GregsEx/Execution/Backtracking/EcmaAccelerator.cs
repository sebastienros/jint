#nullable enable
// Jint: the StringSearchValues alias is file-local here (see Polyfills/StringSearchValues.cs).
#if NET9_0_OR_GREATER
using StringSearchValues = System.Buffers.SearchValues<string>;
#else
using StringSearchValues = Jint.Runtime.RegExp.GregsEx.StringSearchValuesFallback;
#endif
using System.Threading;
using System.Buffers;
using System.Numerics;
using System.Runtime.CompilerServices;
using Jint.Runtime.RegExp.GregsEx.Contracts;
using Jint.Runtime.RegExp.GregsEx.Contracts.EcmaScript;
using Jint.Runtime.RegExp.GregsEx.Text;
using ExecutionState = Jint.Runtime.RegExp.GregsEx.Contracts.RunState;
#if NET8_0_OR_GREATER
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.Arm;
using System.Runtime.Intrinsics.X86;
#endif

namespace Jint.Runtime.RegExp.GregsEx.Execution.Backtracking;

internal sealed class EcmaFastSet
{
    internal readonly EcmaSetSlice Slice;
    internal readonly ulong AsciiLow;
    internal readonly ulong AsciiHigh;
    internal readonly ulong[]? BmpBits;
    internal readonly bool BmpBitsIsExact;
    internal readonly SearchValues<char>? SearchValues;
    internal readonly bool IsNegatedSearchValues;
    // For a Unicode-aware class holding every surrogate and astral code point (/./u, /[^"]/u), the BMP code
    // units that end a run of it. Such a class matches a pair or a lone surrogate alike, so a run is a span of code
    // units up to the first of these, and is measured vectorized where the inexact bitmap scanned unit by unit.
    internal readonly SearchValues<char>? UnicodeRunStops;
    // Whether the units that end a run (the negated SearchValues, or UnicodeRunStops) are exactly the line
    // terminators, as for /./ and /./u: see IndexOfLineTerminator.
    internal readonly bool StopsAtLineTerminatorsOnly;
    internal readonly bool IgnoreCase;
    private readonly EcmaInterval[] _intervals;

    internal EcmaFastSet(EcmaProgram program, EcmaSetSlice slice, EcmaScriptFlags effectiveFlags, EcmaCaseTables caseTables)
    {
        Slice = slice;
        var ignoreCase = IgnoreCase = (effectiveFlags & EcmaScriptFlags.IgnoreCase) != 0;
        var unicodeAware = program.Profile.IsUnicodeAware;
        var intervals = program.Intervals.Slice(slice.IntervalOffset, slice.IntervalCount);
        _intervals = intervals.ToArray();

        // Under legacy i (no u/v) every UTF-16 unit is matched alone and Canonicalize maps BMP to BMP, so the folded
        // membership of each unit is exact too: the intervals, corrected at the few units that have a case mapping.
        // Without a bitmap an i-flag class took the slow path per character and lost every accelerated plan.
        var foldedBmp = ignoreCase && !unicodeAware;
        var hasBmp = (!ignoreCase || foldedBmp) && slice.StringCount == 0;
        ulong low = 0, high = 0;
        // A bitmap's first two words are the ASCII membership, folded or not; only u/v with i folds here.
        if (slice.StringCount == 0 && !hasBmp)
        {
            for (var c = 0; c < 128; c++)
            {
                var folded = ignoreCase ? Fold(c, unicodeAware, ignoreCase, caseTables) : c;
                if (ContainsInterval(intervals, folded))
                {
                    if (c < 64)
                    {
                        low |= 1UL << c;
                    }
                    else
                    {
                        high |= 1UL << (c - 64);
                    }
                }
            }
        }
        AsciiLow = low;
        AsciiHigh = high;

        if (hasBmp && IsAsciiOnly(intervals))
        {
            // Every member is ASCII (legacy folding never maps a non-ASCII unit to an ASCII one, so i adds none): the
            // bitmap is two words, and identical classes share one bitmap and one SearchValues instead of allocating
            // 8 KiB and a SearchValues per Set node on every compile.
            for (var c = 0; c < 128; c++)
            {
                if (ContainsInterval(intervals, ignoreCase ? Fold(c, unicodeAware, ignoreCase, caseTables) : c))
                {
                    if (c < 64)
                    {
                        low |= 1UL << c;
                    }
                    else
                    {
                        high |= 1UL << (c - 64);
                    }
                }
            }

            var shared = SharedAsciiSet(low, high);
            BmpBits = shared.Bits;
            AsciiLow = low;
            AsciiHigh = high;
            BmpBitsIsExact = true;
            SearchValues = shared.Values;
            return;
        }

        if (hasBmp && SharedBmpSets.TryGetValue(new(_intervals, unicodeAware, foldedBmp ? caseTables : null), out var sharedBmp))
        {
            BmpBits = sharedBmp.Bits;
            AsciiLow = sharedBmp.Bits[0];
            AsciiHigh = sharedBmp.Bits[1];
            BmpBitsIsExact = sharedBmp.Exact;
            SearchValues = sharedBmp.Values;
            IsNegatedSearchValues = sharedBmp.Negated;
            UnicodeRunStops = sharedBmp.RunStops;
            StopsAtLineTerminatorsOnly = sharedBmp.StopsAtLineTerminatorsOnly;
            return;
        }

        if (hasBmp)
        {
            var bmp = new ulong[1024];
            var hasSurrogateOrAstral = false;
            var totalBmp = 0;
            foreach (var iv in intervals)
            {
                if (iv.Last >= 0xD800)
                {
                    hasSurrogateOrAstral = true;
                }

                var first = iv.First;
                if (first > 0xFFFF)
                {
                    continue;
                }

                var last = Math.Min(iv.Last, 0xFFFF);
                totalBmp += last - first + 1;
                SetBitRange(bmp, first, last);
            }
            if (foldedBmp)
            {
                // A unit with a mapping is a member exactly when its target is. Only the mappings whose source or
                // target lies in the class can change a bit: clear the sources inside it, then set the sources whose
                // target is inside it. Testing each of the ~1,400 mappings cost more than the rest of the set.
                var bySource = caseTables.LegacyUppercase;
                var byTarget = GetLegacyByTarget(caseTables);
                foreach (var iv in intervals)
                {
                    for (var m = FirstAtOrAfter(bySource, iv.First, byTarget: false); m < bySource.Length && bySource[m].Source <= iv.Last; m++)
                    {
                        var source = bySource[m].Source;
                        if (source <= 0xFFFF)
                        {
                            bmp[source >> 6] &= ~(1UL << (source & 63));
                        }
                    }
                }

                foreach (var iv in intervals)
                {
                    for (var m = FirstAtOrAfter(byTarget, iv.First, byTarget: true); m < byTarget.Length && byTarget[m].Target <= iv.Last; m++)
                    {
                        var source = byTarget[m].Source;
                        if (source <= 0xFFFF)
                        {
                            bmp[source >> 6] |= 1UL << (source & 63);
                        }
                    }
                }

                totalBmp = 0;
                foreach (var word in bmp)
                {
                    totalBmp += BitOperations.PopCount(word);
                }
            }

            if (unicodeAware)
            {
                // Clear surrogate range 0xD800..0xDFFF (words 864..895) so a 1-bit in BmpBits
                // guarantees a non-surrogate BMP scalar of UTF-16 width 1.
                Array.Clear(bmp, 0xD800 >> 6, (0xE000 - 0xD800) >> 6);
            }
            BmpBits = bmp;
            AsciiLow = bmp[0];
            AsciiHigh = bmp[1];
            BmpBitsIsExact = !unicodeAware || !hasSurrogateOrAstral;

            if (unicodeAware && hasSurrogateOrAstral)
            {
                var coversAstral = false;
                foreach (var iv in intervals)
                {
                    if (iv.First <= 0xD800 && iv.Last >= 0x10FFFF)
                    {
                        coversAstral = true;
                    }
                }

                var stops = new List<char>();
                for (var w = 0; coversAstral && w < 0xD800 >> 6 && stops.Count <= 512; w++)
                {
                    for (var missing = ~bmp[w]; missing != 0 && stops.Count <= 512; missing &= missing - 1)
                    {
                        stops.Add((char)((w << 6) + BitOperations.TrailingZeroCount(missing)));
                    }
                }

                if (coversAstral && stops.Count is >= 1 and <= 512)
                {
                    StopsAtLineTerminatorsOnly = AreLineTerminators(stops.ToArray());
                    UnicodeRunStops = System.Buffers.SearchValues.Create(stops.ToArray());
                }
            }

            if (BmpBitsIsExact)
            {
                if (foldedBmp)
                {
                    // The intervals are not the membership here; take the members from the bitmap.
                    if (totalBmp is >= 1 and <= 512 || (65536 - totalBmp) is >= 1 and <= 512)
                    {
                        var negated = totalBmp > 512;
                        var chars = new char[negated ? 65536 - totalBmp : totalBmp];
                        // Walk the set bits of the 1,024 words: testing all 65,536 units one by one was most of the
                        // cost of compiling an i-flag pattern.
                        var idx = 0;
                        for (var w = 0; w < bmp.Length; w++)
                        {
                            for (var bits = negated ? ~bmp[w] : bmp[w]; bits != 0; bits &= bits - 1)
                            {
                                chars[idx++] = (char)((w << 6) + BitOperations.TrailingZeroCount(bits));
                            }
                        }

                        SearchValues = System.Buffers.SearchValues.Create(chars);
                        IsNegatedSearchValues = negated;
                    }
                }
                else if (totalBmp is >= 1 and <= 512)
                {
                    var chars = new char[totalBmp];
                    var idx = 0;
                    foreach (var iv in intervals)
                    {
                        if (iv.First > 0xFFFF)
                        {
                            continue;
                        }

                        var last = Math.Min(iv.Last, 0xFFFF);
                        for (var c = iv.First; c <= last; c++)
                        {
                            chars[idx++] = (char)c;
                        }
                    }
                    SearchValues = System.Buffers.SearchValues.Create(chars);
                    IsNegatedSearchValues = false;
                }
                else if ((65536 - totalBmp) is >= 1 and <= 512)
                {
                    var excludedCount = 65536 - totalBmp;
                    var excluded = new char[excludedCount];
                    var idx = 0;
                    var prev = 0;
                    foreach (var iv in intervals)
                    {
                        var first = Math.Min(iv.First, 0x10000);
                        for (var c = prev; c < first; c++)
                        {
                            excluded[idx++] = (char)c;
                        }

                        if (iv.Last >= 0xFFFF)
                        { prev = 0x10000; break; }
                        prev = iv.Last + 1;
                    }
                    for (var c = prev; c <= 0xFFFF; c++)
                    {
                        excluded[idx++] = (char)c;
                    }

                    StopsAtLineTerminatorsOnly = AreLineTerminators(excluded);
                    SearchValues = System.Buffers.SearchValues.Create(excluded);
                    IsNegatedSearchValues = true;
                }
            }

            if (SharedBmpSets.Count < MaxSharedBmpSets)
            {
                SharedBmpSets.TryAdd(new(_intervals, unicodeAware, foldedBmp ? caseTables : null),
                    new(bmp, BmpBitsIsExact, SearchValues, IsNegatedSearchValues, UnicodeRunStops, StopsAtLineTerminatorsOnly));
            }
        }
    }

    // Classes with non-ASCII members ([^"\\], ., \s) recur across patterns, and each built an 8 KiB bitmap and often a
    // SearchValues per compile. Keyed by the exact intervals, the Unicode mode (which clears the surrogates) and, for a
    // class folded under legacy i, the case tables it was folded with; bounded like SharedAsciiSets, and never written
    // after construction.
    private const int MaxSharedBmpSets = 1024;
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<IntervalsKey, BmpSet> SharedBmpSets = new();

    private sealed record BmpSet(ulong[] Bits, bool Exact, SearchValues<char>? Values, bool Negated,
        SearchValues<char>? RunStops, bool StopsAtLineTerminatorsOnly);

    private readonly struct IntervalsKey(EcmaInterval[] intervals, bool unicodeAware, EcmaCaseTables? foldedWith) : IEquatable<IntervalsKey>
    {
        private readonly EcmaInterval[] _intervals = intervals;
        private readonly bool _unicodeAware = unicodeAware;
        private readonly EcmaCaseTables? _foldedWith = foldedWith;

        public bool Equals(IntervalsKey other)
            => _unicodeAware == other._unicodeAware && ReferenceEquals(_foldedWith, other._foldedWith) &&
                _intervals.AsSpan().SequenceEqual(other._intervals);

        public override bool Equals(object? obj) => obj is IntervalsKey other && Equals(other);

        public override int GetHashCode()
        {
            var hash = _unicodeAware ? 1 : 0;
            foreach (var iv in _intervals)
            {
                hash = unchecked(hash * 31 + iv.First) * 31 + iv.Last;
            }

            return hash;
        }
    }

    private static bool IsAsciiOnly(ReadOnlySpan<EcmaInterval> intervals)
    {
        foreach (var iv in intervals)
        {
            if (iv.Last >= 128)
            {
                return false;
            }
        }

        return true;
    }

    private sealed record AsciiSet(ulong[] Bits, SearchValues<char>? Values);

    // Bounded, so a script compiling ever-new ASCII classes cannot grow it without limit; a class past the bound gets
    // its own instance. Shared instances are never written after construction.
    private const int MaxSharedAsciiSets = 4096;
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<(ulong, ulong), AsciiSet> SharedAsciiSets = new();

    private static AsciiSet SharedAsciiSet(ulong low, ulong high)
    {
        if (SharedAsciiSets.TryGetValue((low, high), out var shared))
        {
            return shared;
        }

        var bits = new ulong[1024];
        bits[0] = low;
        bits[1] = high;
        var count = BitOperations.PopCount(low) + BitOperations.PopCount(high);
        SearchValues<char>? values = null;
        if (count > 0)
        {
            var chars = new char[count];
            var idx = 0;
            for (var w = 0; w < 2; w++)
            {
                for (var word = w == 0 ? low : high; word != 0; word &= word - 1)
                {
                    chars[idx++] = (char) ((w << 6) + BitOperations.TrailingZeroCount(word));
                }
            }

            values = System.Buffers.SearchValues.Create(chars);
        }

        shared = new AsciiSet(bits, values);
        return SharedAsciiSets.Count < MaxSharedAsciiSets ? SharedAsciiSets.GetOrAdd((low, high), shared) : shared;
    }

    private static bool AreLineTerminators(ReadOnlySpan<char> chars)
        => chars.Length == 4 && chars.Contains('\n') && chars.Contains('\r') && chars.Contains('\u2028') && chars.Contains('\u2029');

    // The first line terminator. Every one of them is outside 0x0E..0x2027, and an IndexOfAnyExceptInRange for that
    // range runs as fast as IndexOf(char) - twice the speed of a four-value IndexOfAny - so it finds the candidates
    // and each is checked; a span with many units outside the range (tabs, CJK) falls back to the exact search.
    // On x64 the BCL packs two vectors of units into one of bytes only when both bounds are in 1..254, so the search
    // starts over 0x0E..0xFE there, twice the units per vector (/a.*a/ over 64 KiB of letters: the .* run took twice
    // IndexOf('\n'), which .NET Regex scans it with); the first unit from 0xFF to 0x2027 widens it to 0x0E..0x2027.
    // Arm64 has no packed search, and starts wide.
    internal static int IndexOfLineTerminator(ReadOnlySpan<char> span, SearchValues<char> lineTerminators)
    {
#if NET8_0_OR_GREATER
        var offset = 0;
        var high = System.Runtime.Intrinsics.X86.Sse2.IsSupported ? '\u00fe' : '\u2027';
        for (var falseHits = 0; falseHits < 8;)
        {
            var rel = span.Slice(offset).IndexOfAnyExceptInRange('\u000E', high);
            if (rel < 0)
            {
                return -1;
            }

            var index = offset + rel;
            var unit = span[index];
            if (unit is '\n' or '\r' or '\u2028' or '\u2029')
            {
                return index;
            }

            offset = index + 1;
            if (unit > high && unit < '\u2028')
            {
                high = '\u2027';
            }
            else
            {
                falseHits++;
            }
        }

        var tail = span.Slice(offset).IndexOfAny(lineTerminators);
        return tail < 0 ? -1 : offset + tail;
#else
        return span.IndexOfAny(lineTerminators);
#endif
    }

    internal static void SetBitRange(ulong[] bits, int first, int last)
    {
        var startWord = first >> 6;
        var endWord = last >> 6;
        var startMask = ulong.MaxValue << (first & 63);
        var endMask = ulong.MaxValue >> (63 - (last & 63));
        if (startWord == endWord)
        {
            bits[startWord] |= startMask & endMask;
            return;
        }
        bits[startWord] |= startMask;
        for (var w = startWord + 1; w < endWord; w++)
        {
            bits[w] = ulong.MaxValue;
        }

        bits[endWord] |= endMask;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool MatchesSingleChar(char c)
    {
        if (c < 128)
        {
            return ((c < 64 ? AsciiLow : AsciiHigh) & (1UL << (c & 63))) != 0;
        }

        var bmp = BmpBits;
        return bmp is not null && (bmp[c >> 6] & (1UL << (c & 63))) != 0;
    }

    internal bool IsSubsetOf(EcmaFastSet other)
    {
        if (!BmpBitsIsExact || !other.BmpBitsIsExact || BmpBits is null || other.BmpBits is null)
        {
            return false;
        }

        var a = BmpBits;
        var b = other.BmpBits;
        for (var i = 0; i < 1024; i++)
        {
            if ((a[i] & ~b[i]) != 0)
            {
                return false;
            }
        }
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal int FindFirst(ReadOnlySpan<char> span, EcmaProgram program)
    {
        if (SearchValues is { } sv)
        {
            return IsNegatedSearchValues ? span.IndexOfAnyExcept(sv) : span.IndexOfAny(sv);
        }

        var bmp = BmpBits;
        if (bmp is not null)
        {
            if (BmpBitsIsExact)
            {
                for (var i = 0; i < span.Length; i++)
                {
                    var c = span[i];
                    if ((bmp[c >> 6] & (1UL << (c & 63))) != 0)
                    {
                        return i;
                    }
                }
                return -1;
            }
            for (var i = 0; i < span.Length; i++)
            {
                var c = span[i];
                if ((bmp[c >> 6] & (1UL << (c & 63))) != 0)
                {
                    return i;
                }

                if (c >= 0xD800 && c <= 0xDFFF && TryMatchSurrogateAt(span, ref i))
                {
                    return i;
                }
            }
            return -1;
        }
        return -1;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private bool TryMatchSurrogateAt(ReadOnlySpan<char> span, ref int i)
    {
        var c = span[i];
        int cp = c;
        var next = i + 1;
        if (char.IsHighSurrogate(c) && next < span.Length && char.IsLowSurrogate(span[next]))
        {
            cp = char.ConvertToUtf32(c, span[next]);
            if (ContainsInterval(_intervals, cp))
            {
                return true;
            }

            i = next;
            return false;
        }
        return ContainsInterval(_intervals, cp);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal int CountRun(ReadOnlySpan<char> span, int maxCount, EcmaProgram program, out int unitLength)
    {
        if (SearchValues is { } sv)
        {
            var limit = maxCount >= 0 && maxCount < span.Length ? maxCount : span.Length;
            if (limit == 0)
            {
                unitLength = 0;
                return 0;
            }

            if (!StopsAtLineTerminatorsOnly)
            {
                // Short runs (0..3 units: \s*, \d+, short tokens) avoid the virtual SearchValues call.
                var i = 0;
                var fastLimit = limit < 4 ? limit : 4;
                while (i < fastLimit && MatchesSingleChar(span[i]))
                {
                    i++;
                }

                if (i < 4 || i == limit)
                {
                    unitLength = i;
                    return i;
                }

                var tail = span.Slice(i, limit - i);
                var tailStop = !IsNegatedSearchValues ? tail.IndexOfAnyExcept(sv) : tail.IndexOfAny(sv);
                unitLength = tailStop < 0 ? limit : i + tailStop;
                return unitLength;
            }

            var slice = span.Slice(0, limit);
            var stop = IndexOfLineTerminator(slice, sv);
            unitLength = stop < 0 ? limit : stop;
            return unitLength;
        }
        var bmp = BmpBits!;
        if (BmpBitsIsExact)
        {
            var limit = maxCount >= 0 && maxCount < span.Length ? maxCount : span.Length;
            var i = 0;
            for (; i < limit; i++)
            {
                var c = span[i];
                if ((bmp[c >> 6] & (1UL << (c & 63))) == 0)
                {
                    break;
                }
            }
            unitLength = i;
            return i;
        }
        else if (maxCount < 0)
        {
            var i = 0;
            var count = 0;
            while (i < span.Length)
            {
                var c = span[i];
                if ((bmp[c >> 6] & (1UL << (c & 63))) != 0)
                {
                    i++;
                    count++;
                    continue;
                }
                if (c < 0xD800 || c > 0xDFFF || !TryStepSurrogateRun(span, ref i))
                {
                    break;
                }

                count++;
            }
            unitLength = i;
            return count;
        }
        else
        {
            var i = 0;
            var count = 0;
            while (i < span.Length && count < maxCount)
            {
                var c = span[i];
                if ((bmp[c >> 6] & (1UL << (c & 63))) != 0)
                {
                    i++;
                    count++;
                    continue;
                }
                if (c < 0xD800 || c > 0xDFFF || !TryStepSurrogateRun(span, ref i))
                {
                    break;
                }

                count++;
            }
            unitLength = i;
            return count;
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private bool TryStepSurrogateRun(ReadOnlySpan<char> span, ref int i)
    {
        var c = span[i];
        int cp = c;
        var step = 1;
        if (char.IsHighSurrogate(c) && i + 1 < span.Length && char.IsLowSurrogate(span[i + 1]))
        {
            cp = char.ConvertToUtf32(c, span[i + 1]);
            step = 2;
        }
        if (!ContainsInterval(_intervals, cp))
        {
            return false;
        }

        i += step;
        return true;
    }

    internal static bool ContainsInterval(ReadOnlySpan<EcmaInterval> intervals, int value)
    {
        int lo = 0, hi = intervals.Length - 1;
        while (lo <= hi)
        {
            var mid = (lo + hi) >> 1;
            var cur = intervals[mid];
            if (value < cur.First)
            {
                hi = mid - 1;
            }
            else if (value > cur.Last)
            {
                lo = mid + 1;
            }
            else
            {
                return true;
            }
        }
        return false;
    }

    // The legacy mappings ordered by target, per case-table instance (the tables are per Unicode version).
    private static readonly ConditionalWeakTable<EcmaCaseTables, EcmaCaseMapping[]> LegacyByTarget = new();

    private static EcmaCaseMapping[] GetLegacyByTarget(EcmaCaseTables caseTables)
        => LegacyByTarget.GetValue(caseTables, static tables =>
        {
            var sorted = tables.LegacyUppercase.ToArray();
            Array.Sort(sorted, static (a, b) => a.Target != b.Target ? a.Target.CompareTo(b.Target) : a.Source.CompareTo(b.Source));
            return sorted;
        });

    // The first mapping whose source (or target) is at least `point`, in mappings sorted by that key.
    private static int FirstAtOrAfter(ReadOnlySpan<EcmaCaseMapping> mappings, int point, bool byTarget)
    {
        int lo = 0, hi = mappings.Length;
        while (lo < hi)
        {
            var mid = (lo + hi) >> 1;
            if ((byTarget ? mappings[mid].Target : mappings[mid].Source) < point)
            {
                lo = mid + 1;
            }
            else
            {
                hi = mid;
            }
        }
        return lo;
    }

    internal static int Fold(int cp, bool unicodeAware, bool ignoreCase, EcmaCaseTables caseTables)
    {
        if (!ignoreCase)
        {
            return cp;
        }

        var mappings = unicodeAware ? caseTables.UnicodeFold : caseTables.LegacyUppercase;
        int lo = 0, hi = mappings.Length - 1;
        while (lo <= hi)
        {
            var mid = (lo + hi) >> 1;
            var item = mappings[mid];
            if (cp < item.Source)
            {
                hi = mid - 1;
            }
            else if (cp > item.Source)
            {
                lo = mid + 1;
            }
            else
            {
                return item.Target;
            }
        }
        return cp;
    }
}

internal sealed class EcmaAccelerator
{
    private enum PlanKind
    {
        None,
        Literal,
        LiteralAlternation,
        SingleSetRepeat,
        SetRepeatSuffixLiteral,
        AtomicSequence
    }

    private readonly record struct CaptureSlice(int Group, int RelStart, int RelLength);

    private enum AtomicStepKind { Literal, LiteralAlt, SetRepeat }

    private readonly record struct AtomicStep(
        AtomicStepKind Kind,
        string? Literal,
        string[]? Branches,
        EcmaFastSet? Set,
        EcmaFastSet? HeadSet,
        int Min,
        int Max,
        int CaptureGroup);

    private readonly EcmaProgram _program;
    internal readonly EcmaFastSet?[] FastSets;
    internal readonly bool HasBackreferences;
    internal readonly bool[] NonNullable;

    // Direct whole-pattern plan fields
    private readonly PlanKind _planKind;
    internal bool HasDirectPlan => _planKind != PlanKind.None;
    private readonly bool _hasStartAnchor;
    private readonly bool _startMultiline;
    private readonly bool _hasEndAnchor;
    private readonly bool _endMultiline;
    private readonly string _literal = string.Empty;
    private readonly bool _literalIgnoreCase;
    private readonly bool _literalHasTwoAnchors;
    private readonly int _literalAnchor0Offset;
    private readonly int _literalAnchor1Offset;
    private readonly char _literalAnchor0Char;
    private readonly char _literalAnchor1Char;
    private readonly bool _hasRareLiteralChar;
    private readonly char _literalRareChar;
    private readonly int _literalRareOffset;
    private readonly CaptureSlice[] _literalCaptures = [];
    private readonly bool _literalLeadBoundary;
    private readonly bool _literalTrailBoundary;
    private readonly string[] _altBranches = [];
    private readonly bool _altIgnoreCase;
    private readonly int _altUniformLength;
    private readonly StringSearchValues? _altSearchValues;
    private readonly SearchValues<char>? _altFirstCharValues;
    private readonly EcmaFastSet? _repeatSet;
    private readonly int _repeatMin;
    private readonly int _repeatMax;
    private readonly int _repeatCaptureGroup;
    private readonly bool _repeatLeadBoundary;
    private readonly AtomicStep[] _atomicSteps = [];
    private readonly int _atomicAnchorStepIndex = -1;
    private readonly int _atomicFixedAnchorOffset = -1;
    private readonly int _atomicMinBeforeAnchor;
    private readonly int _atomicMinAfterAnchor;
    private readonly int _atomicMinTotalLength;

    // The position matcher replacing the VM for a pattern no plan takes (see EcmaPositionMatcher). Built on the first search
    // rather than here: a pattern compiled and never searched, or refused after the build, costs its compile nothing.
    private readonly EcmaCaseTables _caseTables;
    private readonly bool _positionEligible;
    private EcmaPositionMatcher? _position;
    private int _positionState;

    // General VM prefilters
    internal readonly bool HasEndTerminalChar;
    internal readonly char EndTerminalChar;
    internal readonly string? RequiredLiteral;
    internal readonly int RequiredLiteralMinOffset;
    // A hit at i admits exactly one candidate start, i - CandidateLiteralOffset.
    internal readonly string? CandidateLiteral;
    internal readonly int CandidateLiteralOffset;
    internal readonly EcmaFastSet? FirstSet;
    internal readonly bool StartAnchoredNonMultiline;
    // A repeat holds another repeat, an alternation or a group: backtracking can then try the same text in many ways.
    internal readonly bool HasNestedRepeat;
    // A superset of the characters that can start a match whose first atom is case-insensitive, or that begins with
    // nullable atoms, which neither CandidateLiteral nor FirstSet covers: without it /ZZQ/i over 64 KiB started the VM
    // at every position.
    internal readonly SearchValues<char>? FirstChars;
    // FirstChars leaves out what a non-multiline ^ branch could start with, so the input's start is always a candidate.
    internal bool FirstCharsTryStart { get; private set; }
    // See EcmaUnitFilters.BuildFirst: for a search none of the filters above covers, the ASCII units that can start a
    // match (FirstUnitsExcept: those that cannot, any non-ASCII unit being able to).
    internal readonly SearchValues<char>? FirstUnits;
    internal readonly bool FirstUnitsExcept;
    internal readonly bool FirstUnitsTryStart;
    // See EcmaUnitFilters.BuildRequired: no match starts after the last of these units.
    internal readonly SearchValues<char>? RequiredUnits;
    private StringSearchValues? _literalSearchValues;

    // The leading fixed strings of every branch (literals and small classes expanded), a superset prefilter for
    // an alternation or a case-insensitive literal run, which FirstChars leaves at nearly every position over a small
    // alphabet: /agggtaaa|tttaccct/i over DNA, /aaaaaaaaaa/i over text.
    internal readonly StringSearchValues? FirstStrings;

    // An i-flag literal that no other character canonicalizes with (`@`, `-`, digits) matches exactly what the
    // case-sensitive literal matches, so the planners see it without the flag: they refuse i-flag literals, and an i
    // pattern like /[a-z]+@/i otherwise ran the VM from every position. Only the planners read these nodes.
    private static ReadOnlySpan<EcmaNode> WithoutCaselessIgnoreCase(ReadOnlySpan<EcmaNode> nodes, bool unicodeAware, EcmaCaseTables caseTables)
    {
        EcmaNode[]? copy = null;
        HashSet<int>? cased = null;
        for (var i = 0; i < nodes.Length; i++)
        {
            var n = nodes[i];
            if (n.Kind != EcmaNodeKind.Literal || (n.EffectiveFlags & EcmaScriptFlags.IgnoreCase) == 0)
            {
                continue;
            }

            cased ??= GetCasedPoints(caseTables, unicodeAware);
            if (cased.Contains(n.Value))
            {
                continue;
            }

            copy ??= nodes.ToArray();
            copy[i] = n with { EffectiveFlags = n.EffectiveFlags & ~EcmaScriptFlags.IgnoreCase };
        }

        return copy is null ? nodes : copy;
    }

    // Every source and target of a case mapping, per case-table instance like InverseFolds: rebuilt per compile, the
    // ~2,500-point set cost more than compiling the rest of an i-flag pattern.
    private static readonly ConditionalWeakTable<EcmaCaseTables, HashSet<int>?[]> CasedPoints = new();

    internal static HashSet<int> GetCasedPoints(EcmaCaseTables caseTables, bool unicodeAware)
    {
        var slots = CasedPoints.GetValue(caseTables, static _ => new HashSet<int>?[2]);
        var slot = unicodeAware ? 1 : 0;
        if (Volatile.Read(ref slots[slot]) is { } cached)
        {
            return cached;
        }

        var cased = new HashSet<int>();
        foreach (var mapping in unicodeAware ? caseTables.UnicodeFold : caseTables.LegacyUppercase)
        {
            cased.Add(mapping.Source);
            cased.Add(mapping.Target);
        }

        Interlocked.CompareExchange(ref slots[slot], cased, null);
        return slots[slot]!;
    }

    // Set nodes with the same members and case mode share one EcmaFastSet: each builds an 8 KiB bitmap and possibly a
    // SearchValues, and a pattern such as /[a-z]+@[a-z]+\.[a-z]+/ repeats its classes.
    private static EcmaFastSet GetOrCreateFastSet(EcmaProgram program, EcmaSetSlice slice, EcmaScriptFlags effectiveFlags,
        EcmaCaseTables caseTables, ref List<EcmaFastSet>? built)
    {
        var ignoreCase = (effectiveFlags & EcmaScriptFlags.IgnoreCase) != 0;
        var intervals = program.Intervals.Slice(slice.IntervalOffset, slice.IntervalCount);
        if (slice.StringCount == 0 && built is not null)
        {
            foreach (var candidate in built)
            {
                if (candidate.IgnoreCase == ignoreCase &&
                    program.Intervals.Slice(candidate.Slice.IntervalOffset, candidate.Slice.IntervalCount).SequenceEqual(intervals))
                {
                    return candidate;
                }
            }
        }

        var fastSet = new EcmaFastSet(program, slice, effectiveFlags, caseTables);
        if (slice.StringCount == 0)
        {
            (built ??= []).Add(fastSet);
        }

        return fastSet;
    }

    internal EcmaAccelerator(EcmaProgram program, EcmaCaseTables caseTables)
    {
        _program = program;
        _caseTables = caseTables;
        var nodes = WithoutCaselessIgnoreCase(program.Nodes, program.Profile.IsUnicodeAware, caseTables);
        var hasSets = program.Sets.Length > 0;
        FastSets = hasSets ? new EcmaFastSet?[nodes.Length] : [];
        NonNullable = [];

        Span<int> minLengths = nodes.Length <= 128 ? stackalloc int[nodes.Length] : new int[nodes.Length];
        Span<bool> hasAmbiguousRepeat = nodes.Length <= 128 ? stackalloc bool[nodes.Length] : new bool[nodes.Length];

        var hasBackref = false;
        // A lone surrogate literal in a Unicode-aware pattern matches a lone surrogate code point only,
        // but the plans below assemble literals into UTF-16 strings, where an escaped lead followed by a raw
        // trail (/\uD83D\uDC38/u spelled with one escape) reads as a valid pair and matches U+1F438.
        var loneSurrogateLiteral = false;
        var unicodeAwareProgram = program.Profile.IsUnicodeAware;
        List<EcmaFastSet>? builtSets = null;
        for (var i = 0; i < nodes.Length; i++)
        {
            var n = nodes[i];
            if (n.Kind == EcmaNodeKind.Backreference)
            {
                hasBackref = true;
            }

            if (unicodeAwareProgram && n.Kind == EcmaNodeKind.Literal && n.Value is >= 0xD800 and <= 0xDFFF)
            {
                loneSurrogateLiteral = true;
            }

            if (n.Kind == EcmaNodeKind.Set)
            {
                FastSets[i] = GetOrCreateFastSet(program, program.Sets[n.Value], n.EffectiveFlags, caseTables, ref builtSets);
            }

            var minLen = n.Kind switch
            {
                EcmaNodeKind.Literal => n.Value > 0xFFFF ? 2 : 1,
                EcmaNodeKind.Set => MinSetLength(program, program.Sets[n.Value]),
                EcmaNodeKind.Sequence => SaturatingAdd(minLengths[n.X], minLengths[n.Y]),
                EcmaNodeKind.Alternative => Math.Min(minLengths[n.X], minLengths[n.Y]),
                EcmaNodeKind.Repeat => SaturatingMul(n.Min, minLengths[n.X]),
                EcmaNodeKind.Capture => minLengths[n.X],
                _ => 0
            };
            minLengths[i] = minLen;

            var ambig = n.Kind switch
            {
                EcmaNodeKind.Sequence or EcmaNodeKind.Alternative => hasAmbiguousRepeat[n.X] || hasAmbiguousRepeat[n.Y],
                EcmaNodeKind.Capture or EcmaNodeKind.Lookahead or EcmaNodeKind.NegativeLookahead or
                    EcmaNodeKind.Lookbehind or EcmaNodeKind.NegativeLookbehind => hasAmbiguousRepeat[n.X],
                EcmaNodeKind.Repeat => n.CaptureCount > 0 || ContainsBranchOrBackref(nodes, n.X),
                EcmaNodeKind.Backreference => true,
                _ => false
            };
            hasAmbiguousRepeat[i] = ambig;
        }
        HasBackreferences = hasBackref;
        if (loneSurrogateLiteral)
        {
            NonNullable = BuildNonNullable(minLengths);
            return;
        }

        // Try building direct whole-pattern plans
        if (TryBuildLiteralPlan(nodes, out _hasStartAnchor, out _startMultiline, out _hasEndAnchor, out _endMultiline,
            out _literal, out _literalIgnoreCase, out _literalHasTwoAnchors, out _literalAnchor0Offset, out _literalAnchor1Offset,
            out _literalAnchor0Char, out _literalAnchor1Char, out _hasRareLiteralChar, out _literalRareChar, out _literalRareOffset,
            out _literalCaptures, out _literalLeadBoundary, out _literalTrailBoundary))
        {
            _planKind = PlanKind.Literal;
            return;
        }

        if (TryBuildLiteralAlternationPlan(nodes, out _altBranches, out _altIgnoreCase, out _altUniformLength, out _altSearchValues, out _altFirstCharValues))
        {
            _planKind = PlanKind.LiteralAlternation;
            return;
        }

        if (TryBuildSingleSetRepeatPlan(nodes, out _hasStartAnchor, out _startMultiline, out _hasEndAnchor, out _endMultiline, out _repeatSet, out _repeatMin, out _repeatMax, out _repeatCaptureGroup, out _repeatLeadBoundary))
        {
            _planKind = PlanKind.SingleSetRepeat;
            return;
        }

        if (TryBuildSetRepeatSuffixLiteralPlan(nodes, out _repeatSet, out _repeatMin, out _literal))
        {
            _planKind = PlanKind.SetRepeatSuffixLiteral;
            return;
        }

        if (TryBuildAtomicSequencePlan(nodes, out _hasStartAnchor, out _startMultiline, out _hasEndAnchor, out _endMultiline,
            out _atomicSteps, out _atomicAnchorStepIndex, out _atomicFixedAnchorOffset, out _atomicMinBeforeAnchor, out _atomicMinAfterAnchor, out _atomicMinTotalLength))
        {
            _planKind = PlanKind.AtomicSequence;
            return;
        }

        NonNullable = BuildNonNullable(minLengths);

        // General VM prefilters
        var root = program.Root;
        HasNestedRepeat = hasAmbiguousRepeat[root];
        if (nodes[root].Kind == EcmaNodeKind.Sequence)
        {
            var right = nodes[nodes[root].Y];
            if (right.Kind == EcmaNodeKind.End && (right.EffectiveFlags & EcmaScriptFlags.Multiline) == 0 &&
                TryGetTrailingChar(nodes, nodes[root].X, out var termChar))
            {
                HasEndTerminalChar = true;
                EndTerminalChar = termChar;
            }
        }

        if (TryExtractPrefixInfo(nodes, root, out var startNonMl, out var prefixLit, out var firstSet))
        {
            StartAnchoredNonMultiline = startNonMl;
            CandidateLiteral = prefixLit;
            FirstSet = firstSet;
        }

        if (TryExtractRequiredLiteral(nodes, root, minLengths, hasAmbiguousRepeat, out var reqLit, out var reqMinOffset, out var fixedOffset))
        {
            RequiredLiteral = reqLit;
            RequiredLiteralMinOffset = reqMinOffset;
            // Keep an existing prefix and avoid steering the search by a single common unit.
            if (fixedOffset && !StartAnchoredNonMultiline && CandidateLiteral is null && reqLit!.Length >= 2)
            {
                CandidateLiteral = reqLit;
                CandidateLiteralOffset = reqMinOffset;
            }
        }
        else if (!StartAnchoredNonMultiline)
        {
            RequiredUnits = EcmaUnitFilters.BuildRequired(program, nodes, root, caseTables, FastSets);
        }

        if (!StartAnchoredNonMultiline && CandidateLiteral is null && FirstSet is null)
        {
            FirstStrings = TryBuildFirstStrings(nodes, root);
            FirstChars = TryBuildFirstChars(nodes, root, caseTables);
            if (FirstStrings is null && FirstChars is null)
            {
                FirstUnits = EcmaUnitFilters.BuildFirst(program, nodes, root, caseTables, FastSets, out FirstUnitsExcept, out FirstUnitsTryStart);
            }
        }
        else if (CandidateLiteralOffset > 0 && FirstSet is null)
        {
            // What EcmaExecutor.AdvanceToFixedLiteral tests a start for when the first atom is no set (/k--(?=x)/i).
            FirstChars = TryBuildFirstChars(nodes, root, caseTables);
        }

        _positionEligible = EcmaPositionMatcher.MayApply(program, nodes);
    }

    internal EcmaPositionMatcher? PositionMatcher
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get
        {
            if (!_positionEligible)
            {
                return null;
            }

            var built = Volatile.Read(ref _positionState);
            return built != 0 ? _position : BuildPositionMatcher();
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private EcmaPositionMatcher? BuildPositionMatcher()
    {
        // Deterministic, so threads racing here build equal matchers and either may win.
        var nodes = WithoutCaselessIgnoreCase(_program.Nodes, _program.Profile.IsUnicodeAware, _caseTables);
        _position = EcmaPositionMatcher.TryCreate(_program, nodes, FastSets, _caseTables);
        Volatile.Write(ref _positionState, 1);
        return _position;
    }

    private static int MinSetLength(EcmaProgram program, EcmaSetSlice slice)
    {
        var min = int.MaxValue;
        var intervals = program.Intervals.Slice(slice.IntervalOffset, slice.IntervalCount);
        if (!intervals.IsEmpty)
        {
            min = intervals[0].First > 0xFFFF ? 2 : 1;
        }

        var strings = program.Strings.Slice(slice.StringOffset, slice.StringCount);
        var points = program.StringCodePoints;
        foreach (var s in strings)
        {
            var len = 0;
            for (var k = 0; k < s.Length; k++)
            {
                len += points[s.Offset + k] > 0xFFFF ? 2 : 1;
            }

            if (len < min)
            {
                min = len;
            }
        }
        return min == int.MaxValue ? 1 : min;
    }

    private static int SaturatingAdd(int a, int b) => (long)a + b > int.MaxValue ? int.MaxValue : a + b;
    private static int SaturatingMul(int a, int b) => (long)a * b > int.MaxValue ? int.MaxValue : a * b;

    private static bool ContainsBranchOrBackref(ReadOnlySpan<EcmaNode> nodes, int root)
    {
        for (var i = 0; i <= root; i++)
        {
            var k = nodes[i].Kind;
            if (k is EcmaNodeKind.Alternative or EcmaNodeKind.Backreference or EcmaNodeKind.Repeat or
                EcmaNodeKind.Lookahead or EcmaNodeKind.NegativeLookahead or EcmaNodeKind.Lookbehind or EcmaNodeKind.NegativeLookbehind)
            {
                if (IsDescendant(nodes, root, i))
                {
                    return true;
                }
            }
        }
        return false;
    }

    private static bool IsDescendant(ReadOnlySpan<EcmaNode> nodes, int root, int target)
    {
        if (root == target)
        {
            return true;
        }

        if (root < target)
        {
            return false;
        }

        var n = nodes[root];
        return (n.X >= target && IsDescendant(nodes, n.X, target)) ||
               (n.Y >= target && IsDescendant(nodes, n.Y, target));
    }

    private bool IsUnicodeSafeLiteral(string s)
    {
        if (!_program.Profile.IsUnicodeAware || s.Length == 0)
        {
            return true;
        }

        if (char.IsLowSurrogate(s[0]) || char.IsHighSurrogate(s[^1]))
        {
            return false;
        }

        for (var i = 0; i < s.Length; i++)
        {
            var c = s[i];
            if (char.IsHighSurrogate(c))
            {
                if (i + 1 >= s.Length || !char.IsLowSurrogate(s[i + 1]))
                {
                    return false;
                }

                i++;
            }
            else if (char.IsLowSurrogate(c))
            {
                return false;
            }
        }
        return true;
    }

    private static bool[] BuildNonNullable(ReadOnlySpan<int> minLengths)
    {
        var result = new bool[minLengths.Length];
        for (var i = 0; i < minLengths.Length; i++)
        {
            result[i] = minLengths[i] > 0;
        }
        return result;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsAsciiLetter(int c) => (uint)((c | 0x20) - 'a') <= ('z' - 'a');

    private static int GetCharRarityScore(char c)
    {
        if (c >= 0x80)
        {
            return 100;
        }

        if (c is 'Z' or 'Q' or 'X' or 'J' or 'K' or 'V')
        {
            return 95;
        }

        if (c is >= 'A' and <= 'Y')
        {
            return 85;
        }

        if (c is >= '0' and <= '9')
        {
            return 75;
        }

        if (c is '=' or '@' or '#' or '$' or '%' or '^' or '&' or '*' or '+' or '?' or '~' or '|' or '\\' or '/')
        {
            return 70;
        }

        if (c is >= 'a' and <= 'z')
        {
            return c switch
            {
                'z' => 66, 'q' => 65, 'x' => 64, 'j' => 63, 'k' => 62, 'v' => 61,
                'w' => 55, 'y' => 54, 'b' => 53, 'g' => 52, 'f' => 51, 'p' => 50,
                'm' => 49, 'c' => 48, 'd' => 47, 'u' => 46, 'l' => 45, 'r' => 44,
                'h' => 43, 's' => 42, 'n' => 41, 'i' => 38, 'o' => 37, 't' => 36,
                'a' => 35, _ => 30 // 'e'
            };
        }

        if (c is '_' or ':' or ';' or '<' or '>' or '[' or ']' or '{' or '}' or '(' or ')')
        {
            return 40;
        }

        if (c is '-' or '.' or ',' or '\'' or '"')
        {
            return 20;
        }

        if (c is ' ' or '\n' or '\r' or '\t')
        {
            return 0;
        }

        return 15;
    }

    private static int ScoreAnchorLiteral(string lit)
    {
        var bestCharScore = 0;
        for (var i = 0; i < lit.Length; i++)
        {
            var s = GetCharRarityScore(lit[i]);
            if (s > bestCharScore)
            {
                bestCharScore = s;
            }
        }
        return bestCharScore + lit.Length * 15;
    }

    private bool TryBuildLiteralPlan(
        ReadOnlySpan<EcmaNode> nodes,
        out bool hasStart, out bool startMl,
        out bool hasEnd, out bool endMl,
        out string literal,
        out bool ignoreCase,
        out bool hasTwoAnchors, out int anchor0Offset, out int anchor1Offset,
        out char anchor0Char, out char anchor1Char,
        out bool hasRareChar, out char rareChar, out int rareOffset,
        out CaptureSlice[] captures,
        out bool leadBoundary, out bool trailBoundary)
    {
        leadBoundary = false;
        trailBoundary = false;
        hasStart = false;
        startMl = false;
        hasEnd = false;
        endMl = false;
        literal = string.Empty;
        ignoreCase = false;
        hasTwoAnchors = false;
        anchor0Offset = 0;
        anchor1Offset = 0;
        anchor0Char = '\0';
        anchor1Char = '\0';
        hasRareChar = false;
        rareChar = '\0';
        rareOffset = 0;
        captures = [];

        var sb = new ValueStringBuilder();
        string text;
        List<CaptureSlice>? caps = _program.GroupCount > 1 ? new List<CaptureSlice>(_program.GroupCount - 1) : null;
        var seenChar = false;
        var hasIgnoreCase = false;
        var hasCaseSensitiveCased = false;
        var unicodeAware = _program.Profile.IsUnicodeAware;
        try
        {
            // \b on either side of the literal (/\bkeyword\b/, the packer's replace) is checked at each hit instead of
            // starting the VM there. Outside u+i a word character is [A-Za-z0-9_], which the check reads directly.
            var items = new List<int>();
            FlattenSequence(nodes, _program.Root, items);
            var first = 0;
            var last = items.Count - 1;
            if (items.Count > 1 && IsPlainWordBoundary(nodes[items[0]]))
            {
                leadBoundary = true;
                first++;
            }

            if (last > first && IsPlainWordBoundary(nodes[items[last]]))
            {
                trailBoundary = true;
                last--;
            }

            for (var i = first; i <= last; i++)
            {
                if (!WalkLiteralNode(nodes, items[i], ref sb, caps, ref hasStart, ref startMl, ref hasEnd, ref endMl,
                    ref seenChar, ref hasIgnoreCase, ref hasCaseSensitiveCased))
                {
                    return false;
                }
            }

            if ((leadBoundary || trailBoundary) && (hasStart || hasEnd || sb.Length == 0))
            {
                return false;
            }

            if (hasIgnoreCase)
            {
                if (hasCaseSensitiveCased)
                {
                    return false;
                }

                // OrdinalIgnoreCase agrees with ECMAScript Canonicalize on ASCII literals (excluding k/s under u/v,
                // which fold with KELVIN SIGN and LATIN SMALL LETTER LONG S).
                var span = sb.AsSpan();
                for (var i = 0; i < span.Length; i++)
                {
                    var c = span[i];
                    if (c >= 0x80 || (unicodeAware && c is 'k' or 'K' or 's' or 'S'))
                    {
                        return false;
                    }
                }
            }

            text = sb.ToString();
        }
        finally
        {
            sb.Dispose();
        }

        if (!IsUnicodeSafeLiteral(text))
        {
            return false;
        }

        literal = text;
        ignoreCase = hasIgnoreCase;
        captures = caps is { Count: > 0 } ? caps.ToArray() : [];

        if (text.Length >= 2)
        {
            // Pick the two rarest characters (preferring distinct characters and wider offset separation on ties)
            // for the packed two-anchor SIMD scan. PackUnsignedSaturate is exact for code units 0x01..0xFE.
            var bestIdx0 = -1;
            var bestScore0 = -1;
            var maxChar = hasIgnoreCase ? '\u007F' : '\u00FE';
            for (var i = 0; i < text.Length; i++)
            {
                var c = text[i];
                if (c < 1 || c > maxChar)
                {
                    continue;
                }

                var score = GetCharRarityScore(hasIgnoreCase ? (char)(c | 0x20) : c);
                if (score > bestScore0)
                {
                    bestScore0 = score;
                    bestIdx0 = i;
                }
            }

            if (bestIdx0 >= 0)
            {
                var c0Fold = hasIgnoreCase && IsAsciiLetter(text[bestIdx0]) ? (char)(text[bestIdx0] | 0x20) : text[bestIdx0];
                var bestIdx1 = -1;
                var bestRank1 = -1;
                for (var i = 0; i < text.Length; i++)
                {
                    if (i == bestIdx0)
                    {
                        continue;
                    }

                    var c = text[i];
                    if (c < 1 || c > maxChar)
                    {
                        continue;
                    }

                    var cFold = hasIgnoreCase && IsAsciiLetter(c) ? (char)(c | 0x20) : c;
                    var distinctBonus = cFold != c0Fold ? 1000 : 0;
                    var score = GetCharRarityScore(hasIgnoreCase ? (char)(c | 0x20) : c);
                    var dist = Math.Abs(i - bestIdx0);
                    var rank = distinctBonus + score * 16 + Math.Min(dist, 15);
                    if (rank > bestRank1)
                    {
                        bestRank1 = rank;
                        bestIdx1 = i;
                    }
                }

                if (bestIdx1 >= 0)
                {
                    hasTwoAnchors = true;
                    anchor0Offset = bestIdx0;
                    anchor1Offset = bestIdx1;
                    anchor0Char = text[bestIdx0];
                    anchor1Char = text[bestIdx1];
                }
            }
        }

        if (!hasIgnoreCase && text.Length >= 4)
        {
            var bestScore = 0;
            var bestIdx = -1;
            for (var i = 0; i < text.Length; i++)
            {
                var score = GetCharRarityScore(text[i]);
                if (score > bestScore)
                {
                    bestScore = score;
                    bestIdx = i;
                }
            }
            if (bestScore >= 70 && bestIdx >= 0)
            {
                hasRareChar = true;
                rareChar = text[bestIdx];
                rareOffset = bestIdx;
            }
        }
        return true;
    }

    private bool IsPlainWordBoundary(EcmaNode n)
        => n.Kind == EcmaNodeKind.WordBoundary &&
           !(_program.Profile.IsUnicodeAware && (n.EffectiveFlags & EcmaScriptFlags.IgnoreCase) != 0);

    private static bool IsAsciiWordChar(char c) => c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '_';

    private static bool WalkLiteralNode(
        ReadOnlySpan<EcmaNode> nodes, int id,
        ref ValueStringBuilder sb, List<CaptureSlice>? caps,
        ref bool hasStart, ref bool startMl,
        ref bool hasEnd, ref bool endMl,
        ref bool seenChar,
        ref bool hasIgnoreCase, ref bool hasCaseSensitiveCased)
    {
        var n = nodes[id];
        switch (n.Kind)
        {
            case EcmaNodeKind.Empty:
                return true;
            case EcmaNodeKind.Start:
                if (seenChar || hasEnd || hasStart)
                {
                    return false;
                }

                hasStart = true;
                startMl = (n.EffectiveFlags & EcmaScriptFlags.Multiline) != 0;
                return true;
            case EcmaNodeKind.End:
                if (hasEnd)
                {
                    return false;
                }

                hasEnd = true;
                endMl = (n.EffectiveFlags & EcmaScriptFlags.Multiline) != 0;
                return true;
            case EcmaNodeKind.Literal:
                if (hasEnd)
                {
                    return false;
                }

                if ((n.EffectiveFlags & EcmaScriptFlags.IgnoreCase) != 0)
                {
                    hasIgnoreCase = true;
                }
                else if (IsAsciiLetter(n.Value) || n.Value >= 0x80)
                {
                    hasCaseSensitiveCased = true;
                }

                seenChar = true;
                sb.AppendScalar(n.Value);
                return true;
            case EcmaNodeKind.Capture:
                if (hasEnd)
                {
                    return false;
                }

                var capStart = sb.Length;
                if (!WalkLiteralNode(nodes, n.X, ref sb, caps, ref hasStart, ref startMl, ref hasEnd, ref endMl,
                    ref seenChar, ref hasIgnoreCase, ref hasCaseSensitiveCased))
                {
                    return false;
                }

                if (hasEnd)
                {
                    return false;
                }

                caps!.Add(new(n.Value, capStart, sb.Length - capStart));
                return true;
            case EcmaNodeKind.Sequence:
                return WalkLiteralNode(nodes, n.X, ref sb, caps, ref hasStart, ref startMl, ref hasEnd, ref endMl,
                           ref seenChar, ref hasIgnoreCase, ref hasCaseSensitiveCased) &&
                       WalkLiteralNode(nodes, n.Y, ref sb, caps, ref hasStart, ref startMl, ref hasEnd, ref endMl,
                           ref seenChar, ref hasIgnoreCase, ref hasCaseSensitiveCased);
            default:
                return false;
        }
    }

    private bool TryBuildLiteralAlternationPlan(
        ReadOnlySpan<EcmaNode> nodes,
        out string[] branches,
        out bool ignoreCase,
        out int uniformLength,
        out StringSearchValues? searchValues,
        out SearchValues<char>? firstCharValues)
    {
        branches = [];
        ignoreCase = false;
        uniformLength = 0;
        searchValues = null;
        firstCharValues = null;
        if (_program.GroupCount != 1)
        {
            return false;
        }

        if (nodes[_program.Root].Kind != EcmaNodeKind.Alternative)
        {
            return false;
        }

        var list = new List<string>();
        var unicodeAware = _program.Profile.IsUnicodeAware;
        var hasIgnoreCase = false;
        var hasCaseSensitiveCased = false;
        if (!CollectExactAltBranches(nodes, _program.Root, list, unicodeAware, ref hasIgnoreCase, ref hasCaseSensitiveCased) || list.Count < 2)
        {
            return false;
        }

        if (hasIgnoreCase && hasCaseSensitiveCased)
        {
            return false;
        }

        var allRareFirst = !hasIgnoreCase;
        Span<char> distinctFirst = stackalloc char[5];
        var distinctCount = 0;
        var firstLen = list[0].Length;
        var uniform = firstLen > 0;

        foreach (var b in list)
        {
            if (b.Length == 0 || !IsUnicodeSafeLiteral(b))
            {
                return false;
            }

            if (b.Length != firstLen)
            {
                uniform = false;
            }

            if (allRareFirst)
            {
                var c0 = b[0];
                if (b.Length < 2 || GetCharRarityScore(c0) < 70)
                {
                    allRareFirst = false;
                }
                else
                {
                    var found = false;
                    for (var k = 0; k < distinctCount; k++)
                    {
                        if (distinctFirst[k] == c0)
                        { found = true; break; }
                    }
                    if (!found)
                    {
                        if (distinctCount < 5)
                        {
                            distinctFirst[distinctCount++] = c0;
                        }
                        else
                        {
                            allRareFirst = false;
                        }
                    }
                }
            }
        }
        branches = list.ToArray();
        ignoreCase = hasIgnoreCase;
        uniformLength = uniform ? firstLen : 0;
        searchValues = StringSearch.Create(branches, hasIgnoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
        if (allRareFirst && distinctCount is >= 1 and <= 5)
        {
            firstCharValues = SearchValues.Create(distinctFirst.Slice(0, distinctCount));
        }

        return true;
    }

    private bool CollectExactAltBranches(
        ReadOnlySpan<EcmaNode> nodes, int id, List<string> branches, bool unicodeAware,
        ref bool hasIgnoreCase, ref bool hasCaseSensitiveCased)
    {
        var n = nodes[id];
        if (n.Kind == EcmaNodeKind.Alternative)
        {
            return CollectExactAltBranches(nodes, n.X, branches, unicodeAware, ref hasIgnoreCase, ref hasCaseSensitiveCased) &&
                   CollectExactAltBranches(nodes, n.Y, branches, unicodeAware, ref hasIgnoreCase, ref hasCaseSensitiveCased);
        }

        var items = new List<int>();
        FlattenSequence(nodes, id, items);
        if (items.Count == 0)
        {
            return false;
        }

        var expanded = new List<string> { string.Empty };
        var members = new List<int>();
        foreach (var itemId in items)
        {
            var item = nodes[itemId];
            members.Clear();
            var atomIgnoreCase = (item.EffectiveFlags & EcmaScriptFlags.IgnoreCase) != 0;
            if (item.Kind == EcmaNodeKind.Literal)
            {
                members.Add(item.Value);
            }
            else if (item.Kind == EcmaNodeKind.Set && _program.Sets[item.Value] is { StringCount: 0 } set)
            {
                foreach (var interval in _program.Intervals.Slice(set.IntervalOffset, set.IntervalCount))
                {
                    for (var point = interval.First; point <= interval.Last && members.Count <= MaxStringsPerBranch; point++)
                    {
                        members.Add(point);
                    }
                }
            }
            else
            {
                return false;
            }

            if (members.Count == 0 || expanded.Count * members.Count > MaxStringsPerBranch)
            {
                return false;
            }

            if (atomIgnoreCase)
            {
                if (!AdmitsPrefilter(members, ignoreCase: true, unicodeAware))
                {
                    return false;
                }

                hasIgnoreCase = true;
            }
            else
            {
                foreach (var point in members)
                {
                    if (point > 0xFFFF || point is >= 0xD800 and <= 0xDFFF)
                    {
                        return false;
                    }

                    if (IsAsciiLetter(point) || point >= 0x80)
                    {
                        hasCaseSensitiveCased = true;
                    }
                }
            }

            if (members.Count == 1 && expanded.Count == 1)
            {
                expanded[0] += (char)members[0];
            }
            else
            {
                var next = new List<string>(expanded.Count * members.Count);
                foreach (var prefix in expanded)
                {
                    foreach (var member in members)
                    {
                        next.Add(prefix + (char)member);
                    }
                }
                expanded = next;
            }
        }

        if (expanded[0].Length == 0 || branches.Count + expanded.Count > MaxFirstStrings)
        {
            return false;
        }

        branches.AddRange(expanded);
        return true;
    }

    private static bool CollectAltBranches(ReadOnlySpan<EcmaNode> nodes, int id, List<string> branches)
    {
        var n = nodes[id];
        if (n.Kind == EcmaNodeKind.Alternative)
        {
            return CollectAltBranches(nodes, n.X, branches) && CollectAltBranches(nodes, n.Y, branches);
        }

        var sb = new ValueStringBuilder();
        try
        {
            if (!CollectPureLiteral(nodes, id, ref sb) || sb.Length == 0)
            {
                return false;
            }

            branches.Add(sb.ToString());
            return true;
        }
        finally
        {
            sb.Dispose();
        }
    }

    private static bool CollectPureLiteral(ReadOnlySpan<EcmaNode> nodes, int id, ref ValueStringBuilder sb)
    {
        var n = nodes[id];
        switch (n.Kind)
        {
            case EcmaNodeKind.Literal:
                if ((n.EffectiveFlags & EcmaScriptFlags.IgnoreCase) != 0)
                {
                    return false;
                }

                sb.AppendScalar(n.Value);
                return true;
            case EcmaNodeKind.Sequence:
                return CollectPureLiteral(nodes, n.X, ref sb) && CollectPureLiteral(nodes, n.Y, ref sb);
            default:
                return false;
        }
    }

    private bool TryBuildSingleSetRepeatPlan(
        ReadOnlySpan<EcmaNode> nodes,
        out bool hasStart, out bool startMl,
        out bool hasEnd, out bool endMl,
        out EcmaFastSet? fastSet, out int min, out int max, out int capGroup, out bool leadBoundary)
    {
        hasStart = false;
        startMl = false;
        hasEnd = false;
        endMl = false;
        fastSet = null;
        min = 0;
        max = 0;
        capGroup = 0;
        leadBoundary = false;

        var items = new List<int>();
        FlattenSequence(nodes, _program.Root, items);
        // \b\w+\b (the packer's word replace): an unbounded run of exactly the word class ends at a boundary by
        // itself, and starts at one unless the search starts inside a run, which the leading \b alone has to skip.
        var trailBoundary = items.Count > 1 && IsPlainWordBoundary(nodes[items[^1]]);
        if (trailBoundary)
        {
            items.RemoveAt(items.Count - 1);
        }

        if (items.Count > 1 && IsPlainWordBoundary(nodes[items[0]]))
        {
            leadBoundary = true;
            items.RemoveAt(0);
        }

        var idx = 0;
        if (idx < items.Count && nodes[items[idx]].Kind == EcmaNodeKind.Start)
        {
            var sNode = nodes[items[idx++]];
            if ((sNode.EffectiveFlags & EcmaScriptFlags.Multiline) != 0)
            {
                return false;
            }

            hasStart = true;
        }
        if (idx >= items.Count)
        {
            return false;
        }

        var coreId = items[idx++];
        if (nodes[coreId].Kind == EcmaNodeKind.Capture)
        {
            capGroup = nodes[coreId].Value;
            coreId = nodes[coreId].X;
        }

        var core = nodes[coreId];
        int setNodeId;
        int repMin;
        int repMax;
        if (core.Kind == EcmaNodeKind.Set)
        {
            setNodeId = coreId;
            repMin = 1;
            repMax = 1;
        }
        else if (core.Kind == EcmaNodeKind.Repeat && !core.Lazy && core.Min >= 1 && nodes[core.X].Kind == EcmaNodeKind.Set)
        {
            setNodeId = core.X;
            repMin = core.Min;
            repMax = core.Max;
        }
        else
        {
            return false;
        }

        var fs = FastSets[setNodeId];
        if (fs is null || fs.BmpBits is null || fs.Slice.StringCount != 0)
        {
            return false;
        }

        if (idx < items.Count && nodes[items[idx]].Kind == EcmaNodeKind.End)
        {
            var eNode = nodes[items[idx++]];
            if ((eNode.EffectiveFlags & EcmaScriptFlags.Multiline) != 0)
            {
                return false;
            }

            hasEnd = true;
        }
        if (idx != items.Count)
        {
            return false;
        }

        if (hasStart && !hasEnd)
        {
            return false; // ^Set+ without $ is handled by AtomicSequencePlan
        }

        if (!hasStart && hasEnd)
        {
            return false;
        }

        if ((leadBoundary || trailBoundary) && (hasStart || repMax != -1 || !IsExactlyAsciiWordClass(fs)))
        {
            return false;
        }

        fastSet = fs;
        min = repMin;
        max = repMax;
        return true;
    }

    private static bool IsExactlyAsciiWordClass(EcmaFastSet fs)
    {
        const ulong WordLow = 0x03FF000000000000UL;      // 0-9
        const ulong WordHigh = 0x07FFFFFE87FFFFFEUL;     // A-Z, _, a-z
        if (!fs.BmpBitsIsExact || fs.BmpBits is not { } bmp || fs.AsciiLow != WordLow || fs.AsciiHigh != WordHigh)
        {
            return false;
        }

        for (var i = 2; i < bmp.Length; i++)
        {
            if (bmp[i] != 0)
            {
                return false;
            }
        }

        return true;
    }

    private bool TryBuildSetRepeatSuffixLiteralPlan(
        ReadOnlySpan<EcmaNode> nodes,
        out EcmaFastSet? fastSet, out int min, out string suffixLiteral)
    {
        fastSet = null;
        min = 0;
        suffixLiteral = string.Empty;
        if (_program.GroupCount != 1)
        {
            return false;
        }

        var items = new List<int>();
        FlattenSequence(nodes, _program.Root, items);
        if (items.Count < 2)
        {
            return false;
        }

        var rep = nodes[items[0]];
        if (rep.Kind != EcmaNodeKind.Repeat || rep.Lazy || rep.Min < 1 || rep.Max != -1)
        {
            return false;
        }

        if (nodes[rep.X].Kind != EcmaNodeKind.Set)
        {
            return false;
        }

        var fs = FastSets[rep.X];
        if (fs is null || !fs.BmpBitsIsExact)
        {
            return false;
        }

        var sb = new ValueStringBuilder();
        string lit;
        try
        {
            for (var i = 1; i < items.Count; i++)
            {
                if (!CollectPureLiteral(nodes, items[i], ref sb))
                {
                    return false;
                }
            }
            if (sb.Length == 0)
            {
                return false;
            }

            lit = sb.ToString();
        }
        finally
        {
            sb.Dispose();
        }

        if (!IsUnicodeSafeLiteral(lit))
        {
            return false;
        }

        // If the first char of lit is NOT in fs, AtomicSequencePlan handles it even more generally.
        // SetRepeatSuffixLiteralPlan handles the overlapping case where all chars of lit ARE in fs (e.g. [a-zA-Z]+ing).
        for (var i = 0; i < lit.Length; i++)
        {
            if (!fs.MatchesSingleChar(lit[i]))
            {
                return false;
            }
        }

        fastSet = fs;
        min = rep.Min;
        suffixLiteral = lit;
        return true;
    }

    private bool TryBuildAtomicSequencePlan(
        ReadOnlySpan<EcmaNode> nodes,
        out bool hasStart, out bool startMl,
        out bool hasEnd, out bool endMl,
        out AtomicStep[] steps,
        out int anchorStepIndex,
        out int fixedAnchorOffset,
        out int minBeforeAnchor,
        out int minAfterAnchor,
        out int minTotalLength)
    {
        hasStart = false;
        startMl = false;
        hasEnd = false;
        endMl = false;
        steps = [];
        anchorStepIndex = -1;
        fixedAnchorOffset = -1;
        minBeforeAnchor = 0;
        minAfterAnchor = 0;
        minTotalLength = 0;

        var items = new List<int>();
        FlattenSequence(nodes, _program.Root, items);
        if (items.Count == 0)
        {
            return false;
        }

        var idx = 0;
        if (nodes[items[idx]].Kind == EcmaNodeKind.Start)
        {
            var sNode = nodes[items[idx++]];
            if ((sNode.EffectiveFlags & EcmaScriptFlags.Multiline) != 0)
            {
                return false;
            }

            hasStart = true;
        }
        if (idx < items.Count && nodes[items[^1]].Kind == EcmaNodeKind.End)
        {
            var eNode = nodes[items[^1]];
            if ((eNode.EffectiveFlags & EcmaScriptFlags.Multiline) != 0)
            {
                return false;
            }

            hasEnd = true;
            items.RemoveAt(items.Count - 1);
        }
        if (idx >= items.Count)
        {
            return false;
        }

        var parsed = new List<AtomicStep>();
        var litBuf = new ValueStringBuilder();
        try
        {
            for (; idx < items.Count; idx++)
            {
                var itemId = items[idx];
                var n = nodes[itemId];
                if (n.Kind == EcmaNodeKind.Literal)
                {
                    if ((n.EffectiveFlags & EcmaScriptFlags.IgnoreCase) != 0)
                    {
                        return false;
                    }

                    litBuf.AppendScalar(n.Value);
                    continue;
                }

                if (litBuf.Length > 0)
                {
                    var s = litBuf.ToStringAndClear();
                    parsed.Add(new(AtomicStepKind.Literal, s, null, null, null, s.Length, s.Length, 0));
                }

                var capGroup = 0;
                if (n.Kind == EcmaNodeKind.Capture)
                {
                    capGroup = n.Value;
                    itemId = n.X;
                    n = nodes[itemId];
                    // Captured literal, or HeadSet + TailSet* sequence (e.g. ([A-Za-z_][A-Za-z0-9_]*))
                    if (n.Kind is EcmaNodeKind.Literal or EcmaNodeKind.Sequence)
                    {
                        var subSb = new ValueStringBuilder();
                        try
                        {
                            if (CollectPureLiteral(nodes, itemId, ref subSb) && subSb.Length > 0)
                            {
                                var s = subSb.ToString();
                                if (!IsUnicodeSafeLiteral(s))
                                {
                                    return false;
                                }

                                parsed.Add(new(AtomicStepKind.Literal, s, null, null, null, s.Length, s.Length, capGroup));
                                continue;
                            }
                        }
                        finally
                        {
                            subSb.Dispose();
                        }
                        if (n.Kind == EcmaNodeKind.Sequence && nodes[n.X].Kind == EcmaNodeKind.Set && nodes[n.Y].Kind == EcmaNodeKind.Repeat)
                        {
                            var repY = nodes[n.Y];
                            if (!repY.Lazy && repY.Min == 0 && repY.Max == -1 && repY.CaptureCount == 0 &&
                                nodes[repY.X].Kind == EcmaNodeKind.Set)
                            {
                                var fsHead = FastSets[n.X];
                                var fsTail = FastSets[repY.X];
                                if (fsHead is not null && fsTail is not null && fsHead.IsSubsetOf(fsTail))
                                {
                                    parsed.Add(new(AtomicStepKind.SetRepeat, null, null, fsTail, fsHead, 1, -1, capGroup));
                                    continue;
                                }
                            }
                        }
                        return false;
                    }
                    if (n.Kind == EcmaNodeKind.Alternative)
                    {
                        if (!TryBuildLiteralAltStep(nodes, itemId, capGroup, out var alternatives))
                        {
                            return false;
                        }

                        parsed.Add(alternatives);
                        continue;
                    }
                }

                if (n.Kind == EcmaNodeKind.Set)
                {
                    var fs = FastSets[itemId];
                    if (fs is null || !fs.BmpBitsIsExact)
                    {
                        return false;
                    }

                    parsed.Add(new(AtomicStepKind.SetRepeat, null, null, fs, null, 1, 1, capGroup));
                }
                else if (n.Kind == EcmaNodeKind.Repeat)
                {
                    // A nullable repeat (\s*) is as atomic as a non-nullable one under the same rule: it must be last, or
                    // followed by a literal whose first character it cannot match, so its run is always taken whole.
                    // Refusing it left split(/\s*,\s*/) on the VM at every candidate.
                    if (n.Lazy || n.CaptureCount > 0)
                    {
                        return false;
                    }

                    if (nodes[n.X].Kind != EcmaNodeKind.Set)
                    {
                        return false;
                    }

                    var fs = FastSets[n.X];
                    if (fs is null || !fs.BmpBitsIsExact)
                    {
                        return false;
                    }

                    parsed.Add(new(AtomicStepKind.SetRepeat, null, null, fs, null, n.Min, n.Max, capGroup));
                }
                else if (n.Kind == EcmaNodeKind.Alternative)
                {
                    if (!TryBuildLiteralAltStep(nodes, itemId, capGroup, out var alternatives))
                    {
                        return false;
                    }

                    parsed.Add(alternatives);
                }
                else
                {
                    return false;
                }
            }
            if (litBuf.Length > 0)
            {
                var s = litBuf.ToStringAndClear();
                parsed.Add(new(AtomicStepKind.Literal, s, null, null, null, s.Length, s.Length, 0));
            }
        }
        finally
        {
            litBuf.Dispose();
        }

        if (parsed.Count == 0)
        {
            return false;
        }

        // Verify non-overlapping / atomic property of each step
        for (var i = 0; i < parsed.Count; i++)
        {
            var step = parsed[i];
            if (step.Kind == AtomicStepKind.Literal && !IsUnicodeSafeLiteral(step.Literal!))
            {
                return false;
            }

            if (step.Kind == AtomicStepKind.SetRepeat && step.Min != step.Max)
            {
                if (i == parsed.Count - 1)
                {
                    if (step.HeadSet is not null && i != 0)
                    {
                        return false;
                    }

                    continue;
                }
                if (step.HeadSet is not null && i != 0)
                {
                    return false;
                }

                var next = parsed[i + 1];
                if (next.Kind != AtomicStepKind.Literal)
                {
                    return false;
                }

                var nextFirst = next.Literal![0];
                if (step.Set!.MatchesSingleChar(nextFirst))
                {
                    return false;
                }
            }
            else if (step.Kind == AtomicStepKind.LiteralAlt)
            {
                // Admit LiteralAlt only as Step 0 followed by a Literal step whose first char does not occur in any branch
                if (i != 0 || parsed.Count < 2 || parsed[1].Kind != AtomicStepKind.Literal)
                {
                    return false;
                }

                var anchorFirst = parsed[1].Literal![0];
                foreach (var b in step.Branches!)
                {
                    if (b.AsSpan().IndexOf(anchorFirst) >= 0)
                    {
                        return false;
                    }
                }
            }
        }

        var totalMinWide = 0L;
        for (var i = 0; i < parsed.Count; i++)
        {
            totalMinWide += parsed[i].Min;
        }

        // The offsets below are int sums of step minimums; /.{2147483647}11/ wrapped them negative and
        // the scan sliced past the input. No subject can satisfy such a length, so leave it to the VM.
        if (totalMinWide > int.MaxValue / 2)
        {
            return false;
        }

        var totalMin = (int)totalMinWide;
        minTotalLength = totalMin;

        // Choose anchor strategy if not start-anchored
        if (!hasStart)
        {
            var allFixedBefore = true;
            var fixedOff = 0;
            var bestFixedStep = -1;
            var bestFixedOff = 0;
            var bestFixedScore = int.MinValue;
            for (var i = 0; i < parsed.Count; i++)
            {
                var st = parsed[i];
                if (st.Kind == AtomicStepKind.Literal)
                {
                    if (allFixedBefore)
                    {
                        var score = ScoreAnchorLiteral(st.Literal!);
                        if (score > bestFixedScore)
                        {
                            bestFixedScore = score;
                            bestFixedStep = i;
                            bestFixedOff = fixedOff;
                        }
                    }
                    else if (i == 1 && bestFixedStep < 0)
                    {
                        anchorStepIndex = 1;
                        fixedAnchorOffset = -1;
                        minBeforeAnchor = parsed[0].Min;
                        var after = 0;
                        for (var j = 2; j < parsed.Count; j++)
                        {
                            after += parsed[j].Min;
                        }

                        minAfterAnchor = after;
                        break;
                    }
                }
                if (st.Min != st.Max)
                {
                    allFixedBefore = false;
                }
                else
                {
                    fixedOff += st.Min;
                }
            }
            if (bestFixedStep >= 0)
            {
                anchorStepIndex = bestFixedStep;
                fixedAnchorOffset = bestFixedOff;
                minBeforeAnchor = bestFixedOff;
                var after = 0;
                for (var j = bestFixedStep + 1; j < parsed.Count; j++)
                {
                    after += parsed[j].Min;
                }

                minAfterAnchor = after;
            }
            if (anchorStepIndex < 0)
            {
                return false;
            }
        }

        steps = parsed.ToArray();
        return true;
    }

    private bool TryBuildLiteralAltStep(ReadOnlySpan<EcmaNode> nodes, int id, int captureGroup, out AtomicStep step)
    {
        step = default;
        var branches = new List<string>();
        if (!CollectAltBranches(nodes, id, branches) || branches.Count < 2)
        {
            return false;
        }

        int min = int.MaxValue, max = 0;
        foreach (var b in branches)
        {
            if (!IsUnicodeSafeLiteral(b))
            {
                return false;
            }

            min = Math.Min(min, b.Length);
            max = Math.Max(max, b.Length);
        }

        // Longest first, as the scans take one branch and never return for another: a shorter branch that matches at the
        // same place is a prefix of the longest (forwards, /(a|ab)xy/) or a suffix of it (backwards, /(b|ab)xy/). After
        // the prefix stands a unit of the longest branch, which cannot begin the literal, and the suffix starts later.
        branches.Sort(static (x, y) => y.Length.CompareTo(x.Length));
        step = new(AtomicStepKind.LiteralAlt, null, branches.ToArray(), null, null, min, max, captureGroup);
        return true;
    }

    private static void FlattenSequence(ReadOnlySpan<EcmaNode> nodes, int id, List<int> items)
    {
        var n = nodes[id];
        if (n.Kind == EcmaNodeKind.Sequence)
        {
            FlattenSequence(nodes, n.X, items);
            FlattenSequence(nodes, n.Y, items);
        }
        else
        {
            items.Add(id);
        }
    }

    private static bool TryGetTrailingChar(ReadOnlySpan<EcmaNode> nodes, int id, out char ch)
    {
        var n = nodes[id];
        switch (n.Kind)
        {
            case EcmaNodeKind.Literal:
                if ((n.EffectiveFlags & EcmaScriptFlags.IgnoreCase) == 0 && n.Value <= 0xFFFF)
                {
                    ch = (char)n.Value;
                    return true;
                }
                ch = default;
                return false;
            case EcmaNodeKind.Capture:
                return TryGetTrailingChar(nodes, n.X, out ch);
            case EcmaNodeKind.Repeat:
                if (n.Min >= 1)
                {
                    return TryGetTrailingChar(nodes, n.X, out ch);
                }

                ch = default;
                return false;
            case EcmaNodeKind.Sequence:
                return TryGetTrailingChar(nodes, n.Y, out ch);
            case EcmaNodeKind.Alternative:
                if (TryGetTrailingChar(nodes, n.X, out var left) &&
                    TryGetTrailingChar(nodes, n.Y, out var right) && left == right)
                {
                    ch = left;
                    return true;
                }
                ch = default;
                return false;
            default:
                ch = default;
                return false;
        }
    }

    private bool TryExtractPrefixInfo(
        ReadOnlySpan<EcmaNode> nodes, int root,
        out bool startAnchoredNonMl,
        out string? prefixLit,
        out EcmaFastSet? firstSet)
    {
        startAnchoredNonMl = false;
        prefixLit = null;
        firstSet = null;

        var items = new List<int>();
        FlattenSequence(nodes, root, items);
        if (items.Count == 0)
        {
            return false;
        }

        var firstId = items[0];
        while (nodes[firstId].Kind == EcmaNodeKind.Capture)
        {
            firstId = nodes[firstId].X;
        }

        var first = nodes[firstId];
        if (first.Kind == EcmaNodeKind.Start && (first.EffectiveFlags & EcmaScriptFlags.Multiline) == 0)
        {
            startAnchoredNonMl = true;
            return true;
        }

        using var sb = new ValueStringBuilder();
        for (var i = 0; i < items.Count; i++)
        {
            var cur = items[i];
            while (nodes[cur].Kind == EcmaNodeKind.Capture)
            {
                cur = nodes[cur].X;
            }

            var n = nodes[cur];
            if (n.Kind == EcmaNodeKind.Literal && (n.EffectiveFlags & EcmaScriptFlags.IgnoreCase) == 0)
            {
                sb.AppendScalar(n.Value);
            }
            else
            {
                break;
            }
        }
        if (sb.Length > 0)
        {
            var s = sb.ToString();
            if (IsUnicodeSafeLiteral(s))
            {
                prefixLit = s;
                return true;
            }
        }

        if (first.Kind == EcmaNodeKind.Set)
        {
            var fs = FastSets[firstId];
            if (fs is not null && fs.BmpBitsIsExact)
            {
                firstSet = fs;
                return true;
            }
        }
        else if (first.Kind == EcmaNodeKind.Repeat && first.Min >= 1 && nodes[first.X].Kind == EcmaNodeKind.Set)
        {
            var fs = FastSets[first.X];
            if (fs is not null && fs.BmpBitsIsExact)
            {
                firstSet = fs;
                return true;
            }
        }
        return false;
    }

    private const int MaxStringsPerBranch = 64;
    private const int MaxFirstStrings = 256;

    private StringSearchValues? TryBuildFirstStrings(ReadOnlySpan<EcmaNode> nodes, int root)
    {
        var unicodeAware = _program.Profile.IsUnicodeAware;
        var branches = new List<int>();
        CollectBranches(nodes, root, branches);
        var ignoreCase = false;
        var all = new List<string>();
        var items = new List<int>();
        var members = new List<int>();
        foreach (var branch in branches)
        {
            items.Clear();
            FlattenSequence(nodes, branch, items);
            var prefixes = new List<string> { string.Empty };
            foreach (var item in items)
            {
                var id = item;
                while (nodes[id].Kind == EcmaNodeKind.Capture)
                {
                    id = nodes[id].X;
                }

                var node = nodes[id];
                if (node.Kind is EcmaNodeKind.WordBoundary or EcmaNodeKind.NotWordBoundary or EcmaNodeKind.Lookahead or
                    EcmaNodeKind.NegativeLookahead or EcmaNodeKind.Lookbehind or EcmaNodeKind.NegativeLookbehind)
                {
                    // Zero-width: it only restricts where the strings may sit, and consumes nothing between them.
                    continue;
                }

                members.Clear();
                var atomIgnoreCase = (node.EffectiveFlags & EcmaScriptFlags.IgnoreCase) != 0;
                if (node.Kind == EcmaNodeKind.Literal)
                {
                    members.Add(node.Value);
                }
                else if (node.Kind == EcmaNodeKind.Set && _program.Sets[node.Value] is { StringCount: 0 } set)
                {
                    foreach (var interval in _program.Intervals.Slice(set.IntervalOffset, set.IntervalCount))
                    {
                        for (var point = interval.First; point <= interval.Last && members.Count <= MaxStringsPerBranch; point++)
                        {
                            members.Add(point);
                        }
                    }
                }
                else
                {
                    break;
                }

                if (!AdmitsPrefilter(members, atomIgnoreCase, unicodeAware) || prefixes.Count * members.Count > MaxStringsPerBranch)
                {
                    break;
                }

                ignoreCase |= atomIgnoreCase;
                var next = new List<string>(prefixes.Count * members.Count);
                foreach (var prefix in prefixes)
                {
                    foreach (var member in members)
                    {
                        next.Add(prefix + (char)member);
                    }
                }

                prefixes = next;
            }

            // A branch whose fixed start is shorter than two characters filters no better than FirstChars.
            if (prefixes[0].Length < 2)
            {
                return null;
            }

            all.AddRange(prefixes);
            if (all.Count > MaxFirstStrings)
            {
                return null;
            }
        }

        var distinct = new HashSet<string>(all, StringComparer.Ordinal);
        var strings = new string[distinct.Count];
        distinct.CopyTo(strings);
        return StringSearch.Create(strings,
            ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    }

    private static void CollectBranches(ReadOnlySpan<EcmaNode> nodes, int id, List<int> branches)
    {
        while (nodes[id].Kind == EcmaNodeKind.Capture)
        {
            id = nodes[id].X;
        }

        if (nodes[id].Kind == EcmaNodeKind.Alternative)
        {
            CollectBranches(nodes, nodes[id].X, branches);
            CollectBranches(nodes, nodes[id].Y, branches);
        }
        else
        {
            branches.Add(id);
        }
    }

    // OrdinalIgnoreCase finds every match the specification's Canonicalize admits only where both agree on which
    // characters a point can match: ASCII, where a legacy Canonicalize never leaves ASCII, except k and s under u/v,
    // whose simple case folding also admits KELVIN SIGN and LATIN SMALL LETTER LONG S. Case-sensitive points need only
    // to be whole UTF-16 code units.
    private static bool AdmitsPrefilter(List<int> members, bool ignoreCase, bool unicodeAware)
    {
        if (members.Count == 0)
        {
            return false;
        }

        foreach (var point in members)
        {
            if (ignoreCase ? point >= 0x80 || (unicodeAware && point is 'k' or 'K' or 's' or 'S') : point > 0xFFFF || point is >= 0xD800 and <= 0xDFFF)
            {
                return false;
            }
        }

        return true;
    }

    private const int MaxFirstChars = 2048;
    // Per case-table instance, because the tables are per Unicode version: one slot per mode used to let a Unicode 16
    // program's inverse folds answer for a Unicode 17 program, which lost the 17.0 case pairs from its prefilter.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<EcmaCaseTables, Dictionary<int, List<int>>?[]> InverseFolds = new();

    private SearchValues<char>? TryBuildFirstChars(ReadOnlySpan<EcmaNode> nodes, int root, EcmaCaseTables caseTables)
    {
        var items = new List<int>();
        FlattenSequence(nodes, root, items);
        if (items.Count == 0)
        {
            return null;
        }

        var unicodeAware = _program.Profile.IsUnicodeAware;
        var chars = new HashSet<char>();
        var astral = false;
        Dictionary<int, List<int>>? inverse = null;

        bool Add(int point)
        {
            if (point > 0xFFFF)
            {
                astral = true;
                return true;
            }

            chars.Add((char)point);
            return chars.Count <= MaxFirstChars;
        }

        // Every point whose canonical form is one of the member's: the member itself, its own canonical form, and
        // everything that folds to either. A superset is all a prefilter needs; the VM still verifies the match.
        bool AddVariants(int member, bool ignoreCase)
        {
            if (!Add(member))
            {
                return false;
            }

            if (!ignoreCase)
            {
                return true;
            }

            inverse ??= GetInverseFolds(caseTables, unicodeAware);
            var canonical = EcmaFastSet.Fold(member, unicodeAware, ignoreCase: true, caseTables);
            if (!Add(canonical))
            {
                return false;
            }

            foreach (var key in canonical == member ? new[] { member } : new[] { member, canonical })
            {
                if (inverse.TryGetValue(key, out var sources))
                {
                    foreach (var source in sources)
                    {
                        if (!Add(source))
                        {
                            return false;
                        }
                    }
                }
            }

            return true;
        }

        bool AddAtom(EcmaNode atom)
        {
            var ignoreCase = (atom.EffectiveFlags & EcmaScriptFlags.IgnoreCase) != 0;
            if (atom.Kind == EcmaNodeKind.Literal)
            {
                return AddVariants(atom.Value, ignoreCase);
            }

            var set = _program.Sets[atom.Value];
            if (set.StringCount != 0)
            {
                return false;
            }

            // Every BMP member is added, so a class with more of them than the cap fails anyway: \p{L} used to hash
            // 2,049 characters into the set first.
            var intervals = _program.Intervals.Slice(set.IntervalOffset, set.IntervalCount);
            var bmpMembers = 0L;
            foreach (var interval in intervals)
            {
                if (interval.First <= 0xFFFF)
                {
                    bmpMembers += Math.Min(interval.Last, 0xFFFF) - interval.First + 1;
                }
            }

            if (bmpMembers > MaxFirstChars)
            {
                return false;
            }

            foreach (var interval in intervals)
            {
                if ((long)interval.Last - interval.First >= MaxFirstChars)
                {
                    return false;
                }

                for (var point = interval.First; point <= interval.Last; point++)
                {
                    if (!AddVariants(point, ignoreCase))
                    {
                        return false;
                    }
                }
            }

            return true;
        }

        // The characters an item can start with, through groups, alternations and inner sequences: /(?:abc|def)+/ had
        // no FIRST set and ran the VM at every position. A backreference can start with anything, so it has none.
        // `empty` says whether the item can match the empty string at a position after the input's start. A
        // non-multiline ^ cannot match there at all, so it contributes nothing and does not let the walk continue past
        // it; position 0, where it can, is always tried (FirstCharsTryStart). /(?:^|:|,)(?:\s*\[)+/ otherwise took
        // every space as a candidate, since the ^ branch let \s* lead.
        var startOnly = false;
        bool AddFirst(int id, ReadOnlySpan<EcmaNode> nodes, out bool empty)
        {
            var n = nodes[id];
            switch (n.Kind)
            {
                case EcmaNodeKind.Literal:
                case EcmaNodeKind.Set:
                    empty = false;
                    return AddAtom(n);
                case EcmaNodeKind.Capture:
                    return AddFirst(n.X, nodes, out empty);
                case EcmaNodeKind.Repeat:
                    if (n.Max == 0)
                    {
                        empty = true;
                        return true;
                    }

                    var repeated = AddFirst(n.X, nodes, out var bodyEmpty);
                    empty = bodyEmpty || n.Min == 0;
                    return repeated;
                case EcmaNodeKind.Alternative:
                {
                    var ok = AddFirst(n.X, nodes, out var leftEmpty) & AddFirst(n.Y, nodes, out var rightEmpty);
                    empty = leftEmpty || rightEmpty;
                    return ok;
                }
                case EcmaNodeKind.Sequence:
                {
                    if (!AddFirst(n.X, nodes, out var headEmpty))
                    {
                        empty = false;
                        return false;
                    }

                    if (!headEmpty)
                    {
                        empty = false;
                        return true;
                    }

                    return AddFirst(n.Y, nodes, out empty);
                }
                case EcmaNodeKind.Start when (n.EffectiveFlags & EcmaScriptFlags.Multiline) == 0:
                    startOnly = true;
                    empty = false;
                    return true;
                case EcmaNodeKind.Empty or EcmaNodeKind.Start or EcmaNodeKind.End or EcmaNodeKind.WordBoundary or
                    EcmaNodeKind.NotWordBoundary or EcmaNodeKind.Lookahead or EcmaNodeKind.NegativeLookahead or
                    EcmaNodeKind.Lookbehind or EcmaNodeKind.NegativeLookbehind:
                    empty = true;
                    return true;
                default:
                    empty = false;
                    return false;
            }
        }

        // FIRST set of the sequence: the leading items' characters, through every item that can match empty, up to
        // and including the first that cannot. Zero-width assertions only restrict where a match starts, so they add
        // nothing to a superset and are stepped over. A pattern that can match empty has no FIRST set.
        var mandatory = false;
        foreach (var item in items)
        {
            if (!AddFirst(item, nodes, out var itemEmpty))
            {
                return null;
            }

            if (!itemEmpty)
            {
                mandatory = true;
                break;
            }
        }

        if (!mandatory)
        {
            return null;
        }

        if (astral)
        {
            if (!unicodeAware)
            {
                return null;
            }

            // An astral member starts with one of its high surrogates; admitting them all keeps the superset cheap.
            for (var c = 0xD800; c <= 0xDBFF; c++)
            {
                chars.Add((char)c);
            }
        }

        if (chars.Count == 0)
        {
            return null;
        }

        var array = new char[chars.Count];
        chars.CopyTo(array);
        FirstCharsTryStart = startOnly;
        return System.Buffers.SearchValues.Create(array);
    }

    internal static Dictionary<int, List<int>> GetInverseFolds(EcmaCaseTables caseTables, bool unicodeAware)
    {
        var slots = InverseFolds.GetValue(caseTables, static _ => new Dictionary<int, List<int>>?[2]);
        var slot = unicodeAware ? 1 : 0;
        if (Volatile.Read(ref slots[slot]) is { } cached)
        {
            return cached;
        }

        var inverse = new Dictionary<int, List<int>>();
        foreach (var mapping in unicodeAware ? caseTables.UnicodeFold : caseTables.LegacyUppercase)
        {
            if (!inverse.TryGetValue(mapping.Target, out var sources))
            {
                inverse[mapping.Target] = sources = [];
            }

            sources.Add(mapping.Source);
        }

        Interlocked.CompareExchange(ref slots[slot], inverse, null);
        return slots[slot]!;
    }

    private bool TryExtractRequiredLiteral(
        ReadOnlySpan<EcmaNode> nodes, int root,
        ReadOnlySpan<int> minLengths, ReadOnlySpan<bool> hasAmbiguousRepeat,
        out string? reqLit, out int reqMinOffset, out bool fixedOffset)
    {
        fixedOffset = false;
        reqLit = null;
        reqMinOffset = 0;

        var items = new List<int>();
        FlattenSequence(nodes, root, items);
        if (items.Count < 2)
        {
            return false;
        }

        var minOffset = 0;
        using var sb = new ValueStringBuilder();
        // Keep the runs in one buffer and materialize only the winner. Copying each longer
        // prefix into a string made compilation quadratic in the length of a literal run.
        var bestStart = 0;
        var bestLength = 0;
        var runStart = 0;
        var runOffset = 0;
        var exact = !_program.Profile.IsUnicodeAware;

        for (var i = 0; i < items.Count; i++)
        {
            var id = items[i];
            if (hasAmbiguousRepeat[id])
            {
                return false;
            }

            var cur = id;
            while (nodes[cur].Kind == EcmaNodeKind.Capture)
            {
                cur = nodes[cur].X;
            }

            var n = nodes[cur];
            if (n.Kind == EcmaNodeKind.Literal && (n.EffectiveFlags & EcmaScriptFlags.IgnoreCase) == 0)
            {
                sb.AppendScalar(n.Value);
                if (sb.Length - runStart > bestLength)
                {
                    bestStart = runStart;
                    bestLength = sb.Length - runStart;
                    reqMinOffset = runOffset;
                    fixedOffset = exact;
                }
            }
            else
            {
                // In legacy mode a set or literal consumes one UTF-16 unit. Assertions consume
                // none. Decline variable repeats, compound bodies and all Unicode-aware prefixes.
                exact &= n.Kind switch
                {
                    EcmaNodeKind.Set or EcmaNodeKind.Literal or EcmaNodeKind.Empty or
                    EcmaNodeKind.Start or EcmaNodeKind.End or EcmaNodeKind.WordBoundary or
                    EcmaNodeKind.NotWordBoundary or EcmaNodeKind.Lookahead or EcmaNodeKind.NegativeLookahead or
                    EcmaNodeKind.Lookbehind or EcmaNodeKind.NegativeLookbehind => true,
                    EcmaNodeKind.Repeat => n.Min == n.Max && nodes[n.X].Kind is EcmaNodeKind.Set or EcmaNodeKind.Literal,
                    _ => false
                };
                runStart = sb.Length;
                runOffset = SaturatingAdd(minOffset, minLengths[id]);
            }
            minOffset = SaturatingAdd(minOffset, minLengths[id]);
        }

        if (bestLength == 0)
        {
            return false;
        }

        reqLit = sb.AsSpan().Slice(bestStart, bestLength).ToString();
        return IsUnicodeSafeLiteral(reqLit);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool TrySearch(
        ReadOnlySpan<char> input, int startAt, bool sticky,
        SearchOperation operation, int frames,
        ref ExecutionState state, Span<RegexCapture> groups, out RegexMatchRange match,
        out RegexSearchStatus status)
    {
        switch (_planKind)
        {
            case PlanKind.Literal:
                status = ExecuteLiteral(input, startAt, sticky, operation, ref state, groups, out match);
                return true;
            case PlanKind.LiteralAlternation:
                status = ExecuteLiteralAlternation(input, startAt, sticky, operation, ref state, groups, out match);
                return true;
            case PlanKind.SingleSetRepeat:
                status = ExecuteSingleSetRepeat(input, startAt, sticky, operation, frames, ref state, groups, out match);
                return true;
            case PlanKind.SetRepeatSuffixLiteral:
                status = ExecuteSetRepeatSuffixLiteral(input, startAt, sticky, operation, frames, ref state, groups, out match);
                return true;
            case PlanKind.AtomicSequence:
                status = ExecuteAtomicSequence(input, startAt, sticky, operation, frames, ref state, groups, out match);
                return true;
            default:
                match = default;
                status = default;
                return false;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private bool LiteralEquals(ReadOnlySpan<char> candidate, ReadOnlySpan<char> lit)
        => _literalIgnoreCase ? candidate.Equals(lit, StringComparison.OrdinalIgnoreCase) : candidate.SequenceEqual(lit);

    private RegexSearchStatus ExecuteLiteral(
        ReadOnlySpan<char> input, int startAt, bool sticky,
        SearchOperation operation, ref ExecutionState state,
        Span<RegexCapture> groups, out RegexMatchRange match)
    {
        match = default;
        if (_literalLeadBoundary || _literalTrailBoundary)
        {
            return ExecuteBoundedLiteral(input, startAt, sticky, operation, ref state, groups, out match);
        }

        var lit = _literal.AsSpan();
        var litLen = lit.Length;

        if (_hasEndAnchor && !_endMultiline)
        {
            var pos = input.Length - litLen;
            if (pos < startAt || (sticky && pos != startAt) || (_hasStartAnchor && !_startMultiline && pos != 0) ||
                (_hasStartAnchor && _startMultiline && pos > 0 && !IsLineTerminator(input[pos - 1])))
            {
                if (!TryChargeFast(ref state, startAt, input.Length, 1))
                {
                    return FinishFailure(state, operation, groups);
                }

                return FinishNoMatch(operation, groups);
            }
            if (!TryChargeFast(ref state, startAt, input.Length, Math.Max(1, litLen)))
            {
                return FinishFailure(state, operation, groups);
            }

            if (!LiteralEquals(input.Slice(pos, litLen), lit))
            {
                return FinishNoMatch(operation, groups);
            }

            return CompleteLiteralMatch(pos, input.Length, operation, groups, out match);
        }

        if (_hasStartAnchor && !_startMultiline)
        {
            if (startAt > 0 || input.Length < litLen)
            {
                if (!TryChargeFast(ref state, startAt, input.Length, 1))
                {
                    return FinishFailure(state, operation, groups);
                }

                return FinishNoMatch(operation, groups);
            }
            if (!TryChargeFast(ref state, 0, input.Length, Math.Max(1, litLen)))
            {
                return FinishFailure(state, operation, groups);
            }

            if (!LiteralEquals(input.Slice(0, litLen), lit))
            {
                return FinishNoMatch(operation, groups);
            }

            if (_hasEndAnchor && _endMultiline && litLen < input.Length && !IsLineTerminator(input[litLen]))
            {
                return FinishNoMatch(operation, groups);
            }

            return CompleteLiteralMatch(0, litLen, operation, groups, out match);
        }

        if (sticky)
        {
            if (!TryChargeFast(ref state, startAt, input.Length, Math.Max(1, litLen)))
            {
                return FinishFailure(state, operation, groups);
            }

            if (startAt + litLen > input.Length)
            {
                return FinishNoMatch(operation, groups);
            }

            if (_hasStartAnchor && startAt > 0 && !IsLineTerminator(input[startAt - 1]))
            {
                return FinishNoMatch(operation, groups);
            }

            if (!LiteralEquals(input.Slice(startAt, litLen), lit))
            {
                return FinishNoMatch(operation, groups);
            }

            var end = startAt + litLen;
            if (_hasEndAnchor && end < input.Length && !IsLineTerminator(input[end]))
            {
                return FinishNoMatch(operation, groups);
            }

            return CompleteLiteralMatch(startAt, end, operation, groups, out match);
        }

        // Plain unanchored single-character literal (/a/ in split/replace) stays inline to avoid ScanLiteral's call frame.
        if (litLen == 1 && !_hasStartAnchor && !_hasEndAnchor)
        {
            var c0 = lit[0];
            var rel = _literalIgnoreCase && IsAsciiLetter(c0)
                ? input.Slice(startAt).IndexOfAny((char)(c0 | 0x20), (char)(c0 & ~0x20))
                : input.Slice(startAt).IndexOf(c0);
            if (rel < 0)
            {
                if (!TryChargeFast(ref state, startAt, input.Length, Math.Max(1, input.Length - startAt)))
                {
                    return FinishFailure(state, operation, groups);
                }

                return FinishNoMatch(operation, groups);
            }

            var pos = startAt + rel;
            if (!TryChargeFast(ref state, startAt, input.Length, rel + 1))
            {
                return FinishFailure(state, operation, groups);
            }

            return CompleteLiteralMatch(pos, pos + 1, operation, groups, out match);
        }

        return ScanLiteral(input, startAt, operation, ref state, groups, out match);
    }

    private const int RareCharMinFalseHitGap = 256;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private int IndexOfLiteral(ReadOnlySpan<char> span, ReadOnlySpan<char> lit)
    {
        var litLen = lit.Length;
        if (litLen == 0)
        {
            return 0;
        }

        if (litLen == 1)
        {
            var c0 = lit[0];
            return _literalIgnoreCase && IsAsciiLetter(c0)
                ? span.IndexOfAny((char)(c0 | 0x20), (char)(c0 & ~0x20))
                : span.IndexOf(c0);
        }

#if NET8_0_OR_GREATER
        if (_literalHasTwoAnchors && AdvSimd.Arm64.IsSupported)
        {
            return _literalIgnoreCase
                ? IndexOfTwoAnchorArm64<IgnoreCaseScan>(span, lit, _literalAnchor0Offset, _literalAnchor1Offset, _literalAnchor0Char, _literalAnchor1Char)
                : IndexOfTwoAnchorArm64<OrdinalScan>(span, lit, _literalAnchor0Offset, _literalAnchor1Offset, _literalAnchor0Char, _literalAnchor1Char);
        }

        if (_literalHasTwoAnchors && (Avx2.IsSupported || Sse2.IsSupported))
        {
            return _literalIgnoreCase
                ? IndexOfTwoAnchorIgnoreCase(span, lit, _literalAnchor0Offset, _literalAnchor1Offset, _literalAnchor0Char, _literalAnchor1Char)
                : IndexOfTwoAnchorOrdinal(span, lit, _literalAnchor0Offset, _literalAnchor1Offset, _literalAnchor0Char, _literalAnchor1Char);
        }
#endif

        return span.IndexOfAny(_literalSearchValues ??= StringSearch.Create([_literal],
            _literalIgnoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal));
    }

#if NET8_0_OR_GREATER
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool VerifyOrdinalAt(ReadOnlySpan<char> span, int pos, ReadOnlySpan<char> lit, int off0, int off1)
    {
        if (lit.Length == 2)
        {
            return true;
        }

        if (lit.Length == 3)
        {
            var mid = 3 - off0 - off1;
            return span[pos + mid] == lit[mid];
        }

        return span.Slice(pos, lit.Length).SequenceEqual(lit);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool VerifyIgnoreCaseAt(ReadOnlySpan<char> span, int pos, ReadOnlySpan<char> lit, int off0, int off1)
    {
        if (lit.Length == 2)
        {
            return true;
        }

        if (lit.Length == 3)
        {
            var mid = 3 - off0 - off1;
            var expected = lit[mid];
            var actual = span[pos + mid];
            return IsAsciiLetter(expected)
                ? (actual | 0x20) == (expected | 0x20)
                : actual == expected;
        }

        return span.Slice(pos, lit.Length).Equals(lit, StringComparison.OrdinalIgnoreCase);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint UnswapPackMask(uint mask)
        => (mask & 0xFF0000FFu) | ((mask & 0x0000FF00u) << 8) | ((mask & 0x00FF0000u) >> 8);

    // Two-anchor SIMD scan for case-sensitive literals whose two anchors lie in 0x01..0xFE.
    // On AVX2 over >= 64 positions, starts with a 4-load/64-char 1-anchor scan on the rarest char (half the loads,
    // zero PackUnsignedSaturate) and switches to a 64-char unrolled 2-anchor packed scan after 6 false positives.
    private static int IndexOfTwoAnchorOrdinal(ReadOnlySpan<char> span, ReadOnlySpan<char> lit, int off0, int off1, char c0, char c1)
    {
        var maxStart = span.Length - lit.Length;
        if (maxStart < 0)
        {
            return -1;
        }

        ref var srcRef = ref Unsafe.As<char, short>(ref MemoryMarshal.GetReference(span));
        var uOff0 = (nuint)off0;
        var uOff1 = (nuint)off1;

        if (Avx2.IsSupported && maxStart >= 31)
        {
            nuint i = 0;
            if (maxStart >= 63)
            {
                var last64 = (nuint)(maxStart - 63);
                var t0_16 = Vector256.Create((short)c0);
                var falsePositives = 0;
                while (i <= last64)
                {
                    var eq0 = Avx2.CompareEqual(Vector256.LoadUnsafe(ref srcRef, i + uOff0), t0_16);
                    var eq1 = Avx2.CompareEqual(Vector256.LoadUnsafe(ref srcRef, i + uOff0 + 16), t0_16);
                    var eq2 = Avx2.CompareEqual(Vector256.LoadUnsafe(ref srcRef, i + uOff0 + 32), t0_16);
                    var eq3 = Avx2.CompareEqual(Vector256.LoadUnsafe(ref srcRef, i + uOff0 + 48), t0_16);
                    var any = Avx2.Or(Avx2.Or(eq0, eq1), Avx2.Or(eq2, eq3));
                    if (!Avx.TestZ(any.AsByte(), any.AsByte()))
                    {
                        var m01 = (uint)Avx2.MoveMask(Avx2.PackSignedSaturate(eq0, eq1));
                        if (m01 != 0)
                        {
                            m01 = UnswapPackMask(m01);
                            do
                            {
                                var pos = (int)i + BitOperations.TrailingZeroCount(m01);
                                if (span[pos + off1] == c1 && VerifyOrdinalAt(span, pos, lit, off0, off1))
                                {
                                    return pos;
                                }

                                falsePositives++;
                                m01 &= m01 - 1;
                            } while (m01 != 0);
                        }

                        var m23 = (uint)Avx2.MoveMask(Avx2.PackSignedSaturate(eq2, eq3));
                        if (m23 != 0)
                        {
                            m23 = UnswapPackMask(m23);
                            do
                            {
                                var pos = (int)i + 32 + BitOperations.TrailingZeroCount(m23);
                                if (span[pos + off1] == c1 && VerifyOrdinalAt(span, pos, lit, off0, off1))
                                {
                                    return pos;
                                }

                                falsePositives++;
                                m23 &= m23 - 1;
                            } while (m23 != 0);
                        }

                        if (falsePositives >= 6)
                        {
                            i += 64;
                            goto TwoAnchorAvx2;
                        }
                    }

                    i += 64;
                }

                goto TailAvx2;

            TwoAnchorAvx2:
                var t0 = Vector256.Create((byte)c0);
                var t1 = Vector256.Create((byte)c1);
                while (i <= last64)
                {
                    var p0a = Avx2.PackUnsignedSaturate(
                        Vector256.LoadUnsafe(ref srcRef, i + uOff0),
                        Vector256.LoadUnsafe(ref srcRef, i + uOff0 + 16));
                    var p1a = Avx2.PackUnsignedSaturate(
                        Vector256.LoadUnsafe(ref srcRef, i + uOff1),
                        Vector256.LoadUnsafe(ref srcRef, i + uOff1 + 16));
                    var eqA = Avx2.And(Avx2.CompareEqual(p0a, t0), Avx2.CompareEqual(p1a, t1));

                    var p0b = Avx2.PackUnsignedSaturate(
                        Vector256.LoadUnsafe(ref srcRef, i + uOff0 + 32),
                        Vector256.LoadUnsafe(ref srcRef, i + uOff0 + 48));
                    var p1b = Avx2.PackUnsignedSaturate(
                        Vector256.LoadUnsafe(ref srcRef, i + uOff1 + 32),
                        Vector256.LoadUnsafe(ref srcRef, i + uOff1 + 48));
                    var eqB = Avx2.And(Avx2.CompareEqual(p0b, t0), Avx2.CompareEqual(p1b, t1));

                    var any = Avx2.Or(eqA, eqB);
                    if (!Avx.TestZ(any, any))
                    {
                        var maskA = (uint)Avx2.MoveMask(eqA);
                        if (maskA != 0)
                        {
                            maskA = UnswapPackMask(maskA);
                            do
                            {
                                var pos = (int)i + BitOperations.TrailingZeroCount(maskA);
                                if (VerifyOrdinalAt(span, pos, lit, off0, off1))
                                {
                                    return pos;
                                }

                                maskA &= maskA - 1;
                            } while (maskA != 0);
                        }

                        var maskB = (uint)Avx2.MoveMask(eqB);
                        if (maskB != 0)
                        {
                            maskB = UnswapPackMask(maskB);
                            do
                            {
                                var pos = (int)i + 32 + BitOperations.TrailingZeroCount(maskB);
                                if (VerifyOrdinalAt(span, pos, lit, off0, off1))
                                {
                                    return pos;
                                }

                                maskB &= maskB - 1;
                            } while (maskB != 0);
                        }
                    }

                    i += 64;
                }
            }

        TailAvx2:
            var vt0 = Vector256.Create((byte)c0);
            var vt1 = Vector256.Create((byte)c1);
            var last32 = (nuint)(maxStart - 31);
            while (true)
            {
                if (i > last32)
                {
                    i = last32;
                }

                var p0 = Avx2.PackUnsignedSaturate(
                    Vector256.LoadUnsafe(ref srcRef, i + uOff0),
                    Vector256.LoadUnsafe(ref srcRef, i + uOff0 + 16));
                var p1 = Avx2.PackUnsignedSaturate(
                    Vector256.LoadUnsafe(ref srcRef, i + uOff1),
                    Vector256.LoadUnsafe(ref srcRef, i + uOff1 + 16));
                var eq = Avx2.And(Avx2.CompareEqual(p0, vt0), Avx2.CompareEqual(p1, vt1));
                var mask = (uint)Avx2.MoveMask(eq);
                if (mask != 0)
                {
                    mask = UnswapPackMask(mask);
                    do
                    {
                        var pos = (int)i + BitOperations.TrailingZeroCount(mask);
                        if (VerifyOrdinalAt(span, pos, lit, off0, off1))
                        {
                            return pos;
                        }

                        mask &= mask - 1;
                    } while (mask != 0);
                }

                if (i == last32)
                {
                    return -1;
                }

                i += 32;
            }
        }

        if (Sse2.IsSupported && maxStart >= 15)
        {
            var t0 = Vector128.Create((byte)c0);
            var t1 = Vector128.Create((byte)c1);
            var last = (nuint)(maxStart - 15);
            nuint i = 0;
            while (true)
            {
                var p0 = Sse2.PackUnsignedSaturate(
                    Vector128.LoadUnsafe(ref srcRef, i + uOff0),
                    Vector128.LoadUnsafe(ref srcRef, i + uOff0 + 8));
                var p1 = Sse2.PackUnsignedSaturate(
                    Vector128.LoadUnsafe(ref srcRef, i + uOff1),
                    Vector128.LoadUnsafe(ref srcRef, i + uOff1 + 8));
                var eq = Sse2.And(Sse2.CompareEqual(p0, t0), Sse2.CompareEqual(p1, t1));
                var mask = (uint)Sse2.MoveMask(eq);
                while (mask != 0)
                {
                    var pos = (int)i + BitOperations.TrailingZeroCount(mask);
                    if (VerifyOrdinalAt(span, pos, lit, off0, off1))
                    {
                        return pos;
                    }

                    mask &= mask - 1;
                }

                if (i == last)
                {
                    return -1;
                }

                i += 16;
                if (i > last)
                {
                    i = last;
                }
            }
        }

        for (var pos = 0; pos <= maxStart; pos++)
        {
            if (span[pos + off0] == c0 && span[pos + off1] == c1 && VerifyOrdinalAt(span, pos, lit, off0, off1))
            {
                return pos;
            }
        }

        return -1;
    }

    // Two-anchor SIMD scan for ASCII case-insensitive literals (0x01..0x7F).
    // Starts in a 4-load/64-char 1-anchor loop on the rarest char (no PackUnsignedSaturate) and switches to a
    // 64-char unrolled 2-anchor packed loop after 6 false positives.
    private static int IndexOfTwoAnchorIgnoreCase(ReadOnlySpan<char> span, ReadOnlySpan<char> lit, int off0, int off1, char c0, char c1)
    {
        var maxStart = span.Length - lit.Length;
        if (maxStart < 0)
        {
            return -1;
        }

        var m0Byte = IsAsciiLetter(c0) ? (byte)0x20 : (byte)0x00;
        var m1Byte = IsAsciiLetter(c1) ? (byte)0x20 : (byte)0x00;
        var t0Byte = (byte)(c0 | m0Byte);
        var t1Byte = (byte)(c1 | m1Byte);

        ref var srcRef = ref Unsafe.As<char, short>(ref MemoryMarshal.GetReference(span));
        var uOff0 = (nuint)off0;
        var uOff1 = (nuint)off1;

        if (Avx2.IsSupported && maxStart >= 31)
        {
            nuint i = 0;
            if (maxStart >= 63)
            {
                var last64 = (nuint)(maxStart - 63);
                var m0_16 = Vector256.Create((short)m0Byte);
                var t0_16 = Vector256.Create((short)t0Byte);
                var falsePositives = 0;
                while (i <= last64)
                {
                    var eq0 = Avx2.CompareEqual(Avx2.Or(Vector256.LoadUnsafe(ref srcRef, i + uOff0), m0_16), t0_16);
                    var eq1 = Avx2.CompareEqual(Avx2.Or(Vector256.LoadUnsafe(ref srcRef, i + uOff0 + 16), m0_16), t0_16);
                    var eq2 = Avx2.CompareEqual(Avx2.Or(Vector256.LoadUnsafe(ref srcRef, i + uOff0 + 32), m0_16), t0_16);
                    var eq3 = Avx2.CompareEqual(Avx2.Or(Vector256.LoadUnsafe(ref srcRef, i + uOff0 + 48), m0_16), t0_16);
                    var any = Avx2.Or(Avx2.Or(eq0, eq1), Avx2.Or(eq2, eq3));
                    if (!Avx.TestZ(any.AsByte(), any.AsByte()))
                    {
                        var m01 = (uint)Avx2.MoveMask(Avx2.PackSignedSaturate(eq0, eq1));
                        if (m01 != 0)
                        {
                            m01 = UnswapPackMask(m01);
                            do
                            {
                                var pos = (int)i + BitOperations.TrailingZeroCount(m01);
                                if ((span[pos + off1] | m1Byte) == t1Byte && VerifyIgnoreCaseAt(span, pos, lit, off0, off1))
                                {
                                    return pos;
                                }

                                falsePositives++;
                                m01 &= m01 - 1;
                            } while (m01 != 0);
                        }

                        var m23 = (uint)Avx2.MoveMask(Avx2.PackSignedSaturate(eq2, eq3));
                        if (m23 != 0)
                        {
                            m23 = UnswapPackMask(m23);
                            do
                            {
                                var pos = (int)i + 32 + BitOperations.TrailingZeroCount(m23);
                                if ((span[pos + off1] | m1Byte) == t1Byte && VerifyIgnoreCaseAt(span, pos, lit, off0, off1))
                                {
                                    return pos;
                                }

                                falsePositives++;
                                m23 &= m23 - 1;
                            } while (m23 != 0);
                        }

                        if (falsePositives >= 6)
                        {
                            i += 64;
                            goto TwoAnchorAvx2;
                        }
                    }

                    i += 64;
                }

                goto TailAvx2;

            TwoAnchorAvx2:
                var m0 = Vector256.Create(m0Byte);
                var m1 = Vector256.Create(m1Byte);
                var t0 = Vector256.Create(t0Byte);
                var t1 = Vector256.Create(t1Byte);
                while (i <= last64)
                {
                    var p0a = Avx2.Or(Avx2.PackUnsignedSaturate(
                        Vector256.LoadUnsafe(ref srcRef, i + uOff0),
                        Vector256.LoadUnsafe(ref srcRef, i + uOff0 + 16)), m0);
                    var p1a = Avx2.Or(Avx2.PackUnsignedSaturate(
                        Vector256.LoadUnsafe(ref srcRef, i + uOff1),
                        Vector256.LoadUnsafe(ref srcRef, i + uOff1 + 16)), m1);
                    var eqA = Avx2.And(Avx2.CompareEqual(p0a, t0), Avx2.CompareEqual(p1a, t1));

                    var p0b = Avx2.Or(Avx2.PackUnsignedSaturate(
                        Vector256.LoadUnsafe(ref srcRef, i + uOff0 + 32),
                        Vector256.LoadUnsafe(ref srcRef, i + uOff0 + 48)), m0);
                    var p1b = Avx2.Or(Avx2.PackUnsignedSaturate(
                        Vector256.LoadUnsafe(ref srcRef, i + uOff1 + 32),
                        Vector256.LoadUnsafe(ref srcRef, i + uOff1 + 48)), m1);
                    var eqB = Avx2.And(Avx2.CompareEqual(p0b, t0), Avx2.CompareEqual(p1b, t1));

                    var any = Avx2.Or(eqA, eqB);
                    if (!Avx.TestZ(any, any))
                    {
                        var maskA = (uint)Avx2.MoveMask(eqA);
                        if (maskA != 0)
                        {
                            maskA = UnswapPackMask(maskA);
                            do
                            {
                                var pos = (int)i + BitOperations.TrailingZeroCount(maskA);
                                if (VerifyIgnoreCaseAt(span, pos, lit, off0, off1))
                                {
                                    return pos;
                                }

                                maskA &= maskA - 1;
                            } while (maskA != 0);
                        }

                        var maskB = (uint)Avx2.MoveMask(eqB);
                        if (maskB != 0)
                        {
                            maskB = UnswapPackMask(maskB);
                            do
                            {
                                var pos = (int)i + 32 + BitOperations.TrailingZeroCount(maskB);
                                if (VerifyIgnoreCaseAt(span, pos, lit, off0, off1))
                                {
                                    return pos;
                                }

                                maskB &= maskB - 1;
                            } while (maskB != 0);
                        }
                    }

                    i += 64;
                }
            }

        TailAvx2:
            var vm0 = Vector256.Create(m0Byte);
            var vm1 = Vector256.Create(m1Byte);
            var vt0 = Vector256.Create(t0Byte);
            var vt1 = Vector256.Create(t1Byte);
            var last32 = (nuint)(maxStart - 31);
            while (true)
            {
                if (i > last32)
                {
                    i = last32;
                }

                var p0 = Avx2.Or(Avx2.PackUnsignedSaturate(
                    Vector256.LoadUnsafe(ref srcRef, i + uOff0),
                    Vector256.LoadUnsafe(ref srcRef, i + uOff0 + 16)), vm0);
                var p1 = Avx2.Or(Avx2.PackUnsignedSaturate(
                    Vector256.LoadUnsafe(ref srcRef, i + uOff1),
                    Vector256.LoadUnsafe(ref srcRef, i + uOff1 + 16)), vm1);
                var eq = Avx2.And(Avx2.CompareEqual(p0, vt0), Avx2.CompareEqual(p1, vt1));
                var mask = (uint)Avx2.MoveMask(eq);
                if (mask != 0)
                {
                    mask = UnswapPackMask(mask);
                    do
                    {
                        var pos = (int)i + BitOperations.TrailingZeroCount(mask);
                        if (VerifyIgnoreCaseAt(span, pos, lit, off0, off1))
                        {
                            return pos;
                        }

                        mask &= mask - 1;
                    } while (mask != 0);
                }

                if (i == last32)
                {
                    return -1;
                }

                i += 32;
            }
        }

        if (Sse2.IsSupported && maxStart >= 15)
        {
            var m0 = Vector128.Create(m0Byte);
            var m1 = Vector128.Create(m1Byte);
            var t0 = Vector128.Create(t0Byte);
            var t1 = Vector128.Create(t1Byte);
            var last = (nuint)(maxStart - 15);
            nuint i = 0;
            while (true)
            {
                var p0 = Sse2.Or(Sse2.PackUnsignedSaturate(
                    Vector128.LoadUnsafe(ref srcRef, i + uOff0),
                    Vector128.LoadUnsafe(ref srcRef, i + uOff0 + 8)), m0);
                var p1 = Sse2.Or(Sse2.PackUnsignedSaturate(
                    Vector128.LoadUnsafe(ref srcRef, i + uOff1),
                    Vector128.LoadUnsafe(ref srcRef, i + uOff1 + 8)), m1);
                var eq = Sse2.And(Sse2.CompareEqual(p0, t0), Sse2.CompareEqual(p1, t1));
                var mask = (uint)Sse2.MoveMask(eq);
                while (mask != 0)
                {
                    var pos = (int)i + BitOperations.TrailingZeroCount(mask);
                    if (VerifyIgnoreCaseAt(span, pos, lit, off0, off1))
                    {
                        return pos;
                    }

                    mask &= mask - 1;
                }

                if (i == last)
                {
                    return -1;
                }

                i += 16;
                if (i > last)
                {
                    i = last;
                }
            }
        }

        for (var pos = 0; pos <= maxStart; pos++)
        {
            if ((span[pos + off0] | m0Byte) == t0Byte && (span[pos + off1] | m1Byte) == t1Byte &&
                VerifyIgnoreCaseAt(span, pos, lit, off0, off1))
            {
                return pos;
            }
        }

        return -1;
    }

    // Type arguments of IndexOfTwoAnchorArm64: the JIT compiles a copy per struct, so neither copy tests the case mode.
    private readonly struct OrdinalScan;
    private readonly struct IgnoreCaseScan;

    // The two-anchor scan for Arm64, shaped like the AVX2 one: 32 positions at a time on the rarest char alone, then on
    // both anchors after 6 false positives. It compares 16-bit units: NEON narrows one vector per instruction, so packing
    // to bytes first costs as many instructions as it saves.
    private static int IndexOfTwoAnchorArm64<TCase>(ReadOnlySpan<char> span, ReadOnlySpan<char> lit, int off0, int off1, char c0, char c1)
        where TCase : struct
    {
        var maxStart = span.Length - lit.Length;
        if (maxStart < 0)
        {
            return -1;
        }

        var fold0 = typeof(TCase) == typeof(IgnoreCaseScan) && IsAsciiLetter(c0) ? (ushort)0x20 : (ushort)0;
        var fold1 = typeof(TCase) == typeof(IgnoreCaseScan) && IsAsciiLetter(c1) ? (ushort)0x20 : (ushort)0;
        var target0 = (ushort)(c0 | fold0);
        var target1 = (ushort)(c1 | fold1);

        if (maxStart < 7)
        {
            for (var pos = 0; pos <= maxStart; pos++)
            {
                if ((span[pos + off0] | fold0) == target0 && (span[pos + off1] | fold1) == target1 &&
                    VerifyAt<TCase>(span, pos, lit, off0, off1))
                {
                    return pos;
                }
            }

            return -1;
        }

        ref var anchor0 = ref Unsafe.Add(ref Unsafe.As<char, ushort>(ref MemoryMarshal.GetReference(span)), off0);
        ref var anchor1 = ref Unsafe.Add(ref Unsafe.As<char, ushort>(ref MemoryMarshal.GetReference(span)), off1);
        var f0 = Vector128.Create(fold0);
        var f1 = Vector128.Create(fold1);
        var t0 = Vector128.Create(target0);
        var t1 = Vector128.Create(target1);
        nuint i = 0;

        if (maxStart >= 31)
        {
            var last32 = (nuint)(maxStart - 31);
            var falsePositives = 0;
            while (i <= last32 && falsePositives < 6)
            {
                var a = EqualUnits<TCase>(ref anchor0, i, f0, t0);
                var b = EqualUnits<TCase>(ref anchor0, i + 8, f0, t0);
                var c = EqualUnits<TCase>(ref anchor0, i + 16, f0, t0);
                var d = EqualUnits<TCase>(ref anchor0, i + 24, f0, t0);
                if ((a | b | c | d) != Vector128<ushort>.Zero)
                {
                    for (var mask = HitMask(a, b); mask != 0; mask &= mask - 1)
                    {
                        var pos = (int)i + (BitOperations.TrailingZeroCount(mask) >> 2);
                        if ((span[pos + off1] | fold1) == target1 && VerifyAt<TCase>(span, pos, lit, off0, off1))
                        {
                            return pos;
                        }

                        falsePositives++;
                    }

                    for (var mask = HitMask(c, d); mask != 0; mask &= mask - 1)
                    {
                        var pos = (int)i + 16 + (BitOperations.TrailingZeroCount(mask) >> 2);
                        if ((span[pos + off1] | fold1) == target1 && VerifyAt<TCase>(span, pos, lit, off0, off1))
                        {
                            return pos;
                        }

                        falsePositives++;
                    }
                }

                i += 32;
            }

            while (i <= last32)
            {
                var a = EqualUnits<TCase>(ref anchor0, i, f0, t0) & EqualUnits<TCase>(ref anchor1, i, f1, t1);
                var b = EqualUnits<TCase>(ref anchor0, i + 8, f0, t0) & EqualUnits<TCase>(ref anchor1, i + 8, f1, t1);
                var c = EqualUnits<TCase>(ref anchor0, i + 16, f0, t0) & EqualUnits<TCase>(ref anchor1, i + 16, f1, t1);
                var d = EqualUnits<TCase>(ref anchor0, i + 24, f0, t0) & EqualUnits<TCase>(ref anchor1, i + 24, f1, t1);
                if ((a | b | c | d) != Vector128<ushort>.Zero)
                {
                    for (var mask = HitMask(a, b); mask != 0; mask &= mask - 1)
                    {
                        var pos = (int)i + (BitOperations.TrailingZeroCount(mask) >> 2);
                        if (VerifyAt<TCase>(span, pos, lit, off0, off1))
                        {
                            return pos;
                        }
                    }

                    for (var mask = HitMask(c, d); mask != 0; mask &= mask - 1)
                    {
                        var pos = (int)i + 16 + (BitOperations.TrailingZeroCount(mask) >> 2);
                        if (VerifyAt<TCase>(span, pos, lit, off0, off1))
                        {
                            return pos;
                        }
                    }
                }

                i += 32;
            }
        }

        // The tail, or all of a short subject: 8 positions at a time, the last block overlapping the one before it.
        var last8 = (nuint)(maxStart - 7);
        while (i <= (nuint)maxStart)
        {
            if (i > last8)
            {
                i = last8;
            }

            var eq = EqualUnits<TCase>(ref anchor0, i, f0, t0) & EqualUnits<TCase>(ref anchor1, i, f1, t1);
            if (eq != Vector128<ushort>.Zero)
            {
                for (var mask = HitMask(eq, Vector128<ushort>.Zero); mask != 0; mask &= mask - 1)
                {
                    var pos = (int)i + (BitOperations.TrailingZeroCount(mask) >> 2);
                    if (VerifyAt<TCase>(span, pos, lit, off0, off1))
                    {
                        return pos;
                    }
                }
            }

            i += 8;
        }

        return -1;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<ushort> EqualUnits<TCase>(ref ushort source, nuint offset, Vector128<ushort> fold, Vector128<ushort> target)
        where TCase : struct
    {
        var units = Vector128.LoadUnsafe(ref source, offset);
        return Vector128.Equals(typeof(TCase) == typeof(IgnoreCaseScan) ? units | fold : units, target);
    }

    // One bit per matching unit of two compare results, 4 bits apart: NEON has no move-mask.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ulong HitMask(Vector128<ushort> low, Vector128<ushort> high)
        => AdvSimd.ShiftRightLogicalNarrowingLower(AdvSimd.Arm64.UnzipEven(low.AsByte(), high.AsByte()).AsUInt16(), 4)
            .AsUInt64().ToScalar() & 0x1111_1111_1111_1111UL;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool VerifyAt<TCase>(ReadOnlySpan<char> span, int pos, ReadOnlySpan<char> lit, int off0, int off1)
        where TCase : struct
        => typeof(TCase) == typeof(IgnoreCaseScan)
            ? VerifyIgnoreCaseAt(span, pos, lit, off0, off1)
            : VerifyOrdinalAt(span, pos, lit, off0, off1);
#endif

    // The unanchored literal scan, kept out of ExecuteLiteral: its search lanes inline into a frame of several hundred
    // bytes the method zeroes on entry, which every anchored or sticky literal search paid before failing at its one
    // position (/^aaaaaaaaaa/ took 20 ns, most of it that prologue).
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private RegexSearchStatus ScanLiteral(
        ReadOnlySpan<char> input, int startAt, SearchOperation operation, ref ExecutionState state,
        Span<RegexCapture> groups, out RegexMatchRange match)
    {
        match = default;
        var lit = _literal.AsSpan();
        var litLen = lit.Length;
        var searchPos = startAt;
        var maxStartPos = input.Length - litLen;
        // On platforms without the two-anchor SIMD scanner (netstandard2.0, no SIMD), a rare-character pre-pass
        // accelerates case-sensitive literals whose rarest char is sparse in the subject.
        var useSimdTwoAnchor = false;
#if NET8_0_OR_GREATER
        useSimdTwoAnchor = _literalHasTwoAnchors && (Avx2.IsSupported || Sse2.IsSupported || AdvSimd.Arm64.IsSupported);
#endif
        if (!useSimdTwoAnchor && _hasRareLiteralChar && !_hasStartAnchor && !_hasEndAnchor && maxStartPos - searchPos >= 64)
        {
            var rareChar = _literalRareChar;
            var rareOff = _literalRareOffset;
            var falsePositives = 0;
            while (searchPos <= maxStartPos)
            {
                var rel = input.Slice(searchPos + rareOff, maxStartPos - searchPos + 1).IndexOf(rareChar);
                if (rel < 0)
                {
                    if (!TryChargeFast(ref state, startAt, input.Length, Math.Max(1, input.Length - startAt)))
                    {
                        return FinishFailure(state, operation, groups);
                    }

                    return FinishNoMatch(operation, groups);
                }
                var pos = searchPos + rel;
                if (input.Slice(pos, litLen).SequenceEqual(lit))
                {
                    var end = pos + litLen;
                    if (!TryChargeFast(ref state, startAt, input.Length, Math.Max(1, end - startAt)))
                    {
                        return FinishFailure(state, operation, groups);
                    }

                    return CompleteLiteralMatch(pos, end, operation, groups, out match);
                }
                searchPos = pos + 1;
                if (rel < RareCharMinFalseHitGap)
                {
                    if (falsePositives == 0)
                    {
                        searchPos = startAt;
                    }

                    break;
                }

                if (++falsePositives >= 8)
                {
                    break;
                }
            }
        }

        while (searchPos <= maxStartPos)
        {
            var rel = IndexOfLiteral(input.Slice(searchPos), lit);
            if (rel < 0)
            {
                if (!TryChargeFast(ref state, startAt, input.Length, Math.Max(1, input.Length - startAt)))
                {
                    return FinishFailure(state, operation, groups);
                }

                return FinishNoMatch(operation, groups);
            }
            var pos = searchPos + rel;
            var end = pos + litLen;
            var startOk = !_hasStartAnchor || pos == 0 || IsLineTerminator(input[pos - 1]);
            var endOk = !_hasEndAnchor || end == input.Length || IsLineTerminator(input[end]);
            if (startOk && endOk)
            {
                if (!TryChargeFast(ref state, startAt, input.Length, Math.Max(1, end - startAt)))
                {
                    return FinishFailure(state, operation, groups);
                }

                return CompleteLiteralMatch(pos, end, operation, groups, out match);
            }
            searchPos = pos + 1;
        }

        if (!TryChargeFast(ref state, startAt, input.Length, Math.Max(1, input.Length - startAt)))
        {
            return FinishFailure(state, operation, groups);
        }

        return FinishNoMatch(operation, groups);
    }

    // The literal plan with \b on one or both sides (no anchors): each hit of the literal is a match when the boundary
    // holds there, so no hit starts the VM.
    private RegexSearchStatus ExecuteBoundedLiteral(
        ReadOnlySpan<char> input, int startAt, bool sticky,
        SearchOperation operation, ref ExecutionState state,
        Span<RegexCapture> groups, out RegexMatchRange match)
    {
        match = default;
        var lit = _literal.AsSpan();
        var litLen = lit.Length;
        if (sticky)
        {
            if (!TryChargeFast(ref state, startAt, input.Length, Math.Max(1, litLen)))
            {
                return FinishFailure(state, operation, groups);
            }

            if (startAt + litLen <= input.Length && LiteralEquals(input.Slice(startAt, litLen), lit) &&
                BoundariesHold(input, startAt, startAt + litLen))
            {
                return CompleteLiteralMatch(startAt, startAt + litLen, operation, groups, out match);
            }

            return FinishNoMatch(operation, groups);
        }

        var searchPos = startAt;
        while (searchPos + litLen <= input.Length)
        {
            var rel = IndexOfLiteral(input.Slice(searchPos), lit);
            if (rel < 0)
            {
                break;
            }

            var pos = searchPos + rel;
            var end = pos + litLen;
            if (BoundariesHold(input, pos, end))
            {
                if (!TryChargeFast(ref state, startAt, input.Length, Math.Max(1, end - startAt)))
                {
                    return FinishFailure(state, operation, groups);
                }

                return CompleteLiteralMatch(pos, end, operation, groups, out match);
            }

            searchPos = pos + 1;
        }

        if (!TryChargeFast(ref state, startAt, input.Length, Math.Max(1, input.Length - startAt)))
        {
            return FinishFailure(state, operation, groups);
        }

        return FinishNoMatch(operation, groups);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private bool BoundariesHold(ReadOnlySpan<char> input, int start, int end)
    {
        if (_literalLeadBoundary && (start > 0 && IsAsciiWordChar(input[start - 1])) == IsAsciiWordChar(input[start]))
        {
            return false;
        }

        return !_literalTrailBoundary || IsAsciiWordChar(input[end - 1]) != (end < input.Length && IsAsciiWordChar(input[end]));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private RegexSearchStatus CompleteLiteralMatch(
        int start, int end, SearchOperation operation,
        Span<RegexCapture> groups, out RegexMatchRange match)
    {
        match = new(start, end - start);
        if (operation == SearchOperation.Captures)
        {
            groups[0] = new(true, start, end - start);
            if (_program.GroupCount > 1)
            {
                groups.Slice(1, _program.GroupCount - 1).Clear();
                foreach (var cap in _literalCaptures)
                {
                    groups[cap.Group] = new(true, start + cap.RelStart, cap.RelLength);
                }
            }
        }
        return RegexSearchStatus.Match;
    }

    private RegexSearchStatus ExecuteLiteralAlternation(
        ReadOnlySpan<char> input, int startAt, bool sticky,
        SearchOperation operation, ref ExecutionState state,
        Span<RegexCapture> groups, out RegexMatchRange match)
    {
        match = default;
        var branches = _altBranches;
        var comparison = _altIgnoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

        if (sticky)
        {
            var tail = input.Slice(startAt);
            for (var i = 0; i < branches.Length; i++)
            {
                var b = branches[i];
                if (_altIgnoreCase ? tail.StartsWith(b.AsSpan(), comparison) : tail.StartsWith(b.AsSpan()))
                {
                    if (!TryChargeFast(ref state, startAt, input.Length, Math.Max(1, b.Length)))
                    {
                        return FinishFailure(state, operation, groups);
                    }

                    return CompleteSimpleMatch(startAt, startAt + b.Length, 0, operation, groups, out match);
                }
            }
            if (!TryChargeFast(ref state, startAt, input.Length, 1))
            {
                return FinishFailure(state, operation, groups);
            }

            return FinishNoMatch(operation, groups);
        }

        var searchPos = startAt;
        if (_altFirstCharValues is { } firstSv && input.Length - searchPos >= 32)
        {
            var falsePositives = 0;
            while (searchPos < input.Length)
            {
                var relFirst = input.Slice(searchPos).IndexOfAny(firstSv);
                if (relFirst < 0)
                {
                    if (!TryChargeFast(ref state, startAt, input.Length, Math.Max(1, input.Length - startAt)))
                    {
                        return FinishFailure(state, operation, groups);
                    }

                    return FinishNoMatch(operation, groups);
                }
                var cand = searchPos + relFirst;
                var candSlice = input.Slice(cand);
                for (var i = 0; i < branches.Length; i++)
                {
                    var b = branches[i];
                    if (candSlice.StartsWith(b.AsSpan()))
                    {
                        var end = cand + b.Length;
                        if (!TryChargeFast(ref state, startAt, input.Length, Math.Max(1, end - startAt)))
                        {
                            return FinishFailure(state, operation, groups);
                        }

                        return CompleteSimpleMatch(cand, end, 0, operation, groups, out match);
                    }
                }
                searchPos = cand + 1;
                if (++falsePositives >= 8)
                {
                    break;
                }
            }
        }

        var rel = input.Slice(searchPos).IndexOfAny(_altSearchValues!);
        if (rel < 0)
        {
            if (!TryChargeFast(ref state, startAt, input.Length, Math.Max(1, input.Length - startAt)))
            {
                return FinishFailure(state, operation, groups);
            }

            return FinishNoMatch(operation, groups);
        }

        var pos = searchPos + rel;
        if (_altUniformLength > 0)
        {
            var end = pos + _altUniformLength;
            if (!TryChargeFast(ref state, startAt, input.Length, Math.Max(1, end - startAt)))
            {
                return FinishFailure(state, operation, groups);
            }

            return CompleteSimpleMatch(pos, end, 0, operation, groups, out match);
        }

        var slice = input.Slice(pos);
        for (var i = 0; i < branches.Length; i++)
        {
            var b = branches[i];
            if (_altIgnoreCase ? slice.StartsWith(b.AsSpan(), comparison) : slice.StartsWith(b.AsSpan()))
            {
                var end = pos + b.Length;
                if (!TryChargeFast(ref state, startAt, input.Length, Math.Max(1, end - startAt)))
                {
                    return FinishFailure(state, operation, groups);
                }

                return CompleteSimpleMatch(pos, end, 0, operation, groups, out match);
            }
        }

        return FinishNoMatch(operation, groups);
    }

    private RegexSearchStatus ExecuteSingleSetRepeat(
        ReadOnlySpan<char> input, int startAt, bool sticky,
        SearchOperation operation, int frames, ref ExecutionState state,
        Span<RegexCapture> groups, out RegexMatchRange match)
    {
        match = default;
        var fs = _repeatSet!;
        var min = _repeatMin;
        var max = _repeatMax;

        if (_hasStartAnchor && _hasEndAnchor)
        {
            if (startAt > 0 || input.Length < min)
            {
                if (!TryChargeFast(ref state, startAt, input.Length, 1))
                {
                    return FinishFailure(state, operation, groups);
                }

                return FinishNoMatch(operation, groups);
            }
            var count = fs.CountRun(input, max, _program, out var unitLen);
            if (!TryChargeFast(ref state, 0, input.Length, Math.Max(1, unitLen)))
            {
                return FinishFailure(state, operation, groups);
            }

            if (unitLen != input.Length || count < min)
            {
                return FinishNoMatch(operation, groups);
            }

            if (count - min >= frames)
            {
                return FailFrameCapacity(0, ref state, operation, groups);
            }

            return CompleteSimpleMatch(0, input.Length, _repeatCaptureGroup, operation, groups, out match);
        }

        if (sticky)
        {
            var count = fs.CountRun(input.Slice(startAt), max, _program, out var unitLen);
            if (!TryChargeFast(ref state, startAt, input.Length, Math.Max(1, unitLen)))
            {
                return FinishFailure(state, operation, groups);
            }

            if (count < min || (_repeatLeadBoundary && startAt > 0 && fs.MatchesSingleChar(input[startAt - 1])))
            {
                return FinishNoMatch(operation, groups);
            }

            if (count - min >= frames)
            {
                return FailFrameCapacity(startAt, ref state, operation, groups);
            }

            return CompleteSimpleMatch(startAt, startAt + unitLen, _repeatCaptureGroup, operation, groups, out match);
        }

        if (min == 1 && max == 1 && fs.BmpBitsIsExact)
        {
            var rel = fs.FindFirst(input.Slice(startAt), _program);
            if (rel < 0)
            {
                if (!TryChargeFast(ref state, startAt, input.Length, Math.Max(1, input.Length - startAt)))
                {
                    return FinishFailure(state, operation, groups);
                }

                return FinishNoMatch(operation, groups);
            }

            var hit = startAt + rel;
            if (!TryChargeFast(ref state, startAt, input.Length, rel + 1))
            {
                return FinishFailure(state, operation, groups);
            }

            return CompleteSimpleMatch(hit, hit + 1, _repeatCaptureGroup, operation, groups, out match);
        }

        var pos = startAt;
        while (pos <= input.Length - min)
        {
            var rel = fs.FindFirst(input.Slice(pos), _program);
            if (rel < 0)
            {
                break;
            }

            pos += rel;
            if (pos > input.Length - min)
            {
                break;
            }

            var count = fs.CountRun(input.Slice(pos), max, _program, out var unitLen);
            if (_repeatLeadBoundary && pos > 0 && fs.MatchesSingleChar(input[pos - 1]))
            {
                // A search that starts inside a run: the leading \b holds only where the next run starts.
                pos += Math.Max(1, unitLen);
                continue;
            }

            if (count >= min)
            {
                var end = pos + unitLen;
                if (!TryChargeFast(ref state, startAt, input.Length, Math.Max(1, end - startAt)))
                {
                    return FinishFailure(state, operation, groups);
                }

                if (count - min >= frames)
                {
                    return FailFrameCapacity(pos, ref state, operation, groups);
                }

                return CompleteSimpleMatch(pos, end, _repeatCaptureGroup, operation, groups, out match);
            }

            // FindFirst steps over the character that ended the run, under u/v as a whole pair: no match begins at its
            // trail half (/[^\u{1F600}]{2}/u).
            pos += unitLen;
        }

        if (!TryChargeFast(ref state, startAt, input.Length, Math.Max(1, input.Length - startAt)))
        {
            return FinishFailure(state, operation, groups);
        }

        return FinishNoMatch(operation, groups);
    }

    private RegexSearchStatus ExecuteSetRepeatSuffixLiteral(
        ReadOnlySpan<char> input, int startAt, bool sticky,
        SearchOperation operation, int frames, ref ExecutionState state,
        Span<RegexCapture> groups, out RegexMatchRange match)
    {
        match = default;
        var fs = _repeatSet!;
        var min = _repeatMin;
        var lit = _literal.AsSpan();
        var litLen = lit.Length;

        if (sticky)
        {
            _ = fs.CountRun(input.Slice(startAt), -1, _program, out var unitLen);
            if (!TryChargeFast(ref state, startAt, input.Length, Math.Max(1, unitLen)))
            {
                return FinishFailure(state, operation, groups);
            }

            if (unitLen < min + litLen)
            {
                return FinishNoMatch(operation, groups);
            }

            var lastRel = input.Slice(startAt + min, unitLen - min).LastIndexOf(lit);
            if (lastRel < 0)
            {
                return FinishNoMatch(operation, groups);
            }

            return CompleteSimpleMatch(startAt, startAt + min + lastRel + litLen, 0, operation, groups, out match);
        }

        var searchPos = startAt + min;
        while (searchPos <= input.Length - litLen)
        {
            var rel = input.Slice(searchPos).IndexOf(lit);
            if (rel < 0)
            {
                break;
            }

            var m = searchPos + rel;

            var runStart = m;
            while (runStart > startAt && fs.MatchesSingleChar(input[runStart - 1]))
            {
                runStart--;
            }

            if (m - runStart < min)
            {
                searchPos = m + 1;
                continue;
            }

            var runEnd = m + litLen;
            while (runEnd < input.Length && fs.MatchesSingleChar(input[runEnd]))
            {
                runEnd++;
            }

            var matchEnd = m + litLen;
            if (runEnd - matchEnd >= 1)
            {
                var lastRel = input.Slice(m + 1, runEnd - (m + 1)).LastIndexOf(lit);
                if (lastRel >= 0)
                {
                    matchEnd = m + 1 + lastRel + litLen;
                }
            }

            if (!TryChargeFast(ref state, startAt, input.Length, Math.Max(1, matchEnd - startAt)))
            {
                return FinishFailure(state, operation, groups);
            }

            if ((matchEnd - litLen - runStart) - min >= frames)
            {
                return FailFrameCapacity(runStart, ref state, operation, groups);
            }

            return CompleteSimpleMatch(runStart, matchEnd, 0, operation, groups, out match);
        }

        if (!TryChargeFast(ref state, startAt, input.Length, Math.Max(1, input.Length - startAt)))
        {
            return FinishFailure(state, operation, groups);
        }

        return FinishNoMatch(operation, groups);
    }

    private RegexSearchStatus ExecuteAtomicSequence(
        ReadOnlySpan<char> input, int startAt, bool sticky,
        SearchOperation operation, int frames, ref ExecutionState state,
        Span<RegexCapture> groups, out RegexMatchRange match)
    {
        match = default;
        var steps = _atomicSteps;

        if (_hasStartAnchor)
        {
            if (startAt > 0 || input.Length < _atomicMinTotalLength)
            {
                if (!TryChargeFast(ref state, startAt, input.Length, 1))
                {
                    return FinishFailure(state, operation, groups);
                }

                return FinishNoMatch(operation, groups);
            }
            if (TryMatchAtomicStepsAt(input, 0, operation, groups, out var matchEnd, out var maxOptRepeat))
            {
                if (!TryChargeFast(ref state, 0, input.Length, Math.Max(1, matchEnd)))
                {
                    return FinishFailure(state, operation, groups);
                }

                if (maxOptRepeat >= frames)
                {
                    return FailFrameCapacity(0, ref state, operation, groups);
                }

                match = new(0, matchEnd);
                return RegexSearchStatus.Match;
            }
            if (!TryChargeFast(ref state, 0, input.Length, 1))
            {
                return FinishFailure(state, operation, groups);
            }

            return FinishNoMatch(operation, groups);
        }

        if (sticky)
        {
            if (startAt + _atomicMinTotalLength <= input.Length &&
                TryMatchAtomicStepsAt(input, startAt, operation, groups, out var matchEnd, out var maxOptRepeat))
            {
                if (!TryChargeFast(ref state, startAt, input.Length, Math.Max(1, matchEnd - startAt)))
                {
                    return FinishFailure(state, operation, groups);
                }

                if (maxOptRepeat >= frames)
                {
                    return FailFrameCapacity(startAt, ref state, operation, groups);
                }

                match = new(startAt, matchEnd - startAt);
                return RegexSearchStatus.Match;
            }
            if (!TryChargeFast(ref state, startAt, input.Length, 1))
            {
                return FinishFailure(state, operation, groups);
            }

            return FinishNoMatch(operation, groups);
        }

        var anchorLit = steps[_atomicAnchorStepIndex].Literal.AsSpan();
        var anchorLen = anchorLit.Length;
        var anchorChar0 = anchorLit[0];

        if (_atomicFixedAnchorOffset >= 0)
        {
            var c = startAt;
            var maxStart = input.Length - _atomicMinTotalLength;
            while (c <= maxStart)
            {
                var searchSlice = input.Slice(c + _atomicFixedAnchorOffset);
                var rel = anchorLen == 1 ? searchSlice.IndexOf(anchorChar0) : searchSlice.IndexOf(anchorLit);
                if (rel < 0)
                {
                    break;
                }

                c += rel;
                if (c > maxStart)
                {
                    break;
                }

                if (TryMatchAtomicStepsAt(input, c, operation, groups, out var matchEnd, out var maxOptRepeat))
                {
                    if (!TryChargeFast(ref state, startAt, input.Length, Math.Max(1, matchEnd - startAt)))
                    {
                        return FinishFailure(state, operation, groups);
                    }

                    if (maxOptRepeat >= frames)
                    {
                        return FailFrameCapacity(c, ref state, operation, groups);
                    }

                    match = new(c, matchEnd - c);
                    return RegexSearchStatus.Match;
                }
                c++;
            }
        }
        else
        {
            // _atomicAnchorStepIndex == 1, Step 0 is variable SetRepeat or LiteralAlt
            var step0 = steps[0];
            var searchFrom = startAt + _atomicMinBeforeAnchor;
            var maxAnchorPos = input.Length - anchorLen - _atomicMinAfterAnchor;
            while (searchFrom <= maxAnchorPos)
            {
                var searchSlice = input.Slice(searchFrom);
                var rel = anchorLen == 1 ? searchSlice.IndexOf(anchorChar0) : searchSlice.IndexOf(anchorLit);
                if (rel < 0)
                {
                    break;
                }

                var m = searchFrom + rel;
                if (m > maxAnchorPos)
                {
                    break;
                }

                var c = -1;
                if (step0.Kind == AtomicStepKind.SetRepeat)
                {
                    var fs0 = step0.Set!;
                    var runStart = m;
                    var minStart = step0.Max >= 0 ? Math.Max(startAt, m - step0.Max) : startAt;
                    while (runStart > minStart && fs0.MatchesSingleChar(input[runStart - 1]))
                    {
                        runStart--;
                    }

                    if (step0.HeadSet is { } head0)
                    {
                        while (runStart < m && !head0.MatchesSingleChar(input[runStart]))
                        {
                            runStart++;
                        }
                    }
                    if (m - runStart >= step0.Min)
                    {
                        c = runStart;
                    }
                }
                else if (step0.Kind == AtomicStepKind.LiteralAlt)
                {
                    var branches = step0.Branches!;
                    for (var b = 0; b < branches.Length; b++)
                    {
                        var br = branches[b];
                        if (m - br.Length >= startAt && input.Slice(m - br.Length, br.Length).SequenceEqual(br.AsSpan()))
                        {
                            c = m - br.Length;
                            break;
                        }
                    }
                }

                if (c >= 0 && TryMatchAtomicSuffix(input, c, m, m + anchorLen, operation, groups, out var matchEnd, out var maxOptRepeat))
                {
                    if (!TryChargeFast(ref state, startAt, input.Length, Math.Max(1, matchEnd - startAt)))
                    {
                        return FinishFailure(state, operation, groups);
                    }

                    if (maxOptRepeat >= frames)
                    {
                        return FailFrameCapacity(c, ref state, operation, groups);
                    }

                    match = new(c, matchEnd - c);
                    return RegexSearchStatus.Match;
                }

                searchFrom = m + 1;
            }
        }

        if (!TryChargeFast(ref state, startAt, input.Length, Math.Max(1, input.Length - startAt)))
        {
            return FinishFailure(state, operation, groups);
        }

        return FinishNoMatch(operation, groups);
    }

    private bool TryMatchAtomicStepsAt(
        ReadOnlySpan<char> input, int start,
        SearchOperation operation, Span<RegexCapture> groups,
        out int matchEnd, out int maxOptRepeat)
    {
        matchEnd = 0;
        maxOptRepeat = 0;
        var steps = _atomicSteps;
        var pos = start;
        var writeCaps = operation == SearchOperation.Captures;

        for (var i = 0; i < steps.Length; i++)
        {
            var st = steps[i];
            var stepStart = pos;
            if (st.Kind == AtomicStepKind.Literal)
            {
                var lit = st.Literal.AsSpan();
                if (lit.Length == 1)
                {
                    if (pos >= input.Length || input[pos] != lit[0])
                    {
                        return false;
                    }

                    pos++;
                }
                else
                {
                    if (pos + lit.Length > input.Length || !input.Slice(pos, lit.Length).SequenceEqual(lit))
                    {
                        return false;
                    }

                    pos += lit.Length;
                }
            }
            else if (st.Kind == AtomicStepKind.SetRepeat)
            {
                if (st.HeadSet is { } headSet)
                {
                    if (pos >= input.Length || !headSet.MatchesSingleChar(input[pos]))
                    {
                        return false;
                    }

                    var tailCount = st.Set!.CountRun(input.Slice(pos + 1), -1, _program, out var tailLen);
                    if (tailCount > maxOptRepeat)
                    {
                        maxOptRepeat = tailCount;
                    }

                    pos += 1 + tailLen;
                }
                else if (st.Min == 1 && st.Max == 1)
                {
                    if (pos >= input.Length || !st.Set!.MatchesSingleChar(input[pos]))
                    {
                        return false;
                    }

                    pos++;
                }
                else
                {
                    var count = st.Set!.CountRun(input.Slice(pos), st.Max, _program, out var unitLen);
                    if (count < st.Min)
                    {
                        return false;
                    }

                    if (count - st.Min > maxOptRepeat)
                    {
                        maxOptRepeat = count - st.Min;
                    }

                    pos += unitLen;
                }
            }
            else if (st.Kind == AtomicStepKind.LiteralAlt)
            {
                var branches = st.Branches!;
                var slice = input.Slice(pos);
                var matchedLen = -1;
                for (var b = 0; b < branches.Length; b++)
                {
                    if (slice.StartsWith(branches[b].AsSpan()))
                    {
                        matchedLen = branches[b].Length;
                        break;
                    }
                }
                if (matchedLen < 0)
                {
                    return false;
                }

                pos += matchedLen;
            }

            if (writeCaps && st.CaptureGroup > 0)
            {
                groups[st.CaptureGroup] = new(true, stepStart, pos - stepStart);
            }
        }

        if (_hasEndAnchor && pos != input.Length)
        {
            return false;
        }

        if (writeCaps)
        {
            groups[0] = new(true, start, pos - start);
        }

        matchEnd = pos;
        return true;
    }

    private bool TryMatchAtomicSuffix(
        ReadOnlySpan<char> input, int start, int step0End, int step2Start,
        SearchOperation operation, Span<RegexCapture> groups,
        out int matchEnd, out int maxOptRepeat)
    {
        matchEnd = 0;
        var steps = _atomicSteps;
        var step0 = steps[0];
        maxOptRepeat = step0.Kind == AtomicStepKind.SetRepeat ? (step0End - start) - step0.Min : 0;
        var pos = step2Start;
        var writeCaps = operation == SearchOperation.Captures;
        if (writeCaps)
        {
            if (step0.CaptureGroup > 0)
            {
                groups[step0.CaptureGroup] = new(true, start, step0End - start);
            }

            if (steps[1].CaptureGroup > 0)
            {
                groups[steps[1].CaptureGroup] = new(true, step0End, step2Start - step0End);
            }
        }

        for (var i = 2; i < steps.Length; i++)
        {
            var st = steps[i];
            var stepStart = pos;
            if (st.Kind == AtomicStepKind.Literal)
            {
                var lit = st.Literal.AsSpan();
                if (lit.Length == 1)
                {
                    if (pos >= input.Length || input[pos] != lit[0])
                    {
                        return false;
                    }

                    pos++;
                }
                else
                {
                    if (pos + lit.Length > input.Length || !input.Slice(pos, lit.Length).SequenceEqual(lit))
                    {
                        return false;
                    }

                    pos += lit.Length;
                }
            }
            else if (st.Kind == AtomicStepKind.SetRepeat)
            {
                if (st.Min == 1 && st.Max == 1)
                {
                    if (pos >= input.Length || !st.Set!.MatchesSingleChar(input[pos]))
                    {
                        return false;
                    }

                    pos++;
                }
                else
                {
                    var count = st.Set!.CountRun(input.Slice(pos), st.Max, _program, out var unitLen);
                    if (count < st.Min)
                    {
                        return false;
                    }

                    if (count - st.Min > maxOptRepeat)
                    {
                        maxOptRepeat = count - st.Min;
                    }

                    pos += unitLen;
                }
            }
            if (writeCaps && st.CaptureGroup > 0)
            {
                groups[st.CaptureGroup] = new(true, stepStart, pos - stepStart);
            }
        }

        if (_hasEndAnchor && pos != input.Length)
        {
            return false;
        }

        if (writeCaps)
        {
            groups[0] = new(true, start, pos - start);
        }

        matchEnd = pos;
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private RegexSearchStatus CompleteSimpleMatch(
        int start, int end, int captureGroup,
        SearchOperation operation, Span<RegexCapture> groups, out RegexMatchRange match)
    {
        match = new(start, end - start);
        if (operation == SearchOperation.Captures)
        {
            groups[0] = new(true, start, end - start);
            if (_program.GroupCount > 1)
            {
                if (_program.GroupCount == 2 && captureGroup == 1)
                {
                    groups[1] = new(true, start, end - start);
                }
                else
                {
                    groups.Slice(1, _program.GroupCount - 1).Clear();
                    if (captureGroup > 0)
                    {
                        groups[captureGroup] = new(true, start, end - start);
                    }
                }
            }
        }
        return RegexSearchStatus.Match;
    }

    private RegexSearchStatus FailFrameCapacity(
        int offset, ref ExecutionState state, SearchOperation operation, Span<RegexCapture> groups)
    {
        state.Failure = new(RegexExecutionFailureCode.WorkspaceCapacityExceeded, offset, state.Budget.WorkConsumed);
        if (operation == SearchOperation.Captures)
        {
            groups[.._program.GroupCount].Clear();
        }

        return RegexSearchStatus.LimitExceeded;
    }

    private RegexSearchStatus FinishNoMatch(SearchOperation operation, Span<RegexCapture> groups)
    {
        if (operation == SearchOperation.Captures)
        {
            groups[.._program.GroupCount].Clear();
        }

        return RegexSearchStatus.NoMatch;
    }

    private RegexSearchStatus FinishFailure(ExecutionState state, SearchOperation operation, Span<RegexCapture> groups)
    {
        if (operation == SearchOperation.Captures)
        {
            groups[.._program.GroupCount].Clear();
        }

        return state.Failure.Code switch
        {
            RegexExecutionFailureCode.Cancelled => RegexSearchStatus.Cancelled,
            RegexExecutionFailureCode.TimedOut => RegexSearchStatus.TimedOut,
            _ => RegexSearchStatus.LimitExceeded
        };
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool TryChargeFast(ref ExecutionState state, int startAt, int endAt, int scanUnits)
    {
        var total = 2 * EcmaExecutor.TaskWidth + (long)scanUnits;
        if (total <= state.Budget.RemainingWork)
        {
            return state.TryCharge(total, startAt);
        }

        return TryChargeSlow(ref state, startAt, endAt, scanUnits);
    }

    private static bool TryChargeSlow(ref ExecutionState state, int startAt, int endAt, int scanUnits)
    {
        if (!state.TryCharge(EcmaExecutor.TaskWidth, startAt))
        {
            return false;
        }

        if (!state.TryCharge(EcmaExecutor.TaskWidth, startAt))
        {
            return false;
        }

        for (var i = 0; i < scanUnits; i++)
        {
            var pos = startAt + i;
            if (pos > endAt)
            {
                pos = endAt;
            }

            if (!state.TryCharge(1, pos))
            {
                return false;
            }
        }
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsLineTerminator(char c) => c is '\n' or '\r' or '\u2028' or '\u2029';
}
