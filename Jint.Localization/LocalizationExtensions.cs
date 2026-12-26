using Jint.Localization;
using Jint.Native.Intl;
using Jint.Native.Intl.Data;

namespace Jint;

/// <summary>
/// Gives an engine every language and the full history of every time zone.
/// </summary>
public static class LocalizationExtensions
{
    private static readonly DefaultCldrProvider _cldrProvider = new(
        new CldrDataSet(typeof(LocalizationExtensions).Assembly, "Jint.Localization.Data.", static () => OtherLanguagesNumberSymbols.Rows),
        isShipped: true);

    /// <summary>
    /// Lets <c>Intl</c> and <c>toLocaleString</c> write every language, and gives <c>Date</c>, <c>Intl</c> and <c>Temporal</c> the
    /// time zones of the tz database.
    /// </summary>
    /// <remarks>
    /// <para>
    /// An engine without it writes English, also when its <see cref="Options.Culture"/> is another one, and has the time zones of
    /// .NET, which leave out much of their history on Windows.
    /// </para>
    /// <para>
    /// This sets <see cref="Options.IntlOptions.CldrProvider"/> and <see cref="Options.TemporalOptions.TimeZoneProvider"/>, and
    /// makes the default of <see cref="Options.TimeSystem"/>. What you set to any of them afterwards wins, and so does a time
    /// system you set before. <see cref="Options.TimeZone"/> and <see cref="Options.Culture"/> can be set before or after it. A time
    /// zone you made yourself keeps the rules you gave it.
    /// </para>
    /// <para>
    /// A worker gets options of its own, so call this for them too.
    /// </para>
    /// </remarks>
    /// <param name="options">The options of the engine.</param>
    /// <returns>The same options.</returns>
    /// <example>
    /// <code>
    /// var engine = new Engine(options => options.UseLocalization());
    /// </code>
    /// </example>
    public static Options UseLocalization(this Options options)
    {
        options.Intl.CldrProvider = _cldrProvider;
        options.Temporal.TimeZoneProvider = NodaTimeZoneProvider.Instance;
        options.TimeSystemFactory = static (timeZone, culture) => new NodaTimeSystem(timeZone, culture);
        return options;
    }
}
