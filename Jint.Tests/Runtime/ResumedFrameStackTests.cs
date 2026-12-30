#nullable enable

namespace Jint.Tests.Runtime;

/// <summary>
/// The stack of an error names the generator or async function that runs again after a suspension, as in Node.js.
/// </summary>
public class ResumedFrameStackTests
{
    [TestCase("function* g() { yield; log(new Error('x')); }\nfunction caller(i) { i.next(); i.next(); }\ncaller(g());", "g:1", "next", "caller:2")]
    [TestCase("function* g() { log(new Error('x')); }\nfunction caller() { for (const x of g()) { } }\ncaller();", "g:1", "caller")]
    [TestCase("function* g() { log(new Error('x')); }\nfunction* outer() { yield* g(); }\nfunction caller(i) { i.next(); }\ncaller(outer());", "g:1", "outer:2", "next", "caller:3")]
    [TestCase("async function* ag() { log(new Error('x')); }\nasync function* outer() { yield* ag(); }\nfunction caller(i) { i.next(); }\ncaller(outer());", "ag:1", "outer:2", "next", "caller:3")]
    [TestCase("const g = (() => function* () { log(new Error('x')); })();\nfunction* outer() { yield* g(); }\n[...outer()];", "\\(anonymous\\):1", "outer:2")]
    [TestCase("function* g() { try { yield; } finally { log(new Error('x')); } }\nfunction caller(i) { i.next(); i.return(1); }\ncaller(g());", "g:1", "return", "caller:2")]
    [TestCase("async function a() { await null; log(new Error('x')); }\na();", "a:1")]
    [TestCase("async function a() { log(new Error('x')); }\nfunction caller() { a(); }\ncaller();", "a:1", "caller:2")]
    [TestCase("async function* ag() { await null; log(new Error('x')); }\nag().next();", "ag:1")]
    [TestCase("function* g() { yield; null.x; }\nfunction caller(i) { i.next(); try { i.next(); } catch (e) { log(e); } }\ncaller(g());", "g:1", "next", "caller:2")]
    [TestCase("function f() { log(new Error('x')); }\nfunction* g() { f(); }\nfunction caller() { g().next(); }\ncaller();", "f:1", "g:2", "next", "caller:3")]
    public void NamesTheResumedFunction(string code, params string[] expected)
    {
        var engine = new Engine();
        var stack = "";
        engine.SetValue("log", new Action<Jint.Native.JsValue>(error => stack = error.AsObject().Get("stack").AsString()));

        engine.Execute(code, "app.js");

        // "at name (app.js:line:column)", without the frame of the script. A caller that no call expression describes has
        // the line of the function that it resumed, and is expected without a line.
        var lines = stack.Split('\n').Select(static line => line.Trim()).ToArray();
        lines.Length.Should().Be(expected.Length + 1, stack);
        for (var i = 0; i < expected.Length; i++)
        {
            var parts = expected[i].Split(':');
            lines[i].Should().MatchRegex($@"^at (\w+\.|\(.*\)\.)?{parts[0]} \(app\.js:{(parts.Length > 1 ? parts[1] : @"\d+")}:\d+\)$", stack);
        }
    }
}
