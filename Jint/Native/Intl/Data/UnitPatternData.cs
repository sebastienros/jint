using Jint.Runtime;

namespace Jint.Native.Intl.Data;

/// <summary>
/// CLDR's unit patterns for every locale <see cref="DateTimePatternData"/> carries, read from the embedded
/// <c>UnitPatterns.bin</c>: for each unit <c>Intl.NumberFormat</c> formats, in each style, the pattern of each plural
/// category - the patterns https://tc39.es/ecma402/#sec-partitionnumberpattern writes a unit with. The resource is read by
/// <see cref="LocaleSlotData{TView}"/>; a block is inflated the first time a locale of its language formats.
/// </summary>
internal sealed partial class UnitPatternData
{
    private const string ResourceName = "Jint.Native.Intl.Data.UnitPatterns.bin";

    private const string Per = "-per-";

    private const string Number = "{0}";

    /// <summary>
    /// The units, in the resource's order: the simple ones of
    /// https://tc39.es/ecma402/#table-sanctioned-single-unit-identifiers, then the compounds CLDR has patterns of their own for.
    /// </summary>
    private static readonly string[] Units =
    [
        "acre", "bit", "byte", "celsius", "centimeter", "day", "degree", "fahrenheit", "fluid-ounce", "foot", "gallon", "gigabit",
        "gigabyte", "gram", "hectare", "hour", "inch", "kilobit", "kilobyte", "kilogram", "kilometer", "liter", "megabit",
        "megabyte", "meter", "microsecond", "mile", "mile-scandinavian", "milliliter", "millimeter", "millisecond", "minute",
        "month", "nanosecond", "ounce", "percent", "petabyte", "pound", "second", "stone", "terabit", "terabyte", "week", "yard",
        "year",
        "kilometer-per-hour", "liter-per-kilometer", "meter-per-second", "mile-per-gallon", "mile-per-hour",
    ];

    /// <summary>The styles, in the resource's order.</summary>
    private static readonly string[] Styles = ["long", "short", "narrow"];

    /// <summary>CLDR's plural categories, in the resource's order.</summary>
    private static readonly string[] Categories = ["zero", "one", "two", "few", "many", "other"];

    private const int One = 1;
    private const int Other = 5;

    /// <summary>A unit's pattern for a number per unit, after its categories': <c>{0}/h</c>.</summary>
    private const int PerUnit = 6;

    private const int SlotsPerUnit = 7;

    /// <summary>A style's units and its pattern of a compound: <c>{0}/{1}</c>.</summary>
    private static readonly int SlotsPerStyle = Units.Length * SlotsPerUnit + 1;

    internal static readonly UnitPatternData Shared = new(OpenEmbeddedResource, DateTimePatternData.Shared);

    private readonly LocaleSlotData<UnitLocale> _data;

    /// <param name="openResource">Opens a seekable stream over the resource; called once for the index and once per block inflated.</param>
    /// <param name="patterns">The date and time data whose locales and parents this data follows.</param>
    internal UnitPatternData(Func<Stream> openResource, DateTimePatternData patterns)
    {
        _data = new LocaleSlotData<UnitLocale>("unit pattern", nameof(UnitPatternData), "JUPT", openResource, patterns, CldrVersion, SlotCount, LocaleCount, static slotNames =>
        {
            CheckLayout(slotNames);
            return static slots => new UnitLocale(slots);
        });
    }

    /// <summary>
    /// The patterns of the CLDR locale that serves the BCP 47 tag <paramref name="locale"/> (<see cref="DateTimePatternData.ResolveLocale"/>).
    /// </summary>
    internal UnitLocale GetLocale(string locale) => _data.GetView(locale);

    /// <summary>
    /// The slots <see cref="UnitLocale"/> reads, which the generator writes in this order for each style:
    /// <c>&lt;style&gt;/&lt;unit&gt;/&lt;category&gt;</c> and <c>/per</c> for each unit, then <c>&lt;style&gt;/per</c>.
    /// </summary>
    private static void CheckLayout(string[] slotNames)
    {
        var ok = slotNames.Length == Styles.Length * SlotsPerStyle;
        var i = 0;
        foreach (var style in Styles)
        {
            foreach (var unit in Units)
            {
                foreach (var category in Categories)
                {
                    ok = ok && string.Equals(slotNames[i++], $"{style}/{unit}/{category}", StringComparison.Ordinal);
                }

                ok = ok && string.Equals(slotNames[i++], $"{style}/{unit}/per", StringComparison.Ordinal);
            }

            ok = ok && string.Equals(slotNames[i++], $"{style}/per", StringComparison.Ordinal);
        }

        if (!ok)
        {
            Throw.InvalidOperationException("The embedded unit pattern data has a layout UnitPatternData does not read; update both together.");
        }
    }

    private static Stream OpenEmbeddedResource()
    {
        // As DateTimePatternData's: a constant name on the declaring type's own assembly, which trimming and Native AOT keep.
        return typeof(UnitPatternData).Assembly.GetManifestResourceStream(ResourceName)
               ?? throw new InvalidOperationException("Could not load the embedded Intl unit pattern data.");
    }

    /// <summary>One locale's unit patterns, resolved through its CLDR parents.</summary>
    internal sealed class UnitLocale
    {
        private readonly string[] _slots;

        internal UnitLocale(string[] slots)
        {
            _slots = slots;
        }

        /// <summary>
        /// <paramref name="unit"/>'s patterns in <paramref name="style"/>, a category the locale has no pattern for being null;
        /// null for a style the resource has not and for a unit that is neither one of its units nor a compound of two of them.
        /// </summary>
        internal UnitPatterns? GetPatterns(string unit, string style)
        {
            var styleIndex = System.Array.IndexOf(Styles, style);
            if (styleIndex < 0)
            {
                return null;
            }

            var start = styleIndex * SlotsPerStyle;
            var first = FirstSlotOf(start, unit);
            if (first >= 0)
            {
                return Create(first, compound: null);
            }

            var per = unit.IndexOf(Per, StringComparison.Ordinal);
            if (per < 0)
            {
                return null;
            }

            first = FirstSlotOf(start, unit.Substring(0, per));
            var denominator = FirstSlotOf(start, unit.Substring(per + Per.Length));
            return first < 0 || denominator < 0 ? null : Create(first, CompoundPatternOf(start, denominator));
        }

        private static int FirstSlotOf(int start, string unit)
        {
            var index = System.Array.IndexOf(Units, unit);
            return index < 0 ? -1 : start + index * SlotsPerUnit;
        }

        /// <summary>
        /// The pattern of a number per the unit at <paramref name="denominator"/>, whose <c>{0}</c> is the number with its own
        /// unit: https://www.unicode.org/reports/tr35/tr35-general.html#compound-units. A unit without one of its own is named
        /// in the style's as one of it is.
        /// </summary>
        private string CompoundPatternOf(int start, int denominator)
        {
            var pattern = _slots[denominator + PerUnit];
            if (pattern.Length > 0)
            {
                return pattern;
            }

            var one = _slots[denominator + One];
            return _slots[start + SlotsPerStyle - 1].Replace("{1}", NameIn(one.Length > 0 ? one : _slots[denominator + Other]));
        }

        private UnitPatterns Create(int first, string? compound)
        {
            var other = Read(first + Other, compound)!;
            return new UnitPatterns
            {
                DisplayName = NameIn(other),
                Zero = Read(first, compound),
                One = Read(first + One, compound),
                Two = Read(first + 2, compound),
                Few = Read(first + 3, compound),
                Many = Read(first + 4, compound),
                Other = other,
            };
        }

        private string? Read(int slot, string? compound)
        {
            var pattern = _slots[slot];
            return pattern.Length == 0 ? null : compound?.Replace(Number, pattern) ?? pattern;
        }

        /// <summary>What a pattern writes beside its number.</summary>
        private static string NameIn(string pattern) => pattern.Replace(Number, "").Trim();
    }
}
