using Jint.Runtime;

namespace Jint.Native.Intl.Data;

/// <summary>
/// CLDR's names of languages, regions, scripts, language variants, calendars and date-time fields for every locale
/// <see cref="DateTimePatternData"/> carries, read from the embedded <c>DisplayNames.bin</c>: the [[Fields]] of
/// https://tc39.es/ecma402/#sec-Intl.DisplayNames for every type but currency, whose names <see cref="CurrencyNameData"/> has.
/// The resource is read by <see cref="LocaleSlotData{TView}"/>; a block is inflated the first time a locale of its language
/// names something.
/// </summary>
internal sealed partial class DisplayNameData
{
    private const string ResourceName = "Jint.Native.Intl.Data.DisplayNames.bin";

    internal static readonly DisplayNameData Shared = new(OpenEmbeddedResource, DateTimePatternData.Shared);

    private readonly LocaleSlotData<DisplayNameLocale> _data;

    /// <param name="openResource">Opens a seekable stream over the resource; called once for the index and once per block inflated.</param>
    /// <param name="patterns">The date and time data whose locales and parents this data follows.</param>
    internal DisplayNameData(Func<Stream> openResource, DateTimePatternData patterns)
    {
        _data = new LocaleSlotData<DisplayNameLocale>("display name", nameof(DisplayNameData), "JDSP", openResource, patterns, CldrVersion, SlotCount, LocaleCount, static slotNames =>
        {
            CheckLayout(slotNames);
            return slots => new DisplayNameLocale(slotNames, slots);
        });
    }

    /// <summary>
    /// The names of the CLDR locale that serves the BCP 47 tag <paramref name="locale"/> (<see cref="DateTimePatternData.ResolveLocale"/>).
    /// </summary>
    internal DisplayNameLocale GetLocale(string locale) => _data.GetView(locale);

    /// <summary>The slots <see cref="DisplayNameLocale"/> searches: <c>&lt;type&gt;/&lt;code&gt;</c> in ordinal order.</summary>
    private static void CheckLayout(string[] slotNames)
    {
        var ok = slotNames.Length > 0;
        for (var i = 0; ok && i < slotNames.Length; i++)
        {
            ok = slotNames[i].IndexOf('/') > 0 && (i == 0 || string.CompareOrdinal(slotNames[i - 1], slotNames[i]) < 0);
        }

        if (!ok)
        {
            Throw.InvalidOperationException("The embedded display name data has a layout DisplayNameData does not read; update both together.");
        }
    }

    private static Stream OpenEmbeddedResource()
    {
        // As DateTimePatternData's: a constant name on the declaring type's own assembly, which trimming and Native AOT keep.
        return typeof(DisplayNameData).Assembly.GetManifestResourceStream(ResourceName)
               ?? throw new InvalidOperationException("Could not load the embedded Intl display name data.");
    }
}

/// <summary>
/// One locale's names, resolved through its CLDR parents. A code is spelled as
/// https://tc39.es/ecma402/#sec-canonicalcodefordisplaynames returns it, and what the locale has no name for is null.
/// </summary>
internal sealed class DisplayNameLocale
{
    private readonly string[] _slotNames;
    private readonly string[] _slots;

    internal DisplayNameLocale(string[] slotNames, string[] slots)
    {
        _slotNames = slotNames;
        _slots = slots;
    }

    /// <summary>CLDR's <c>localePattern</c>: a language's name, <c>{0}</c>, and what qualifies it, <c>{1}</c>.</summary>
    internal string LocalePattern => Read("pattern/locale", form: 0)!;

    /// <summary>CLDR's <c>localeSeparator</c>: the qualifiers so far, <c>{0}</c>, and the next one, <c>{1}</c>.</summary>
    internal string LocaleSeparator => Read("pattern/separator", form: 0)!;

    internal string? GetCalendar(string calendar) => Read("calendar/" + calendar, form: 0);

    internal string? GetField(string field, string style)
        => Read("field/" + field, style switch { "short" => 1, "narrow" => 2, _ => 0 });

    /// <param name="tag">A language alone or with its script, region or both, where CLDR has a name for all of it.</param>
    /// <param name="abbreviated">Whether to prefer the short name, which few have: English has <c>UK English</c>.</param>
    internal string? GetLanguage(string tag, bool abbreviated) => Read("language/" + tag, abbreviated ? 1 : 0);

    internal string? GetRegion(string region, bool abbreviated) => Read("region/" + region, abbreviated ? 1 : 0);

    /// <summary>The name of a script beside a language's: <c>Simplified</c>.</summary>
    internal string? GetScript(string script, bool abbreviated) => Read("script/" + script, abbreviated ? 1 : 0);

    /// <summary>The name of a script by itself: <c>Simplified Han</c>.</summary>
    internal string? GetStandAloneScript(string script, bool abbreviated) => Read("script/" + script, abbreviated ? 3 : 2);

    internal string? GetVariant(string variant) => Read("variant/" + variant, form: 0);

    /// <summary>
    /// The <paramref name="form"/> of a slot whose value is its forms separated by line feeds, one that is absent or empty being
    /// the first one's. The first can be empty too: Arabic has a short name for <c>en-GB</c> and no long one.
    /// </summary>
    private string? Read(string slotName, int form)
    {
        var slot = System.Array.BinarySearch(_slotNames, slotName, StringComparer.Ordinal);
        if (slot < 0 || _slots[slot].Length == 0)
        {
            return null;
        }

        var forms = _slots[slot].Split('\n');
        var name = (uint) form < (uint) forms.Length && forms[form].Length > 0 ? forms[form] : forms[0];
        return name.Length > 0 ? name : null;
    }
}
