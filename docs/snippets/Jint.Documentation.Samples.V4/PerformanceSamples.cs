using System.Globalization;
using Jint;
using Jint.Native;
using Jint.Native.Intl;
using Jint.Native.Temporal;
using Jint.Runtime.Interop;

namespace Documentation.Samples.V4;

public static class PerformanceSamples
{
    public static void Snapshot(Prepared<Script> script)
    {
        #region docs:v4-snapshot

        var engine = new Engine().SetValue("log", new Action<string>(Console.WriteLine));
        var snapshot = engine.Advanced.CaptureGlobalSnapshot();

        // For each run. The globals are restored also when the script throws.
        engine.Advanced.WithRestoredGlobals(snapshot, () => engine.Execute(in script));

        #endregion
    }

    public static string LazyGlobal(string user)
    {
        #region docs:v4-lazy-global

        // Once: the function runs only if a script reads `user`.
        var options = new Options()
            .AddLazyGlobal("user", static engine =>
                JsValue.FromObject(engine, engine.Advanced.HostDefined));

        // For each request
        var engine = new Engine(options);
        engine.Advanced.HostDefined = user;

        #endregion

        return engine.Evaluate("user").AsString();
    }

    #region docs:v4-records

    private static readonly JsObjectLayout RowLayout = JsObjectLayout.CreateBuilder()
        .Add("id")
        .Add("name")
        .Build();

    public static JsObject CreateRow(Engine engine, int id, string name)
        => JsObject.Create(engine, RowLayout, [new JsNumber(id), new JsString(name)]);

    #endregion

    public static JsValue OptionalData()
    {
        #region docs:v4-optional-data

        var engine = new Engine(options => options.SetReferencesResolver(
            NullPropagatingReferenceResolver.Instance,
            ReferenceResolverInterests.NullishPropertyBase));

        engine.SetValue("input", new { Address = (object?) null });
        JsValue city = engine.Evaluate("input.Address.City"); // null, not a TypeError

        #endregion

        return city;
    }

    public static string Culture()
    {
        #region docs:v4-culture

        var engine = new Engine(options => options
            .Culture(CultureInfo.GetCultureInfo("de-DE"))
            .LocalTimeZone(TimeZoneInfo.Utc));

        string number = engine.Evaluate("(1234.5).toLocaleString()").AsString(); // 1.234,5
        string date = engine.Evaluate("new Date(0).toString()").AsString(); // Thu Jan 01 1970 00:00:00 GMT+0000 …

        #endregion

        return number + "|" + date;
    }

    public static Engine Providers(ITimeZoneProvider timeZones, ICldrProvider cldr, ICalendarProvider calendars)
    {
        #region docs:v4-providers

        var engine = new Engine(options =>
        {
            options.Temporal.TimeZoneProvider = timeZones;
            options.Temporal.CalendarProvider = calendars;
            options.Intl.CldrProvider = cldr;
        });

        #endregion

        return engine;
    }
}
