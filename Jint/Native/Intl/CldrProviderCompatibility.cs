using System.Globalization;
using Jint.Native.Intl.Data;
using Jint.Native.Temporal;

namespace Jint.Native.Intl;

// What 4.x has beyond Jint 5, kept out of the files both lines share. A provider compiled against an earlier 4.x implements the
// members below and does not have the three Jint 5 added, so the interface can neither lose the first nor gain the second.

public partial interface ICldrProvider
{
    /// <summary>
    /// Gets compact number patterns for a locale.
    /// </summary>
    /// <param name="locale">The locale identifier.</param>
    /// <param name="style">Compact display style: "short" or "long".</param>
    /// <returns>Compact patterns or null if not available.</returns>
    [Obsolete("Jint does not ask for this: Intl.NumberFormat writes compact numbers from CLDR's own patterns. Jint 5 does not have it.")]
    CompactPatterns? GetCompactPatterns(string locale, string style);

    /// <summary>
    /// Gets date/time formatting patterns for a locale.
    /// </summary>
    /// <param name="locale">The locale identifier.</param>
    /// <param name="dateStyle">Date style: "full", "long", "medium", "short", or null.</param>
    /// <param name="timeStyle">Time style: "full", "long", "medium", "short", or null.</param>
    /// <returns>DateTime patterns or null if not available.</returns>
    [Obsolete("Jint does not ask for this: Intl.DateTimeFormat writes dates and times from CLDR's own patterns. Jint 5 does not have it.")]
    DateTimePatterns? GetDateTimePatterns(string locale, string? dateStyle, string? timeStyle);

    /// <summary>
    /// Gets the likely subtags expansion for a locale.
    /// </summary>
    /// <param name="locale">The locale to expand.</param>
    /// <returns>Expanded locale or null if not available.</returns>
    [Obsolete("Jint does not ask for this: Intl.Locale reads CLDR's own likely subtags. Jint 5 does not have it.")]
    string? GetLikelySubtags(string locale);

    /// <summary>
    /// Selects the plural category for a numeric value in a locale.
    /// </summary>
    /// <param name="locale">The locale identifier.</param>
    /// <param name="value">The numeric value to categorize.</param>
    /// <param name="type">Plural type: "cardinal" or "ordinal".</param>
    /// <returns>Plural category: "zero", "one", "two", "few", "many", or "other".</returns>
    [Obsolete("Jint does not ask for this: Intl.PluralRules reads CLDR's own plural rules. Jint 5 does not have it.")]
    string SelectPluralCategory(string locale, double value, string type);

    /// <summary>
    /// Gets all supported calendar identifiers.
    /// </summary>
    [Obsolete("Jint does not ask for this: Intl lists the calendars of Options.Temporal.CalendarProvider. Jint 5 does not have it.")]
    IReadOnlyCollection<string> GetSupportedCalendars();
}

public partial class DefaultCldrProvider
{
    /// <inheritdoc />
    [Obsolete("Jint does not ask for this: Intl.NumberFormat writes compact numbers from CLDR's own patterns. Jint 5 does not have it.")]
    public CompactPatterns? GetCompactPatterns(string locale, string style)
    {
        if (!IsEnglish(locale))
        {
            return null;
        }

        return style switch
        {
            "short" => new CompactPatterns { Patterns = new() { [3] = "{0}K", [6] = "{0}M", [9] = "{0}B", [12] = "{0}T" } },
            "long" => new CompactPatterns { Patterns = new() { [3] = "{0} thousand", [6] = "{0} million", [9] = "{0} billion", [12] = "{0} trillion" } },
            _ => null
        };
    }

    /// <inheritdoc />
    [Obsolete("Jint does not ask for this: Intl.DateTimeFormat writes dates and times from CLDR's own patterns. Jint 5 does not have it.")]
    public DateTimePatterns? GetDateTimePatterns(string locale, string? dateStyle, string? timeStyle) => null;

    /// <inheritdoc />
    [Obsolete("Jint does not ask for this: Intl.Locale reads CLDR's own likely subtags. Jint 5 does not have it.")]
    public string? GetLikelySubtags(string locale) => LikelySubtagsData.TryResolve(locale, out var result) ? result : null;

    /// <inheritdoc />
    [Obsolete("Jint does not ask for this: Intl.PluralRules reads CLDR's own plural rules. Jint 5 does not have it.")]
    public string SelectPluralCategory(string locale, double value, string type)
    {
        if (!double.IsFinite(value))
        {
            return "other";
        }

        var digits = System.Math.Abs(value).ToString("0.####################", CultureInfo.InvariantCulture).Split('.');
        return PluralRulesData.Select(locale, string.Equals(type, "ordinal", StringComparison.Ordinal), PluralOperands.Of(digits[0], digits.Length > 1 ? digits[1] : "", exponent: 0));
    }

    /// <inheritdoc />
    [Obsolete("Jint does not ask for this: Intl lists the calendars of Options.Temporal.CalendarProvider. Jint 5 does not have it.")]
    public IReadOnlyCollection<string> GetSupportedCalendars() => AvailableCalendars.BuiltinCalendars;
}

/// <summary>
/// The members of Jint 5's <c>ICldrProvider</c> that are not in 4.x's: a provider answers them when it derives from
/// <see cref="DefaultCldrProvider"/>, and any other has the answers of that class.
/// </summary>
internal static class CldrProviderExtensions
{
    internal static string? GetDefaultCalendar(this ICldrProvider provider, string locale) => WithEveryMember(provider).GetDefaultCalendar(locale);

    internal static string[]? GetHourCycles(this ICldrProvider provider, string locale) => WithEveryMember(provider).GetHourCycles(locale);

    internal static string[]? GetCalendars(this ICldrProvider provider, string locale) => WithEveryMember(provider).GetCalendars(locale);

    private static DefaultCldrProvider WithEveryMember(ICldrProvider provider) => provider as DefaultCldrProvider ?? DefaultCldrProvider.Instance;
}

/// <summary>
/// Compact number formatting patterns from CLDR.
/// </summary>
public sealed class CompactPatterns
{
    /// <summary>
    /// Patterns keyed by magnitude (3 for thousands, 6 for millions, etc.).
    /// Value is the pattern, e.g., "{0}K" or "{0} thousand".
    /// </summary>
    public required Dictionary<int, string> Patterns { get; init; }
}

/// <summary>
/// Date/time formatting patterns from CLDR.
/// </summary>
public sealed class DateTimePatterns
{
    /// <summary>
    /// Date pattern component.
    /// </summary>
    public string? DatePattern { get; init; }

    /// <summary>
    /// Time pattern component.
    /// </summary>
    public string? TimePattern { get; init; }

    /// <summary>
    /// Combined date/time pattern.
    /// </summary>
    public string? DateTimePattern { get; init; }
}

public sealed partial class WeekInfo
{
    /// <summary>
    /// Gets the minimal days in the first week of a year. No part of <c>Intl</c> shows them, and Jint 5 does not have them.
    /// </summary>
    public required int MinimalDays { get; init; }
}
