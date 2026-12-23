using Jint.Runtime;

namespace Jint.Native.Intl.Data;

/// <summary>
/// CLDR's currency symbols and names for every locale <see cref="DateTimePatternData"/> carries, read from the embedded
/// <c>CurrencyNames.bin</c>: what https://tc39.es/ecma402/#sec-partitionnumberpattern writes for a currency, the patterns
/// that put its name beside a number, and the name <c>Intl.DisplayNames</c> gives it. The resource is read by
/// <see cref="LocaleSlotData{TView}"/>; a block is inflated the first time a locale of its language needs a currency.
/// </summary>
internal sealed partial class CurrencyNameData
{
    private const string ResourceName = "Jint.Native.Intl.Data.CurrencyNames.bin";

    /// <summary>CLDR's plural categories, in the resource's order.</summary>
    private static readonly string[] Categories = ["zero", "one", "two", "few", "many", "other"];

    internal static readonly CurrencyNameData Shared = new(OpenEmbeddedResource, DateTimePatternData.Shared);

    private readonly LocaleSlotData<CurrencyLocale> _data;

    /// <param name="openResource">Opens a seekable stream over the resource; called once for the index and once per block inflated.</param>
    /// <param name="patterns">The date and time data whose locales and parents this data follows.</param>
    internal CurrencyNameData(Func<Stream> openResource, DateTimePatternData patterns)
    {
        _data = new LocaleSlotData<CurrencyLocale>("currency name", nameof(CurrencyNameData), "JCUR", openResource, patterns, CldrVersion, SlotCount, LocaleCount, static slotNames =>
        {
            CheckLayout(slotNames);
            return slots => new CurrencyLocale(slotNames, slots);
        });
    }

    /// <summary>
    /// The currencies of the CLDR locale that serves the BCP 47 tag <paramref name="locale"/> (<see cref="DateTimePatternData.ResolveLocale"/>).
    /// </summary>
    internal CurrencyLocale GetLocale(string locale) => _data.GetView(locale);

    /// <summary>
    /// The slots <see cref="CurrencyLocale"/> reads: <c>unitPattern/&lt;category&gt;</c> for each category, then each currency's code
    /// in ordinal order.
    /// </summary>
    private static void CheckLayout(string[] slotNames)
    {
        var ok = slotNames.Length > Categories.Length;
        for (var i = 0; ok && i < slotNames.Length; i++)
        {
            ok = i < Categories.Length
                ? string.Equals(slotNames[i], "unitPattern/" + Categories[i], StringComparison.Ordinal)
                : slotNames[i].Length == 3 && (i == Categories.Length || string.CompareOrdinal(slotNames[i - 1], slotNames[i]) < 0);
        }

        if (!ok)
        {
            Throw.InvalidOperationException("The embedded currency name data has a layout CurrencyNameData does not read; update both together.");
        }
    }

    private static Stream OpenEmbeddedResource()
    {
        // As DateTimePatternData's: a constant name on the declaring type's own assembly, which trimming and Native AOT keep.
        return typeof(CurrencyNameData).Assembly.GetManifestResourceStream(ResourceName)
               ?? throw new InvalidOperationException("Could not load the embedded Intl currency name data.");
    }

    /// <summary>One locale's currencies, resolved through its CLDR parents.</summary>
    internal sealed class CurrencyLocale
    {
        private readonly string[] _slotNames;
        private readonly string[] _slots;

        internal CurrencyLocale(string[] slotNames, string[] slots)
        {
            _slotNames = slotNames;
            _slots = slots;
            NamePattern = new UnitPatterns
            {
                DisplayName = "",
                Zero = Read(0),
                One = Read(1),
                Two = Read(2),
                Few = Read(3),
                Many = Read(4),
                Other = slots[5],
            };

            string? Read(int slot) => slots[slot].Length == 0 ? null : slots[slot];
        }

        /// <summary>
        /// The pattern of a number, <c>{0}</c>, and its currency's name, <c>{1}</c>, by the number's plural category, a category
        /// without one having <see cref="UnitPatterns.Other"/>'s: https://www.unicode.org/reports/tr35/tr35-numbers.html#Currencies.
        /// </summary>
        internal UnitPatterns NamePattern { get; }

        /// <summary>What the locale knows of the currency <paramref name="code"/>; null if nothing.</summary>
        internal CurrencyNames? GetNames(string code)
        {
            var slot = System.Array.BinarySearch(_slotNames, Categories.Length, _slotNames.Length - Categories.Length, code, StringComparer.Ordinal);
            return slot < 0 || _slots[slot].Length == 0 ? null : new CurrencyNames(_slots[slot]);
        }

        /// <summary>
        /// The codes of the currencies the locale has a name for, in ordinal order. English's are the ones of
        /// https://tc39.es/ecma402/#sec-availablecanonicalcurrencies.
        /// </summary>
        internal string[] GetNamedCurrencies()
        {
            var codes = new List<string>(_slotNames.Length - Categories.Length);
            for (var i = Categories.Length; i < _slotNames.Length; i++)
            {
                if (GetNames(_slotNames[i])?.DisplayName is not null)
                {
                    codes.Add(_slotNames[i]);
                }
            }

            return codes.ToArray();
        }
    }
}

/// <summary>One currency in one locale; what the locale does not say is null.</summary>
internal sealed class CurrencyNames
{
    /// <param name="slot">
    /// The values in the order they are read here, separated by line feeds and without the empty ones at the end, as
    /// <c>tools/cldr-dates</c> writes them.
    /// </param>
    internal CurrencyNames(string slot)
    {
        var values = slot.Split('\n');
        Symbol = Read(0);
        NarrowSymbol = Read(1);
        Other = Read(2);
        DisplayName = Read(3) ?? Other;
        One = Read(4);
        Few = Read(5);
        Many = Read(6);
        Two = Read(7);
        Zero = Read(8);
        Pattern = Read(9) is { } pattern ? new CurrencyPattern(pattern) : null;
        DecimalSeparator = Read(10);
        GroupSeparator = Read(11);

        string? Read(int index) => (uint) index < (uint) values.Length && values[index].Length > 0 ? values[index] : null;
    }

    /// <summary>Null where it is the currency's code.</summary>
    internal string? Symbol { get; }

    /// <summary>Null where it is <see cref="Symbol"/>.</summary>
    internal string? NarrowSymbol { get; }

    /// <summary>The name without a number: <c>US Dollar</c>, where <see cref="Other"/> is <c>US dollars</c>.</summary>
    internal string? DisplayName { get; }

    /// <summary>The name beside a number of the plural category, one that is null being <see cref="Other"/>'s.</summary>
    internal string? Zero { get; }
    internal string? One { get; }
    internal string? Two { get; }
    internal string? Few { get; }
    internal string? Many { get; }
    internal string? Other { get; }

    /// <summary>
    /// The pattern an amount of this one currency has instead of the locale's, for its accounting format too, as in ICU: in
    /// Germany's English the euro stands before the number and other currencies after it, <c>€5.00</c> and <c>5.00 US$</c> but
    /// for the separators. Its digits are in groups of three.
    /// </summary>
    internal CurrencyPattern? Pattern { get; }

    /// <summary>The separators an amount of this one currency has: Cape Verde writes <c>1234$50</c> escudos.</summary>
    internal string? DecimalSeparator { get; }
    internal string? GroupSeparator { get; }
}
