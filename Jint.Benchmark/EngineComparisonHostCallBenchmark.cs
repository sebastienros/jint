#if JINT_4X
extern alias Jint4x;
using Engine4x = Jint4x::Jint.Engine;
using Value4x = Jint4x::Jint.Native.JsValue;
#endif
using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Configs;
using BenchmarkDotNet.Order;
using Jint.Native;
using Microsoft.ClearScript;
using Microsoft.ClearScript.V8;
using Okojo.Runtime;
using NilArguments = NiL.JS.Core.Arguments;
using NilContext = NiL.JS.Core.Context;
using NilFunction = NiL.JS.BaseLibrary.Function;
using OkojoValue = Okojo.JsValue;
using YantraArguments = YantraJS.Core.Arguments;
using YantraContext = YantraJS.Core.JSContext;
using YantraNumber = YantraJS.Core.JSNumber;
using YantraString = YantraJS.Core.JSString;
using YantraUndefined = YantraJS.Core.JSUndefined;
using YantraValue = YantraJS.Core.JSValue;

namespace Jint.Benchmark;

/// <summary>
/// .NET calls a JavaScript function on one engine that lives as long as the application: a rule with three
/// arguments, and a function that takes and returns JSON. Every other comparison creates an engine for each
/// run and calls in the other direction. The functions are warm, as they are in such an application.
/// </summary>
[Config(typeof(EngineComparisonBenchmark.Config))]
[RankColumn]
[MemoryDiagnoser]
[Orderer(SummaryOrderPolicy.FastestToSlowest)]
[GroupBenchmarksBy(BenchmarkLogicalGroupRule.ByParams)]
[HideColumns("Error", "Gen0", "Gen1", "Gen2")]
[BenchmarkCategory("EngineComparison")]
public class EngineComparisonHostCallBenchmark
{
    private const string Order = """{"id":4711,"lines":[{"quantity":2,"unitPrice":10},{"quantity":1,"unitPrice":5},{"quantity":7,"unitPrice":3}]}""";
    private const string OrderSummary = """{"id":4711,"lines":3,"total":46}""";

    private object _engine;

    [Params("call-rule", "call-json")]
    public string FileName { get; set; }

    private bool IsRule => FileName == "call-rule";

    private string Function => IsRule ? "price" : "summarizeOrder";

    private static void Check(double price)
    {
        if (Math.Abs(price - 178.8375) > 1e-9)
        {
            throw new InvalidOperationException($"Wrong price: {price}");
        }
    }

    private static void Check(string summary)
    {
        if (summary != OrderSummary)
        {
            throw new InvalidOperationException($"Wrong summary: {summary}");
        }
    }

    private Engine _jint;
    private Native.JsValue _jintFunction;

    [GlobalSetup(Target = nameof(Jint))]
    public void SetupJint()
    {
        _jint = new Engine(static options => options.Strict = true);
        _jint.Execute(ComparisonScripts.Load("host-calls", nameof(Jint)));
        _jintFunction = _jint.GetValue(Function);
    }

    [Benchmark]
    public void Jint()
    {
        if (IsRule)
        {
            Check(_jint.Invoke(_jintFunction, 15, 10, "FI").AsNumber());
        }
        else
        {
            Check(_jint.Invoke(_jintFunction, Order).AsString());
        }
    }

#if JINT_4X
    private Engine4x _jint4x;
    private Value4x _jint4xFunction;

    [GlobalSetup(Target = nameof(Jint4x))]
    public void SetupJint4x()
    {
        _jint4x = new Engine4x(static options => options.Strict = true);
        _jint4x.Execute(ComparisonScripts.Load("host-calls", nameof(Jint4x)));
        _jint4xFunction = _jint4x.GetValue(Function);
    }

    [Benchmark]
    public void Jint4x()
    {
        if (IsRule)
        {
            Check((double) _jint4x.Invoke(_jint4xFunction, 15, 10, "FI").ToObject());
        }
        else
        {
            Check((string) _jint4x.Invoke(_jint4xFunction, Order).ToObject());
        }
    }
#endif

    private NilFunction _nilFunction;

    [GlobalSetup(Target = nameof(NilJS))]
    public void SetupNilJS()
    {
        var context = new NilContext(strict: true);
        // Strict code declares its functions in a scope of its own, so the function is taken as the value of the script.
        _nilFunction = (NilFunction) context.Eval(ComparisonScripts.Load("host-calls", nameof(NilJS)) + Function).Value;
    }

    [Benchmark]
    public void NilJS()
    {
        if (IsRule)
        {
            Check((double) _nilFunction.Call(new NilArguments { 15, 10, "FI" }));
        }
        else
        {
            Check(_nilFunction.Call(new NilArguments { Order }).ToString());
        }
    }

    private JsRuntime _okojo;
    private OkojoValue _okojoFunction;

    [GlobalSetup(Target = nameof(Okojo))]
    public void SetupOkojo()
    {
        _okojo = JsRuntime.Create();
        _okojo.Execute(ComparisonScripts.Load("host-calls", nameof(Okojo)));
        _okojoFunction = _okojo.Evaluate(Function);
    }

    [Benchmark]
    public void Okojo()
    {
        if (IsRule)
        {
            Check(_okojo.MainRealm.Call(_okojoFunction, OkojoValue.Undefined, 15, 10, "FI").NumberValue);
        }
        else
        {
            Check(_okojo.MainRealm.Call(_okojoFunction, OkojoValue.Undefined, Order).AsString());
        }
    }

    private YantraValue _yantraFunction;

    [GlobalSetup(Target = nameof(YantraJS))]
    public void SetupYantraJS()
    {
        var context = new YantraContext();
        context.Eval(ComparisonScripts.Load("host-calls", nameof(YantraJS)), null, context);
        _yantraFunction = context[(YantraValue) new YantraString(Function)];
        _engine = context;
    }

    [Benchmark]
    public void YantraJS()
    {
        if (IsRule)
        {
            Check(_yantraFunction.InvokeFunction(new YantraArguments(
                YantraUndefined.Value, new YantraNumber(15), new YantraNumber(10), new YantraString("FI"))).DoubleValue);
        }
        else
        {
            Check(_yantraFunction.InvokeFunction(new YantraArguments(YantraUndefined.Value, new YantraString(Order))).ToString());
        }
    }

    private V8ScriptEngine _v8;
    private ScriptObject _v8Function;

    [GlobalSetup(Target = nameof(ClearScript))]
    public void SetupClearScript()
    {
        _v8 = new V8ScriptEngine();
        _v8.Execute(ComparisonScripts.Load("host-calls", nameof(ClearScript)));
        _v8Function = (ScriptObject) _v8.Global[Function];
    }

    [Benchmark]
    public void ClearScript()
    {
        if (IsRule)
        {
            Check(Convert.ToDouble(_v8Function.Invoke(asConstructor: false, 15, 10, "FI")));
        }
        else
        {
            Check((string) _v8Function.Invoke(asConstructor: false, Order));
        }
    }

    [GlobalCleanup(Target = nameof(ClearScript))]
    public void CleanupClearScript() => _v8.Dispose();
}
