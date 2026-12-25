using Jint;
using Jint.Native;
using Jint.Runtime.Interop;

namespace Documentation.Samples.V4;

public static class ScriptSamples
{
    public static void Hello()
    {
        #region docs:v4-hello

        var engine = new Engine()
            .SetValue("log", new Action<string>(Console.WriteLine));

        engine.Execute("log('Hello from JavaScript')");

        #endregion
    }

    public static double Evaluate()
    {
        #region docs:v4-evaluate

        var engine = new Engine();

        engine.Execute("function square(x) { return x * x; }", "math.js");
        double result = engine.Evaluate("square(6)").AsNumber(); // 36

        #endregion

        return result;
    }

    public static double Invoke()
    {
        #region docs:v4-invoke

        var engine = new Engine()
            .Execute("""
                function add(a, b) { return a + b; }
                const api = { twice: x => x * 2 };
                """);

        double sum = engine.Invoke("add", 1, 2).AsNumber(); // 3

        // A const, a let or a nested function: evaluate it, then invoke the value.
        JsValue twice = engine.Evaluate("api.twice");
        double result = engine.Invoke(twice, 21).AsNumber(); // 42

        #endregion

        return sum + result;
    }

    #region docs:v4-prepare

    // Parsed once. Any engine on any thread can run it.
    private static readonly Prepared<Script> Rule =
        Engine.PrepareScript("order.Total > 100", source: "rule.js", strict: true);

    public static bool IsLarge(Order order)
    {
        var engine = new Engine().SetValue("order", order);
        return engine.Evaluate(in Rule).AsBoolean();
    }

    #endregion

    public static double Context()
    {
        #region docs:v4-context

        var engine = new Engine();
        JsValue total = engine.Evaluate("(ctx) => ctx.price * ctx.quantity");

        double first = engine.Invoke(total, new { price = 4, quantity = 3 }).AsNumber(); // 12
        double second = engine.Invoke(total, new { price = 5, quantity = 2 }).AsNumber(); // 10

        #endregion

        return first + second;
    }

    public static string ReadValue()
    {
        #region docs:v4-read-value

        JsValue value = new Engine().Evaluate("({ name: 'Ada', score: 9.5 })");

        string name = "";
        if (value.IsObject())
        {
            name = value.AsObject().Get("name").AsString(); // "Ada"
        }

        #endregion

        return name;
    }

    public static int ConvertValue()
    {
        #region docs:v4-convert

        var engine = new Engine();
        var result = (IDictionary<string, object?>) engine
            .Evaluate("({ ok: true, items: [1, 2] })")
            .ToObject()!;

        bool ok = (bool) result["ok"]!;
        var items = (object[]) result["items"]!; // two doubles

        #endregion

        return ok ? items.Length : 0;
    }

    public static string Json()
    {
        #region docs:v4-json

        string json = new Engine()
            .Evaluate("JSON.stringify({ ok: true, items: [1, 2] })")
            .AsString();

        #endregion

        return json;
    }

    public static void ExposeObject(Order order)
    {
        #region docs:v4-expose-object

        var engine = new Engine().SetValue("order", order);

        engine.Execute("order.Total = 50"); // changes your .NET object

        #endregion
    }

    public static Engine ReadOnly(Order order)
    {
        #region docs:v4-read-only

        var engine = new Engine(options =>
        {
            options.AllowClrWrite(false);
            options.Interop.ArrayConversion = ArrayConversionMode.Copy;
        }).SetValue("order", order);

        #endregion

        return engine;
    }

    public static Engine ExportType()
    {
        #region docs:v4-type

        var engine = new Engine();
        engine.SetValue("Order", TypeReference.CreateTypeReference<Order>(engine));

        engine.Execute("const order = new Order(); order.Total = 10;");

        #endregion

        return engine;
    }

    public static double AllowClr()
    {
        #region docs:v4-allow-clr

        // Trusted scripts only.
        var engine = new Engine(options => options.AllowClr(typeof(Order).Assembly));

        var count = engine.Evaluate("""
            const StringList = System.Collections.Generic.List(System.String);
            const list = new StringList();
            list.Add('foo');

            const Samples = importNamespace('Documentation.Samples.V4');
            const order = new Samples.Order();

            list.Count
            """).AsNumber(); // 1

        #endregion

        return count;
    }

    public static double Linq(List<Order> orders)
    {
        #region docs:v4-extension-methods

        var engine = new Engine(options => options.AddExtensionMethods(typeof(Enumerable)))
            .SetValue("orders", orders);

        var large = engine.Evaluate("orders.Where(x => x.Total > 100).Count()").AsNumber();

        #endregion

        return large;
    }

    public static Engine MemberFilter()
    {
        #region docs:v4-member-filter

        var engine = new Engine(options => options.SetTypeResolver(new TypeResolver
        {
            MemberFilter = member => member.Name != "InternalNote"
        }));

        #endregion

        return engine;
    }

    public static Engine Wrap()
    {
        #region docs:v4-proxy-usage

        var engine = new Engine(options =>
            options.SetWrapObjectHandler((e, target, type) =>
                e.Advanced.CreateProxy(ObjectWrapper.Create(e, target, type), new LoggingHandler())));

        #endregion

        return engine;
    }
}

public sealed class Order
{
    public double Total { get; set; }

    public string Country { get; set; } = "FI";

    public string? InternalNote { get; set; }

    public List<string> Tags { get; } = [];
}
