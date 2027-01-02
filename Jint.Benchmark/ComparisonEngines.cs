#if JINT_4X
extern alias Jint4x;
using Engine4x = Jint4x::Jint.Engine;
#endif

namespace Jint.Benchmark;

/// <summary>
/// How each engine of the comparison runs a script many times: the method prepares the script in the form that the
/// engine can keep, and returns the run, which takes a new engine each time.
/// </summary>
/// <remarks>
/// Jint.Benchmark.NativeAot compiles this file with one of the symbols, so that its program has one engine only.
/// </remarks>
internal static class ComparisonEngines
{
#if COMPARE_JINT
    public static Action Jint(string source)
    {
        var script = Engine.PrepareScript(source, strict: true);
        return () =>
        {
            var engine = new Engine(static options => options.Strict = true);
            engine.Execute(script);
        };
    }
#endif

#if JINT_4X
    public static Action Jint4x(string source)
    {
        var script = Engine4x.PrepareScript(source, strict: true);
        return () =>
        {
            var engine = new Engine4x(static options => options.Strict = true);
            engine.Execute(script);
        };
    }
#endif

#if COMPARE_NILJS
    public static Action NilJS(string source)
    {
        var script = NiL.JS.Script.Parse(source, options: NiL.JS.Options.ForceStrict);
        return () => script.Evaluate(new NiL.JS.Core.Context(strict: true));
    }
#endif

#if COMPARE_OKOJO
    // Bytecode belongs to one realm, so what Okojo can keep is the parsed program.
    public static Action Okojo(string source)
    {
        var program = global::Okojo.Parsing.JavaScriptParser.ParseScript(source);
        return () =>
        {
            using var runtime = global::Okojo.Runtime.JsRuntime.Create();
            runtime.Execute(global::Okojo.Compiler.JsCompiler.Compile(runtime.MainRealm, program));
        };
    }
#endif

#if COMPARE_YANTRAJS
    // Every context looks a source up in one cache of the process, so only the first run compiles.
    public static Action YantraJS(string source) => () =>
    {
        var context = new global::YantraJS.Core.JSContext();
        // Strict code gets no `this` at the top level unless it is passed.
        context.Eval(source, null, context);
    };
#endif

#if COMPARE_CLEARSCRIPT
    public static Action ClearScript(string source, out IDisposable isolate)
    {
        var runtime = new Microsoft.ClearScript.V8.V8Runtime();
        var script = runtime.Compile(source);
        isolate = runtime;
        return () =>
        {
            // A new context in the isolate that the runs share. Its memory is native, so it must be disposed.
            using var engine = runtime.CreateScriptEngine();
            engine.Execute(script);
        };
    }
#endif
}
