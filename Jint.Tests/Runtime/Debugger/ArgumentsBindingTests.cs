#nullable enable

namespace Jint.Tests.Runtime.Debugger;

/// <summary>
/// Turning the debugger on must not change what a script computes about <c>arguments</c>: which functions get an
/// arguments object of their own is the argumentsObjectNeeded decision of
/// https://tc39.es/ecma262/#sec-functiondeclarationinstantiation steps 15-18, whatever is watching.
/// </summary>
public class ArgumentsBindingTests
{
    /// <summary>Calls that rent and return arguments objects and argument arrays, to overwrite any released one.</summary>
    private const string Noise = """
        function noise() {
            for (var i = 0; i < 20; i++) {
                (function (a, b, c) { return arguments.length + a; })(i, 'n1', 'n2');
                (function (x) { return arguments[0]; })('n' + i);
            }
        }

        """;

    public static IEnumerable<TheoryDataRow<string, string, bool>> Scripts()
    {
        // every expected value is what Node 26 answers; the script leaves it in `result`
        var scripts = new (string Name, string Script, string Expected)[]
        {
            ("arrow reads outer", "function f(a) { return (() => arguments[0])(); } var result = f(1);", "1"),
            ("arrow reads outer length", "function f() { return (() => arguments.length)(); } var result = f(1, 2, 3);", "3"),
            ("arrow with a parameter", "function f() { return ((x) => arguments[0] + x)(10); } var result = f(1);", "11"),
            ("nested arrows", "function f() { return (() => (() => (() => arguments[1])())())(); } var result = f('a', 'b');", "b"),
            ("arrow after outer returned", "function outer() { return () => arguments[0] + arguments.length; } var g = outer('x', 'y'); noise(); var result = g();", "x2"),
            ("arrow parameter default", "function f() { return ((x = arguments[0]) => x)(); } var result = f('d');", "d"),
            ("arrow parameter default with block body", "function f() { return ((x = arguments[1]) => { return x; })(); } var result = f('d', 'e');", "e"),

            ("parameter named arguments", "function f(arguments) { return typeof arguments + ':' + arguments; } var result = f(5);", "number:5"),
            ("missing parameter named arguments", "function f(arguments) { return String(arguments); } var result = f();", "undefined"),
            ("second parameter named arguments", "function f(a, arguments) { return arguments; } var result = f(1, 2);", "2"),
            ("parameter named arguments with default", "function f(arguments = 'd') { return arguments; } var result = f() + f(7);", "d7"),
            ("destructured object parameter named arguments", "function f({ arguments }) { return arguments; } var result = f({ arguments: 'x' });", "x"),
            ("destructured array parameter named arguments", "function f([arguments]) { return arguments; } var result = f(['y']);", "y"),
            ("rest parameter named arguments", "function f(...arguments) { return String(arguments); } var result = f(1, 2);", "1,2"),
            ("arrow reads parameter named arguments", "function f(arguments) { return (() => arguments)(); } var result = f('p');", "p"),

            ("inner function named arguments", "function f() { function arguments() {} return typeof arguments; } var result = f(1);", "function"),
            ("arrow reads inner function named arguments", "function f() { function arguments() {} return (() => typeof arguments)(); } var result = f(1);", "function"),
            ("let named arguments", "function f() { let arguments = 3; return arguments; } var result = f(9);", "3"),
            ("const named arguments", "function f() { const arguments = 4; return arguments; } var result = f(9);", "4"),
            ("let named arguments in the dead zone", "function f() { try { arguments; } catch (e) { return e.constructor.name; } let arguments = 1; } var result = f(9);", "ReferenceError"),
            ("inner function named arguments with parameter expressions", "function f(a = (() => arguments.length)()) { function arguments() {} return a + ':' + typeof arguments; } var result = f(undefined, 1);", "2:function"),
            ("let named arguments with parameter expressions", "function f(a = (() => arguments.length)()) { let arguments = 'l'; return a + ':' + arguments; } var result = f(undefined, 1);", "2:l"),

            ("var arguments", "function f() { var arguments; return arguments.length; } var result = f(1, 2);", "2"),
            ("var arguments with initializer", "function f() { var arguments = 'v'; return arguments; } var result = f(1);", "v"),
            ("var arguments with defaults", "function f(a = 1) { var arguments; return arguments.length; } var result = f(1, 2, 3);", "3"),
            ("var arguments in arrow", "function f() { return (() => { var arguments; return String(arguments); })(); } var result = f(1);", "undefined"),
            ("var arguments with initializer in arrow", "function f() { return (() => { var arguments = 'q'; return arguments; })(); } var result = f(1);", "q"),

            ("top-level arrow", "var result = (() => typeof arguments)();", "undefined"),
            ("top-level arrow with block body", "var result = (() => { return typeof arguments; })();", "undefined"),
            ("top-level arrow reads global var", "var arguments = 'g'; var result = (() => arguments)();", "g"),
            ("top-level arrow reads global property", "globalThis.arguments = 'gp'; var result = (() => arguments)();", "gp"),

            ("arrow in object method", "var o = { m() { return (() => arguments[0])(); } }; var result = o.m('m');", "m"),
            ("arrow in constructor and methods", "class A { constructor() { this.c = (() => arguments[0])(); } m() { return (() => arguments[0])(); } static s() { return (() => arguments[0])(); } } var a = new A('c'); var result = a.c + a.m('m') + A.s('s');", "cms"),
            ("arrow in class field function", "class A { x = function () { return (() => arguments[0])(); }; } var result = new A().x('cf');", "cf"),
            ("eval in class field arrow", "class A { x = () => { try { return eval('typeof arguments'); } catch (e) { return e.name; } }; } var result = new A().x();", "SyntaxError"),
            ("arrow in generator", "function* g() { yield (() => arguments[0])(); yield (() => arguments.length)(); } var it = g('g', 2); var result = [it.next().value, it.next().value].join();", "g,2"),
            ("arrow in resumed generator", "function* g() { var f = () => arguments[0] + arguments[1]; yield; yield f(); } var it = g('g', 'v'); it.next(); noise(); var result = it.next().value;", "gv"),
            ("arguments in resumed generator", "function* g(a) { yield; yield arguments[0]; } var it = g('ga'); it.next(); noise(); var result = it.next().value;", "ga"),
            ("arrow in async function", "var result; async function a() { await 0; return (() => arguments[0])(); } a('as').then(v => result = v); noise();", "as"),
            ("async arrow", "var result; function f() { return (async () => { await 0; return arguments[0]; })(); } f('aa').then(v => result = v); noise();", "aa"),
            ("async concise arrow", "var result; function f() { return (async () => await arguments[0])(); } f('ac').then(v => result = v); noise();", "ac"),

            ("sloppy write through arguments reaches the parameter", "function f(a) { return (() => { arguments[0] = 'w'; return a; })(); } var result = f('o');", "w"),
            ("sloppy write through parameter reaches arguments", "function f(a) { var g = () => arguments[0]; a = 'n'; return g(); } var result = f('o');", "n"),
            ("strict arguments are unmapped", "function f(a) { 'use strict'; a = 'n'; return (() => arguments[0])(); } var result = f('o');", "o"),
            ("mapping survives the return", "function f(a) { return () => { a = 'z'; return arguments[0]; }; } var g = f('o'); noise(); var result = g();", "z"),

            ("direct eval in arrow", "function f() { return (() => eval('arguments[0]'))(); } var result = f('e');", "e"),
            ("direct eval in function", "function f() { return eval('arguments[0]'); } var result = f('e2');", "e2"),
            ("direct eval in returned arrow", "function f() { return () => eval('arguments[0]'); } var g = f('e3'); noise(); var result = g();", "e3"),
            ("direct eval in arrow with parameter named arguments", "function f() { return ((arguments) => eval('arguments'))('own'); } var result = f('outer');", "own"),
            ("direct eval in function with parameter named arguments", "function f(arguments) { return eval('arguments'); } var result = f('pp');", "pp"),
            ("direct eval in top-level arrow", "var result = (() => eval('typeof arguments'))();", "undefined"),
            ("strict direct eval in arrow", "function f() { 'use strict'; return (() => eval('arguments[0]'))(); } var result = f('se');", "se"),
        };

        foreach (var (name, script, expected) in scripts)
        {
            yield return new TheoryDataRow<string, string, bool>(script, expected, false) { TestDisplayName = $"{nameof(ResolvesArgumentsAsNodeDoes)}({name}, debugger off)" };
            yield return new TheoryDataRow<string, string, bool>(script, expected, true) { TestDisplayName = $"{nameof(ResolvesArgumentsAsNodeDoes)}({name}, debugger on)" };
        }
    }

    [Theory]
    [MemberData(nameof(Scripts))]
    public void ResolvesArgumentsAsNodeDoes(string script, string expected, bool debugger)
    {
        var engine = new Engine(options => options.Debugger.Enabled = debugger);

        engine.Execute(Noise + script);

        engine.Evaluate("String(result)").AsString().Should().Be(expected);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ClassNamedArgumentsIsAnEarlyError(bool debugger)
    {
        // class code is strict, so the name is refused before any of the instantiation rules apply
        var engine = new Engine(options => options.Debugger.Enabled = debugger);

        engine.Invoking(e => e.Execute("function f() { class arguments {} }")).Should().Throw<Exception>().WithMessage("*arguments*");
    }
}
