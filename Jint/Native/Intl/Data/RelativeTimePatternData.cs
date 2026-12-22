using Jint.Runtime;

namespace Jint.Native.Intl.Data;

/// <summary>
/// CLDR's relative-time patterns for every locale <see cref="DateTimePatternData"/> carries, read from the embedded
/// <c>RelativeTimePatterns.bin</c>: for each unit <c>Intl.RelativeTimeFormat</c> formats, in each style, the future and
/// past pattern of each plural category and the phrases <c>numeric: "auto"</c> writes for -2 to 2 ("yesterday",
/// "übermorgen") - https://tc39.es/ecma402/#sec-PartitionRelativeTimePattern's patterns. The resource is read by
/// <see cref="LocaleSlotData{TView}"/>; a block is inflated the first time a locale of its language formats.
/// </summary>
internal sealed partial class RelativeTimePatternData
{
    private const string ResourceName = "Jint.Native.Intl.Data.RelativeTimePatterns.bin";

    /// <summary>The units, in the resource's order.</summary>
    private static readonly string[] Units = ["year", "quarter", "month", "week", "day", "hour", "minute", "second"];

    /// <summary>The styles, in the resource's order, as ECMA-402 names them and as CLDR suffixes a field with them.</summary>
    private static readonly string[] Styles = ["long", "short", "narrow"];

    private static readonly string[] StyleSuffixes = ["", "-short", "-narrow"];

    /// <summary>CLDR's plural categories, in the resource's order.</summary>
    private static readonly string[] Categories = ["zero", "one", "two", "few", "many", "other"];

    private const int CategoryCount = 6;

    private const int MinOffset = -2;
    private const int MaxOffset = 2;

    /// <summary>A unit's future patterns, its past patterns and its phrases, in one style.</summary>
    private const int SlotsPerStyle = 2 * CategoryCount + (MaxOffset - MinOffset + 1);

    internal static readonly RelativeTimePatternData Shared = new(OpenEmbeddedResource, DateTimePatternData.Shared);

    private readonly LocaleSlotData<RelativeTimeLocale> _data;

    /// <param name="openResource">Opens a seekable stream over the resource; called once for the index and once per block inflated.</param>
    /// <param name="patterns">The date and time data whose locales and parents this data follows.</param>
    internal RelativeTimePatternData(Func<Stream> openResource, DateTimePatternData patterns)
    {
        _data = new LocaleSlotData<RelativeTimeLocale>("relative time pattern", nameof(RelativeTimePatternData), "JRTP", openResource, patterns, CldrVersion, SlotCount, LocaleCount, static slotNames =>
        {
            CheckLayout(slotNames);
            return static slots => new RelativeTimeLocale(slots);
        });
    }

    /// <summary>
    /// The patterns of the CLDR locale that serves the BCP 47 tag <paramref name="locale"/> (<see cref="DateTimePatternData.ResolveLocale"/>).
    /// </summary>
    internal RelativeTimeLocale GetLocale(string locale) => _data.GetView(locale);

    /// <summary>The first slot of <paramref name="unit"/> in <paramref name="style"/>; -1 for a unit or a style the resource has not.</summary>
    internal static int FirstSlotOf(string unit, string style)
    {
        var u = System.Array.IndexOf(Units, unit);
        var s = System.Array.IndexOf(Styles, style);
        return u < 0 || s < 0 ? -1 : (u * Styles.Length + s) * SlotsPerStyle;
    }

    /// <summary>
    /// The slots <see cref="RelativeTimeLocale"/> reads, which the generator writes in this order:
    /// <c>&lt;unit&gt;&lt;style&gt;/future/&lt;category&gt;</c>, <c>/past/&lt;category&gt;</c> and <c>/relative/&lt;offset&gt;</c>.
    /// </summary>
    private static void CheckLayout(string[] slotNames)
    {
        var ok = slotNames.Length == Units.Length * Styles.Length * SlotsPerStyle;
        var i = 0;
        foreach (var unit in Units)
        {
            foreach (var style in StyleSuffixes)
            {
                foreach (var direction in (string[]) ["future", "past"])
                {
                    foreach (var category in Categories)
                    {
                        ok = ok && string.Equals(slotNames[i++], $"{unit}{style}/{direction}/{category}", StringComparison.Ordinal);
                    }
                }

                for (var offset = MinOffset; offset <= MaxOffset; offset++)
                {
                    ok = ok && string.Equals(slotNames[i++], $"{unit}{style}/relative/{offset}", StringComparison.Ordinal);
                }
            }
        }

        if (!ok)
        {
            Throw.InvalidOperationException("The embedded relative time pattern data has a layout RelativeTimePatternData does not read; update both together.");
        }
    }

    private static Stream OpenEmbeddedResource()
    {
        // As DateTimePatternData's: a constant name on the declaring type's own assembly, which trimming and Native AOT keep.
        return typeof(RelativeTimePatternData).Assembly.GetManifestResourceStream(ResourceName)
               ?? throw new InvalidOperationException("Could not load the embedded Intl relative time pattern data.");
    }

    /// <summary>
    /// One locale's relative-time patterns, resolved through its CLDR parents. An empty slot is a pattern or a phrase the
    /// locale does not have.
    /// </summary>
    internal sealed class RelativeTimeLocale
    {
        private readonly string[] _slots;

        internal RelativeTimeLocale(string[] slots)
        {
            _slots = slots;
        }

        /// <summary>
        /// <paramref name="unit"/>'s patterns in <paramref name="style"/>, keyed by plural category; null for a unit or a style
        /// the resource has not. A new instance on every call, as <see cref="RelativeTimePatterns"/> is a mutable public type.
        /// </summary>
        internal RelativeTimePatterns? GetPatterns(string unit, string style)
        {
            var first = FirstSlotOf(unit, style);
            if (first < 0)
            {
                return null;
            }

            var future = Read(first);
            var past = Read(first + CategoryCount);
            return new RelativeTimePatterns
            {
                Future = future.TryGetValue("one", out var futureOne) ? futureOne : "",
                FuturePlural = future.TryGetValue("other", out var futureOther) ? futureOther : "",
                Past = past.TryGetValue("one", out var pastOne) ? pastOne : "",
                PastPlural = past.TryGetValue("other", out var pastOther) ? pastOther : "",
                FuturePatterns = future.Count > 0 ? future : null,
                PastPatterns = past.Count > 0 ? past : null,
            };
        }

        /// <summary>
        /// The phrase <c>numeric: "auto"</c> writes for <paramref name="offset"/> <paramref name="unit"/>s ("yesterday" for
        /// -1 day); null where the locale has none, which is every offset outside -2 to 2.
        /// </summary>
        internal string? GetPhrase(string unit, string style, int offset)
        {
            var first = FirstSlotOf(unit, style);
            if (first < 0 || offset < MinOffset || offset > MaxOffset)
            {
                return null;
            }

            var phrase = _slots[first + 2 * CategoryCount + offset - MinOffset];
            return phrase.Length > 0 ? phrase : null;
        }

        private Dictionary<string, string> Read(int first)
        {
            var patterns = new Dictionary<string, string>(StringComparer.Ordinal);
            for (var i = 0; i < CategoryCount; i++)
            {
                var pattern = _slots[first + i];
                if (pattern.Length > 0)
                {
                    patterns.Add(Categories[i], pattern);
                }
            }

            return patterns;
        }
    }
}
