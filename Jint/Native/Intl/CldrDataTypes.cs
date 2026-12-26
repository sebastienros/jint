namespace Jint.Native.Intl;

/// <summary>
/// List formatting patterns from CLDR.
/// </summary>
public sealed class ListPatterns
{
    /// <summary>
    /// Pattern for the first pair in a list of 3+ items. E.g., "{0}, {1}".
    /// </summary>
    public required string Start { get; init; }

    /// <summary>
    /// Pattern for middle pairs in a list of 4+ items. E.g., "{0}, {1}".
    /// </summary>
    public required string Middle { get; init; }

    /// <summary>
    /// Pattern for the last pair in a list of 3+ items. E.g., "{0}, and {1}".
    /// </summary>
    public required string End { get; init; }

    /// <summary>
    /// Pattern for exactly two items. E.g., "{0} and {1}".
    /// </summary>
    public required string Two { get; init; }
}

/// <summary>
/// Relative time formatting patterns from CLDR.
/// </summary>
public sealed class RelativeTimePatterns
{
    /// <summary>
    /// Pattern for future singular. E.g., "in {0} day".
    /// Legacy property for backwards compatibility. Use FuturePatterns for full plural form support.
    /// </summary>
    public string Future { get; init; } = "";

    /// <summary>
    /// Pattern for past singular. E.g., "{0} day ago".
    /// Legacy property for backwards compatibility. Use PastPatterns for full plural form support.
    /// </summary>
    public string Past { get; init; } = "";

    /// <summary>
    /// Pattern for future plural. E.g., "in {0} days".
    /// Legacy property for backwards compatibility. Use FuturePatterns for full plural form support.
    /// </summary>
    public string FuturePlural { get; init; } = "";

    /// <summary>
    /// Pattern for past plural. E.g., "{0} days ago".
    /// Legacy property for backwards compatibility. Use PastPatterns for full plural form support.
    /// </summary>
    public string PastPlural { get; init; } = "";

    /// <summary>
    /// Full plural form support for future patterns.
    /// Dictionary keyed by plural form (one, few, many, other).
    /// If set, this takes precedence over Future/FuturePlural.
    /// </summary>
    public Dictionary<string, string>? FuturePatterns { get; init; }

    /// <summary>
    /// Full plural form support for past patterns.
    /// Dictionary keyed by plural form (one, few, many, other).
    /// If set, this takes precedence over Past/PastPlural.
    /// </summary>
    public Dictionary<string, string>? PastPatterns { get; init; }
}

/// <summary>
/// Currency formatting data from CLDR.
/// </summary>
public sealed class CurrencyData
{
    /// <summary>
    /// Gets the symbol <c>currencyDisplay: "symbol"</c> writes, which may name the country. E.g., "US$".
    /// </summary>
    public required string Symbol { get; init; }

    /// <summary>
    /// Gets the symbol <c>currencyDisplay: "narrowSymbol"</c> writes. E.g., "$" instead of "US$".
    /// </summary>
    /// <remarks>Null falls back to <see cref="Symbol"/>.</remarks>
    public string? NarrowSymbol { get; init; }

    /// <summary>
    /// Gets the name <c>currencyDisplay: "name"</c> writes beside an amount. E.g., "US dollars".
    /// </summary>
    /// <remarks>
    /// <para>
    /// This is the name for the plural category "other", and for every category without a name of its own below.
    /// </para>
    /// <para>
    /// It is not the name <c>Intl.DisplayNames</c> shows — CLDR spells that one "US Dollar" and
    /// <see cref="ICldrProvider.GetCurrencyDisplayName"/> answers for it.
    /// </para>
    /// </remarks>
    public required string DisplayName { get; init; }

    /// <summary>
    /// Gets the name beside an amount of the plural category "zero", or null for <see cref="DisplayName"/>.
    /// </summary>
    public string? DisplayNameZero { get; init; }

    /// <summary>
    /// Gets the name beside an amount of the plural category "one", or null for <see cref="DisplayName"/>. E.g., "US dollar".
    /// </summary>
    public string? DisplayNameOne { get; init; }

    /// <summary>
    /// Gets the name beside an amount of the plural category "two", or null for <see cref="DisplayName"/>.
    /// </summary>
    public string? DisplayNameTwo { get; init; }

    /// <summary>
    /// Gets the name beside an amount of the plural category "few", or null for <see cref="DisplayName"/>.
    /// </summary>
    public string? DisplayNameFew { get; init; }

    /// <summary>
    /// Gets the name beside an amount of the plural category "many", or null for <see cref="DisplayName"/>.
    /// </summary>
    public string? DisplayNameMany { get; init; }
}

/// <summary>
/// Unit formatting patterns from CLDR.
/// Supports all CLDR plural categories: zero, one, two, few, many, other.
/// </summary>
/// <remarks>
/// A pattern without <c>{0}</c> stands for the number as well: Arabic's long year is <c>سنة</c> for one of it, and neither the
/// digits nor the sign is written then.
/// </remarks>
public sealed class UnitPatterns
{
    /// <summary>
    /// Display name for the unit. E.g., "meters".
    /// </summary>
    public required string DisplayName { get; init; }

    /// <summary>
    /// Pattern for zero (some languages). E.g., "{0} ימים" in Hebrew for 0 days.
    /// </summary>
    public string? Zero { get; init; }

    /// <summary>
    /// Pattern for singular. E.g., "{0} meter".
    /// </summary>
    public string? One { get; init; }

    /// <summary>
    /// Pattern for dual (some languages like Arabic). E.g., "{0} يومان" for 2 days.
    /// </summary>
    public string? Two { get; init; }

    /// <summary>
    /// Pattern for few (some languages like Polish, Russian). E.g., "{0} dni" for 3-4 days.
    /// </summary>
    public string? Few { get; init; }

    /// <summary>
    /// Pattern for many (some languages like Polish, Russian). E.g., "{0} dni" for 5+ days.
    /// </summary>
    public string? Many { get; init; }

    /// <summary>
    /// Pattern for plural/other. E.g., "{0} meters". Required fallback.
    /// </summary>
    public required string Other { get; init; }
}

/// <summary>
/// Week information from CLDR.
/// </summary>
public sealed partial class WeekInfo
{
    /// <summary>
    /// Gets the day a week starts on.
    /// </summary>
    public required DayOfWeek FirstDay { get; init; }

    /// <summary>
    /// Gets the days that are weekend, which <c>getWeekInfo</c> reports sorted with Sunday last.
    /// </summary>
    /// <remarks>Null and empty both report an empty <c>weekend</c> array.</remarks>
    public DayOfWeek[]? Weekend { get; init; }
}
