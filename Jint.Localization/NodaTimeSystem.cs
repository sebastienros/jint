using System.Globalization;
using Jint.Runtime;

namespace Jint.Localization;

/// <summary>
/// <see cref="DefaultTimeSystem"/> with the offsets that <see cref="NodaTimeZoneProvider"/> gives <c>Intl</c> and <c>Temporal</c>.
/// </summary>
internal sealed class NodaTimeSystem(TimeZoneInfo timeZone, CultureInfo parsingCulture) : DefaultTimeSystem(timeZone, parsingCulture)
{
    private readonly NodaTimeZoneRules? _rules = NodaTimeZoneProvider.Instance.FindRules(timeZone);

    internal override bool IsShipped => true;

    public override TimeSpan GetUtcOffset(long epochMilliseconds)
        => _rules is null ? base.GetUtcOffset(epochMilliseconds) : _rules.GetUtcOffset(epochMilliseconds);
}
