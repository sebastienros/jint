using Jint.Runtime;

namespace Jint.Native.Intl.Data;

/// <summary>
/// CLDR's list patterns for every locale <see cref="DateTimePatternData"/> carries, read from the embedded
/// <c>ListPatterns.bin</c>: for each type <c>Intl.ListFormat</c> formats, in each style, the start, middle, end and
/// two-element patterns - https://tc39.es/ecma402/#sec-createpartsfromlist's templates. The resource is read by
/// <see cref="LocaleSlotData{TView}"/>; a block is inflated the first time a locale of its language formats.
/// </summary>
internal sealed partial class ListPatternData
{
    private const string ResourceName = "Jint.Native.Intl.Data.ListPatterns.bin";

    /// <summary>The types, in the resource's order, as ECMA-402 names them and as CLDR does.</summary>
    private static readonly string[] Types = ["conjunction", "disjunction", "unit"];

    private static readonly string[] CldrTypes = ["standard", "or", "unit"];

    /// <summary>The styles, in the resource's order, as ECMA-402 names them and as CLDR suffixes a type with them.</summary>
    private static readonly string[] Styles = ["long", "short", "narrow"];

    private static readonly string[] StyleSuffixes = ["", "-short", "-narrow"];

    /// <summary>A type's patterns in one style, in the resource's order.</summary>
    private static readonly string[] Parts = ["start", "middle", "end", "2"];

    internal static readonly ListPatternData Shared = new(OpenEmbeddedResource, DateTimePatternData.Shared);

    private readonly LocaleSlotData<ListPatternLocale> _data;

    /// <param name="openResource">Opens a seekable stream over the resource; called once for the index and once per block inflated.</param>
    /// <param name="patterns">The date and time data whose locales and parents this data follows.</param>
    internal ListPatternData(Func<Stream> openResource, DateTimePatternData patterns)
    {
        _data = new LocaleSlotData<ListPatternLocale>("list pattern", nameof(ListPatternData), "JLPT", openResource, patterns, CldrVersion, SlotCount, LocaleCount, static slotNames =>
        {
            CheckLayout(slotNames);
            return static slots => new ListPatternLocale(slots);
        });
    }

    /// <summary>
    /// The patterns of the CLDR locale that serves the BCP 47 tag <paramref name="locale"/> (<see cref="DateTimePatternData.ResolveLocale"/>).
    /// </summary>
    internal ListPatternLocale GetLocale(string locale) => _data.GetView(locale);

    /// <summary>The position of <paramref name="type"/> in <paramref name="style"/> among a locale's patterns; -1 for a type or a style the resource has not.</summary>
    internal static int IndexOf(string type, string style)
    {
        var t = System.Array.IndexOf(Types, type);
        var s = System.Array.IndexOf(Styles, style);
        return t < 0 || s < 0 ? -1 : t * Styles.Length + s;
    }

    /// <summary>
    /// The slots <see cref="ListPatternLocale"/> reads, which the generator writes in this order: <c>&lt;type&gt;&lt;style&gt;/&lt;part&gt;</c>.
    /// </summary>
    private static void CheckLayout(string[] slotNames)
    {
        var ok = slotNames.Length == CldrTypes.Length * StyleSuffixes.Length * Parts.Length;
        var i = 0;
        foreach (var type in CldrTypes)
        {
            foreach (var style in StyleSuffixes)
            {
                foreach (var part in Parts)
                {
                    ok = ok && string.Equals(slotNames[i++], $"{type}{style}/{part}", StringComparison.Ordinal);
                }
            }
        }

        if (!ok)
        {
            Throw.InvalidOperationException("The embedded list pattern data has a layout ListPatternData does not read; update both together.");
        }
    }

    private static Stream OpenEmbeddedResource()
    {
        // As DateTimePatternData's: a constant name on the declaring type's own assembly, which trimming and Native AOT keep.
        return typeof(ListPatternData).Assembly.GetManifestResourceStream(ResourceName)
               ?? throw new InvalidOperationException("Could not load the embedded Intl list pattern data.");
    }

    /// <summary>One locale's list patterns, resolved through its CLDR parents, built once for each type and style.</summary>
    internal sealed class ListPatternLocale
    {
        private readonly ListPatterns[] _patterns;

        internal ListPatternLocale(string[] slots)
        {
            // ListPatterns is immutable, so one instance per type and style serves every caller.
            _patterns = new ListPatterns[slots.Length / Parts.Length];
            for (var i = 0; i < _patterns.Length; i++)
            {
                var first = i * Parts.Length;
                _patterns[i] = new ListPatterns
                {
                    Start = slots[first],
                    Middle = slots[first + 1],
                    End = slots[first + 2],
                    Two = slots[first + 3],
                };
            }
        }

        /// <summary><paramref name="type"/>'s patterns in <paramref name="style"/>; null for a type or a style the resource has not.</summary>
        internal ListPatterns? GetPatterns(string type, string style)
        {
            var index = IndexOf(type, style);
            return index < 0 ? null : _patterns[index];
        }
    }
}
