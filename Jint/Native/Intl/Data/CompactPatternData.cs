using System.Globalization;
using System.Runtime.InteropServices;
using System.Threading;
using Jint.Runtime;

namespace Jint.Native.Intl.Data;

/// <summary>What compact notation abbreviates a number with: its patterns' forms, in the resource's names.</summary>
internal enum CompactForm
{
    /// <summary><c>1.2K</c>, <c>compactDisplay: "short"</c>.</summary>
    Short,

    /// <summary><c>1.2 thousand</c>, <c>compactDisplay: "long"</c>.</summary>
    Long,

    /// <summary><c>$1.2K</c>, beside a currency's symbol or code, for which CLDR has no long form.</summary>
    Currency,
}

/// <summary>
/// CLDR's compact number patterns for every locale <see cref="DateTimePatternData"/> carries, read from the embedded
/// <c>CompactPatterns.bin</c>: what https://tc39.es/ecma402/#sec-computeexponentformagnitude scales a number by and
/// https://tc39.es/ecma402/#sec-partitionnotationsubpattern abbreviates it with. The resource is read by
/// <see cref="LocaleSlotData{TView}"/>; a block is inflated the first time a locale of its language formats.
/// </summary>
internal sealed partial class CompactPatternData
{
    private const string ResourceName = "Jint.Native.Intl.Data.CompactPatterns.bin";

    /// <summary>The forms, in <see cref="CompactForm"/>'s order.</summary>
    private static readonly string[] Forms = ["short", "long", "currency"];

    internal static readonly CompactPatternData Shared = new(OpenEmbeddedResource, DateTimePatternData.Shared);

    private readonly LocaleSlotData<CompactLocale> _data;

    /// <param name="openResource">Opens a seekable stream over the resource; called once for the index and once per block inflated.</param>
    /// <param name="patterns">The date and time data whose locales and parents this data follows.</param>
    internal CompactPatternData(Func<Stream> openResource, DateTimePatternData patterns)
    {
        _data = new LocaleSlotData<CompactLocale>("compact pattern", nameof(CompactPatternData), "JCPT", openResource, patterns, CldrVersion, SlotCount, LocaleCount, static slotNames =>
        {
            var layout = ReadLayout(slotNames);
            return slots => new CompactLocale(slots, layout);
        });
    }

    /// <summary>
    /// The patterns of <paramref name="form"/> in the CLDR locale that serves the BCP 47 tag <paramref name="locale"/>
    /// (<see cref="DateTimePatternData.ResolveLocale"/>): <paramref name="numberingSystem"/>'s own, which Lao has, or else
    /// the <c>latn</c> ones, as in ICU.
    /// </summary>
    internal CompactPatterns GetPatterns(string locale, string numberingSystem, CompactForm form)
        => _data.GetView(locale).GetPatterns(numberingSystem, form);

    /// <summary>
    /// The slots of each form in each numbering system, from their names:
    /// <c>&lt;form&gt;/&lt;power of ten&gt;/&lt;category&gt;</c>, and <c>/&lt;numbering system&gt;</c> for one that is not
    /// <c>latn</c>. The first three are the <c>latn</c> ones, in <see cref="CompactForm"/>'s order.
    /// </summary>
    private static List<FormLayout> ReadLayout(string[] slotNames)
    {
        var layout = new List<FormLayout> { new(CompactForm.Short, "latn"), new(CompactForm.Long, "latn"), new(CompactForm.Currency, "latn") };
        for (var slot = 0; slot < slotNames.Length; slot++)
        {
            var name = slotNames[slot].Split('/');
            var formIndex = System.Array.IndexOf(Forms, name[0]);
            var category = name.Length is 3 or 4 ? System.Array.IndexOf(CompactPatterns.Categories, name[2]) : -1;
            if (formIndex < 0 || category < 0 || !int.TryParse(name[1], NumberStyles.None, CultureInfo.InvariantCulture, out var magnitude) || magnitude < CompactPatterns.FirstMagnitude)
            {
                Throw.InvalidOperationException("The embedded compact pattern data has a layout CompactPatternData does not read; update both together.");
                return layout;
            }

            var form = (CompactForm) formIndex;
            var system = name.Length == 4 ? name[3] : "latn";
            var formLayout = layout.Find(l => l.Form == form && string.Equals(l.NumberingSystem, system, StringComparison.Ordinal));
            if (formLayout is null)
            {
                formLayout = new FormLayout(form, system);
                layout.Add(formLayout);
            }

            formLayout.Slots.Add(new FormSlot(slot, magnitude, category));
        }

        return layout;
    }

    private static Stream OpenEmbeddedResource()
    {
        // As DateTimePatternData's: a constant name on the declaring type's own assembly, which trimming and Native AOT keep.
        return typeof(CompactPatternData).Assembly.GetManifestResourceStream(ResourceName)
               ?? throw new InvalidOperationException("Could not load the embedded Intl compact pattern data.");
    }

    /// <summary>Where a slot's pattern goes in <see cref="CompactPatterns"/>.</summary>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct FormSlot(int Slot, int Magnitude, int Category);

    private sealed class FormLayout
    {
        internal FormLayout(CompactForm form, string numberingSystem)
        {
            Form = form;
            NumberingSystem = numberingSystem;
        }

        internal CompactForm Form { get; }

        internal string NumberingSystem { get; }

        internal List<FormSlot> Slots { get; } = [];
    }

    /// <summary>One locale's compact patterns, resolved through its CLDR parents and read when a form is first written.</summary>
    private sealed class CompactLocale
    {
        private readonly string[] _slots;
        private readonly List<FormLayout> _layout;
        private readonly CompactPatterns?[] _patterns;

        internal CompactLocale(string[] slots, List<FormLayout> layout)
        {
            _slots = slots;
            _layout = layout;
            _patterns = new CompactPatterns?[layout.Count];
        }

        internal CompactPatterns GetPatterns(string numberingSystem, CompactForm form)
        {
            for (var i = (int) CompactForm.Currency + 1; i < _layout.Count; i++)
            {
                if (_layout[i].Form == form
                    && string.Equals(_layout[i].NumberingSystem, numberingSystem, StringComparison.Ordinal)
                    && Read(i) is { IsEmpty: false } own)
                {
                    return own;
                }
            }

            return Read((int) form);
        }

        private CompactPatterns Read(int index)
        {
            ref var slot = ref _patterns[index];
            var patterns = Volatile.Read(ref slot);
            if (patterns is not null)
            {
                return patterns;
            }

            patterns = new CompactPatterns(_layout[index].Slots.ConvertAll(s => (s.Magnitude, s.Category, _slots[s.Slot])));
            return Interlocked.CompareExchange(ref slot, patterns, null) ?? patterns;
        }
    }
}

/// <summary>One form's compact patterns in one locale and numbering system. Immutable, so every engine shares it.</summary>
internal sealed class CompactPatterns
{
    /// <summary>The least power of ten that is abbreviated: a thousand.</summary>
    internal const int FirstMagnitude = 3;

    /// <summary>CLDR's explicit pattern for exactly 1, then its plural categories.</summary>
    internal static readonly string[] Categories = ["1", "zero", "one", "two", "few", "many", "other"];

    private const int ExactlyOne = 0;
    private const int Other = 6;

    /// <summary>By power of ten from <see cref="FirstMagnitude"/> on, then by category.</summary>
    private readonly CompactPattern?[] _patterns;

    /// <summary>By power of ten, the exponent a number of it is scaled down by, and whether its pattern depends on the category.</summary>
    private readonly int[] _exponents;
    private readonly bool[] _isInvariant;

    internal CompactPatterns(List<(int Magnitude, int Category, string Pattern)> patterns)
    {
        // Past the largest power the locale has patterns for, the largest's are written: 1000T, 10,000T.
        var count = 0;
        foreach (var (magnitude, category, pattern) in patterns)
        {
            if (category == Other && pattern.Length > 0)
            {
                count = System.Math.Max(count, magnitude - FirstMagnitude + 1);
            }
        }

        _patterns = new CompactPattern?[count * Categories.Length];
        _exponents = new int[count];
        _isInvariant = new bool[count];
        for (var i = 0; i < _isInvariant.Length; i++)
        {
            _isInvariant[i] = true;
        }

        foreach (var (magnitude, category, pattern) in patterns)
        {
            if (pattern.Length == 0)
            {
                continue;
            }

            var index = magnitude - FirstMagnitude;
            _patterns[index * Categories.Length + category] = new CompactPattern(pattern);
            if (category == Other)
            {
                // 000K writes three digits of a number of six
                _exponents[index] = magnitude + 1 - CompactPattern.DigitsOf(pattern);
            }
            else
            {
                _isInvariant[index] = false;
            }
        }
    }

    internal bool IsEmpty => _exponents.Length == 0;

    /// <summary>
    /// The power of ten https://tc39.es/ecma402/#sec-computeexponentformagnitude scales a number of
    /// <paramref name="magnitude"/> down by: 0 below a thousand, and where the locale writes the number out, as German's
    /// short form does up to a million.
    /// </summary>
    internal int ExponentOf(int magnitude) => IndexOf(magnitude) is var index && index >= 0 ? _exponents[index] : 0;

    /// <summary>
    /// The pattern of a number of <paramref name="magnitude"/>, by the plural category of the digits it is written with once
    /// scaled; null where the locale writes the number out. CLDR's pattern for exactly 1 is not one for -1: French writes 1000
    /// as <c>mille</c> and -1000 as <c>-1 millier</c>.
    /// </summary>
    internal CompactPattern? PatternOf(int magnitude, string locale, bool isNegative, string integerDigits, string fractionDigits)
    {
        var index = IndexOf(magnitude);
        if (index < 0)
        {
            return null;
        }

        var first = index * Categories.Length;
        var pattern = _patterns[first + Other];
        if (!_isInvariant[index])
        {
            var operands = PluralOperands.Of(integerDigits, fractionDigits, exponent: 0);
            var category = System.Array.IndexOf(Categories, PluralRulesData.Select(locale, ordinal: false, in operands));
            pattern = (operands.N == 1 && !isNegative ? _patterns[first + ExactlyOne] : null) ?? _patterns[first + category] ?? pattern;
        }

        return pattern is { IsNumberAlone: true } ? null : pattern;
    }

    private int IndexOf(int magnitude) => System.Math.Min(magnitude - FirstMagnitude, _exponents.Length - 1);
}

/// <summary>
/// A compact pattern as the parts a number is written with. Three types stand for what the formatter fills in:
/// <see cref="Number"/>, <see cref="Currency"/> and <see cref="Sign"/>; the rest is the abbreviation, a <c>compact</c> part,
/// and the literals around it.
/// </summary>
internal sealed class CompactPattern
{
    internal const string Number = "number";
    internal const string Currency = "currency";
    internal const string Sign = "sign";

    /// <param name="pattern">
    /// CLDR's, with a <c>0</c> for each digit, <c>¤</c> for the currency, and a <c>-</c> before the number for its sign if
    /// that is not in front of the whole pattern. An abbreviation can stand for the number: Italian's <c>mille</c> is 1000.
    /// </param>
    internal CompactPattern(string pattern)
    {
        var parts = new List<NumberFormatPart>();
        var number = pattern.IndexOf('0');
        var text = 0;
        for (var i = 0; i < pattern.Length; i++)
        {
            var type = pattern[i] switch
            {
                '0' => Number,
                '\u00a4' => Currency,
                '-' when i < number => Sign,
                _ => null,
            };
            if (type is null)
            {
                continue;
            }

            NumberFormatPart.AddAffix(parts, "compact", pattern.Substring(text, i - text));
            if (type is not Number || i == number)
            {
                parts.Add(new NumberFormatPart(type, ""));
            }

            HasCurrency |= type is Currency;
            HasSign |= type is Sign;
            text = i + 1;
        }

        NumberFormatPart.AddAffix(parts, "compact", pattern.Substring(text));
        Parts = parts.ToArray();
    }

    /// <summary>In the order they are written. Do not change it.</summary>
    internal NumberFormatPart[] Parts { get; }

    /// <summary>Whether the pattern says where the currency stands, so that nothing else writes it.</summary>
    internal bool HasCurrency { get; }

    /// <summary>
    /// Whether the pattern says where the sign stands, next to the number inside whatever else is written around it, as
    /// Swahili's <c>elfu -0</c> does.
    /// </summary>
    internal bool HasSign { get; }

    /// <summary>Whether this is <c>0</c>, CLDR's way to say that the number is written out.</summary>
    internal bool IsNumberAlone => Parts.Length == 1 && Parts[0].Type is Number;

    internal static int DigitsOf(string pattern)
    {
        var digits = 0;
        foreach (var c in pattern)
        {
            if (c == '0')
            {
                digits++;
            }
        }

        return digits;
    }
}
