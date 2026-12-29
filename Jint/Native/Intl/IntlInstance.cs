using System.Linq;
using Jint.Native.Object;
using Jint.Native.Temporal;
using Jint.Runtime;
using Jint.Runtime.Descriptors;

namespace Jint.Native.Intl;

/// <summary>
/// https://tc39.es/ecma402/#intl-object
/// </summary>
// The 10 sub-namespace constructor references (Collator/DateTimeFormat/.../Segmenter) are lazy
// realm-intrinsic references, emitted by the generator exactly like globalThis's constructor
// properties (see GlobalObject.Properties.cs): each resolves _realm.Intrinsics.X on first read.
[JsIntrinsicReference("Collator")]
[JsIntrinsicReference("DateTimeFormat")]
[JsIntrinsicReference("DisplayNames")]
[JsIntrinsicReference("DurationFormat")]
[JsIntrinsicReference("ListFormat")]
[JsIntrinsicReference("Locale")]
[JsIntrinsicReference("NumberFormat")]
[JsIntrinsicReference("PluralRules")]
[JsIntrinsicReference("RelativeTimeFormat")]
[JsIntrinsicReference("Segmenter")]
[JsObject(UseShape = true)]
internal sealed partial class IntlInstance : ObjectInstance
{
    private readonly Realm _realm;
    private string[]? _supportedTimeZones;

    // The default providers' time zones, the same for every engine in the process. Building the list resolves every zone,
    // a system lookup each that would also churn DefaultTimeZoneProvider.Instance's bounded cache once per engine.
    private static string[]? _defaultSupportedTimeZones;

    [JsSymbol("ToStringTag", Flags = PropertyFlag.Configurable)] private static readonly JsString IntlToStringTag = new("Intl");

    internal IntlInstance(
        Engine engine,
        Realm realm,
        ObjectPrototype objectPrototype) : base(engine)
    {
        _realm = realm;
        _prototype = objectPrototype;
    }

    /// <summary>
    /// Gets the CLDR provider from engine options.
    /// </summary>
    private ICldrProvider CldrProvider => _engine.Options.Intl.CldrProvider;

    protected override void Initialize()
    {
        CreateProperties_Generated();
        CreateSymbols_Generated();
    }

    /// <summary>
    /// https://tc39.es/ecma402/#sec-intl.getcanonicallocales
    /// </summary>
    [JsFunction]
    private JsArray GetCanonicalLocales(JsValue thisObject, JsValue locales)
    {
        return new JsArray(_realm.Intrinsics.Array, IntlUtilities.CanonicalizeLocaleList(_engine, locales).Select(x => new JsString(x)).ToArray<JsValue>());
    }

    /// <summary>
    /// https://tc39.es/ecma402/#sec-intl.supportedvaluesof
    /// </summary>
    [JsFunction]
    private JsValue SupportedValuesOf(JsValue thisObject, JsValue keyArg)
    {
        var key = TypeConverter.ToString(keyArg);

        string[] values;
        switch (key)
        {
            case "calendar":
                values = GetSupportedCalendars();
                break;
            case "collation":
                values = GetSupportedCollations();
                break;
            case "currency":
                values = GetSupportedCurrencies();
                break;
            case "numberingSystem":
                values = GetSupportedNumberingSystems();
                break;
            case "timeZone":
                values = GetSupportedTimeZones();
                break;
            case "unit":
                values = GetSupportedUnits();
                break;
            default:
                Throw.RangeError(_realm, $"Invalid key: {key}");
                return Undefined;
        }

        // Sort values alphabetically
        System.Array.Sort(values, StringComparer.Ordinal);

        var result = new JsArray(_realm.Intrinsics.Array, (uint) values.Length);
        for (var i = 0; i < values.Length; i++)
        {
            result.SetIndexValue((uint) i, values[i], updateLength: true);
        }

        return result;
    }

    /// <summary>
    /// https://tc39.es/ecma402/#sec-intl.supportedvaluesof step 2 — the calendars this engine answers for,
    /// which is one list rather than this one's own. Extending it is <c>ICalendarProvider</c>: a calendar
    /// needs conversions before it needs names, and a host that adds one adds it once.
    /// </summary>
    private string[] GetSupportedCalendars() => AvailableCalendars.SupportedValues(_engine);

    private string[] GetSupportedCollations()
    {
        // Use CLDR provider for supported collations
        var collations = CldrProvider.GetSupportedCollations();
        var result = new string[collations.Count];
        var i = 0;
        foreach (var collation in collations)
        {
            result[i++] = collation;
        }
        return result;
    }

    private string[] GetSupportedCurrencies()
    {
        // Use CLDR provider for supported currencies
        var currencies = CldrProvider.GetSupportedCurrencies();
        var result = new string[currencies.Count];
        var i = 0;
        foreach (var currency in currencies)
        {
            result[i++] = currency;
        }
        return result;
    }

    private string[] GetSupportedNumberingSystems()
    {
        // Use CLDR provider for supported numbering systems
        var systems = CldrProvider.GetSupportedNumberingSystems();
        var result = new string[systems.Count];
        var i = 0;
        foreach (var system in systems)
        {
            result[i++] = system;
        }
        return result;
    }

    /// <summary>
    /// https://tc39.es/ecma402/#sec-availableprimarytimezoneidentifiers: the CLDR provider's zones that the engine's time
    /// zone provider resolves and names by themselves, its primary identifier for them. So <c>Intl.DateTimeFormat</c> and
    /// <c>Temporal</c> accept every zone listed (on .NET Framework the default provider resolves a fraction of them), and
    /// no two listed zones are equal: a provider that follows tzdata's merges names <c>Africa/Accra</c> by
    /// <c>Africa/Abidjan</c>, so it lists only the latter. Built once per process for the default providers and once per
    /// realm for a host's.
    /// </summary>
    private string[] GetSupportedTimeZones()
    {
        var timeZoneProvider = _engine.Options.Temporal.TimeZoneProvider;
        var cldrProvider = CldrProvider;
        var zones = ReferenceEquals(timeZoneProvider, DefaultTimeZoneProvider.Instance) && DefaultCldrProvider.IsShipped(cldrProvider)
            ? _defaultSupportedTimeZones ??= BuildSupportedTimeZones(cldrProvider, timeZoneProvider)
            : _supportedTimeZones ??= BuildSupportedTimeZones(cldrProvider, timeZoneProvider);

        // A copy: SupportedValuesOf sorts what it is given.
        return (string[]) zones.Clone();
    }

    private static string[] BuildSupportedTimeZones(ICldrProvider cldrProvider, ITimeZoneProvider timeZoneProvider)
    {
        var zones = new List<string>();
        foreach (var zone in cldrProvider.GetSupportedTimeZones())
        {
            if (string.Equals(GetAvailablePrimaryTimeZone(timeZoneProvider, zone), zone, StringComparison.Ordinal))
            {
                zones.Add(zone);
            }
        }

        return zones.ToArray();
    }

    /// <summary>
    /// The primary identifier <paramref name="timeZoneProvider"/> gives <paramref name="zone"/>, or null where the provider
    /// cannot resolve it.
    /// </summary>
    internal static string? GetAvailablePrimaryTimeZone(ITimeZoneProvider timeZoneProvider, string zone)
        => timeZoneProvider.GetPrimaryTimeZoneIdentifier(zone) is { } primary && timeZoneProvider.IsValidTimeZone(primary) ? primary : null;

    private string[] GetSupportedUnits()
    {
        // Use CLDR provider for supported units
        var units = CldrProvider.GetSupportedUnits();
        var result = new string[units.Count];
        var i = 0;
        foreach (var unit in units)
        {
            result[i++] = unit;
        }
        return result;
    }
}
